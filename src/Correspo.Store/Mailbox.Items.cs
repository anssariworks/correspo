namespace Correspo;

public sealed partial class Mailbox
{
    const long CacheBudget = 48L * 1024 * 1024;
    const int BodyBatch = 20;
    readonly ContentCache cache = new(CacheBudget);
    readonly Priority priority = new();
    readonly Shared<MessageKey, (MessageContent Content, RawMessage? Raw)> loading = new();
    readonly Shared<MessageKey, IReadOnlyDictionary<string, byte[]>> drawing = new();
    readonly Shared<(MessageKey, string), byte[]> fetching = new();
    readonly Shared<MessageKey, RawMessage> completing = new();
    /// <summary>Files up to this size are fetched as soon as their email is open, and together no more than the second.</summary>
    const long Ahead = 15 << 20, AheadInAll = 40 << 20;
    long operations;

    // Bodies

    public Task<MessageContent> ContentAsync(MessageKey key, CancellationToken cancel)
    {
        _ = Store;
        return Task.Run(async () => key.IsLocalDraft
            ? (await drafts!.ContentAsync(key, cancel).ConfigureAwait(false)).Content
            : (await LoadAsync(key, cancel).ConfigureAwait(false)).Content, cancel);
    }

    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel)
    {
        _ = Store;
        return Task.Run(async () =>
        {
            if (key.IsLocalDraft) return await drafts!.AttachmentAsync(key, attachmentId, cancel).ConfigureAwait(false);
            var (content, raw) = await LoadAsync(key, cancel).ConfigureAwait(false);
            if (content.Attachments.FirstOrDefault(a => a.Id == attachmentId) is { Inline: true } picture)
            {
                if (await Store.ReadAsync((db, _) => Kept.Picture(db, key, picture), cancel).ConfigureAwait(false) is { } known) return known;
                if (InOne(content, raw, await Store.ReadAsync((db, _) => Kept.Absent(db, key, content), cancel).ConfigureAwait(false)) && (await drawing.AskAsync(key, stop => PicturesAsync(key, content, raw, true, stop), cancel).ConfigureAwait(false)).TryGetValue(attachmentId, out var drawn)) return drawn;
            }
            bool shown = content.Attachments.Any(a => a.Id == attachmentId && a.Inline);
            if (!shown && await files.ReadAsync(key, attachmentId).ConfigureAwait(false) is { } here) return here;
            // Whoever opens a file that is on its way already gets that one.
            return await fetching.AskAsync((key, attachmentId), async stop =>
            {
                // The place of a file in the complete message means something only there. Whoever opens one file may open the next one too.
                if (!content.Parted && raw == null) raw = await completing.AskAsync(key, all => WholeAsync(key, content, all), stop).ConfigureAwait(false);
                var bytes = (raw == null ? null : formats.Attachment(raw, attachmentId)) ?? await priority.FirstAsync(() => Provider.AttachmentAsync(key, attachmentId, stop)).ConfigureAwait(false);
                if (shown) _ = Keep(key, content, new Dictionary<string, byte[]> { [attachmentId] = bytes }); else await files.SaveAsync(key, attachmentId, bytes).ConfigureAwait(false);
                return bytes;
            }, cancel).ConfigureAwait(false);
        }, cancel);
    }

    /// <summary>Fetches the files of the email that is open, the smallest first, so that opening one doesn't wait for the line. It ends when another email is opened.</summary>
    public Task PrepareFilesAsync(MessageKey key, CancellationToken cancel)
    {
        _ = Store; if (key.IsLocalDraft) return Task.CompletedTask;
        return Task.Run(async () =>
        {
            var (content, _) = await LoadAsync(key, cancel).ConfigureAwait(false);
            var wanted = content.Attachments.Where(a => a.Listed && a.Kind != AttachmentKind.CloudLink && a.Size <= Ahead && !files.Has(key, a.Id)).OrderBy(a => a.Size).ToArray(); long sum = 0;
            // Where only the complete message can be had, it brings everything that is in it.
            if (!content.Parted && content.Attachments.Sum(a => a.Size) > AheadInAll) return;
            try { foreach (var file in wanted) { if ((sum += file.Size) > AheadInAll) return; await AttachmentAsync(key, file.Id, cancel).ConfigureAwait(false); } }
            catch (MailException) { } // it is asked for again when somebody opens it, and says then what is wrong
        }, cancel);
    }

    /// <summary>From memory, from this PC, or from the service, in this order. The service is asked for the text alone, so that no file holds it up.</summary>
    Task<(MessageContent Content, RawMessage? Raw)> LoadAsync(MessageKey key, CancellationToken cancel)
    {
        if (cache.TryGet(key, out var content, out var raw)) return Task.FromResult((content with { Origin = ContentOrigin.Memory }, raw));
        return loading.AskAsync(key, async stop =>
        {
            long epoch = cache.Epoch;
            var found = await Store.ReadAsync((db, _) => Kept.Read(db, key), stop).ConfigureAwait(false);
            if (found.Content is { } kept) { cache.Put(key, kept, null, epoch); return (kept with { Origin = ContentOrigin.Kept }, null); }
            var given = await priority.FirstAsync(() => found.Whole ? Provider.ContentAsync(key, stop) : Provider.TextAsync(key, true, stop)).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            var read = formats.Read(key, given) with { Key = key }; var whole = given.Mime == null && given.Rtf == null ? null : given;
            cache.Put(key, read, whole, epoch);
            if (found.Id != 0) _ = KeepAsync(found, read, whole);
            return (read, whole);
        }, cancel);
    }

    /// <summary>Nobody waits for this, and nothing is lost when it fails.</summary>
    async Task KeepAsync(Kept.Found at, MessageContent content, RawMessage? raw)
    {
        await Task.Yield();
        var pictures = raw == null ? null : Drawn(content, raw);
        await LaterAsync(db => Kept.Save(db, at.Id, at.Edition, content, pictures)).ConfigureAwait(false);
        await EncloseAsync([(at.Id, at.Edition, content)]).ConfigureAwait(false);
    }
    async Task EncloseAsync(IReadOnlyList<(long Id, long Edition, MessageContent Content)> read)
    {
        try { await MutateAsync((db, delta) => { foreach (var (id, edition, content) in read) index.Enclose(db, delta, id, edition, content); return true; }, CancellationToken.None, background: true).ConfigureAwait(false); }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException) { }
    }
    /// <summary>Goes through what was kept before Correspo compared the files, once, after an update. Nothing is asked of the service.</summary>
    async Task EncloseKeptAsync(CancellationToken cancel)
    {
        // The same one again means that it couldn't be written down. The next start tries it once more.
        for (long last = 0; await Store.ReadAsync((db, _) => Kept.Unlooked(db, BodyBatch), cancel).ConfigureAwait(false) is { Count: > 0 } next && next[0].Id != last; last = next[0].Id)
        {
            await EncloseAsync(next).ConfigureAwait(false); await Task.Delay(Breath, clock, cancel).ConfigureAwait(false);
        }
    }
    async Task LaterAsync(Action<Db> write)
    {
        try { await Store.WriteAsync(db => { write(db); return true; }, CancellationToken.None, background: true).ConfigureAwait(false); }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    async Task<RawMessage> WholeAsync(MessageKey key, MessageContent content, CancellationToken cancel)
    {
        long epoch = cache.Epoch;
        var raw = await priority.FirstAsync(() => Provider.ContentAsync(key, cancel)).ConfigureAwait(false);
        cache.Put(key, content, raw, epoch);
        return raw;
    }

    /// <summary>
    /// Many small pictures come sooner with the complete message than one by one. That is only true while the message is light: nothing of it can be shown before all of it is there,
    /// and a chain with photos weighs twenty megabytes. Pictures that are fetched by themselves appear one after the other.
    /// </summary>
    static bool InOne(MessageContent content, RawMessage? raw, AttachmentInfo[] absent) => raw != null || !content.Parted || absent.Length > 4 && content.Attachments.Sum(a => a.Size) <= Light;
    const long Light = 1 << 20;
    /// <summary>What is fetched before anybody asks for it stays small: one picture, and all of one email.</summary>
    const long PictureAhead = 3 << 19, PicturesAhead = 5 << 20;

    /// <summary>Every picture of the text at once, by its id in <paramref name="content"/>.</summary>
    async Task<IReadOnlyDictionary<string, byte[]>> PicturesAsync(MessageKey key, MessageContent content, RawMessage? raw, bool first, CancellationToken cancel)
    {
        if (raw == null)
        {
            if (first) raw = await priority.FirstAsync(() => Provider.ContentAsync(key, cancel)).ConfigureAwait(false);
            else { var (done, given) = await priority.WhenIdleAsync(token => Provider.ContentAsync(key, token), cancel).ConfigureAwait(false); if (!done) return new Dictionary<string, byte[]>(); raw = given!; }
        }
        var drawn = Drawn(content, raw); var kept = Keep(key, content, drawn); if (!first) await kept.ConfigureAwait(false);
        return drawn;
    }

    /// <summary>Two ways of reading one message name its parts differently. What the text calls a picture by is the same in both.</summary>
    IReadOnlyDictionary<string, byte[]> Drawn(MessageContent content, RawMessage raw)
    {
        var pictures = content.Attachments.Where(a => a.Inline && a.ContentId != null).ToArray();
        if (pictures.Length == 0) return new Dictionary<string, byte[]>();
        if (!content.Parted) return formats.Attachments(raw, [.. pictures.Select(p => p.Id)]);
        var places = formats.Read(content.Key, raw).Attachments.Where(a => a.ContentId != null).GroupBy(a => a.ContentId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var named = pictures.Where(p => places.ContainsKey(p.ContentId!)).ToArray(); var bytes = formats.Attachments(raw, [.. named.Select(p => places[p.ContentId!])]);
        return named.Where(p => bytes.ContainsKey(places[p.ContentId!])).ToDictionary(p => p.Id, p => bytes[places[p.ContentId!]]);
    }

    /// <summary>Whoever is on screen doesn't wait for this. What fetches ahead does: the next email of a chain shows the same pictures, and would ask for each of them again.</summary>
    Task Keep(MessageKey key, MessageContent content, IReadOnlyDictionary<string, byte[]> pictures)
    {
        if (pictures.Count == 0) return Task.CompletedTask;
        return LaterAsync(db => { var at = Kept.Read(db, key); if (at.Id != 0) foreach (var info in content.Attachments) if (pictures.TryGetValue(info.Id, out var bytes)) Kept.Save(db, at.Id, at.Edition, info, bytes); });
    }

    /// <summary>Reads every waiting body for the search index, newest first, giving way to whatever the user opens.</summary>
    async Task<TimeSpan?> IndexBodiesAsync(CancellationToken cancel)
    {
        int refused = 0; HashSet<string> away = []; Exception? unreached = null;
        while (true)
        {
            var waiting = await Store.ReadAsync((db, _) => IndexWriter.NextBodies(db, clock.GetUtcNow().UtcTicks, BodyBatch, away), cancel).ConfigureAwait(false);
            // The accounts that answer have been read. The others are tried again after a while, as they would be alone.
            if (waiting.Count == 0 && unreached != null) throw unreached;
            if (waiting.Count == 0) { keeper.Notify(); return snapshot.Tally.Waiting > 0 ? TimeSpan.FromMinutes(1) : null; }
            var read = new List<(Waiting Item, Body? Body)>();
            Exception? lost = null;
            long started = Environment.TickCount64;
            foreach (var item in waiting)
            {
                try
                {
                    var body = await BodyAsync(item.Key, cancel).ConfigureAwait(false);
                    if (body == null) break;
                    read.Add((item, body));
                    refused = 0;
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested)
                {
                    // Without a connection every body would fail. Stop here and let the worker wait before it tries again.
                    if (ex is MailException { Error: MailError.Offline or MailError.SignInRequired } || Provider.ConnectionOf(item.Key.Account) is Connection.Offline or Connection.SignInRequired or Connection.Failed)
                    {
                        away.Add(item.Key.Account); unreached = ex;
                        break;
                    }
                    read.Add((item, null));
                    // One message may be out of bounds. A row of refusals means the user or Outlook said no, and every further try could ask again.
                    if (ex is not MailException { Error: MailError.AccessDenied }) refused = 0;
                    else if (++refused == 3) { lost = ex; break; }
                }
                // Keep what's been read, and see whether something newer has arrived.
                if (Environment.TickCount64 - started > 250) break;
            }
            if (read.Count > 0)
                await MutateAsync((db, delta) => { long floor = Math.Max(Kept.Floor(db, KeptBudget), Since); foreach (var (item, body) in read) { IndexWriter.SaveBody(db, item, body, clock.GetUtcNow(), floor); if (body != null) index.Enclose(db, delta, item.Id, item.Edition, body.Content); } return true; }, cancel, background: true).ConfigureAwait(false);
            if (lost != null) throw lost;
        }
    }

    /// <returns>Null when it had to give way to what the user opened.</returns>
    async Task<Body?> BodyAsync(MessageKey key, CancellationToken cancel)
    {
        if (!cache.TryGet(key, out var content, out var raw))
        {
            bool complete = (await Store.ReadAsync((db, _) => Kept.Read(db, key), cancel).ConfigureAwait(false)).Whole;
            var (done, given) = await priority.WhenIdleAsync(token => complete ? Provider.ContentAsync(key, token) : Provider.TextAsync(key, false, token), cancel).ConfigureAwait(false);
            if (!done) return null;
            content = formats.Read(key, given!) with { Key = key }; raw = given!.Mime == null && given.Rtf == null ? null : given;
        }
        string text = string.IsNullOrWhiteSpace(content.Text) ? formats.PlainText(content.Html) : content.Text;
        return new(text, formats.Unquoted(text), content, raw == null ? null : Drawn(content, raw));
    }

    /// <summary>How far back pictures are fetched before anybody opens the email. Older ones come when it is opened.</summary>
    static readonly TimeSpan Fresh = TimeSpan.FromDays(14), Breath = TimeSpan.FromMilliseconds(150), Settled = TimeSpan.FromSeconds(30), Later = TimeSpan.FromMinutes(10);
    long keptBack = long.MaxValue;

    /// <summary>Tells the words of older mail from those it quotes, once, after an update. The texts are here, so nothing is asked of the service.</summary>
    /// <returns>False when new mail goes first.</returns>
    async Task<bool> DivideAsync(CancellationToken cancel)
    {
        for (bool any = false; ; any = true)
        {
            if (snapshot.Tally.Waiting > snapshot.Tally.Unreadable) return false;
            var next = await Store.ReadAsync((db, _) => IndexWriter.Undivided(db, BodyBatch), cancel).ConfigureAwait(false);
            // A search on screen puts its results in order again, once and not for every few emails.
            if (next.Count == 0) { if (any) events.Raise(new MailboxChange(MailboxAspect.Messages, [], [], [])); return true; }
            var read = next.ConvertAll(m => (m.Id, m.Edition, m.Text, formats.Unquoted(m.Text)));
            // What waits to be read again is counted anew, and that wakes the one who reads.
            if (await Store.WriteAsync(db => IndexWriter.Divide(db, read), cancel, background: true).ConfigureAwait(false)) await MutateAsync((_, _) => true, cancel, background: true).ConfigureAwait(false);
            await Task.Delay(Breath, clock, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>With the search complete and nothing else to do: the readable form of older mail, then the pictures of the newest, then the room they take.</summary>
    /// <returns>When to look again. Null when there is nothing left to do.</returns>
    async Task<TimeSpan?> KeepMoreAsync(CancellationToken cancel)
    {
        // The first half minute belongs to whoever has just opened the program.
        if (opened + Settled - clock.GetUtcNow() is { Ticks: > 0 } early) return early;
        if (!await DivideAsync(cancel).ConfigureAwait(false)) return Later;
        await EncloseKeptAsync(cancel).ConfigureAwait(false);
        await MakeRoomAsync(cancel).ConfigureAwait(false);
        await Store.TidyAsync().ConfigureAwait(false);
        long size = await Store.ReadAsync((db, _) => Kept.Size(db), cancel).ConfigureAwait(false); int failed = 0;
        while (size < KeptBudget * 8 / 10 && failed < 3)
        {
            var next = await Store.ReadAsync((db, _) => Kept.Missing(db, keptBack, BodyBatch), cancel).ConfigureAwait(false);
            long since = Since; if (next.Count == 0 || next[0].Date < since) break;
            foreach (var (item, date) in next)
            {
                if (date < since) break;
                // New mail goes first. It wakes this worker again.
                if (snapshot.Tally.Waiting > snapshot.Tally.Unreadable) return Later;
                Body? body = null;
                try { while ((body = await BodyAsync(item.Key, cancel).ConfigureAwait(false)) == null) { } failed = 0; }
                catch (Exception ex) when (ex is MailException && !cancel.IsCancellationRequested) { failed++; }
                if (failed == 3) return Later;
                if (body != null) size += await Store.WriteAsync(db => { Kept.Save(db, item.Id, item.Edition, body.Content, body.Pictures); return body.Content.Html.Length / 6; }, cancel, background: true).ConfigureAwait(false);
                if (body != null) await EncloseAsync([(item.Id, item.Edition, body.Content)]).ConfigureAwait(false);
                keptBack = date;
                await Task.Delay(Breath, clock, cancel).ConfigureAwait(false);
            }
        }
        foreach (var key in await Store.ReadAsync((db, _) => Kept.Bare(db, (clock.GetUtcNow() - Fresh).UtcTicks), cancel).ConfigureAwait(false))
        {
            if (snapshot.Tally.Waiting > snapshot.Tally.Unreadable) return Later;
            if (!bare.Add(key)) continue;
            var found = await Store.ReadAsync((db, _) => Kept.Read(db, key), cancel).ConfigureAwait(false);
            if (found.Content is not { } content) continue;
            var absent = await Store.ReadAsync((db, _) => Kept.Absent(db, key, content), cancel).ConfigureAwait(false);
            if (absent.Length == 0) continue;
            try
            {
                if (InOne(content, null, absent)) { if (content.Attachments.Sum(a => a.Size) <= PicturesAhead) await PicturesAsync(key, content, null, false, cancel).ConfigureAwait(false); continue; }
                long sum = 0;
                foreach (var picture in absent.Where(a => a.Size <= PictureAhead).OrderBy(a => a.Size))
                    if ((sum += picture.Size) > PicturesAhead) break;
                    else if (await priority.WhenIdleAsync(token => Provider.AttachmentAsync(key, picture.Id, token), cancel).ConfigureAwait(false) is (true, { } bytes)) await Keep(key, content, new Dictionary<string, byte[]> { [picture.Id] = bytes });
            } catch (MailException) { return Later; }
        }
        await MakeRoomAsync(cancel).ConfigureAwait(false);
        await Store.TidyAsync().ConfigureAwait(false);
        return null;
    }
    /// <summary>What is too old goes, and then what is beyond the room.</summary>
    async Task MakeRoomAsync(CancellationToken cancel)
    {
        if (Aged is > long.MinValue and var old) await Store.WriteAsync(db => { Kept.Before(db, old); return true; }, cancel, background: true).ConfigureAwait(false);
        files.Tidy(age is { } most ? clock.GetUtcNow().UtcDateTime - most : null);
        if (await Store.ReadAsync((db, _) => Kept.Size(db), cancel).ConfigureAwait(false) > KeptBudget) await Store.WriteAsync(db => { Kept.Trim(db, KeptBudget * 9 / 10); return true; }, cancel, background: true).ConfigureAwait(false);
    }
    readonly HashSet<MessageKey> bare = [];
    internal long KeptBudget { get; set; } = Kept.Budget;

    // Changes

    public Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        _ = Store;
        return Task.Run(async () =>
        {
            var results = new Dictionary<MessageKey, ItemResult>();
            var keys = change.Items.Distinct().ToArray();
            var needed = change switch { MailChange.Move or MailChange.Copy => Capability.Move, MailChange.Purge => Capability.Delete, _ => Capability.ChangeState };
            foreach (var key in keys)
                if (key.IsLocalDraft) results[key] = new(key, false, MailError.NotSupported, "This draft is kept on this computer. Open or discard it instead.");
                else if (Provider.InfoOf(key.Account) is var info && !info.Can(needed)) results[key] = new(key, false, MailError.ReadOnly, info.Limitation ?? "This mailbox is read-only.");
            var groups = keys.Where(k => !results.ContainsKey(k)).GroupBy(k => k.Account).Select(g => ApplyAsync(change with { Items = g.ToArray() }, g.Key, cancel)).ToArray();
            foreach (var group in await Task.WhenAll(groups).ConfigureAwait(false))
                foreach (var result in group) results[result.Key] = result;
            return (IReadOnlyList<ItemResult>)keys.Select(k => results[k]).ToArray();
        }, cancel);
    }

    async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, string account, CancellationToken cancel)
    {
        long operation = Interlocked.Increment(ref operations);
        var rows = await MutateAsync((db, delta) => index.Begin(db, delta, change, change.Items, operation), cancel, now: true, starting: operation).ConfigureAwait(false);
        ItemResult[] results;
        Exception? failure = null;
        try
        {
            var answers = (await Provider.ApplyAsync(change, cancel).ConfigureAwait(false)).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
            results = change.Items.Select(k => answers.GetValueOrDefault(k) ?? new(k, false, MailError.Rejected, "The mail service didn't confirm this change.")).ToArray();
        }
        catch (Exception ex)
        {
            failure = ex;
            var (error, message) = ex is MailException known ? (known.Error, known.Message) : (MailError.Rejected, "The mail service couldn't make this change.");
            results = change.Items.Select(k => new ItemResult(k, false, error, message)).ToArray();
        }
        // Never cancelled: the local copy must end up agreeing with what the provider answered.
        await MutateAsync((db, delta) => { index.End(db, delta, rows, operation, results); return true; }, CancellationToken.None, now: true).ConfigureAwait(false);
        // After a failure the service may still have done some of it, and a copy only becomes visible by syncing.
        if (failure != null || change is MailChange.Copy)
            lock (workers) if (workers.TryGetValue(account, out var known)) known.Worker.Notify();
        if (failure is OperationCanceledException && cancel.IsCancellationRequested) throw failure;
        return results;
    }
}
