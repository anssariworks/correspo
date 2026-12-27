using System.Runtime.CompilerServices;

namespace Correspo.Live;

/// <summary>What the provider remembers about the last finished sync of one mailbox.</summary>
internal sealed record Finished(string Cursor, long At, IReadOnlyDictionary<string, FolderMark> Marks);

/// <summary>
/// One incremental sync. Rows come first, newest first and in bounded pages, so a list fills quickly. Each item is then opened once for
/// what a table row can't hold: recipient addresses and attachment names. New mail is picked up in between.
/// </summary>
internal sealed class MailSync(OutlookProvider outlook, TimeProvider clock, string account, string? cursor)
{
    public const int FirstPage = 100, Page = 500, DetailPage = 40, RemovalPage = 1000;
    /// <summary>Few enough changes to open each item directly.</summary>
    const int Few = 40;
    static readonly TimeSpan Refresh = TimeSpan.FromSeconds(20), CursorAge = TimeSpan.FromSeconds(3), Unit = TimeSpan.FromMilliseconds(400), Breath = TimeSpan.FromMilliseconds(20);

    SyncState state = new();
    bool reset;
    string latest = "";
    long encodedAt;
    int total;

    public async IAsyncEnumerable<SyncPage> RunAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        var resumed = await Task.Run(() => SyncState.Decode(account, cursor), cancel).ConfigureAwait(false);
        (state, reset) = (resumed ?? new(), resumed == null);
        bool bulk = reset;
        // A folder whose mark matches the last finished sync is skipped, but only for exactly the cursor that sync ended with.
        var marks = resumed != null && outlook.Trusted(account, cursor!) is { } last ? new Dictionary<string, FolderMark>(last) : [];
        var queue = new PriorityQueue<(MailFolder Folder, string Id), long>();

        while (true)
        {
            long started = clock.GetTimestamp();
            var folders = await Ask((s, c) => s.Folders(account, c), cancel).ConfigureAwait(false);
            if (folders.Count == 0 && state.Count > 0) throw new MailException(MailError.Offline, "Outlook is still opening this mailbox. Correspo will try again.");
            total = folders.Sum(f => f.Total);
            var present = folders.Select(f => f.Id).ToHashSet();
            var gone = state.Folders.Where(f => !present.Contains(f.Key)).SelectMany(f => f.Value.Keys.Select(id => (Folder: f.Key, Id: id))).ToList();
            MailException? trouble = null;
            List<Opened> open = [];
            try
            {
                foreach (var folder in folders.OrderBy(Rank))
                {
                    var (scan, mark, problem) = await ScanAsync(folder, marks, cancel).ConfigureAwait(false);
                    trouble ??= problem;
                    if (scan == null) continue;
                    marks[folder.Id] = mark;
                    var wanted = Compare(folder, scan, gone, queue);
                    if (wanted.Count == 0) continue;
                    if (!bulk && wanted.Count <= Few && folder.Kind != FolderKind.Outbox)
                    {
                        var ids = new Queue<string>(wanted.Values.OrderByDescending(w => w.When).Select(w => w.Id));
                        List<MessageHeader> ready = [];
                        while (ids.Count > 0)
                            foreach (var (id, header) in await DetailsAsync(folder, ids, cancel).ConfigureAwait(false))
                            {
                                if (header == null) continue; // left for the table below
                                ready.Add(header);
                                Remember(folder.Id, wanted[id], true);
                                wanted.Remove(id);
                            }
                        if (ready.Count > 0) yield return Make(ready, [], true);
                        if (wanted.Count == 0) continue;
                    }
                    var reader = new Opened(folder, wanted);
                    open.Add(reader);
                    var first = await RowsAsync(reader, FirstPage, queue, cancel).ConfigureAwait(false);
                    trouble ??= reader.Problem;
                    if (first.Count > 0) yield return Make(first, [], true);
                }
                foreach (var reader in open)
                    while (!reader.Finished)
                    {
                        var rows = await RowsAsync(reader, Page, queue, cancel).ConfigureAwait(false);
                        trouble ??= reader.Problem;
                        if (rows.Count > 0) yield return Make(rows, [], true);
                    }
            }
            finally { foreach (var reader in open) outlook.LetGo(() => reader.Table); }
            bulk = false;

            // Removals come after every folder was read. In a data file a moved item keeps its id, and must not be reported as gone.
            foreach (var chunk in Vanished(gone).Chunk(RemovalPage)) yield return Make([], chunk, true);

            bool detailed = false;
            while (queue.Count > 0 && clock.GetElapsedTime(started) < Refresh)
            {
                List<MessageHeader> ready = [];
                long pageStarted = clock.GetTimestamp();
                while (ready.Count < DetailPage && queue.Count > 0 && clock.GetElapsedTime(pageStarted) < TimeSpan.FromSeconds(1))
                {
                    var folder = queue.Peek().Folder;
                    var ids = new Queue<string>();
                    while (ids.Count < 10 && queue.TryPeek(out var next, out _) && next.Folder.Id == folder.Id)
                    {
                        queue.Dequeue();
                        if (state.Folder(folder.Id).TryGetValue(next.Id, out var known) && !known.Complete && !ids.Contains(next.Id)) ids.Enqueue(next.Id);
                    }
                    while (ids.Count > 0)
                    {
                        foreach (var (id, header) in await DetailsAsync(folder, ids, cancel).ConfigureAwait(false))
                        {
                            // An item Outlook can't open keeps the header from its row, and isn't tried again until it changes.
                            state.Folder(folder.Id)[id] = state.Folder(folder.Id)[id] with { Complete = true };
                            if (header != null) ready.Add(header);
                        }
                        await Task.Delay(Breath, clock, cancel).ConfigureAwait(false); // Outlook answers on its own UI thread
                    }
                    detailed = true;
                }
                if (ready.Count > 0) yield return Make(ready, [], true, grew: false);
            }
            if (queue.Count > 0 || detailed) continue; // look for what arrived meanwhile
            if (trouble != null) throw trouble;
            var end = Make([], [], false);
            outlook.Finish(account, new(end.Cursor, clock.GetTimestamp(), marks));
            yield return end;
            yield break;
        }
    }

    static int Rank(MailFolder f) => f.Kind switch
    {
        FolderKind.Inbox => 0, FolderKind.Sent => 1, FolderKind.Drafts => 2, FolderKind.Other => 3, FolderKind.Archive => 4, FolderKind.Outbox => 5, FolderKind.Deleted => 6, _ => 7
    };

    Task<T> Ask<T>(Func<OutlookSession, CancellationToken, T> work, CancellationToken cancel) => outlook.AskAsync(Lane.Background, work, cancel);

    /// <summary>Lists a changed folder's ids and fingerprints. No scan means unchanged, gone, or a problem.</summary>
    async Task<(List<Scanned>? Scan, FolderMark Mark, MailException? Problem)> ScanAsync(MailFolder folder, Dictionary<string, FolderMark> marks, CancellationToken cancel)
    {
        OutlookTable? table = null;
        try
        {
            // The mark is taken first, so anything that changes during the scan shows up next time.
            if (await Ask((s, _) => s.Mark(account, folder.Id), cancel).ConfigureAwait(false) is not { } mark) return default;
            if (marks.TryGetValue(folder.Id, out var before) && before == mark) return default;
            List<Scanned> found = [];
            while (await Ask((s, _) =>
            {
                table ??= s.Open(account, folder.Id, Shape.Scan);
                return table.Read(Page);
            }, cancel).ConfigureAwait(false) is { Count: > 0 } rows)
                foreach (var values in rows)
                {
                    var r = Shape.Scan.Row(values);
                    if (!SyncState.IsId(r.Id)) continue;
                    var modified = r.Utc(Tag.Modified);
                    found.Add(new(r.Id, SyncState.Digest(modified, r.Int(Tag.Flags) ?? 0, r.Int(Tag.LastVerb) ?? 0, r.Int(Tag.FlagStatus) ?? 0),
                        Mapping.IsMail(r.Text(Tag.Class)), (r.Utc(Tag.Received) ?? modified ?? default).Ticks));
                }
            // An empty answer for a folder that has items would read as "everything was removed".
            if (found.Count == 0 && mark.Total > 0 && await Ask((s, _) => s.Mark(account, folder.Id), cancel).ConfigureAwait(false) is { Total: > 0 })
                return (null, default, new(MailError.Rejected, "Outlook did not list the messages in one folder. Correspo will try again."));
            return (found, mark, null);
        }
        catch (MailException e) when (e.Error == MailError.NotFound) { return default; }
        catch (MailException e) when (e.Error is MailError.Rejected or MailError.TooLarge) { return (null, default, e); }
        finally { outlook.LetGo(() => table); }
    }

    /// <summary>Sorts a scan into what is new or changed, what still needs opening, and what has gone.</summary>
    Dictionary<string, Scanned> Compare(MailFolder folder, List<Scanned> scan, List<(string, string)> gone, PriorityQueue<(MailFolder, string), long> queue)
    {
        var known = state.Folder(folder.Id);
        var seen = scan.Select(s => s.Id).ToHashSet();
        gone.AddRange(known.Keys.Where(id => !seen.Contains(id)).Select(id => (folder.Id, id)));
        var wanted = new Dictionary<string, Scanned>();
        foreach (var s in scan)
            if (!s.Mail) known[s.Id] = new(s.Digest, true);
            else if (!known.TryGetValue(s.Id, out var k) || k.Digest != s.Digest) wanted[s.Id] = s;
            else if (!k.Complete) queue.Enqueue((folder, s.Id), -s.When);
        return wanted;
    }

    void Remember(string folder, Scanned item, bool complete) => state.Folder(folder)[item.Id] = new(item.Digest, complete);

    async Task<List<MessageHeader>> RowsAsync(Opened reader, int limit, PriorityQueue<(MailFolder, string), long> queue, CancellationToken cancel)
    {
        List<MessageHeader> page = [];
        try
        {
            while (page.Count == 0 && !reader.Finished)
            {
                var (rows, headers) = await Ask((s, _) =>
                {
                    reader.Table ??= s.Open(account, reader.Folder.Id, Shape.Header);
                    return s.Quick(reader.Table, account, reader.Folder, limit, reader.Wanted.ContainsKey);
                }, cancel).ConfigureAwait(false);
                foreach (var header in headers)
                {
                    if (!reader.Wanted.Remove(header.Key.Id, out var item)) continue;
                    page.Add(header);
                    bool final = reader.Folder.Kind == FolderKind.Outbox; // never opened, see OutlookSession.Queued
                    Remember(reader.Folder.Id, item, final);
                    if (!final) queue.Enqueue((reader.Folder, item.Id), -item.When);
                }
                reader.Finished = rows == 0 || reader.Wanted.Count == 0;
            }
        }
        catch (MailException e) when (e.Error is MailError.Rejected or MailError.TooLarge or MailError.NotFound) { (reader.Problem, reader.Finished) = (e, true); }
        return page;
    }

    /// <summary>Opens items from the queue until a short time is up or someone needs Outlook for something on screen.</summary>
    async Task<List<(string Id, MessageHeader? Header)>> DetailsAsync(MailFolder folder, Queue<string> ids, CancellationToken cancel)
    {
        var batch = ids.ToArray();
        var done = await Ask((s, c) =>
        {
            long from = clock.GetTimestamp();
            List<(string, MessageHeader?)> found = [];
            foreach (var id in batch)
            {
                found.Add((id, s.Header(account, folder, id, c)));
                if (outlook.Urgent || clock.GetElapsedTime(from) > Unit) break;
            }
            return found;
        }, cancel).ConfigureAwait(false);
        for (int i = 0; i < done.Count; i++) ids.Dequeue();
        return done;
    }

    IEnumerable<string> Vanished(List<(string Folder, string Id)> gone)
    {
        foreach (var (folder, id) in gone)
        {
            var items = state.Folder(folder);
            items.Remove(id);
            if (items.Count == 0) state.Folders.Remove(folder);
            if (!state.Folders.Values.Any(f => f.ContainsKey(id))) yield return id;
        }
    }

    /// <param name="grew">An older cursor is good enough when a page only completes items that cursor already lists.</param>
    SyncPage Make(IReadOnlyList<MessageHeader> upserts, IReadOnlyList<string> removed, bool more, bool grew = true)
    {
        if (grew || latest == "" || clock.GetElapsedTime(encodedAt) > CursorAge) (latest, encodedAt) = (state.Encode(account), clock.GetTimestamp());
        int known = state.Count, complete = state.Folders.Values.Sum(f => f.Values.Count(k => k.Complete)), all = more ? Math.Max(total, known) : known;
        var page = new SyncPage(upserts, removed, latest, more, more ? (known + complete) / 2 : all, all, reset);
        reset = false;
        return page;
    }

    sealed class Opened(MailFolder folder, Dictionary<string, Scanned> wanted)
    {
        public MailFolder Folder { get; } = folder;
        public Dictionary<string, Scanned> Wanted { get; } = wanted;
        public OutlookTable? Table;
        public bool Finished;
        public MailException? Problem;
    }
}
