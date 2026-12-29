using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Correspo.Outgoing;

/// <summary>Answers without loading a file whether its captured bytes are still there.</summary>
interface IStoredFiles
{
    bool Has(DraftAttachment attachment);
}

/// <summary>What is known of the copy of a draft in the mailbox.</summary>
/// <param name="Id">What the service calls it. Null until it is there.</param>
/// <param name="Mark">What it was put there with, to find it again. Empty when the draft began somewhere else.</param>
/// <param name="Stamp">The service's change stamp, and with <paramref name="Words"/> what it said when both were last the same.</param>
/// <param name="Revision">The draft it was made from, and with <paramref name="Print"/> what that one said.</param>
/// <param name="Files">The files that lie with it, and whatever else only a new copy can change.</param>
/// <param name="Next">The mark of one that was on its way. After a crash or a lost line nobody knows whether it arrived.</param>
/// <param name="Old">One that a newer copy replaced and that is still to be taken away.</param>
/// <param name="Put">What was handed over the last time, said the same way as <paramref name="Words"/>.</param>
/// <param name="Held">What stood for the files there when both were last the same (<see cref="OnlineDraft.Files"/>), and with <paramref name="Parts"/> what is in them.</param>
sealed record OnlineCopy(Guid Draft, string Account, string? Id = null, string Mark = "", string Stamp = "", string Words = "", int Revision = 0, string Print = "", string Files = "", string? Next = null, string? NextPrint = null, string? Old = null, string Put = "", string Held = "", string Parts = "");

/// <summary>Drafts, the recoverable bin and signatures in one SQLite file, with attachment bytes beside it.</summary>
public sealed class DraftStore : IDraftStore, IStoredFiles
{
    internal static readonly TimeSpan BinPeriod = TimeSpan.FromDays(30), BlobGrace = TimeSpan.FromDays(7);
    internal static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Stored, never served. Keeps Arabic text compact.
        IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() }
    };
    const string Schema = """
        CREATE TABLE IF NOT EXISTS drafts(id TEXT PRIMARY KEY, revision INTEGER NOT NULL, updated INTEGER NOT NULL, state TEXT NOT NULL, json TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS bin(id TEXT PRIMARY KEY, discarded INTEGER NOT NULL, json TEXT) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS signatures(id TEXT PRIMARY KEY, json TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS uses(owner TEXT NOT NULL, sha TEXT NOT NULL, PRIMARY KEY(owner, sha)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS uses_sha ON uses(sha);
        CREATE TABLE IF NOT EXISTS blobs(sha TEXT PRIMARY KEY, released INTEGER NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS online(draft TEXT PRIMARY KEY, json TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS said(draft TEXT PRIMARY KEY, turn TEXT NOT NULL, seen INTEGER NOT NULL) WITHOUT ROWID;
        """;

    readonly TimeProvider clock;
    readonly Database db;
    readonly BlobFolder blobs;
    /// <summary>Captured in this session and not part of any save yet, such as files in a message that is still being composed.</summary>
    readonly ConcurrentDictionary<string, bool> unsaved = new();
    readonly CancellationTokenSource closing = new();
    readonly ITimer sweeper;

    public DraftStore(string directory, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.clock = clock;
        db = new Database(directory, "drafts.db", Schema);
        blobs = new BlobFolder(Path.Combine(directory, "files"));
        sweeper = clock.CreateTimer(_ => _ = SweepQuietlyAsync(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(6));
    }

    public event Action<Guid>? Changed;

    public Task<IReadOnlyList<Draft>> AllAsync(CancellationToken cancel) => db.RunAsync<IReadOnlyList<Draft>>(s =>
        s.Query("SELECT json FROM drafts ORDER BY updated DESC, id", r => r.GetString(0)).Select(TryRead).OfType<Draft>().ToArray(), cancel);

    public Task<Draft?> GetAsync(Guid id, CancellationToken cancel) => db.RunAsync(s => Stored(s, id), cancel);

    static Draft? Stored(Session s, Guid id) =>
        s.Query("SELECT json FROM drafts WHERE id=$id", r => r.GetString(0), ("$id", Name(id))) is [var json] ? Read(json) : null;

    public Task<Draft> SaveAsync(Draft draft, CancellationToken cancel) => SaveAsync(draft, null, cancel);
    /// <param name="link">What is known of its copy in the mailbox, noted together with the draft or not at all.</param>
    /// <param name="written">When it was written, if that was before now and somewhere else.</param>
    internal async Task<Draft> SaveAsync(Draft draft, Func<Draft, OnlineCopy>? link, CancellationToken cancel, DateTimeOffset? written = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Id == Guid.Empty) throw new MailException(MailError.Invalid, "A draft needs an identity before it can be saved.");
        var saved = await db.RunAsync(s =>
        {
            var id = ("$id", (object?)Name(draft.Id));
            var stored = s.Query("SELECT revision FROM drafts WHERE id=$id", r => r.GetInt32(0), id);
            // A late autosave must not bring back a draft that was sent or discarded meanwhile.
            if (stored is [var revision] ? revision != draft.Revision : draft.Revision != 0 || s.Any("SELECT 1 FROM bin WHERE id=$id", id))
                throw new MailException(MailError.Conflict, stored.Count > 0
                    ? "This draft was changed somewhere else since it was opened." : "This draft was already sent or discarded.");
            var next = Write(s, draft, written);
            if (link != null) Note(s, link(next));
            return next;
        }, cancel).ConfigureAwait(false);
        foreach (var a in saved.Attachments) unsaved.TryRemove(a.Sha256, out _);
        Raise(saved.Id);
        return saved;
    }

    Draft Write(Session s, Draft draft, DateTimeOffset? written = null)
    {
        var now = clock.GetUtcNow(); if (written is { Year: > 1990 } at && at < now) now = at;
        var next = draft with { Revision = draft.Revision + 1, Updated = now, Created = draft.Created == default ? now : draft.Created };
        s.Execute("""
            INSERT INTO drafts(id, revision, updated, state, json) VALUES($id, $revision, $updated, $state, $json)
            ON CONFLICT(id) DO UPDATE SET revision=excluded.revision, updated=excluded.updated, state=excluded.state, json=excluded.json
            """, ("$id", Name(next.Id)), ("$revision", next.Revision), ("$updated", now.UtcTicks), ("$state", next.State.ToString()),
            ("$json", JsonSerializer.Serialize(next, Json)));
        Use(s, Name(next.Id), next.Attachments);
        return next;
    }

    /// <summary>Records which stored files an owner needs. Files it no longer needs start their grace period now.</summary>
    void Use(Session s, string owner, IReadOnlyList<DraftAttachment> attachments)
    {
        s.Execute("INSERT OR REPLACE INTO blobs(sha, released) SELECT sha, $now FROM uses WHERE owner=$owner", ("$now", clock.GetUtcNow().UtcTicks), ("$owner", owner));
        s.Execute("DELETE FROM uses WHERE owner=$owner", ("$owner", owner));
        foreach (var sha in attachments.Select(a => a.Sha256).Where(BlobFolder.IsHash).Distinct())
            s.Execute("INSERT INTO uses(owner, sha) VALUES($owner, $sha)", ("$owner", owner), ("$sha", sha));
    }

    public async Task DiscardAsync(Guid id, CancellationToken cancel)
    {
        bool gone = await db.RunAsync(s =>
        {
            var key = ("$id", (object?)Name(id));
            if (s.Query("SELECT state FROM drafts WHERE id=$id", r => r.GetString(0), key) is not [var state]) return false;
            if (state is nameof(DraftState.Queued) or nameof(DraftState.Sending) or nameof(DraftState.Checking))
                throw new MailException(MailError.Conflict, "This message is in the Outbox. Cancel sending before you discard it.");
            // A sent draft leaves only its id behind, so nothing can save or send it again. The sent copy lives in the mailbox.
            bool sent = state == nameof(DraftState.Sent);
            s.Execute("INSERT OR REPLACE INTO bin(id, discarded, json) SELECT id, $now, CASE WHEN $sent THEN NULL ELSE json END FROM drafts WHERE id=$id",
                key, ("$now", clock.GetUtcNow().UtcTicks), ("$sent", sent));
            s.Execute("DELETE FROM drafts WHERE id=$id", key);
            if (sent) Use(s, Name(id), []);
            return true;
        }, cancel).ConfigureAwait(false);
        if (gone) Raise(id);
    }

    public async Task<Draft?> RestoreAsync(Guid id, CancellationToken cancel)
    {
        var (draft, restored) = await db.RunAsync(s =>
        {
            if (Stored(s, id) is { } live) return (live, false);
            var key = ("$id", (object?)Name(id));
            if (s.Query("SELECT json FROM bin WHERE id=$id AND json IS NOT NULL AND discarded>$oldest", r => r.GetString(0), key, ("$oldest", OldestInBin())) is not [var json])
                return ((Draft?)null, false);
            var back = Write(s, Read(json) with { State = DraftState.Editing, Problem = null, Token = null });
            s.Execute("DELETE FROM bin WHERE id=$id", key);
            return (back, true);
        }, cancel).ConfigureAwait(false);
        if (restored) Raise(id);
        return draft;
    }

    /// <summary>Copies the drafts and signatures of another store here. What is here already stays, so it can be done again after an interruption.</summary>
    /// <param name="held">What a draft says that was on its way out there. Whether it went can't be told from here, so it isn't sent again by itself.</param>
    public async Task TakeAsync(DraftStore other, string held, CancellationToken cancel)
    {
        async Task FilesAsync(IEnumerable<DraftAttachment> files)
        {
            // A file that is missing there is missing here too, and the draft says so.
            foreach (var a in files.Where(a => BlobFolder.IsHash(a.Sha256) && !((IStoredFiles)this).Has(a) && ((IStoredFiles)other).Has(a))) await AttachBytesAsync(a.Name, a.ContentType, await other.ReadAsync(a, cancel).ConfigureAwait(false), a.Inline, a.ContentId, cancel).ConfigureAwait(false);
        }
        var known = (await SignaturesAsync(cancel).ConfigureAwait(false)).Select(s => s.Id).ToHashSet();
        foreach (var s in await other.SignaturesAsync(cancel).ConfigureAwait(false)) if (!known.Contains(s.Id)) { await FilesAsync(s.Images).ConfigureAwait(false); await SaveSignatureAsync(s, cancel).ConfigureAwait(false); }
        var copies = (await other.CopiesAsync(cancel).ConfigureAwait(false)).ToDictionary(c => c.Draft);
        foreach (var d in await other.AllAsync(cancel).ConfigureAwait(false))
        {
            if (d.State == DraftState.Sent || await GetAsync(d.Id, cancel).ConfigureAwait(false) != null) continue;
            await FilesAsync(d.Attachments).ConfigureAwait(false);
            var next = d with { Revision = 0, Token = null }; if (d.State is not (DraftState.Editing or DraftState.Failed)) next = next with { State = DraftState.Failed, Problem = held };
            if (await other.SaidAsync(d.Id, cancel).ConfigureAwait(false) is { } said) await SayAsync(d.Id, said.Turn, said.Seen, cancel).ConfigureAwait(false);
            try { await SaveAsync(next, copies.GetValueOrDefault(d.Id) is { } copy ? _ => copy with { Revision = 0 } : null, cancel).ConfigureAwait(false); } catch (MailException ex) when (ex.Error == MailError.Conflict) { }
        }
    }
    /// <summary>Removes every draft of an account for good, also those that could still be restored.</summary>
    public Task ForgetAsync(string account, CancellationToken cancel) => db.RunAsync(s =>
    {
        foreach (var table in new[] { "drafts", "bin" })
            foreach (var (id, json) in s.Query($"SELECT id, json FROM {table} WHERE json IS NOT NULL", r => (r.GetString(0), r.GetString(1))))
                if (Read(json).Account == account) { s.Execute($"DELETE FROM {table} WHERE id=$id", ("$id", id)); Use(s, id, []); }
        // Only what this PC knows of them. The drafts in the mailbox belong to the account and stay there.
        foreach (var copy in Copies(s).Where(c => c.Account == account)) s.Execute("DELETE FROM online WHERE draft=$draft", ("$draft", Name(copy.Draft)));
        return true;
    }, cancel);

    // What happened to a draft on another device, until it is sent or thrown away

    /// <returns>Whether that is news. That it was sent, or may have been, stays said, whatever happens to it afterwards.</returns>
    internal Task<bool> SayAsync(Guid draft, DraftTurn turn, bool seen, CancellationToken cancel) => db.RunAsync(s =>
    {
        if (s.Query("SELECT turn FROM said WHERE draft=$draft", r => r.GetString(0), ("$draft", Name(draft))) is [var before])
        {
            if (before == turn.ToString() && turn != DraftTurn.Both) return false;
            if (turn != DraftTurn.Sent && before is nameof(DraftTurn.Sent) or nameof(DraftTurn.Missing)) return true;
        }
        s.Execute("INSERT OR REPLACE INTO said(draft, turn, seen) VALUES($draft, $turn, $seen)", ("$draft", Name(draft)), ("$turn", turn.ToString()), ("$seen", seen)); return true;
    }, cancel);
    internal Task<(DraftTurn Turn, bool Seen)?> SaidAsync(Guid draft, CancellationToken cancel) => db.RunAsync<(DraftTurn, bool)?>(s =>
        s.Query("SELECT turn, seen FROM said WHERE draft=$draft", r => (r.GetString(0), r.GetInt64(1) != 0), ("$draft", Name(draft))) is [var (turn, seen)] && Enum.TryParse<DraftTurn>(turn, out var known) ? (known, seen) : null, cancel);
    internal Task SeenAsync(Guid draft, CancellationToken cancel) => db.RunAsync(s => { s.Execute("UPDATE said SET seen=1 WHERE draft=$draft", ("$draft", Name(draft))); return true; }, cancel);
    internal Task UnsayAsync(Guid draft, CancellationToken cancel) => db.RunAsync(s => { s.Execute("DELETE FROM said WHERE draft=$draft", ("$draft", Name(draft))); return true; }, cancel);
    internal Task TidySaidAsync(CancellationToken cancel) => db.RunAsync(s => { s.Execute("DELETE FROM said WHERE draft NOT IN (SELECT id FROM drafts) AND draft NOT IN (SELECT id FROM bin WHERE json IS NOT NULL)"); return true; }, cancel);

    // The copies in the mailbox

    static void Note(Session s, OnlineCopy copy) => s.Execute("INSERT OR REPLACE INTO online(draft, json) VALUES($draft, $json)", ("$draft", Name(copy.Draft)), ("$json", JsonSerializer.Serialize(copy, Json)));
    static OnlineCopy[] Copies(Session s) => [.. s.Query("SELECT json FROM online", r => r.GetString(0)).Select(json => JsonSerializer.Deserialize<OnlineCopy>(json, Json)!)];
    internal Task<OnlineCopy[]> CopiesAsync(CancellationToken cancel) => db.RunAsync(Copies, cancel);
    internal Task<OnlineCopy?> CopyAsync(Guid draft, CancellationToken cancel) => db.RunAsync(s =>
        s.Query("SELECT json FROM online WHERE draft=$draft", r => r.GetString(0), ("$draft", Name(draft))) is [var json] ? JsonSerializer.Deserialize<OnlineCopy>(json, Json) : null, cancel);
    internal async Task NoteAsync(OnlineCopy copy, CancellationToken cancel) { await db.RunAsync(s => { Note(s, copy); return true; }, cancel).ConfigureAwait(false); Raise(copy.Draft); }
    internal async Task ForgetCopyAsync(Guid draft, CancellationToken cancel) { if (await db.RunAsync(s => { bool any = s.Any("SELECT 1 FROM online WHERE draft=$draft", ("$draft", Name(draft))); s.Execute("DELETE FROM online WHERE draft=$draft", ("$draft", Name(draft))); return any; }, cancel).ConfigureAwait(false)) Raise(draft); }
    public Task<IReadOnlyCollection<MessageKey>> OnlineAsync(CancellationToken cancel) => db.RunAsync<IReadOnlyCollection<MessageKey>>(s =>
        [.. Copies(s).SelectMany(c => new[] { c.Id, c.Old }.OfType<string>().Select(id => new MessageKey(c.Account, id)))], cancel);
    /// <summary>What became of a draft that isn't here any more. Null when nobody knows, because its time in the bin is over or its account was removed.</summary>
    internal Task<DraftState?> FateAsync(Guid id, CancellationToken cancel) => db.RunAsync<DraftState?>(s =>
        s.Query("SELECT json IS NULL FROM bin WHERE id=$id", r => r.GetInt64(0) == 1, ("$id", Name(id))) is [var sent] ? sent ? DraftState.Sent : DraftState.Editing : null, cancel);

    long OldestInBin() => (clock.GetUtcNow() - BinPeriod).UtcTicks;

    public Task<DraftAttachment> AttachFileAsync(string path, CancellationToken cancel) => WhileOpen(async token =>
    {
        using var source = OpenSource(path, out var full);
        if (source.Length > BlobFolder.Limit) throw BlobFolder.TooLarge();
        var before = (source.Length, File.GetLastWriteTimeUtc(source.SafeFileHandle));
        using var copy = await blobs.CopyAsync(source, token).ConfigureAwait(false);
        // Word and Excel allow reading while they save, which could otherwise capture half of each version.
        if (before != (source.Length, File.GetLastWriteTimeUtc(source.SafeFileHandle)) || copy.Size != before.Length)
            throw new MailException(MailError.Conflict, "The file changed while it was being attached. Try again once it has finished saving.");
        var name = FileNames.Clean(Path.GetFileName(full));
        return await KeepAsync(copy, new DraftAttachment("", name, FileNames.ContentType(name), 0, "", SourcePath: full), token).ConfigureAwait(false);
    }, cancel);

    static FileStream OpenSource(string path, out string full)
    {
        full = "";
        try
        {
            full = Path.GetFullPath(path);
            if (Directory.Exists(full)) throw new MailException(MailError.Invalid, "That is a folder. Attach the files inside it, or a zip file of the folder.");
            var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.CanSeek) return stream;
            stream.Dispose();
            throw new MailException(MailError.Invalid, "That isn't an ordinary file.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            throw new MailException(MailError.NotFound, "The file can't be found. It may have been moved, renamed or deleted.");
        }
        catch (UnauthorizedAccessException) { throw new MailException(MailError.AccessDenied, "Windows doesn't allow this file to be read."); }
        catch (IOException) { throw new MailException(MailError.AccessDenied, "The file is in use by another program or can't be reached. Close it there and try again."); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { throw new MailException(MailError.Invalid, "That isn't a valid file path."); }
    }

    public Task<DraftAttachment> AttachBytesAsync(string name, string contentType, byte[] bytes, bool inline, string? contentId, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return WhileOpen(async token =>
        {
            using var copy = await blobs.CopyAsync(new MemoryStream(bytes, writable: false), token).ConfigureAwait(false);
            var clean = FileNames.Clean(name);
            var type = string.IsNullOrWhiteSpace(contentType) ? FileNames.ContentType(clean) : contentType.Trim();
            return await KeepAsync(copy, new DraftAttachment("", clean, type, 0, "", inline, contentId), token).ConfigureAwait(false);
        }, cancel);
    }

    async Task<DraftAttachment> KeepAsync(BlobFolder.Copy copy, DraftAttachment info, CancellationToken cancel)
    {
        // Takes a turn at the database so a sweep can't remove the file between its arrival and its registration.
        await db.RunAsync(s =>
        {
            blobs.Keep(copy);
            unsaved[copy.Sha256] = true;
            s.Execute("INSERT OR REPLACE INTO blobs(sha, released) VALUES($sha, $now)", ("$sha", copy.Sha256), ("$now", clock.GetUtcNow().UtcTicks));
        }, cancel).ConfigureAwait(false);
        return info with { Id = Guid.NewGuid().ToString("N"), Size = copy.Size, Sha256 = copy.Sha256 };
    }

    public Task<byte[]> ReadAsync(DraftAttachment attachment, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (attachment.Kind == AttachmentKind.CloudLink) throw new MailException(MailError.Invalid, "A link has no file of its own to read.");
        return WhileOpen(token => blobs.ReadAsync(attachment.Sha256, token), cancel);
    }

    bool IStoredFiles.Has(DraftAttachment attachment) => blobs.Holds(attachment.Sha256, attachment.Size);

    /// <summary>File work runs on the thread pool, because opening a file on a slow share can block for seconds.</summary>
    async Task<T> WhileOpen<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(closing.IsCancellationRequested, this);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancel, closing.Token);
        return await Task.Run(() => work(either.Token), either.Token).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Signature>> SignaturesAsync(CancellationToken cancel) => db.RunAsync<IReadOnlyList<Signature>>(s =>
        s.Query("SELECT json FROM signatures", r => JsonSerializer.Deserialize<Signature>(r.GetString(0), Json)!)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray(), cancel);

    public async Task SaveSignatureAsync(Signature signature, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(signature);
        if (string.IsNullOrWhiteSpace(signature.Id) || string.IsNullOrWhiteSpace(signature.Name))
            throw new MailException(MailError.Invalid, "Give the signature a name first.");
        await db.RunAsync(s =>
        {
            s.Execute("INSERT OR REPLACE INTO signatures(id, json) VALUES($id, $json)", ("$id", signature.Id), ("$json", JsonSerializer.Serialize(signature, Json)));
            Use(s, SignatureOwner(signature.Id), signature.Images);
        }, cancel).ConfigureAwait(false);
        foreach (var image in signature.Images) unsaved.TryRemove(image.Sha256, out _);
    }

    public Task DeleteSignatureAsync(string id, CancellationToken cancel) => db.RunAsync(s =>
    {
        s.Execute("DELETE FROM signatures WHERE id=$id", ("$id", id));
        Use(s, SignatureOwner(id), []);
    }, cancel);

    /// <summary>Empties what is older than 30 days from the bin, then removes files nothing has used for the grace period.</summary>
    internal Task<int> SweepAsync(CancellationToken cancel) => db.RunAsync(s =>
    {
        foreach (var id in s.Query("SELECT id FROM bin WHERE discarded<=$oldest", r => r.GetString(0), ("$oldest", OldestInBin())))
        {
            Use(s, id, []);
            s.Execute("DELETE FROM bin WHERE id=$id", ("$id", id));
        }
        int removed = 0;
        var used = s.Query("SELECT DISTINCT sha FROM uses", r => r.GetString(0)).ToHashSet();
        var released = s.Query("SELECT sha, released FROM blobs", r => (Sha: r.GetString(0), Ticks: r.GetInt64(1))).ToDictionary(x => x.Sha, x => x.Ticks);
        long now = clock.GetUtcNow().UtcTicks;
        foreach (var sha in blobs.Names().Where(n => !used.Contains(n) && !unsaved.ContainsKey(n)))
            // Without a row the file arrived just before a crash. It gets the same grace period from now on.
            if (!released.TryGetValue(sha, out var since)) s.Execute("INSERT INTO blobs(sha, released) VALUES($sha, $now)", ("$sha", sha), ("$now", now));
            else if (now - since >= BlobGrace.Ticks && blobs.Remove(sha))
            {
                s.Execute("DELETE FROM blobs WHERE sha=$sha", ("$sha", sha));
                removed++;
            }
        return removed;
    }, cancel);

    async Task SweepQuietlyAsync()
    {
        try { await SweepAsync(closing.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or MailException) { } // Housekeeping only. The timer comes round again.
    }

    /// <summary>The save is already on disk here, so a listener's failure must not look like a failed save.</summary>
    void Raise(Guid id)
    {
        foreach (var listener in Changed?.GetInvocationList() ?? [])
            try { ((Action<Guid>)listener)(id); }
            catch (Exception) { }
    }

    static string Name(Guid id) => id.ToString("N");
    static string SignatureOwner(string id) => "signature:" + id;

    static Draft Read(string json)
    {
        try { return JsonSerializer.Deserialize<Draft>(json, Json)!; }
        catch (JsonException) { throw new MailException(MailError.Invalid, "This draft was saved by a different version of Correspo and can't be opened by this one."); }
    }

    static Draft? TryRead(string json)
    {
        try { return Read(json); }
        catch (MailException) { return null; } // One unreadable draft must not hide the others. It stays on disk.
    }

    public void Dispose()
    {
        if (closing.IsCancellationRequested) return;
        closing.Cancel();
        sweeper.Dispose();
        db.Dispose();
    }
}
