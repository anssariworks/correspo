using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Correspo.Verify;

/// <summary>Time that moves only when a check says so. Timers fire during <see cref="Advance"/>.</summary>
sealed class StoreClock(DateTimeOffset start, TimeZoneInfo zone) : TimeProvider
{
    readonly List<Timer> timers = [];
    DateTimeOffset now = start;
    public override TimeZoneInfo LocalTimeZone => zone;
    public override DateTimeOffset GetUtcNow() { lock (timers) return now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public void Advance(TimeSpan by)
    {
        Timer[] due;
        lock (timers) { now += by; due = [.. timers.Where(t => t.Due <= now)]; foreach (var t in due) timers.Remove(t); }
        foreach (var timer in due) timer.Fire();
    }
    public int Waiting { get { lock (timers) return timers.Count; } }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, () => callback(state));
        timer.Change(dueTime, period);
        return timer;
    }

    sealed class Timer(StoreClock clock, Action fire) : ITimer
    {
        public DateTimeOffset Due;
        public void Fire() => fire();
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.timers)
            {
                clock.timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan) { Due = clock.now + dueTime; clock.timers.Add(this); }
            }
            return true;
        }
        public void Dispose() { lock (clock.timers) clock.timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}

/// <summary>A mail service in memory. Checks can delay, fail and reorder anything it does.</summary>
sealed class StoreProvider : IMailProvider
{
    readonly object gate = new();
    readonly List<(string Account, string Id)> log = [];
    readonly Dictionary<MessageKey, MessageHeader> mail = [];
    public readonly Dictionary<MessageKey, string> Bodies = [];
    public readonly List<Account> People = [];
    public readonly List<MailFolder> Boxes = [];
    public readonly ConcurrentQueue<MessageKey> Fetched = [];
    public readonly ConcurrentQueue<string?> Cursors = [];
    /// <summary>For messages that come in parts: the text with the names of its files, the complete message, and each file by itself. What isn't here is plain text.</summary>
    public readonly ConcurrentDictionary<MessageKey, RawMessage> Texts = [], Wholes = [];
    public readonly ConcurrentDictionary<(MessageKey, string), byte[]> Files = [];
    public readonly ConcurrentQueue<MessageKey> TextsAsked = [];
    public readonly ConcurrentQueue<(MessageKey Key, string Id)> FilesAsked = [];
    public void Forget() { Fetched.Clear(); TextsAsked.Clear(); FilesAsked.Clear(); }
    public int PageSize = 100, FolderCalls, SyncCalls;
    public bool ResetNext;
    /// <summary>Said once on the last page of a sync: what messages turned out to be.</summary>
    public IReadOnlyDictionary<string, ItemKind>? KindsNext;
    /// <summary>Runs before each page is handed over, with the number of the page in this pass.</summary>
    public Func<string, int, Task>? BeforePage;
    public Func<MessageKey, CancellationToken, Task>? BeforeContent;
    public Func<MailChange, CancellationToken, Task>? BeforeApply;
    public Func<MessageKey, ItemResult?>? Refuse;
    public bool Rekey, Announce = true;

    public ProviderInfo Info { get; set; } = new("fake", "Fake mail", false, Capability.All);
    public Connection Connection { get; private set; } = Connection.Online;
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed;

    public void Connect(Connection value) { Connection = value; ConnectionChanged?.Invoke(value); }
    public void Announcement(string account) => Changed?.Invoke(account);

    public MessageHeader? this[MessageKey key] { get { lock (gate) return mail.GetValueOrDefault(key); } }
    public void Put(params MessageHeader[] headers) { lock (gate) foreach (var h in headers) { mail[h.Key] = h; log.Add((h.Key.Account, h.Key.Id)); } }
    public void Remove(MessageKey key) { lock (gate) { mail.Remove(key); log.Add((key.Account, key.Id)); } }
    /// <summary>Forgets without a trace, as a service does when its change history has expired.</summary>
    public void Lose(MessageKey key) { lock (gate) mail.Remove(key); }

    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<Account>>([.. People]);

    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel)
    {
        Interlocked.Increment(ref FolderCalls);
        lock (gate) return Task.FromResult<IReadOnlyList<MailFolder>>([.. Boxes.Where(f => f.Account == account)]);
    }

    public async IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, [EnumeratorCancellation] CancellationToken cancel)
    {
        Interlocked.Increment(ref SyncCalls);
        Cursors.Enqueue(cursor);
        bool reset = ResetNext;
        ResetNext = false;
        int from = reset || cursor == null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
        for (int page = 0; ; page++)
        {
            if (BeforePage is { } before) await before(account, page);
            cancel.ThrowIfCancellationRequested();
            SyncPage next;
            lock (gate)
            {
                var ids = new List<string>();
                int at = from;
                for (; at < log.Count && ids.Count < PageSize; at++) if (log[at].Account == account && !ids.Contains(log[at].Id)) ids.Add(log[at].Id);
                from = at;
                var keys = ids.Select(id => new MessageKey(account, id)).ToArray();
                next = new([.. keys.Where(mail.ContainsKey).Select(k => mail[k])], [.. keys.Where(k => !mail.ContainsKey(k)).Select(k => k.Id)],
                    at.ToString(CultureInfo.InvariantCulture), at < log.Count, at, log.Count, reset && page == 0);
                if (!next.More && KindsNext is { } kinds) (next, KindsNext) = (next with { Kinds = kinds }, null);
            }
            yield return next;
            if (!next.More) yield break;
        }
    }

    public async Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel)
    {
        Fetched.Enqueue(key);
        if (BeforeContent is { } before) await before(key, cancel);
        if (Wholes.TryGetValue(key, out var whole)) return whole;
        lock (gate) return Bodies.TryGetValue(key, out var text) ? new() { Text = text } : throw new MailException(MailError.NotFound, "No such message.");
    }
    public async Task<RawMessage> TextAsync(MessageKey key, bool awaited, CancellationToken cancel)
    {
        if (!Texts.TryGetValue(key, out var text)) return await ContentAsync(key, cancel);
        TextsAsked.Enqueue(key);
        if (BeforeContent is { } before) await before(key, cancel);
        return text;
    }
    public async Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel)
    {
        if (!Files.TryGetValue((key, attachmentId), out var file)) return Encoding.UTF8.GetBytes(key + "#" + attachmentId);
        FilesAsked.Enqueue((key, attachmentId));
        if (BeforeContent is { } before) await before(key, cancel);
        return file;
    }

    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        if (BeforeApply is { } before) await before(change, cancel);
        var results = new List<ItemResult>();
        foreach (var key in change.Items)
        {
            if (Refuse?.Invoke(key) is { } refused) { results.Add(refused); continue; }
            if (this[key] is not { } h) { results.Add(new(key, false, MailError.NotFound, "No such message.")); continue; }
            MessageKey? renamed = null;
            switch (change)
            {
                case MailChange.SetUnread c: Put(h with { Unread = c.Unread }); break;
                case MailChange.SetFlag c: Put(h with { Flag = c.Flag }); break;
                case MailChange.SetCategories c: Put(h with { Categories = c.Categories }); break;
                case MailChange.Purge: Remove(key); break;
                case MailChange.Move c when Rekey:
                    renamed = key with { Id = key.Id + "-moved" };
                    Bodies[renamed.Value] = Bodies.GetValueOrDefault(key, "");
                    Remove(key);
                    Put(h with { Key = renamed.Value, FolderId = c.FolderId });
                    break;
                case MailChange.Move c: Put(h with { FolderId = c.FolderId }); break;
                case MailChange.Copy c:
                    var copy = key with { Id = key.Id + "-copy" };
                    Bodies[copy] = Bodies.GetValueOrDefault(key, "");
                    Put(h with { Key = copy, FolderId = c.FolderId });
                    break;
            }
            results.Add(new(key, true, NewKey: renamed));
        }
        if (Announce) foreach (string account in change.Items.Select(k => k.Account).Distinct()) Changed?.Invoke(account);
        return results;
    }

    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => throw new NotSupportedException();
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => throw new NotSupportedException();
    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel) => throw new NotSupportedException();
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => throw new NotSupportedException();
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => default;
}

sealed class StoreFormats : IMessageFormats
{
    public MessageContent Read(MessageKey key, RawMessage raw) => new() { Key = key, Text = raw.Text ?? "", Html = raw.Html ?? "" };
    public byte[]? Attachment(RawMessage raw, string attachmentId) => attachmentId == "inside" ? [1, 2, 3] : null;
    public string PlainText(string html) => System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", "");
    public string Unquoted(string text) => new Formats.MessageFormats().Unquoted(text);
    public RenderedMessage Render(MessageContent content, RenderOptions options) => throw new NotSupportedException();
    public string EditableHtml(MessageContent content) => throw new NotSupportedException();
    public string Quote(MessageHeader header, MessageContent content) => throw new NotSupportedException();
    public byte[] Encode(OutgoingMessage message) => throw new NotSupportedException();
    public string CleanPaste(string clipboardHtml, PasteMode mode) => throw new NotSupportedException();
    public string Sanitise(string fragment) => throw new NotSupportedException();
}

sealed class StoreDrafts : IDraftStore
{
    readonly Dictionary<Guid, Draft> drafts = [];
    public event Action<Guid>? Changed;
    public Task<IReadOnlyList<Draft>> AllAsync(CancellationToken cancel) { lock (drafts) return Task.FromResult<IReadOnlyList<Draft>>([.. drafts.Values]); }
    public Task<Draft?> GetAsync(Guid id, CancellationToken cancel) { lock (drafts) return Task.FromResult(drafts.GetValueOrDefault(id)); }
    public Task<Draft> SaveAsync(Draft draft, CancellationToken cancel)
    {
        draft = draft with { Revision = draft.Revision + 1 };
        lock (drafts) drafts[draft.Id] = draft;
        Changed?.Invoke(draft.Id);
        return Task.FromResult(draft);
    }
    public Task DiscardAsync(Guid id, CancellationToken cancel) { lock (drafts) drafts.Remove(id); Changed?.Invoke(id); return Task.CompletedTask; }
    public Task<Draft?> RestoreAsync(Guid id, CancellationToken cancel) => throw new NotSupportedException();
    public Task<DraftAttachment> AttachFileAsync(string path, CancellationToken cancel) => throw new NotSupportedException();
    public Task<DraftAttachment> AttachBytesAsync(string name, string contentType, byte[] bytes, bool inline, string? contentId, CancellationToken cancel) => throw new NotSupportedException();
    public Task<byte[]> ReadAsync(DraftAttachment attachment, CancellationToken cancel) => Task.FromResult(Encoding.UTF8.GetBytes(attachment.Sha256));
    public IReadOnlyList<Signature> Signatures = [];
    public Task<IReadOnlyList<Signature>> SignaturesAsync(CancellationToken cancel) => Task.FromResult(Signatures);
    public Task SaveSignatureAsync(Signature signature, CancellationToken cancel) => throw new NotSupportedException();
    public Task DeleteSignatureAsync(string id, CancellationToken cancel) => throw new NotSupportedException();
    public void Dispose() { }
}

/// <summary>One fictional mailbox with its service, clock, drafts and index folder. Survives closing and reopening the index.</summary>
sealed class StoreWorld : IAsyncDisposable
{
    /// <summary>Takes an index back to version 4, as 1.0.0 to 1.2.0 have it.</summary>
    public const string Undivided = Unthreaded + UndividedOnly;
    public const string UndividedOnly = "DROP TABLE own; DROP INDEX message_undivided; ALTER TABLE message DROP COLUMN quoted; PRAGMA user_version=4;";
    /// <summary>Takes an index back to version 5, as 1.3.0 has it: evidence belongs to a folder, and drafts and notices leave their id like any other mail.</summary>
    public const string Unthreaded = """
        DROP TABLE enclosed;
        ALTER TABLE evidence RENAME TO threaded;
        CREATE TABLE evidence(topic INTEGER NOT NULL, kind TEXT NOT NULL, value TEXT NOT NULL, letter TEXT NOT NULL, subject INTEGER NOT NULL, PRIMARY KEY(topic, kind, value, letter, subject)) WITHOUT ROWID;
        INSERT OR IGNORE INTO evidence SELECT e.topic, CASE e.kind WHEN 'd' THEN 'm' ELSE e.kind END, e.value, e.letter, t.subject FROM threaded e JOIN thread t ON t.id=e.thread WHERE NOT (e.kind='s' AND e.value LIKE '#%');
        DROP TABLE threaded; DROP TABLE thread; DROP INDEX message_thread; ALTER TABLE message DROP COLUMN thread; PRAGMA user_version=5;
        """;
    public static readonly CancellationToken None = CancellationToken.None;
    public static readonly MailAddress Me = new("Sara Mansour", "sara@beacon.example"), Lina = new("Lina Aziz", "lina@beacon.example"), Hadi = new("Hadi Salem", "hadi@beacon.example"),
        Nora = new("Nora Haddad", "nora@cove.example"), Omar = new("Omar Nasser", "omar@meridian.example"), Tala = new("Tala Darwish", "tala@cove.example");

    public readonly StoreProvider Provider = new();
    public readonly StoreDrafts Drafts = new();
    public readonly StoreClock Clock;
    public readonly string Directory;
    public readonly ConcurrentQueue<MailboxChange> Changes = [];
    public Mailbox Box = null!;
    public IMessageFormats Formats = new StoreFormats();
    public long KeptBudget = Kept.Budget;
    int count;

    public StoreWorld(Suite suite, string name, TimeZoneInfo? zone = null)
    {
        Directory = suite.Folder(name);
        // A Wednesday, late in the morning.
        Clock = new(new(2026, 3, 18, 8, 30, 0, TimeSpan.Zero), zone ?? TimeZoneInfo.Utc);
        AddAccount("a", Me);
    }

    public void AddAccount(string id, MailAddress address, bool shared = false)
    {
        Provider.People.Add(new(id, address.Name, address, [new(address, true)]) { Shared = shared });
        foreach (var kind in (FolderKind[])[FolderKind.Inbox, FolderKind.Sent, FolderKind.Drafts, FolderKind.Deleted, FolderKind.Junk, FolderKind.Archive, FolderKind.Outbox])
            Provider.Boxes.Add(new(id, kind.ToString().ToLowerInvariant(), null, kind switch { FolderKind.Sent => "Sent Items", FolderKind.Deleted => "Deleted Items", _ => kind.ToString() }, kind));
    }

    /// <summary>Adds a message to the service. Received an hour apart unless a date is given, the first one oldest.</summary>
    public MessageHeader Mail(string subject, MailAddress from, MailAddress[]? to = null, string body = "", MailAddress[]? cc = null, DateTimeOffset? date = null, string account = "a",
        string? folder = null, string? id = null, string? mid = null, string? reply = null, string? conversation = null, Func<MessageHeader, MessageHeader>? with = null)
    {
        count++;
        bool mine = Provider.People.First(p => p.Id == account).IsSelf(from.Address);
        var when = date ?? new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero).AddHours(count);
        var h = new MessageHeader
        {
            Key = new(account, id ?? "m" + count), FolderId = folder ?? (mine ? "sent" : "inbox"), Subject = subject, From = from, To = to ?? [Me], Cc = cc ?? [],
            InternetMessageId = mid ?? $"<{account}{count}@mail.example>", InReplyTo = reply, ConversationId = conversation, Sent = when, Received = when, Outgoing = mine, Preview = body.Length > 60 ? body[..60] : body, Size = body.Length,
        };
        if (with != null) h = with(h);
        Provider.Bodies[h.Key] = body;
        Provider.Put(h);
        return h;
    }

    public Mailbox Create()
    {
        Box = new Mailbox(Provider, Formats, Drafts, Directory, Clock) { KeptBudget = KeptBudget };
        Box.Changed += Changes.Enqueue;
        return Box;
    }

    public async Task<StoreWorld> OpenAsync(Suite suite, bool indexed = true)
    {
        await Create().StartAsync(None);
        await Box.SyncAsync(None);
        if (indexed) await suite.Until(() => Box.Status.IndexComplete, "the index to complete", 60);
        return this;
    }

    public async Task<string[]> Ids(ListScope scope, BoxFilter filter = BoxFilter.All) => [.. (await Box.ListAsync(scope, filter, None)).Rows.Select(r => r.Key.Id)];
    public async Task<string> Find(string query, ListScope? within = null, BoxFilter filter = BoxFilter.All) => string.Join(' ', (await Ids(ListScope.Search(query, within), filter)).Order(StringComparer.Ordinal));
    public async Task<string> SubjectOf(MessageHeader h) => await Box.SubjectOfAsync(h.Key, None) ?? "none";
    public Task<IReadOnlyList<SubjectFolder>> Subjects(SubjectOrder order = SubjectOrder.LatestActivity) => Box.SubjectsAsync(order, null, None);

    /// <summary>Looks into the file itself, past the code under test.</summary>
    public long Stored(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(Directory, "index.db")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Puts one email into a second folder with the same people, as 1.3.0 left them. Only while the index is closed.</summary>
    /// <returns>How many folders the title has then.</returns>
    public long Tear(string mid)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(Directory, "index.db")};Pooling=False"); connection.Open(); using var command = connection.CreateCommand();
        command.CommandText = Unthreaded + """
            INSERT INTO subject(uid) VALUES('torn');
            INSERT OR IGNORE INTO evidence SELECT e.topic, e.kind, e.value, e.letter, (SELECT id FROM subject WHERE uid='torn') FROM evidence e WHERE e.kind IN ('i', 'e', 'x') AND e.topic = (SELECT topic FROM evidence WHERE kind='m' AND value=$mid);
            UPDATE OR IGNORE evidence SET subject=(SELECT id FROM subject WHERE uid='torn') WHERE kind='m' AND value=$mid;
            UPDATE message SET subject=(SELECT id FROM subject WHERE uid='torn') WHERE mid=$mid;
            SELECT count(DISTINCT m.subject) FROM message m WHERE m.gone=0 AND m.subject IN (SELECT coalesce(s.target, s.id) FROM evidence e JOIN subject s ON s.id=e.subject WHERE e.topic=(SELECT topic FROM evidence WHERE kind='m' AND value=$mid));
            """;
        command.Parameters.AddWithValue("$mid", mid); return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync() { if (Box != null) await Box.DisposeAsync(); }
}
