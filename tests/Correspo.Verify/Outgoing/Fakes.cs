using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Correspo.Verify.OutgoingFakes;

/// <summary>A clock that moves only when a check moves it.</summary>
sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    readonly List<Timer> timers = [];
    DateTimeOffset now = start;
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.CreateCustomTimeZone("Test+4", TimeSpan.FromHours(4), "Test+4", "Test+4");
    public override TimeZoneInfo LocalTimeZone => Zone;
    public override DateTimeOffset GetUtcNow() { lock (timers) return now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(due, period);
        return timer;
    }
    public void Advance(TimeSpan by)
    {
        var target = GetUtcNow() + by;
        while (true)
        {
            Timer? next;
            lock (timers)
            {
                next = timers.Where(t => t.Due <= target).MinBy(t => t.Due);
                now = next == null ? target : next.Due > now ? next.Due.Value : now;
                next?.Reschedule(now);
            }
            if (next == null) return;
            next.Fire();
        }
    }
    sealed class Timer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        TimeSpan period;
        public DateTimeOffset? Due { get; private set; }
        public void Reschedule(DateTimeOffset at) => Due = period > TimeSpan.Zero ? at + period : null;
        public void Fire() => callback(state);
        public bool Change(TimeSpan due, TimeSpan every)
        {
            lock (clock.timers)
            {
                period = every;
                Due = due == Timeout.InfiniteTimeSpan ? null : clock.now + due;
                if (!clock.timers.Contains(this)) clock.timers.Add(this);
            }
            return true;
        }
        public void Dispose() { lock (clock.timers) clock.timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}

/// <summary>A readable stand-in for MIME: headers, body and the hash of every attachment.</summary>
sealed class FakeFormats : IMessageFormats
{
    public List<MessageHeader> Quoted { get; } = [];
    public string Quote(MessageHeader header, MessageContent content)
    {
        Quoted.Add(header);
        static string People(IEnumerable<MailAddress> list) => WebUtility.HtmlEncode(string.Join("; ", list));
        return $"<div style=\"border:none;border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> {People([header.From])}<br><b>Sent:</b> {header.Sent:u}<br><b>To:</b> {People(header.To)}<br>"
            + (header.Cc.Count > 0 ? $"<b>Cc:</b> {People(header.Cc)}<br>" : "") + (header.Bcc.Count > 0 ? $"<b>Bcc:</b> {People(header.Bcc)}<br>" : "")
            + $"<b>Subject:</b> {WebUtility.HtmlEncode(header.Subject)}</p></div>{content.Html}";
    }
    public byte[] Encode(OutgoingMessage m)
    {
        if (m.Subject.Contains("unencodable")) throw new FormatException("broken");
        return Encoding.UTF8.GetBytes($"Message-ID: {m.InternetMessageId}\nDate: {m.Date:yyyy-MM-dd'T'HH:mm:sszzz}\nFrom: {m.From}\nSender: {m.Sender}\nTo: {string.Join(", ", m.To)}\nCc: {string.Join(", ", m.Cc)}\n"
            + $"Subject: {m.Subject}\nIn-Reply-To: {m.InReplyTo}\nReferences: {string.Join(" ", m.References)}\n"
            + string.Concat(m.Attachments.Select(a => $"{a.Info.Kind}: {a.Info.Name} {(a.Info.Url ?? Convert.ToHexStringLower(SHA256.HashData(a.Bytes)))} {a.Info.SourcePath}\n")) + "\n" + m.Html);
    }
    public string PlainText(string html) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<br>|</p>|</div>", "\n"), "<[^>]*>", ""));
    public MessageContent Read(MessageKey key, RawMessage raw) => throw new NotSupportedException();
    public byte[]? Attachment(RawMessage raw, string attachmentId) => throw new NotSupportedException();
    public RenderedMessage Render(MessageContent content, RenderOptions options) => throw new NotSupportedException();
    public string EditableHtml(MessageContent content) => content.Html;
    public string CleanPaste(string clipboardHtml, PasteMode mode) => throw new NotSupportedException();
    public string Sanitise(string fragment) => throw new NotSupportedException();
}

sealed class FakeMailbox : IMailbox
{
    readonly Dictionary<MessageKey, (MessageContent Content, Dictionary<string, byte[]> Files)> messages = [];
    public List<string> Asked { get; } = [];
    /// <summary>Makes ContentAsync answer with the wrong message, as a racing cache might.</summary>
    public MessageKey? Misdirect { get; set; }

    public MessageHeader Add(MessageHeader header, string html, params (AttachmentInfo Info, byte[] Bytes)[] files)
    {
        messages[header.Key] = (new MessageContent
        {
            Key = header.Key, Html = html, Text = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")), Attachments = files.Select(f => f.Info).ToArray()
        }, files.ToDictionary(f => f.Info.Id, f => f.Bytes));
        return header;
    }
    public void Lose(MessageKey key, string attachment) => messages[key].Files.Remove(attachment);
    public Task<MessageContent> ContentAsync(MessageKey key, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Asked.Add("content " + key);
        return Task.FromResult(messages[Misdirect ?? key].Content);
    }
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel)
    {
        Asked.Add("file " + key + "/" + attachmentId);
        return messages[key].Files.TryGetValue(attachmentId, out var bytes) ? Task.FromResult(bytes) : Task.FromException<byte[]>(new MailException(MailError.NotFound, "gone"));
    }

    public IMailProvider Provider => throw new NotSupportedException();
    public IReadOnlyList<Account> Accounts => throw new NotSupportedException();
    public IReadOnlyList<MailFolder> Folders => throw new NotSupportedException();
    public SyncStatus Status => throw new NotSupportedException();
    public event Action<SyncStatus>? StatusChanged { add { } remove { } }
    public event Action<MailboxChange>? Changed { add { } remove { } }
    public Task StartAsync(CancellationToken cancel) => throw new NotSupportedException();
    public Task SyncAsync(CancellationToken cancel) => throw new NotSupportedException();
    public Task<IReadOnlyList<SubjectFolder>> SubjectsAsync(SubjectOrder order, string? account, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MessageList> ListAsync(ListScope scope, BoxFilter filter, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MessageHeader?> HeaderAsync(MessageKey key, CancellationToken cancel) => throw new NotSupportedException();
    public Task<string?> SubjectOfAsync(MessageKey key, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MessageHeader?> SameAsync(string account, string internetId, CancellationToken cancel) => throw new NotSupportedException();
    public Task<IReadOnlyList<MessageHeader?>> QuotedAsync(MessageKey key, IReadOnlyList<QuotedHead> heads, CancellationToken cancel) => throw new NotSupportedException();
    public Task<RuleFind> FitsAsync(MailRule rule, string account, string folder, CancellationToken cancel) => throw new NotSupportedException();
    public Task<SubjectFolder?> SubjectAsync(string id, CancellationToken cancel) => throw new NotSupportedException();
    public Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel) => throw new NotSupportedException();
    public IReadOnlyList<MailAddress> RecentRecipients(string text, int limit) => throw new NotSupportedException();
    public void RememberRecipients(IEnumerable<MailAddress> people) => throw new NotSupportedException();
    public void ForgetRecipient(string address) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => default;
}

/// <summary>
/// A mail service that counts every acceptance as a delivery and never recognises a repeated token by itself,
/// so a second submission of an accepted message shows up as a duplicate.
/// </summary>
sealed class FakeProvider(params Account[] accounts) : IMailProvider
{
    readonly Lock sync = new();
    readonly List<Submission> submitted = [], delivered = [];
    readonly List<string> asked = [], withdrawn = [];
    readonly HashSet<string> rejected = [];
    Connection connection = Connection.Online;

    public ProviderInfo Info { get; set; } = new("fake", "Fake service", false, Capability.All);
    public Connection Connection { get => connection; set { connection = value; ConnectionChanged?.Invoke(value); } }
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed { add { } remove { } }
    public int Listeners => ConnectionChanged?.GetInvocationList().Length ?? 0;

    public Submission[] Submitted { get { lock (sync) return [.. submitted]; } }
    public Submission[] Delivered { get { lock (sync) return [.. delivered]; } }
    public string[] Asked { get { lock (sync) return [.. asked]; } }
    public string[] Withdrawn { get { lock (sync) return [.. withdrawn]; } }

    /// <summary>What happens on the first, second, … submission. Afterwards everything is accepted.</summary>
    public Queue<Func<Submission, CancellationToken, Task<SubmitResult>>> Script { get; } = new();
    public Func<string, SubmissionState?>? Lookup { get; set; }
    public Func<bool>? Withdraw { get; set; }
    public Func<IReadOnlyList<Account>>? List { get; set; }

    public void Deliver(Submission s) { lock (sync) delivered.Add(s); }
    public Task<SubmitResult> Accept(Submission s) { Deliver(s); return Task.FromResult(new SubmitResult(SubmitOutcome.Accepted)); }
    public Task<SubmitResult> Reject(Submission s, string message)
    {
        lock (sync) rejected.Add(s.Token);
        return Task.FromResult(new SubmitResult(SubmitOutcome.Rejected, message));
    }

    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel)
    {
        Func<Submission, CancellationToken, Task<SubmitResult>>? next;
        lock (sync) { submitted.Add(submission); Script.TryDequeue(out next); }
        return next != null ? next(submission, cancel) : Accept(submission);
    }
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel)
    {
        lock (sync)
        {
            asked.Add(token);
            return Task.FromResult(Lookup?.Invoke(token) ?? (withdrawn.Contains(token) ? SubmissionState.NotFound : delivered.Any(d => d.Token == token) ? SubmissionState.Accepted
                : rejected.Contains(token) ? SubmissionState.Rejected : SubmissionState.NotFound));
        }
    }
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel)
    {
        bool ok = Withdraw?.Invoke() ?? true;
        if (ok) lock (sync) { withdrawn.Add(token); delivered.RemoveAll(d => d.Token == token); }
        return Task.FromResult(ok);
    }
    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) => Task.FromResult(List?.Invoke() ?? accounts);
    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => throw new NotSupportedException();
    public IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, CancellationToken cancel) => throw new NotSupportedException();
    public Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel) => throw new NotSupportedException();
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel) => throw new NotSupportedException();
    public Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => throw new NotSupportedException();
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => throw new NotSupportedException();
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => default;
}

static class People
{
    public static readonly MailAddress Mira = new("Mira Saleh", "mira@studio.example"), Alias = new("Mira Saleh", "mira.saleh@studio.example"),
        Desk = new("Reports Desk", "reports@studio.example"), Omar = new("Omar Nasr", "omar@studio.example"), Layla = new("Layla Haddad", "layla@cove.example"),
        Yusuf = new("يوسف منصور", "yusuf@cove.example"), Tariq = new("Tariq Aziz", "tariq@meridian.example");
    public static readonly Account Account = new("studio", "Studio", Mira, [new(Mira, true), new(Alias), new(Desk, SharedMailbox: "reports-desk")]);
    public static readonly DateTimeOffset Start = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    public static async Task<MailException?> Fails(Func<Task> work)
    {
        try { await work(); return null; }
        catch (MailException ex) { return ex; }
    }
    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Addresses(IEnumerable<MailAddress> people) => string.Join(",", people.Select(p => p.Address));

    /// <summary>What a power cut would leave: the files as they are right now, while the originals are still open.</summary>
    public static string Snapshot(string directory, string target)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("-shm")))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(directory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var to = File.Create(copy);
            from.CopyTo(to);
        }
        return target;
    }
}
