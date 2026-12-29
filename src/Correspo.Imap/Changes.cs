using MailKit;
using MailKit.Net.Imap;

namespace Correspo.Imap;

/// <summary>What the user does with messages, on a server whose folders are real. Every item gets its own answer, and a lost connection is followed by a look at what had already happened.</summary>
internal class Changes(Line line, Folders folders, Mapping mapping, Notes notes, Reader reader)
{
    const int AtOnce = 500;
    protected const string NoCategories = "This mail service can't keep categories.", Unsafe = "This mail service offers no way to remove a message without risking others, so nothing was changed.";

    protected sealed record Item(MessageKey Key, Position At);
    protected Line Line => line;
    protected Folders Folders => folders;
    protected Mapping Mapping => mapping;
    protected Notes Notes => notes;
    protected Reader Reader => reader;

    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        var results = new Dictionary<MessageKey, ItemResult>();
        MailException? lost = null;
        if (folders.Last.Count == 0) await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
        foreach (var group in await GroupAsync(change.Items.Distinct().ToArray(), results, cancel).ConfigureAwait(false))
            foreach (var part in group.Chunk(AtOnce))
            {
                try
                {
                    if (lost != null) throw lost;
                    await ApplyAsync(change, part[0].At.Shelf, part[0].At.Validity, part, results, cancel).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is MailException or ImapCommandException or UnreadableException)
                {
                    var told = ex as MailException ?? (ex is ImapCommandException refused ? Failures.Command(refused) : new(MailError.Rejected, "The mail service gave an answer Correspo can't read."));
                    if (told.Error is MailError.Offline or MailError.SignInRequired) lost = told;
                    foreach (var item in part) results.TryAdd(item.Key, new(item.Key, false, told.Error, told.Message));
                }
            }
        return [.. change.Items.Select(k => results.GetValueOrDefault(k) ?? new(k, false, MailError.NotFound, Failures.Gone))];
    }

    /// <summary>Items that can be handled with one folder open.</summary>
    protected virtual Task<IReadOnlyList<Item[]>> GroupAsync(IReadOnlyList<MessageKey> keys, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<Item[]>>([.. keys.Select(k => (Key: k, At: Position.Parse(k.Id))).Where(k => k.At != null).Select(k => new Item(k.Key, k.At!.Value)).GroupBy(i => (i.At.Shelf, i.At.Validity)).Select(g => g.ToArray())]);

    protected virtual Task ApplyAsync(MailChange change, string shelf, uint validity, Item[] items, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel) => change switch
    {
        MailChange.SetUnread c => WithAsync(shelf, validity, items, false, results, (folder, found, t) => FlagAsync(folder, found, !c.Unread, MessageFlags.Seen, t), cancel),
        MailChange.SetFlag c => WithAsync(shelf, validity, items, true, results, (folder, found, t) => FollowAsync(folder, found, items, c.Flag, t), cancel),
        MailChange.SetCategories c => WithAsync(shelf, validity, items, false, results, (folder, found, t) => SortAsync(folder, found, c, t), cancel),
        MailChange.Move c => CarryAsync(shelf, validity, items, folders.Find(c.FolderId), true, results, cancel),
        MailChange.Copy c => CarryAsync(shelf, validity, items, folders.Find(c.FolderId), false, results, cancel),
        MailChange.Purge => PurgeAsync(shelf, validity, items, results, cancel),
        _ => throw new MailException(MailError.NotSupported, "This mail account can't do that.")
    };

    protected static UniqueId[] Ids(IEnumerable<uint> uids) => [.. uids.Order().Select(u => new UniqueId(u))];
    protected static async Task<ImapFolder> WritableAsync(ImapClient client, string path, uint validity, CancellationToken cancel, bool afresh = false)
    {
        var folder = await Line.OpenAsync(client, path, true, validity, cancel, afresh).ConfigureAwait(false);
        return folder.Access == FolderAccess.ReadWrite ? folder : throw new MailException(MailError.AccessDenied, "The mail service doesn't allow changes in this folder.");
    }
    /// <summary>What the server still has of these. When something seems missing the folder is opened again, because a session may not have heard of the newest mail.</summary>
    protected static async Task<IReadOnlyList<IMessageSummary>> PresentAsync(ImapFolder folder, IReadOnlyCollection<uint> uids, FetchRequest request, CancellationToken cancel)
    {
        var found = await Line.FetchAsync(folder, uids, request, cancel).ConfigureAwait(false);
        if (found.Count >= uids.Count) return found;
        await folder.OpenAsync(folder.Access, cancel).ConfigureAwait(false);
        return await Line.FetchAsync(folder, uids, request, cancel).ConfigureAwait(false);
    }

    protected async Task WithAsync(string shelf, uint validity, Item[] items, bool named, Dictionary<MessageKey, ItemResult> results, Func<ImapFolder, IReadOnlyList<IMessageSummary>, CancellationToken, Task> change, CancellationToken cancel)
    {
        var found = await line.RunAsync(async (client, token) =>
        {
            var folder = await WritableAsync(client, folders.PathOf(shelf), validity, token).ConfigureAwait(false);
            var present = await PresentAsync(folder, [.. items.Select(i => i.At.Uid)], named ? mapping.Named() : mapping.Light(), token).ConfigureAwait(false);
            if (present.Count > 0) await change(folder, present, token).ConfigureAwait(false);
            return present.Select(m => m.UniqueId.Id).ToHashSet();
        }, cancel).ConfigureAwait(false);
        foreach (var item in items) if (found.Contains(item.At.Uid)) results[item.Key] = new(item.Key, true);
    }

    protected static Task FlagAsync(ImapFolder folder, IEnumerable<IMessageSummary> found, bool on, MessageFlags flag, CancellationToken cancel) =>
        folder.StoreAsync(Ids(found.Select(m => m.UniqueId.Id)), new StoreFlagsRequest(on ? StoreAction.Add : StoreAction.Remove, flag) { Silent = true }, cancel);

    /// <summary>The server keeps the flag. Its date, its reminder and that it is done are noted here first, so that a sync in between already sees them.</summary>
    async Task FollowAsync(ImapFolder folder, IReadOnlyList<IMessageSummary> found, Item[] items, FollowUp flag, CancellationToken cancel)
    {
        var keys = items.ToDictionary(i => i.At.Uid, i => i.Key.Id);
        var before = found.Select(m => notes.RawFlag(Mapping.Lasting(m, keys[m.UniqueId.Id]))).Distinct().ToArray();
        notes.Write(before.Select(b => (b.Key, Notes.Text(flag))), keys.Values);
        try { await FlagAsync(folder, found, flag.State == FlagState.Flagged, MessageFlags.Flagged, cancel).ConfigureAwait(false); }
        catch { notes.Write(before, keys.Values); throw; }
    }

    static async Task SortAsync(ImapFolder folder, IReadOnlyList<IMessageSummary> found, MailChange.SetCategories change, CancellationToken cancel)
    {
        foreach (var (wanted, some) in Sorted(change, found, Mapping.Marked))
            await KeywordsAsync(folder, some, [.. wanted.Select(Mapping.Categories.Keyword).Distinct(StringComparer.OrdinalIgnoreCase)], cancel).ConfigureAwait(false);
    }
    /// <summary>What each message is to carry afterwards, starting from what it carries now. Those that end up with the same go together.</summary>
    protected static IEnumerable<(IReadOnlyList<string> Wanted, IReadOnlyList<IMessageSummary> Found)> Sorted(MailChange.SetCategories change, IReadOnlyList<IMessageSummary> found, Func<IMessageSummary, IEnumerable<string>> now) =>
        found.GroupBy(m => change.Onto([.. now(m)]), Alike.One).Select(g => (g.Key, (IReadOnlyList<IMessageSummary>)[.. g]));
    sealed class Alike : IEqualityComparer<IReadOnlyList<string>>
    {
        public static readonly Alike One = new();
        public bool Equals(IReadOnlyList<string>? a, IReadOnlyList<string>? b) => a!.SequenceEqual(b!);
        public int GetHashCode(IReadOnlyList<string> all) => all.Count;
    }
    protected static async Task KeywordsAsync(ImapFolder folder, IReadOnlyList<IMessageSummary> found, string[] wanted, CancellationToken cancel)
    {
        bool free = folder.PermanentFlags.HasFlag(MessageFlags.UserDefined);
        if (!free && wanted.Any(w => folder.PermanentKeywords?.Contains(w, StringComparer.OrdinalIgnoreCase) != true)) throw new MailException(MailError.NotSupported, NoCategories);
        var uids = Ids(found.Select(m => m.UniqueId.Id));
        var extra = found.SelectMany(m => m.Keywords ?? Enumerable.Empty<string>()).Where(k => Mapping.Categories.Name(k) != null).Distinct(StringComparer.OrdinalIgnoreCase).Except(wanted, StringComparer.OrdinalIgnoreCase).ToArray();
        if (wanted.Length > 0) await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Add, wanted) { Silent = true }, cancel).ConfigureAwait(false);
        if (extra.Length > 0) await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Remove, extra) { Silent = true }, cancel).ConfigureAwait(false);
    }

    // Moving

    /// <summary>
    /// Moves or copies with MOVE, or with COPY and the removal of exactly these messages. The work can start over after a lost connection: it then looks at both folders and only does what is still missing,
    /// so nothing is copied twice and nothing is removed before its copy exists.
    /// </summary>
    protected async Task CarryAsync(string shelf, uint validity, Item[] items, Shelf to, bool move, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel)
    {
        if (move && shelf == to.Id) { foreach (var item in items) results[item.Key] = new(item.Key, true); return; }
        if (!to.Holds) throw new MailException(MailError.Invalid, "This folder can't hold messages.");
        var waiting = items.ToDictionary(i => i.At.Uid);
        Dictionary<uint, string>? names = null;
        Dictionary<uint, Position> landed = [];
        uint before = 0;
        bool asked = false;
        await line.RunAsync(async (client, token) =>
        {
            bool atOnce = client.Capabilities.Contains(ImapCapability.Move), exact = client.Capabilities.Contains(ImapCapability.UidPlus);
            if (move && !atOnce && !exact) throw new MailException(MailError.NotSupported, Unsafe);
            var target = (ImapFolder)await client.GetFolderAsync(to.Path, token).ConfigureAwait(false);
            if (asked) foreach (var (uid, copy) in await LandedAsync(client, to, before, waiting.Keys.Except(landed.Keys).ToDictionary(u => u, u => names![u]), token).ConfigureAwait(false)) landed[uid] = copy;
            var source = await WritableAsync(client, folders.PathOf(shelf), validity, token, afresh: asked).ConfigureAwait(false);
            var present = (await PresentAsync(source, waiting.Keys, mapping.Named(), token).ConfigureAwait(false)).ToDictionary(m => m.UniqueId.Id, m => Mapping.Id(m.Envelope?.MessageId));
            if (names == null)
            {
                await target.StatusAsync(StatusItems.UidNext | StatusItems.UidValidity, token).ConfigureAwait(false);
                (names, before) = (present, target.UidNext?.Id ?? 0);
                foreach (uint gone in waiting.Keys.Except(present.Keys).ToArray()) waiting.Remove(gone);
            }
            var rest = move && atOnce ? waiting.Keys.Where(present.ContainsKey).ToArray() : waiting.Keys.Where(u => present.ContainsKey(u) && !landed.ContainsKey(u)).ToArray();
            if (rest.Length > 0)
            {
                asked = true;
                var map = move && atOnce ? await source.MoveToAsync(Ids(rest), new MoveRequest(target), token).ConfigureAwait(false) : await source.CopyToAsync(Ids(rest), new CopyRequest(target), token).ConfigureAwait(false);
                if (map is { Count: > 0 }) foreach (var (from, into) in map) landed[from.Id] = new(to.Id, into.Validity, into.Id);
            }
            if (move && !atOnce && waiting.Keys.Where(present.ContainsKey).ToArray() is { Length: > 0 } copied) await RemoveAsync(source, copied, token).ConfigureAwait(false);
            // A server that doesn't tell the new numbers is asked for them, so the messages keep their place in the list.
            if (move && waiting.Keys.Except(landed.Keys).ToDictionary(u => u, u => names[u]) is { Count: > 0 } unknown)
                foreach (var (uid, copy) in await LandedAsync(client, to, before, unknown, token).ConfigureAwait(false)) landed[uid] = copy;
            foreach (var (uid, item) in waiting)
                results[item.Key] = new(item.Key, true, NewKey: move && landed.TryGetValue(uid, out var copy) ? new(item.Key.Account, copy.Key) : null);
        }, cancel).ConfigureAwait(false);
    }

    /// <summary>Finds messages that arrived in a folder since it had this next number, by their ids.</summary>
    async Task<Dictionary<uint, Position>> LandedAsync(ImapClient client, Shelf to, uint before, Dictionary<uint, string> names, CancellationToken cancel)
    {
        Dictionary<uint, Position> found = [];
        if (before == 0 || names.Count == 0) return found;
        var folder = await Line.OpenAsync(client, to.Path, false, null, cancel, afresh: true).ConfigureAwait(false);
        if (folder.UidNext is { } next && next.Id <= before) return found;
        var arrived = await folder.FetchAsync(new UniqueIdRange(new UniqueId(before), UniqueId.MaxValue), mapping.Named(), cancel).ConfigureAwait(false);
        var free = arrived.Where(m => m.UniqueId.Id >= before).OrderBy(m => m.UniqueId.Id).GroupBy(m => Mapping.Id(m.Envelope?.MessageId)).ToDictionary(g => g.Key, g => new Queue<uint>(g.Select(m => m.UniqueId.Id)));
        foreach (var (uid, name) in names.OrderBy(n => n.Key)) if (name.Length > 0 && free.TryGetValue(name, out var copies) && copies.TryDequeue(out uint copy)) found[uid] = new(to.Id, folder.UidValidity, copy);
        return found;
    }

    /// <summary>Removes exactly these messages for good. A plain EXPUNGE is never sent, because it would take along whatever another program has marked.</summary>
    protected static async Task RemoveAsync(ImapFolder folder, IReadOnlyCollection<uint> uids, CancellationToken cancel)
    {
        await folder.StoreAsync(Ids(uids), new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, cancel).ConfigureAwait(false);
        await folder.ExpungeAsync(Ids(uids), new ExpungeRequest(), cancel).ConfigureAwait(false);
    }

    protected virtual async Task PurgeAsync(string shelf, uint validity, Item[] items, Dictionary<MessageKey, ItemResult> results, CancellationToken cancel)
    {
        await line.RunAsync(async (client, token) =>
        {
            if (!client.Capabilities.Contains(ImapCapability.UidPlus)) throw new MailException(MailError.NotSupported, Unsafe);
            var folder = await WritableAsync(client, folders.PathOf(shelf), validity, token).ConfigureAwait(false);
            await RemoveAsync(folder, [.. items.Select(i => i.At.Uid)], token).ConfigureAwait(false);
        }, cancel).ConfigureAwait(false);
        // One that was gone already is what the user wanted.
        foreach (var item in items) results[item.Key] = new(item.Key, true);
    }

    // Folders

    /// <summary>Empties a folder and those below it into Deleted Items, then removes them. A folder is only removed once the server says that it is empty.</summary>
    public async Task DeleteFolderAsync(string account, string id, CancellationToken cancel)
    {
        await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
        foreach (var shelf in folders.Branch(id))
        {
            for (int round = 0; shelf.Holds; round++)
            {
                if (await EmptyAsync(account, shelf, cancel).ConfigureAwait(false)) break;
                if (round == 3) throw new MailException(MailError.Conflict, "New mail keeps arriving in this folder, so it wasn't deleted. Try again.");
            }
            await line.RunAsync(async (client, token) =>
            {
                try { await (await client.GetFolderAsync(shelf.Path, token).ConfigureAwait(false)).DeleteAsync(token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException { ErrorType: CommandErrorType.NotFound }) { }
            }, cancel).ConfigureAwait(false);
            folders.Forget(shelf.Id);
        }
        await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
    }

    /// <returns>True when nothing is left that would be lost with the folder.</returns>
    protected virtual async Task<bool> EmptyAsync(string account, Shelf shelf, CancellationToken cancel)
    {
        var (validity, uids) = await line.RunAsync(async (client, token) =>
        {
            var folder = await Line.OpenAsync(client, shelf.Path, false, null, token, afresh: true).ConfigureAwait(false);
            return (folder.UidValidity, Uids: folder.Count == 0 ? [] : (await folder.SearchAsync(MailKit.Search.SearchQuery.All, token).ConfigureAwait(false)).Select(u => u.Id).ToArray());
        }, cancel).ConfigureAwait(false);
        if (uids.Length == 0) return true;
        var deleted = folders.Of(FolderKind.Deleted) ?? throw new MailException(MailError.NotSupported, "This mailbox has no folder for deleted messages, so the folder can't be emptied. Move its messages first.");
        foreach (var part in uids.Chunk(AtOnce))
        {
            Dictionary<MessageKey, ItemResult> results = [];
            await CarryAsync(shelf.Id, validity, [.. part.Select(u => new Position(shelf.Id, validity, u)).Select(p => new Item(new(account, p.Key), p))], deleted, true, results, cancel).ConfigureAwait(false);
        }
        return false;
    }
}
