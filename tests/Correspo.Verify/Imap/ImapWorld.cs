using System.Collections.Concurrent;
using System.Text;
using Correspo.Imap;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>Time that moves only when a check moves it. Timers fire in their order.</summary>
sealed class ImapClock(DateTimeOffset start) : TimeProvider
{
    readonly List<Timer> timers = [];
    DateTimeOffset now = start;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() { lock (timers) return now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;
    public int Waiting { get { lock (timers) return timers.Count(t => t.Due != null); } }
    /// <summary>The PC slept: the time is another one, and no timer fired in between.</summary>
    public void Jump(TimeSpan by) { lock (timers) { now += by; foreach (var t in timers) if (t.Due < now) t.Due = now; } Advance(TimeSpan.Zero); }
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
                if (next != null) next.Due = next.Every > TimeSpan.Zero ? now + next.Every : null;
            }
            if (next == null) return;
            next.Fire();
        }
    }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period) { var t = new Timer(this, callback, state); t.Change(due, period); return t; }
    sealed class Timer(ImapClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due; public TimeSpan Every;
        public void Fire() => callback(state);
        public bool Change(TimeSpan due, TimeSpan period)
        {
            lock (clock.timers) { Every = period; Due = due == Timeout.InfiniteTimeSpan ? null : clock.now + due; if (!clock.timers.Contains(this)) clock.timers.Add(this); }
            return true;
        }
        public void Dispose() { lock (clock.timers) clock.timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}

/// <summary>Keeps the stand-in's account signed in, or refuses to.</summary>
sealed class ImapKeys(MailCredential first) : ICredentials
{
    public MailCredential Now { get; set; } = first;
    public MailCredential? Renewed { get; set; }
    public MailException? Trouble { get; set; }
    public int Renewals;
    public Task<MailCredential> GetAsync(bool renew, CancellationToken cancel)
    {
        if (renew) { Interlocked.Increment(ref Renewals); if (Renewed is { } next) Now = next; }
        return Trouble is { } trouble ? Task.FromException<MailCredential>(trouble) : Task.FromResult(Now);
    }
}

/// <summary>One mailbox on the stand-in, the provider in front of it, and a copy of what an index would hold after every page.</summary>
sealed class ImapWorld : IAsyncDisposable
{
    public static readonly MailAddress Self = new("Mira Chen", "mira@cove.example"), Alias = new("Mira at Reef", "mira@reef.example");
    public static readonly Account Mira = new("mira", "Mira", Self, [new(Self, true), new(Alias)]);
    public static readonly DateTimeOffset Day = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    public StandIn Server { get; }
    public ImapKeys Keys { get; }
    public string Directory { get; }
    public ImapProvider Provider { get; private set; }
    public ConcurrentQueue<Connection> States { get; } = [];
    public int Changes;
    readonly TimeProvider clock;
    readonly ImapSettings settings;

    public Dictionary<string, MessageHeader> Shown { get; } = [];
    public IReadOnlyList<MailFolder> Folders { get; private set; } = [];
    public string? Cursor { get; set; }
    public List<SyncPage> Pages { get; } = [];
    /// <summary>Messages the server still had when a page made them disappear, by subject.</summary>
    public List<string> Flickered { get; } = [];

    public ImapWorld(Suite s, string name, Traits traits, TimeProvider? clock = null, StandIn? server = null, Advice? advice = null, bool files = false)
    {
        Server = server ?? new StandIn(traits);
        Keys = new(traits.Gmail || traits.TokensOnly ? new("mira@cove.example", "fresh", true) : new("mira@cove.example", "correct horse", false));
        Directory = s.Folder("imap-" + name);
        this.clock = clock ?? TimeProvider.System;
        settings = new(new("127.0.0.1", Server.ImapPort, Encryption.None), new("127.0.0.1", Server.SmtpPort, Encryption.None), traits.Gmail) { Advice = advice, FilesSent = files };
        Provider = Open();
    }
    public ImapSettings Settings => settings;
    ImapProvider Open()
    {
        var provider = new ImapProvider(Mira, settings, Keys, Directory, clock);
        provider.ConnectionChanged += States.Enqueue;
        provider.Changed += _ => Interlocked.Increment(ref Changes);
        return provider;
    }
    /// <summary>The app was closed and opened again.</summary>
    public async Task RestartAsync(bool forget = false)
    {
        await Provider.DisposeAsync();
        if (forget) System.IO.Directory.Delete(Directory, true);
        Provider = Open();
    }
    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync(); await Server.DisposeAsync();
        if (Server.Problems.Count > 0) throw new InvalidOperationException("The stand-in failed: " + Server.Problems[0]);
    }

    public Letter Post(string box, string subject, string from = "Lena Ortiz <lena@cove.example>", string to = "Mira Chen <mira@cove.example>", string flags = "", string labels = "", int minute = 0, string body = "Hello.", string extra = "", string? id = null, ulong thread = 0) =>
        Server.Mail.Deliver(box, StandInStore.Mail(from, to, subject, body, id ?? Id(subject), extra, Day.AddMinutes(minute)), Day.AddMinutes(minute), flags, labels, thread);
    public static string Id(string subject) => string.Concat(subject.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant() + "@cove.example";
    public Letter Letter(string subject) => Server.Mail.ByMessageId(Id(subject)) ?? throw new InvalidOperationException("No message " + subject);

    /// <summary>One sync as the index runs it, from the cursor the last page brought.</summary>
    /// <param name="stop">Ends the sync after this many pages, as if the app was closed.</param>
    public async Task SyncAsync(int stop = int.MaxValue)
    {
        Folders = await Provider.FoldersAsync("mira", default);
        HashSet<string>? mentioned = null;
        int count = 0;
        await foreach (var page in Provider.SyncAsync("mira", Cursor, default))
        {
            var before = Subjects();
            if (page.Reset) resetting = [];
            foreach (var h in page.Upserts) { Shown[h.Key.Id] = h; resetting?.Add(h.Key.Id); }
            foreach (string id in page.Removed) Shown.Remove(id);
            (Cursor, mentioned) = (page.Cursor, resetting);
            Pages.Add(page);
            if (!page.More) { if (resetting != null) foreach (string id in Shown.Keys.Except(resetting).ToArray()) Shown.Remove(id); resetting = null; }
            var after = Subjects();
            foreach (var (what, subject) in before) if (!after.ContainsKey(what) && Server.Mail.ByMessageId(Id(subject)) != null) Flickered.Add(subject);
            if (++count >= stop) return;
        }
        if (Pages[^1].More) throw new InvalidOperationException("The last page says there is more");
    }
    HashSet<string>? resetting;
    /// <summary>What is shown, told apart by what never changes. A message that couldn't be read has no subject.</summary>
    Dictionary<(DateTimeOffset, long), string> Subjects() => Shown.Values.GroupBy(h => (h.Received, h.Size)).ToDictionary(g => g.Key, g => g.First().Subject);

    public MessageHeader Header(string subject) => Shown.Values.FirstOrDefault(h => h.Subject == subject) ?? throw new InvalidOperationException("Not shown: " + subject);
    public MessageKey Key(string subject) => Header(subject).Key;
    public string FolderOf(string subject) => Shown.Values.Where(h => h.Subject == subject).Select(h => Folders.FirstOrDefault(f => f.Id == h.FolderId)?.Name ?? "?" + h.FolderId).ToArray() is { Length: > 0 } all ? string.Join("+", all) : "nowhere";
    public MailFolder Folder(FolderKind kind) => Folders.First(f => f.Kind == kind);
    public MailFolder Folder(string name) => Folders.First(f => f.Name == name);

    /// <summary>Compares what is shown with what the server has: every message once, in its folder, with its flags. Empty when they agree.</summary>
    public string Differences()
    {
        lock (Server.Mail.Gate)
        {
            var boxes = Server.Mail.Boxes.Where(b => Server.Traits.Gmail ? b.Use is "\\All" or "\\Trash" or "\\Junk" : b.Holds);
            var there = boxes.SelectMany(b => b.Slots.Select(x => Line(x.Letter.Mime.Subject ?? "", Server.Traits.Gmail ? b.Use is "\\All" ? "" : b.Use : b.Name, !x.Letter.Flags.Contains("\\Seen"), x.Letter.Flags.Contains("\\Flagged")))).Order().ToArray();
            var here = Shown.Values.Select(h => Line(h.Subject, Server.Traits.Gmail ? h.FolderId is "\\Trash" or "\\Junk" ? h.FolderId : "" : Folders.FirstOrDefault(f => f.Id == h.FolderId) is { } f ? f.Kind == FolderKind.Inbox ? "INBOX" : Path(f) : "?", h.Unread, h.Flag.State == FlagState.Flagged)).Order().ToArray();
            var missing = there.ToList(); foreach (var h in here) missing.Remove(h);
            var extra = here.ToList(); foreach (var t in there) extra.Remove(t);
            return missing.Count + extra.Count == 0 ? "" : $"missing {missing.Count}: {string.Join("; ", missing.Take(4))} / too many {extra.Count}: {string.Join("; ", extra.Take(4))}";
        }
        static string Line(string subject, string box, bool unread, bool flagged) => $"{subject}@{box}{(unread ? " unread" : "")}{(flagged ? " flagged" : "")}";
    }
    string Path(MailFolder f) => f.ParentId is { } p && Folders.FirstOrDefault(o => o.Id == p) is { } above ? Path(above) + "/" + f.Name : f.Name;

    public async Task<ItemResult> DoAsync(MailChange change)
    {
        var results = await Provider.ApplyAsync(change, default);
        return results.FirstOrDefault(r => !r.Ok) ?? results[0];
    }
    public Task<ItemResult> MoveAsync(string subject, MailFolder to) => DoAsync(new MailChange.Move([Key(subject)], to.Id));

    public static Submission Draft(string token, string[] to, string[]? bcc = null, MailAddress? from = null, string body = "Hello.", string extra = "", string[]? cc = null)
    {
        static MailAddress[] People(string[]? all) => [.. (all ?? []).Select(a => new MailAddress("", a))];
        var sender = from ?? Self;
        string id = $"{token}@{sender.Domain}";
        var mime = Encoding.UTF8.GetBytes($"From: {sender}\r\nTo: {string.Join(", ", to)}\r\n{(cc is { Length: > 0 } ? $"Cc: {string.Join(", ", cc)}\r\n" : "")}Subject: Sent {token}\r\nDate: Mon, 02 Mar 2026 09:00:00 +0000\r\nMessage-ID: <{id}>\r\n{extra}MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}\r\n");
        return new("mira", token, sender, People(to), People(cc), People(bcc), mime, $"<{id}>");
    }
}

static class ImapChecks
{
    /// <summary>Waits for something that has to be asked for. Blocking for the answer could stop the very thread that gives it.</summary>
    public static async Task UntilAsync(Func<Task<bool>> done, string what, double seconds = 20)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !await done(); await Task.Delay(15)) if (clock.Elapsed.TotalSeconds > seconds * Suite.Patience) throw new TimeoutException("Timed out waiting for " + what);
    }
    /// <summary>What a call failed with, as "Error: sentence", or null when it worked.</summary>
    public static async Task<MailException?> Trouble(Func<Task> work) { try { await work(); return null; } catch (MailException ex) { return ex; } }
}
