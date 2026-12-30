using System.Runtime.CompilerServices;
using System.Text.Json;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>What the last finished sync left behind for the regular look whether anything is new.</summary>
internal sealed record Finished(IReadOnlyList<MailFolder> Tree, IReadOnlyDictionary<string, string> Links);

/// <summary>What the service turned out not to do. Every sync of a session knows it from the one that found out.</summary>
internal sealed class Learned
{
    /// <summary>It refuses to say what a meeting message is, other than by its class.</summary>
    public volatile bool Untyped;
    /// <summary>It couldn't name the meeting messages. It is asked again the next time the program starts.</summary>
    public volatile bool Unnamed;
    /// <summary>The service refuses to name the id of a file.</summary>
    public volatile bool NoPictureIds;
}

/// <summary>
/// One incremental sync. Microsoft keeps the changes of each folder apart, so the Inbox comes first, and the others are asked twenty at a time. Every page
/// carries a cursor from which the next sync goes on. Removals come last, after each was looked up, because a moved message is reported as removed too.
/// </summary>
internal sealed class GraphMailSync(GraphClient client, GraphMailFolders tree, Account owner, TimeProvider clock, string? cursor, Learned learned, GraphMailNotes notes, Action<Finished> finished)
{
    /// <summary>One look-up less than fits in a batch, because a question of another kind goes with it.</summary>
    const int FirstPage = 50, Together = 20, LookUp = Together - 1;

    readonly Dictionary<string, Reply> early = new(StringComparer.Ordinal);
    /// <summary>Messages of the page in hand that came without something because of an error.</summary>
    readonly HashSet<string> halves = new(StringComparer.Ordinal);
    IReadOnlyList<MailFolder> folders = [];
    GraphMailState state = new();
    bool reset, plain;
    int total;

    public async IAsyncEnumerable<SyncPage> RunAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        var kept = GraphMailState.Decode(owner.Id, cursor);
        (state, reset) = (kept ?? new() { Passing = true, Kinds = true }, kept == null);
        for (bool again = true; again;)
        {
            early.Clear();
            folders = await tree.RecentAsync(cancel).ConfigureAwait(false);
            total = folders.Sum(f => f.Total);
            foreach (var id in state.Folders.Keys.Except(folders.Select(f => f.Id)).ToArray()) await LeaveAsync(id, cancel).ConfigureAwait(false);
            GraphException? trouble = null; string where = "";
            MailFolder[] order = [.. folders.OrderBy(Rank)];
            for (int i = 0; i < order.Length; i++)
            {
                if (i > 0) await AheadAsync(order.AsMemory(i), cancel).ConfigureAwait(false);
                for (bool more = true; more;)
                {
                    var (page, problem) = await ReadAsync(order[i], cancel).ConfigureAwait(false);
                    if (trouble == null && problem != null) (trouble, where) = (problem, order[i].Name);
                    more = problem == null && state.Folders.TryGetValue(order[i].Id, out var reading) && !reading.Done;
                    if (page.Count > 0 || more) yield return Make(page, [], true);
                }
            }
            foreach (var chunk in state.Sought.All.ToArray().Chunk(LookUp))
            {
                var (back, removed) = await FindAsync(chunk, cancel).ConfigureAwait(false);
                if (back.Count + removed.Count > 0) yield return Make(back, removed, true);
            }
            if (trouble != null)
            {
                // One folder in trouble doesn't hold up the others: from here on they are watched for new mail as always. But a pass that left something out doesn't count as finished, and its folder is asked again.
                Settled();
                throw new GraphException(trouble.Error, $"The folder \u201C{where}\u201D can't be brought up to date. {trouble.Message}", trouble.Status, trouble.Code);
            }
            again = state.Passing;
            state.Passing = false;
        }
        if (!state.Kinds && await KindsAsync(cancel).ConfigureAwait(false) is { } kinds)
        {
            foreach (var part in kinds.Chunk(500)) yield return Make([], [], true) with { Kinds = part.ToDictionary() };
            state.Kinds = true;
        }
        var end = Make([], [], false);
        Settled();
        yield return end;
    }
    /// <summary>Tells the watch from where on something is new.</summary>
    void Settled() => finished(new(folders, state.Folders.Where(f => f.Value.Done).ToDictionary(f => f.Key, f => f.Value.Link!)));

    static int Rank(MailFolder f) => f.Kind switch
    {
        FolderKind.Inbox => 0, FolderKind.Sent => 1, FolderKind.Drafts => 2, FolderKind.Other => 3, FolderKind.Archive => 4, FolderKind.Outbox => 5, FolderKind.Deleted => 6, _ => 7
    };

    SyncPage Make(IReadOnlyList<MessageHeader> upserts, IReadOnlyList<string> removed, bool more)
    {
        int known = state.Count;
        var page = new SyncPage(upserts, removed, state.Encode(owner.Id), more, known, more ? Math.Max(total, known) : known, reset);
        reset = false; // Only the first page starts the pass. A later one that said so again would throw away what came before it.
        return page;
    }

    string Start(MailFolder folder) => $"me/mailFolders/{Id(folder.Id)}/messages/delta?{(plain ? GraphMailMapping.Fields(!learned.Untyped) : GraphMailMapping.Query(!learned.Untyped))}&$orderby=receivedDateTime%20desc";
    /// <summary>The first page is small, so that the list fills at once. Later ones grow with the mailbox, because every page carries a cursor that grows too.</summary>
    int PageSize => state.Count == 0 ? FirstPage : Math.Clamp(state.Count / 20, 100, 500);
    static string Prefer(int size) => $"{GraphClient.LastingIds}, odata.maxpagesize={size}";

    /// <summary>Asks about the next folders in one request where nothing but news is expected.</summary>
    async Task AheadAsync(ReadOnlyMemory<MailFolder> rest, CancellationToken cancel)
    {
        if (early.ContainsKey(rest.Span[0].Id) || !state.Folders.TryGetValue(rest.Span[0].Id, out var first) || !first.Done) return;
        var next = rest.ToArray().Where(f => state.Folders.TryGetValue(f.Id, out var r) && r.Done).Take(Together).ToArray();
        var replies = await client.BatchAsync([.. next.Select(f => Call.Get(state.Folders[f.Id].Link!, Prefer(FirstPage)))], cancel).ConfigureAwait(false);
        for (int i = 0; i < next.Length; i++) early[next[i].Id] = replies[i];
    }

    /// <summary>The next page of one folder. Trouble that concerns only this folder is returned, so that the others still get their turn.</summary>
    async Task<(List<MessageHeader> Page, GraphException? Trouble)> ReadAsync(MailFolder folder, CancellationToken cancel)
    {
        if (!state.Folders.TryGetValue(folder.Id, out var reading)) state.Folders[folder.Id] = reading = new();
        for (int restarts = 0; ;)
        {
            try
            {
                var page = early.Remove(folder.Id, out var reply) ? reply.Need() : await client.GetAsync(reading.Link ?? Start(folder), cancel, Prefer(PageSize)).ConfigureAwait(false);
                string? next = Known(page, "@odata.nextLink"), done = Known(page, "@odata.deltaLink");
                if (Part(page, "value") is not { ValueKind: JsonValueKind.Array } value || (next ?? done) is not { } link) throw GraphClient.Unreadable();
                // Refused now, because once it is in the cursor every later sync would stumble over it.
                GraphClient.Address(link);
                if (reading.Link == null && next == null && value.GetArrayLength() == 0 && await HoldsAsync(folder, cancel).ConfigureAwait(false))
                    throw new GraphException(MailError.Rejected, "Microsoft 365 didn't list the messages in one folder. Correspo will try again.");
                var headers = await TakeAsync(folder, reading, value, cancel).ConfigureAwait(false);
                (reading.Link, reading.Done) = (link, next == null);
                if (reading.Done && reading.Before.Count > 0)
                {
                    foreach (var id in reading.Before.All) if (!Held(id)) state.Sought.Add(id);
                    reading.Before = new();
                }
                return (headers, null);
            }
            // A link the service gave itself and no longer accepts is as good as forgotten, whatever reason it names.
            catch (GraphException ex) when ((IsExpired(ex) || ex.Status == 400) && reading.Link != null && restarts++ < 2) { reading.Restart(); }
            // A field that only meeting messages have may be refused. Their class says the same.
            catch (GraphException ex) when (ex.Status == 400 && reading.Link == null && !learned.Untyped) { learned.Untyped = true; }
            // The documentation doesn't promise that a list of changes can bring properties without a field of their own. If it can't, they are asked for message by message.
            catch (GraphException ex) when (ex.Status == 400 && reading.Link == null && !plain) { plain = true; }
            catch (GraphException ex) when (ex.Error == MailError.NotFound && !IsExpired(ex))
            {
                await LeaveAsync(folder.Id, cancel).ConfigureAwait(false);
                return ([], state.Folders.ContainsKey(folder.Id) ? ex : null);
            }
            catch (GraphException ex) when (!IsDown(ex)) { return ([], ex); }
        }
    }

    /// <summary>Trouble with the service as a whole, which would meet every other request too.</summary>
    static bool IsDown(GraphException ex) => ex.Error is MailError.Offline or MailError.SignInRequired || ex.Status == 429;
    public static bool IsExpired(GraphException ex) => ex.Status == 410 || ex.Status is >= 400 and < 500 && (ex.Code.Contains("syncState", StringComparison.OrdinalIgnoreCase) || ex.Code.Contains("resync", StringComparison.OrdinalIgnoreCase));

    /// <summary>An empty answer about a folder that has messages would read as "everything was deleted". The count alone proves nothing, because it includes items that aren't mail.</summary>
    async Task<bool> HoldsAsync(MailFolder folder, CancellationToken cancel) =>
        folder.Total > 0 && List(await client.GetAsync($"me/mailFolders/{Id(folder.Id)}/messages?$select=id&$top=1", cancel, GraphClient.LastingIds).ConfigureAwait(false), "value").Any();

    /// <summary>A folder that is no longer listed. Only the service's word that it is gone lets go of its messages, and those are then looked for one by one.</summary>
    async Task LeaveAsync(string id, CancellationToken cancel)
    {
        try { await client.GetAsync($"me/mailFolders/{Id(id)}?$select=id", cancel).ConfigureAwait(false); }
        // An id the service gave itself and no longer understands is as good as gone.
        catch (GraphException ex) when (ex.Error is MailError.NotFound or MailError.Invalid)
        {
            if (!state.Folders.Remove(id, out var left)) return;
            foreach (var item in left.Known.All.Concat(left.Before.All)) if (!Held(item)) state.Sought.Add(item);
        }
        catch (GraphException ex) when (!IsDown(ex)) { } // no word about the folder, so everything stays as it is
    }

    bool Held(string id) => state.Folders.Values.Any(f => f.Known.Contains(id));

    /// <summary>Turns one page of changes into headers. Nothing is remembered before everything it needs was read.</summary>
    async Task<List<MessageHeader>> TakeAsync(MailFolder folder, Reading reading, JsonElement value, CancellationToken cancel)
    {
        // The service may report a message twice. The last word counts.
        var news = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray()) if (Text(item, "id") is var id && IdSet.Fits(id)) { news.Remove(id); news[id] = item; }
        string[] left = [.. news.Where(n => n.Value.TryGetProperty("@removed", out _)).Select(n => n.Key)];
        foreach (var id in left) news.Remove(id);

        var partial = news.Where(n => !GraphMailMapping.IsWhole(n.Value)).Select(n => n.Key).ToArray();
        foreach (var (id, reply) in partial.Zip(await WholeAsync(partial, [], cancel).ConfigureAwait(false)))
            // One message that can't be read must not hold up its folder for ever. It is asked for again at the end, and at every sync from then on.
            if (reply.Problem == null) news[id] = reply.Body; else if (IsDown(reply.Problem)) throw reply.Problem; else { news.Remove(id); halves.Add(id); }
        var shown = news.Values.Where(m => !GraphMailMapping.IsPassing(m, owner)).ToArray();
        var headers = await HeadersAsync(shown, _ => folder, cancel).ConfigureAwait(false);

        foreach (var id in left.Concat(news.Keys.Except(headers.Select(h => h.Key.Id)))) if (reading.Known.Remove(id) && !Held(id)) state.Sought.Add(id);
        foreach (var h in headers) { reading.Known.Add(h.Key.Id); state.Sought.Remove(h.Key.Id); }
        SeekHalves();
        return headers;
    }

    /// <summary>Asks for each of these messages in full, and with them for something else.</summary>
    async Task<Reply[]> WholeAsync(string[] ids, Call[] besides, CancellationToken cancel)
    {
        Call Whole(string id, bool typed) => Call.Get($"me/messages/{Id(id)}?{GraphMailMapping.Query(typed)}");
        bool typed = !learned.Untyped;
        var replies = await client.BatchAsync([.. ids.Select(id => Whole(id, typed)), .. besides], cancel).ConfigureAwait(false);
        int[] refused = typed ? [.. Enumerable.Range(0, ids.Length).Where(i => replies[i].Status == 400)] : [];
        var again = await client.BatchAsync([.. refused.Select(i => Whole(ids[i], false))], cancel).ConfigureAwait(false);
        // Only when they come without that field was it the field.
        if (again.Any(r => r.Problem == null)) learned.Untyped = true;
        foreach (var (i, reply) in refused.Zip(again)) replies[i] = reply;
        return replies;
    }

    /// <summary>What a calendar writes, by the classes Exchange gives it.</summary>
    static readonly string[] calendar = ["Request", "Canceled", "Resp.Pos", "Resp.Neg", "Resp.Tent", "Notification.Forward"];

    /// <summary>
    /// Asks which messages of the mailbox are meeting messages, by their ids alone. Older versions took some of them for mail, and none of those is read again for this.
    /// Null when the service can't say. Everything else is in place by then, so that is no reason for the sync to fail.
    /// </summary>
    async Task<Dictionary<string, ItemKind>?> KindsAsync(CancellationToken cancel)
    {
        if (learned.Unnamed) return null;
        var kinds = new Dictionary<string, ItemKind>(StringComparer.Ordinal);
        try
        {
            foreach (var type in calendar.Select(c => "IPM.Schedule.Meeting." + c))
                for (string? link = $"me/messages?$filter={Uri.EscapeDataString($"singleValueExtendedProperties/Any(ep: ep/id eq '{Extra.Class}' and ep/value eq '{type}')")}&$select=id&$top=500"; link != null;)
                {
                    var page = await client.GetAsync(link, cancel, GraphClient.LastingIds).ConfigureAwait(false);
                    foreach (var item in List(page, "value")) if (Text(item, "id") is { Length: > 0 } id) kinds[id] = ItemKinds.OfClass(type);
                    link = Known(page, "@odata.nextLink") is { } next && next != link ? next : null;
                }
            return kinds;
        }
        catch (GraphException ex) { learned.Unnamed = !IsDown(ex); return null; }
    }

    async Task<List<MessageHeader>> HeadersAsync(JsonElement[] messages, Func<JsonElement, MailFolder> folder, CancellationToken cancel)
    {
        var full = messages.Where(m => Yes(m, "hasAttachments")).Select(m => Text(m, "id")).ToArray();
        var files = new Dictionary<string, string[]>(StringComparer.Ordinal);
        // Without this selection the service would send every file along.
        async Task<IEnumerable<(string Id, Reply Reply)>> Names(string more) => full.Zip(await client.BatchAsync([.. full.Select(id => Call.Get($"me/messages/{Id(id)}/attachments?$select=id,name,contentType,isInline{more}&$top=100"))], cancel).ConfigureAwait(false));
        // The id tells a picture that was left behind from one that was attached. A service that doesn't know the question is asked without it.
        var named = learned.NoPictureIds ? await Names("").ConfigureAwait(false) : await Names(",microsoft.graph.fileAttachment/contentId").ConfigureAwait(false);
        if (!learned.NoPictureIds && named.Any(n => n.Reply.Problem is { Status: 400 })) { learned.NoPictureIds = true; named = await Names("").ConfigureAwait(false); }
        foreach (var (id, reply) in named)
            if (reply.Problem is { } problem && IsDown(problem)) throw problem;
            else if (reply.Problem != null) halves.Add(id);
            else files[id] = [.. List(reply.Body, "value").Where(Listed).Select(FileName).Where(n => n.Length > 0)];
        // What the service knows as read was read. Marked as unread there later on, it is unread. And a reminder goes with its flag.
        void Settle(string part, Func<JsonElement, bool> over, Func<Note, Note> change) => notes.Change(messages.Where(m => Part(m, part) != null && over(m)).Select(m => Text(m, "id")).Where(id => notes[id] != null), (_, note) => change(note));
        Settle("isRead", m => Yes(m, "isRead"), note => note with { Read = false });
        Settle("flag", m => Text(Part(m, "flag")!.Value, "flagStatus") == "notFlagged", note => note with { Reminder = null });
        return [.. messages.Select(m => GraphMailMapping.Header(m, folder(m), owner, clock.LocalTimeZone, files.GetValueOrDefault(Text(m, "id")) ?? [], notes[Text(m, "id")])).OrderByDescending(h => h.Date)];
    }

    /// <summary>The rule of the open email. The service calls a PDF part of the text when its sender did, and it is a file all the same.</summary>
    static bool Listed(JsonElement a) => new AttachmentInfo("", Text(a, "name").Trim(), Text(a, "contentType").ToLowerInvariant(), 0, Yes(a, "isInline"), Known(a, "contentId"), Text(a, "@odata.type").EndsWith("itemAttachment", StringComparison.OrdinalIgnoreCase) ? AttachmentKind.Message : AttachmentKind.File).Listed;
    static string FileName(JsonElement a) => Text(a, "name").Trim() is { Length: > 0 } name && Text(a, "@odata.type").EndsWith("itemAttachment", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)
        ? name + ".eml" : Text(a, "name").Trim();

    /// <summary>Asks where the messages are that left their folder. Ids are lasting, so one that was moved answers from its new place, and only "not found" means deleted.</summary>
    async Task<(List<MessageHeader> Back, List<string> Removed)> FindAsync(string[] ids, CancellationToken cancel)
    {
        var replies = await WholeAsync(ids, [Call.Get("me/mailFolders/inbox?$select=id")], cancel).ConfigureAwait(false);
        // Every mailbox has an Inbox. While even that isn't found, for example because the mailbox is being moved, "not found" says nothing about a message.
        if (replies[^1].Missing) throw new GraphException(MailError.Timeout, "Microsoft 365 has a problem of its own. Correspo will try again.");
        if (replies.FirstOrDefault(r => r.Problem != null && IsDown(r.Problem)) is { } down) throw down.Problem!;
        bool Unlisted(Reply r) => r.Problem == null && folders.All(f => f.Id != Text(r.Body, "parentFolderId"));
        // It may have gone into a folder that is newer than the list.
        if (replies.Any(Unlisted)) folders = await tree.ListAsync(cancel).ConfigureAwait(false);
        List<string> removed = [];
        List<JsonElement> found = [];
        foreach (var (id, reply) in ids.Zip(replies))
        {
            // Deleted messages stay retrievable for a while in a place outside the folders. For the user they are gone.
            if (reply.Missing || reply.Problem == null && (Unlisted(reply) || GraphMailMapping.IsPassing(reply.Body, owner))) removed.Add(id);
            else if (reply.Problem == null) found.Add(reply.Body);
            // Any other trouble proves nothing. The question stays open until the next sync.
        }
        var back = await HeadersAsync([.. found], m => folders.First(f => f.Id == Text(m, "parentFolderId")), cancel).ConfigureAwait(false);
        foreach (var h in back)
        {
            if (!state.Folders.TryGetValue(h.FolderId, out var place)) state.Folders[h.FolderId] = place = new();
            place.Known.Add(h.Key.Id);
        }
        foreach (var id in removed.Concat(back.Select(h => h.Key.Id))) state.Sought.Remove(id);
        notes.Change(removed, (_, _) => new());
        SeekHalves();
        return (back, removed);
    }

    void SeekHalves()
    {
        foreach (var id in halves) state.Sought.Add(id);
        halves.Clear();
    }
}
