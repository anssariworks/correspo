using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace Correspo.Imap;

/// <summary>
/// The same on Gmail, where moving means changing labels. What is in All Mail is never marked as deleted and never expunged there: depending on a setting of the account, that would archive the message or destroy it.
/// Deleting is a MOVE to Trash, and only what stands in Trash or Spam can be removed for good.
/// </summary>
internal sealed class GmailChanges(Line line, Folders folders, Mapping mapping, Notes notes, Reader reader, Labels labels, Whereabouts where) : Changes(line, folders, mapping, notes, reader)
{
    const string OnlyDrafts = "Gmail decides itself which messages are drafts, so a draft stays in its folder until it is sent or deleted.";
    sealed record Plan(IReadOnlyList<string> Add, IReadOnlyList<string> Remove, Labels.Filed? Note, Labels.Filed? Before);

    protected override async Task<IReadOnlyList<Item[]>> GroupAsync(IReadOnlyList<MessageKey> keys, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel)
    {
        var numbers = keys.Select(k => (Key: k, Number: Position.Number(k.Id))).Where(k => k.Number != null).ToDictionary(k => k.Key, k => k.Number!.Value);
        List<Item> items = [];
        foreach (var part in numbers.Chunk(500))
        {
            var found = await Line.RunAsync((c, t) => Reader.FindAsync(c, [.. part.Select(p => p.Value)], t), cancel).ConfigureAwait(false);
            foreach (var (key, number) in part) if (found.TryGetValue(number, out var at)) items.Add(new(key, at));
        }
        return [.. items.GroupBy(i => (i.At.Shelf, i.At.Validity)).Select(g => g.ToArray())];
    }

    protected override Task ApplyAsync(MailChange change, string shelf, uint validity, Item[] items, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel) => change switch
    {
        MailChange.SetCategories c => WithAsync(shelf, validity, items, false, results, async (folder, found, t) =>
        {
            foreach (var (wanted, some) in Sorted(c, found, m => Mapping.Marked(m).Concat(labels.Others(labels.Place(shelf, Number(m), Mapping.Names(m), Mapping.IsDraft(m)), Mapping.Names(m))))) await SortAsync(folder, shelf, some, wanted, t).ConfigureAwait(false);
        }, cancel),
        MailChange.Move c => FileAsync(items, Folders.Find(c.FolderId), results, cancel),
        MailChange.Copy c when labels.Of(c.FolderId) is { } label && shelf == Folders.All => WithAsync(shelf, validity, items, false, results, (folder, found, t) => AddAsync(folder, found, [label], [], t), cancel),
        MailChange.Copy => throw new MailException(MailError.NotSupported, "Gmail keeps one copy of each message. It can be copied to a label, or moved."),
        _ => base.ApplyAsync(change, shelf, validity, items, results, cancel)
    };

    static ulong Number(IMessageSummary m) => m.GMailMessageId ?? 0;

    /// <summary>A category with the name of a label is that label. Any other name is kept as a keyword.</summary>
    async Task SortAsync(ImapFolder folder, string shelf, IReadOnlyList<IMessageSummary> found, IReadOnlyList<string> categories, CancellationToken cancel)
    {
        var tags = categories.Where(labels.IsLabel).ToHashSet(StringComparer.Ordinal);
        await KeywordsAsync(folder, found, [.. categories.Where(c => !tags.Contains(c)).Select(Mapping.Categories.Keyword).Distinct(StringComparer.OrdinalIgnoreCase)], cancel).ConfigureAwait(false);
        foreach (var group in found.GroupBy(m => labels.Place(shelf, Number(m), Mapping.Names(m), Mapping.IsDraft(m))))
        {
            var remove = group.SelectMany(m => labels.Others(group.Key, Mapping.Names(m))).Distinct().Except(tags).ToArray();
            await AddAsync(folder, [.. group], [.. tags.Where(t => t != labels.Of(group.Key))], remove, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Changes labels that aren't the place of a message, and makes sure that it stays in its place.</summary>
    async Task AddAsync(ImapFolder folder, IReadOnlyList<IMessageSummary> found, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken cancel)
    {
        var before = found.Select(m => (Number: Number(m), Note: labels.Note(Number(m)))).ToArray();
        labels.Note([.. found.Select(m => (Number(m), Place: labels.Place(Folders.All, Number(m), Mapping.Names(m), Mapping.IsDraft(m)), After: labels.Place(Folders.All, Number(m), [.. Mapping.Names(m).Except(remove).Union(add)], Mapping.IsDraft(m))))
            .Where(p => p.After != p.Place).Select(p => (p.Item1, (Labels.Filed?)new Labels.Filed(p.Place, false)))]);
        try { await LabelAsync(folder, found.Select(m => m.UniqueId.Id), add, remove, cancel).ConfigureAwait(false); }
        catch (ImapCommandException) { labels.Note(before); throw; }
    }

    static async Task LabelAsync(ImapFolder folder, IEnumerable<uint> uids, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken cancel)
    {
        var ids = Ids(uids);
        // Added first, so a message is never without a place in between.
        if (add.Count > 0) await folder.StoreAsync(ids, new StoreLabelsRequest(StoreAction.Add, add) { Silent = true }, cancel).ConfigureAwait(false);
        if (remove.Count > 0) await folder.StoreAsync(ids, new StoreLabelsRequest(StoreAction.Remove, remove) { Silent = true }, cancel).ConfigureAwait(false);
    }

    /// <summary>Brings messages to a place. Each run starts with a look at where they are, so it can be repeated after a lost connection.</summary>
    async Task FileAsync(Item[] items, Shelf to, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel)
    {
        if (!to.Holds) throw new MailException(MailError.Invalid, "This folder can't hold messages.");
        if (to.Kind == FolderKind.Drafts) throw new MailException(MailError.Invalid, OnlyDrafts);
        bool hidden = to.Kind is FolderKind.Deleted or FolderKind.Junk;
        var keys = items.ToDictionary(i => Position.Number(i.Key.Id)!.Value, i => i.Key);
        Dictionary<ulong, Plan> plans = [];
        Dictionary<ulong, string>? from = null;
        await Line.RunAsync(async (client, token) =>
        {
            var at = await Reader.FindAsync(client, keys.Keys, token).ConfigureAwait(false);
            from ??= at.Where(a => a.Value.Shelf != Folders.All).ToDictionary(a => a.Key, a => a.Value.Shelf);
            string goal = hidden ? to.Id : Folders.All;
            var away = at.Where(a => a.Value.Shelf != goal).GroupBy(a => (a.Value.Shelf, a.Value.Validity)).ToArray();
            if (away.Length > 0)
            {
                // Gmail takes a message out of Trash when it is moved to where it should stand. For Sent and the archive that is All Mail.
                var door = await client.GetFolderAsync(hidden || to.Kind is FolderKind.Inbox or FolderKind.Other ? to.Path : Folders.PathOf(Folders.All), token).ConfigureAwait(false);
                foreach (var group in away)
                {
                    var source = await WritableAsync(client, Folders.PathOf(group.Key.Shelf), group.Key.Validity, token).ConfigureAwait(false);
                    await source.MoveToAsync(Ids(group.Select(a => a.Value.Uid)), new MoveRequest(door), token).ConfigureAwait(false);
                    foreach (var a in group) where[a.Key] = null;
                }
                at = await Reader.FindAsync(client, keys.Keys, token).ConfigureAwait(false);
            }
            var there = at.Where(a => a.Value.Shelf == goal).ToDictionary();
            if (!hidden && there.Count > 0)
            {
                var folder = await WritableAsync(client, Folders.PathOf(Folders.All), there.First().Value.Validity, token).ConfigureAwait(false);
                foreach (var m in await PresentAsync(folder, [.. there.Values.Select(a => a.Uid)], Mapping.Light(), token).ConfigureAwait(false))
                    try { if (!plans.ContainsKey(Number(m))) plans[Number(m)] = Arrange(m, from.GetValueOrDefault(Number(m)), to); }
                    catch (MailException ex) { results[keys[Number(m)]] = new(keys[Number(m)], false, ex.Error, ex.Message); there.Remove(Number(m)); at.Remove(Number(m)); }
                labels.Note([.. plans.Select(p => (p.Key, p.Value.Note))]);
                try
                {
                    foreach (var group in plans.Where(p => there.ContainsKey(p.Key)).GroupBy(p => string.Join('\n', p.Value.Add) + "\0" + string.Join('\n', p.Value.Remove)))
                        await LabelAsync(folder, group.Select(p => there[p.Key].Uid), group.First().Value.Add, group.First().Value.Remove, token).ConfigureAwait(false);
                }
                catch (ImapCommandException) { labels.Note([.. plans.Select(p => (p.Key, p.Value.Before))]); throw; }
            }
            foreach (var (number, key) in keys)
                if (there.ContainsKey(number)) results[key] = new(key, true);
                else if (at.ContainsKey(number)) results[key] = new(key, false, MailError.Rejected, "Gmail didn't move this message.");
        }, cancel).ConfigureAwait(false);
    }

    Plan Arrange(IMessageSummary m, string? hiddenIn, Shelf to)
    {
        var names = Mapping.Names(m);
        ulong number = Number(m);
        string place = hiddenIn ?? labels.Place(Folders.All, number, names, Mapping.IsDraft(m));
        if (place == to.Id && hiddenIn == null) return new([], [], labels.Note(number), labels.Note(number));
        if (Mapping.IsDraft(m)) throw new MailException(MailError.Invalid, OnlyDrafts);
        if (to.Kind == FolderKind.Sent && !names.Contains(Labels.Sent)) throw new MailException(MailError.Invalid, "Gmail decides itself what was sent, so this message can't be moved there.");
        // Leaving Trash through a label puts that label on. It wasn't there before the user asked for it.
        var (add, remove, note) = labels.Move(number, hiddenIn != null && labels.Of(to.Id) is { } fresh ? [.. names.Where(n => n != fresh)] : names, place, to.Id);
        return new(add, remove, note, labels.Note(number));
    }

    protected override async Task PurgeAsync(string shelf, uint validity, Item[] items, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel)
    {
        if (shelf is not (Folders.Trash or Folders.Junk))
        {
            await FileAsync(items, Folders.Find(Folders.Trash), results, cancel).ConfigureAwait(false);
            var moved = items.Where(i => results.GetValueOrDefault(i.Key) is { Ok: true }).Select(i => i.Key).ToArray();
            foreach (var key in moved) results.Remove(key);
            foreach (var group in await GroupAsync(moved, results, cancel).ConfigureAwait(false)) await PurgeAsync(group[0].At.Shelf is Folders.Trash ? Folders.Trash : throw new MailException(MailError.Rejected, "Gmail didn't move this message."), group[0].At.Validity, group, results, cancel).ConfigureAwait(false);
            return;
        }
        await base.PurgeAsync(shelf, validity, items, results, cancel).ConfigureAwait(false);
        var gone = items.Select(i => Position.Number(i.Key.Id)!.Value).ToArray();
        foreach (ulong number in gone) where[number] = null;
        labels.Note([.. gone.Select(n => (n, (Labels.Filed?)null))]);
    }

    /// <summary>Only messages that have no other place go to Trash. One that stands elsewhere, was sent from here or carries a second label just loses this one.</summary>
    protected override async Task<bool> EmptyAsync(string account, Shelf shelf, CancellationToken cancel)
    {
        var numbers = await Line.RunAsync(async (client, token) =>
        {
            var folder = await Line.OpenAsync(client, shelf.Path, false, null, token, afresh: true).ConfigureAwait(false);
            List<ulong> standing = [];
            if (folder.Count == 0) return standing;
            foreach (var part in (await folder.SearchAsync(SearchQuery.All, token).ConfigureAwait(false)).Chunk(500))
                foreach (var m in await Line.FetchAsync(folder, [.. part.Select(u => u.Id)], Mapping.Light(), token).ConfigureAwait(false))
                    // Gmail leaves out the label of the folder that is open.
                    if (labels.Place(Folders.All, [.. Mapping.Names(m).Where(l => l != shelf.Path)], Mapping.IsDraft(m), null) == Folders.All && labels.Place(Folders.All, Number(m), [.. Mapping.Names(m).Append(shelf.Path).Distinct()], Mapping.IsDraft(m)) == shelf.Id) standing.Add(Number(m));
            return standing;
        }, cancel).ConfigureAwait(false);
        foreach (var part in numbers.Chunk(500))
        {
            Dictionary<MessageKey, ItemResult> results = [];
            await FileAsync([.. part.Select(n => new Item(new(account, Position.Gmail(n)), default))], Folders.Find(Folders.Trash), results, cancel).ConfigureAwait(false);
        }
        return numbers.Count == 0;
    }
}
