using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>What the user does to messages, with an outcome for each of them.</summary>
internal sealed class GraphMailChanges(GraphClient client, GraphMailFolders tree, GraphMailSending sending, GraphMailNotes notes, Account owner)
{
    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        var results = new Dictionary<MessageKey, ItemResult>();
        foreach (var key in change.Items) if (key.Account != owner.Id || string.IsNullOrEmpty(key.Id)) results[key] = new(key, false, MailError.NotFound, "That message isn't in this mailbox.");
        MessageKey[] keys = [.. change.Items.Distinct().Where(k => !results.ContainsKey(k))];
        var done = keys.Length == 0 ? [] : change switch
        {
            MailChange.SetUnread { Unread: true } => await UnreadAsync(keys, false, cancel).ConfigureAwait(false),
            MailChange.SetUnread => await ReadAsync(keys, cancel).ConfigureAwait(false),
            MailChange.SetFlag c => await FlagAsync(keys, c.Flag, cancel).ConfigureAwait(false),
            MailChange.SetCategories { Opened: null } c => await PatchAsync(keys, _ => Sorted(c.Categories), cancel).ConfigureAwait(false),
            // What is known here can be minutes old, and the service takes only whole lists.
            MailChange.SetCategories c => await ThenAsync(keys, await AskAsync(keys, "$select=categories", cancel).ConfigureAwait(false), (known, now) => PatchAsync(known, i => Sorted(c.Onto([.. List(now[i], "categories").Select(n => n.GetString() ?? "")])), cancel)).ConfigureAwait(false),
            MailChange.Move c => await PlaceAsync(keys, c.FolderId, true, cancel).ConfigureAwait(false),
            MailChange.Copy c => await PlaceAsync(keys, c.FolderId, false, cancel).ConfigureAwait(false),
            MailChange.Purge c => await PurgeAsync(keys, c.Where, cancel).ConfigureAwait(false),
            MailChange.AnswerReceipt c => await AnswerAsync(keys, c.Send, cancel).ConfigureAwait(false),
            _ => [.. keys.Select(k => new ItemResult(k, false, MailError.NotSupported, "Correspo can't make that change in Microsoft 365."))]
        };
        foreach (var result in done) results[result.Key] = result;
        return [.. change.Items.Distinct().Select(k => results[k])];
    }

    static ItemResult Result(MessageKey key, GraphException? problem) => problem == null ? new(key, true)
        : new(key, false, problem.Error, problem.Error == MailError.NotFound ? "That message is no longer there. It may have been moved or deleted somewhere else." : problem.Message);
    static ItemResult[] Results(IEnumerable<MessageKey> keys, IEnumerable<Reply> replies) => [.. keys.Zip(replies, (k, r) => Result(k, r.Problem))];
    static JsonObject Sorted(IEnumerable<string> categories) => new() { ["categories"] = new JsonArray([.. categories.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).Select(n => (JsonNode)n)]) };
    static string Path(MessageKey key) => "me/messages/" + Id(key.Id);

    async Task<ItemResult[]> PatchAsync(MessageKey[] keys, Func<int, JsonObject> set, CancellationToken cancel) =>
        Results(keys, await client.BatchAsync([.. keys.Select((k, i) => new Call(HttpMethod.Patch, Path(k), set(i)))], cancel).ConfigureAwait(false));

    Task<Reply[]> AskAsync(MessageKey[] keys, string what, CancellationToken cancel) => client.BatchAsync([.. keys.Select(k => Call.Get(Path(k) + "?" + what))], cancel);

    /// <summary>Does something to the messages that could be asked about, and keeps the trouble with the others as their outcome.</summary>
    static async Task<ItemResult[]> ThenAsync(MessageKey[] keys, Reply[] asked, Func<MessageKey[], JsonElement[], Task<ItemResult[]>> work)
    {
        int[] known = [.. Enumerable.Range(0, keys.Length).Where(i => asked[i].Problem == null)];
        var results = Results(keys, asked);
        if (known.Length == 0) return results;
        var done = await work([.. known.Select(i => keys[i])], [.. known.Select(i => asked[i].Body)]).ConfigureAwait(false);
        for (int i = 0; i < known.Length; i++) results[known[i]] = done[i];
        return results;
    }

    /// <summary>The change itself, once a first step that only some messages needed is done.</summary>
    /// <param name="settled">Messages that have their outcome already, because that step failed or was enough. The change isn't made to them.</param>
    static async Task<ItemResult[]> AfterAsync(MessageKey[] keys, IEnumerable<ItemResult> settled, Func<MessageKey[], Task<ItemResult[]>> change)
    {
        var results = settled.ToDictionary(r => r.Key);
        foreach (var result in await change([.. keys.Where(k => !results.ContainsKey(k))]).ConfigureAwait(false)) results[result.Key] = result;
        return [.. keys.Select(k => results[k])];
    }

    // Read marks and receipts

    static readonly string receiptState = "$select=id,isRead,isDraft,isReadReceiptRequested,parentFolderId&" + Extra.Expand(Extra.Receipt);

    static bool Asking(JsonElement m) => Yes(m, "isReadReceiptRequested") && !Yes(m, "isRead") && !Yes(m, "isDraft");

    /// <summary>
    /// Exchange answers a request for a receipt by itself as soon as the message is marked as read, or deleted unread. So the request is taken off first, with a note that keeps the question
    /// open for the user, and the message is looked at again: nothing else happens to it before the request is seen to be off.
    /// </summary>
    /// <returns>What went wrong, and the messages whose request Microsoft 365 doesn't take off.</returns>
    async Task<(List<ItemResult> Failed, MessageKey[] Loud)> QuietAsync(MessageKey[] keys, JsonElement[] state, CancellationToken cancel)
    {
        int[] asking = [.. Enumerable.Range(0, keys.Length).Where(i => Asking(state[i]))];
        if (asking.Length == 0) return ([], []);
        bool Open(int i) => GraphMailMapping.Asks(state[asking[i]], notes[keys[asking[i]].Id]);
        bool[] open = [.. asking.Select((_, i) => Open(i))];
        var replies = await notes.SettleAsync(client, [.. asking.Select(i => keys[i].Id)], i => open[i] ? Extra.Open : Extra.Answered, cancel).ConfigureAwait(false);
        List<ItemResult> failed = [.. asking.Select((k, i) => (Key: keys[k], Reply: replies[i])).Where(r => r.Reply.Problem != null && !GraphMailNotes.IsRefused(r.Reply)).Select(r => Result(r.Key, r.Reply.Problem))];
        MessageKey[] rest = [.. asking.Select(i => keys[i]).Where(k => failed.All(f => f.Key != k))];
        var now = await AskAsync(rest, receiptState, cancel).ConfigureAwait(false);
        failed.AddRange(rest.Zip(now).Where(r => r.Second.Problem != null).Select(r => Result(r.First, r.Second.Problem)));
        return (failed, [.. rest.Zip(now).Where(r => r.Second.Problem == null && Asking(r.Second.Body)).Select(r => r.First)]);
    }

    async Task<ItemResult[]> UnreadAsync(MessageKey[] keys, bool here, CancellationToken cancel)
    {
        var results = await PatchAsync(keys, _ => new() { ["isRead"] = false }, cancel).ConfigureAwait(false);
        notes.Change(results.Where(r => r.Ok).Select(r => r.Key.Id), (_, note) => note with { Read = here });
        return results;
    }

    async Task<ItemResult[]> ReadAsync(MessageKey[] keys, CancellationToken cancel) =>
        await ThenAsync(keys, await AskAsync(keys, receiptState, cancel).ConfigureAwait(false), async (some, state) =>
        {
            var (failed, loud) = await QuietAsync(some, state, cancel).ConfigureAwait(false);
            // Told that these were read, Microsoft 365 would write to their senders. So they are read on this PC only. Marking them as unread, which they are, shows whether the mailbox takes changes at all.
            var here = loud.Length == 0 ? [] : await UnreadAsync(loud, true, cancel).ConfigureAwait(false);
            return await AfterAsync(some, failed.Concat(here), free => PatchAsync(free, _ => new() { ["isRead"] = true }, cancel)).ConfigureAwait(false);
        }).ConfigureAwait(false);

    async Task<ItemResult[]> PurgeAsync(MessageKey[] keys, IReadOnlyDictionary<MessageKey, string>? where, CancellationToken cancel)
    {
        return await ThenAsync(keys, await AskAsync(keys, receiptState, cancel).ConfigureAwait(false), async (all, states) =>
        {
            // A message keeps its id when it moves. One that was brought back on the phone a moment ago would be gone for good, and this PC may not have heard of that yet.
            var moved = all.Where((k, i) => where?.GetValueOrDefault(k) is { } chosen && Text(states[i], "parentFolderId") is { Length: > 0 } now && now != chosen).ToHashSet();
            var some = all.Where(k => !moved.Contains(k)).ToArray(); var state = states.Where((_, i) => !moved.Contains(all[i])).ToArray();
            var gone = some.Length == 0 ? [] : await EraseAsync(some, state).ConfigureAwait(false); var results = gone.ToDictionary(r => r.Key);
            return [.. all.Select(k => results.TryGetValue(k, out var r) ? r : new(k, false, MailError.Conflict, "This message was moved on another device in the meantime, so it was not deleted."))];
        }).ConfigureAwait(false);
        async Task<ItemResult[]> EraseAsync(MessageKey[] some, JsonElement[] state)
        {
            var (failed, loud) = await QuietAsync(some, state, cancel).ConfigureAwait(false);
            var kept = loud.Select(k => new ItemResult(k, false, MailError.NotSupported, "This message asks for a read receipt. Microsoft 365 would tell its sender that it was deleted without being read, and doesn't let Correspo prevent that, so it wasn't deleted."));
            var stays = await SetAsideAsync([.. some.Zip(state).Where(p => Yes(p.Second, "isDraft")).Select(p => (p.First, Text(p.Second, "parentFolderId")))], cancel).ConfigureAwait(false);
            return await AfterAsync(some, failed.Concat(kept).Concat(stays), async free => Results(free, await tree.EraseAsync([.. free.Select(k => k.Id)], cancel).ConfigureAwait(false))).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A draft keeps its id when it is sent. One that the phone sends between the look at it and its deletion would vanish from Sent Items for good, and the service can't be asked to delete it only while it is a draft. So it
    /// goes to Deleted Items first. The answer says what it is by then, and what was sent goes back where it belongs.
    /// </summary>
    /// <returns>The ones that must not be deleted.</returns>
    async Task<ItemResult[]> SetAsideAsync((MessageKey Key, string Place)[] drafts, CancellationToken cancel)
    {
        if (drafts.Length == 0 || await tree.StandardAsync(FolderKind.Deleted, cancel).ConfigureAwait(false) is not { } bin) return [];
        MessageKey[] there = [.. drafts.Where(d => d.Place != bin).Select(d => d.Key)]; if (there.Length == 0) return [];
        Task<Reply[]> Put(MessageKey[] keys, string folder) => client.BatchAsync([.. keys.Select(k => new Call(HttpMethod.Post, Path(k) + "/move", new JsonObject { ["destinationId"] = folder }))], cancel);
        var said = await Put(there, bin).ConfigureAwait(false);
        // A refusal can also mean that an earlier attempt had already moved it.
        int[] open = [.. Enumerable.Range(0, there.Length).Where(i => said[i].Problem is { Error: not (MailError.Offline or MailError.SignInRequired) } || said[i].Problem == null && Part(said[i].Body, "isDraft") == null)];
        foreach (var (i, reply) in open.Zip(await AskAsync([.. open.Select(i => there[i])], "$select=id,isDraft,parentFolderId", cancel).ConfigureAwait(false))) if (reply.Problem != null || Text(reply.Body, "parentFolderId") == bin) said[i] = reply;
        MessageKey[] sent = [.. there.Where((_, i) => said[i].Problem == null && !GraphMailSending.IsDraft(said[i].Body))];
        if (sent.Length > 0 && await tree.StandardAsync(FolderKind.Sent, cancel).ConfigureAwait(false) is { } home) await Put(sent, home).ConfigureAwait(false);
        // One that isn't there any more is told by the deletion itself.
        return [.. there.Select((k, i) => sent.Contains(k) ? new(k, false, MailError.Conflict, "This email was sent on another device in the meantime, so it was not deleted.") : said[i] is { Problem: { } problem, Missing: false } ? Result(k, problem) : null).OfType<ItemResult>()];
    }

    /// <summary>How many messages of each folder Microsoft 365 still counts as unread although they were read here.</summary>
    public async Task<IReadOnlyDictionary<string, int>> ReadHereAsync(CancellationToken cancel)
    {
        var replies = await client.BatchAsync([.. notes.ReadHere.Select(id => Call.Get($"me/messages/{Id(id)}?$select=id,isRead,parentFolderId"))], cancel).ConfigureAwait(false);
        return replies.Where(r => r.Problem == null && !Yes(r.Body, "isRead")).GroupBy(r => Text(r.Body, "parentFolderId")).ToDictionary(g => g.Key, g => g.Count());
    }

    async Task<ItemResult[]> AnswerAsync(MessageKey[] keys, bool send, CancellationToken cancel)
    {
        // A no is final wherever it is noted, and nothing was sent.
        if (!send) return Results(keys, (await notes.SettleAsync(client, [.. keys.Select(k => k.Id)], _ => Extra.Answered, cancel).ConfigureAwait(false)).Select(r => GraphMailNotes.IsRefused(r) ? new(204, default, null) : r));
        var results = new ItemResult[keys.Length];
        for (int i = 0; i < keys.Length; i++)
            try { results[i] = await sending.ReceiptAsync(keys[i], await tree.StandardAsync(FolderKind.Junk, cancel).ConfigureAwait(false), cancel).ConfigureAwait(false); }
            catch (GraphException ex) { results[i] = Result(keys[i], ex); }
        return results;
    }

    // Flags and places

    async Task<ItemResult[]> FlagAsync(MessageKey[] keys, FollowUp flag, CancellationToken cancel)
    {
        if (flag is not { State: FlagState.Flagged, Due: null }) return await SetAsync(keys, flag, cancel).ConfigureAwait(false);
        // A flag without a date would keep the date of the flag before it, so such a flag is taken off first.
        return await ThenAsync(keys, await AskAsync(keys, "$select=id,flag", cancel).ConfigureAwait(false), async (some, state) =>
        {
            MessageKey[] dated = [.. some.Where((_, i) => Part(state[i], "flag") is { } old && Part(old, "dueDateTime") != null)];
            var bare = await SetAsync(dated, FollowUp.None, cancel).ConfigureAwait(false);
            return await AfterAsync(some, bare.Where(r => !r.Ok), async free =>
            {
                var set = await SetAsync(free, flag, cancel).ConfigureAwait(false);
                // By now the old flag is gone. Before this counts as failed, and the message is left without any, it is tried once more.
                MessageKey[] open = [.. free.Where((k, i) => !set[i].Ok && dated.Contains(k))]; if (open.Length == 0) return set;
                await Task.Delay(TimeSpan.FromSeconds(1), cancel).ConfigureAwait(false);
                var again = await SetAsync(open, flag, cancel).ConfigureAwait(false); return [.. set.Select((r, i) => Array.IndexOf(open, free[i]) is >= 0 and var at ? again[at] : r)];
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>The flag itself is the message's own. Its reminder may have to stay here.</summary>
    async Task<ItemResult[]> SetAsync(MessageKey[] keys, FollowUp flag, CancellationToken cancel)
    {
        string[] ids = [.. keys.Select(k => k.Id)];
        HashSet<string> here = [];
        var replies = await notes.SendAsync(client, ids, _ => GraphMailMapping.Patch(flag), _ => GraphMailMapping.Remind(flag), async kept =>
        {
            var state = await AskAsync([.. kept.Select(i => keys[i])], GraphMailMapping.ReminderState, cancel).ConfigureAwait(false);
            var seen = kept.Zip(state).ToDictionary(k => ids[k.First], k => k.Second.Problem == null ? GraphMailMapping.Reminding(k.Second.Body) : "");
            here.UnionWith(seen.Keys);
            // Nothing needs to be kept when neither side has a reminder.
            notes.Change(seen.Keys, (id, note) => flag.Reminder == null && seen[id].Length == 0 ? note with { Seen = null, Reminder = null } : note with { Seen = seen[id], Reminder = flag.Reminder });
        }, cancel).ConfigureAwait(false);
        notes.Change(ids.Where((id, i) => replies[i].Problem == null && !here.Contains(id)), (_, note) => note with { Seen = null, Reminder = null });
        return Results(keys, replies);
    }

    async Task<ItemResult[]> PlaceAsync(MessageKey[] keys, string folder, bool move, CancellationToken cancel)
    {
        ItemResult[] All(MailError error, string message) => [.. keys.Select(k => new ItemResult(k, false, error, message))];
        const string Missing = "That folder no longer exists.";
        switch (await tree.KindAsync(folder, cancel).ConfigureAwait(false))
        {
            case null: return All(MailError.NotFound, Missing);
            case FolderKind.Outbox: return All(MailError.Invalid, move ? "Messages can't be moved into the Outbox." : "Messages can't be copied into the Outbox.");
        }
        // Lasting ids make a repeated move harmless. A repeated copy would be a second copy.
        var replies = await client.BatchAsync([.. keys.Select(k => new Call(HttpMethod.Post, Path(k) + (move ? "/move" : "/copy"), new JsonObject { ["destinationId"] = folder }, move))], cancel).ConfigureAwait(false);
        var results = new ItemResult[keys.Length];
        for (int i = 0; i < keys.Length; i++)
            results[i] = replies[i].Problem is not { } problem ? new(keys[i], true, NewKey: move && Known(replies[i].Body, "id") is { } id && id != keys[i].Id ? new(owner.Id, id) : null)
                : problem.Lost && !move ? new(keys[i], false, MailError.Timeout, "Microsoft 365 didn't answer, so it isn't certain whether the copy was made. Look in the folder before you copy it again.") : Result(keys[i], problem);
        // The refusal doesn't say whether the message or the folder is missing, or whether an earlier attempt had already moved it. The message itself does.
        int[] open = [.. Enumerable.Range(0, keys.Length).Where(i => replies[i].Problem is { Error: not (MailError.Offline or MailError.SignInRequired) } p && (move || p.Error == MailError.NotFound))];
        var now = await AskAsync([.. open.Select(i => keys[i])], "$select=id,parentFolderId", cancel).ConfigureAwait(false);
        foreach (var (i, reply) in open.Zip(now))
            if (move && Text(reply.Body, "parentFolderId") == folder) results[i] = new(keys[i], true);
            else if (reply.Problem == null && replies[i].Missing) results[i] = new(keys[i], false, MailError.NotFound, Missing);
        return results;
    }
}
