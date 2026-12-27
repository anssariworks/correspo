using Microsoft.Data.Sqlite;

namespace Correspo.Controlled;

/// <summary>One stored item as it really is: the exact bytes this mailbox received, and the envelope address they were delivered to.</summary>
/// <param name="Recipient">For a Sent Items copy, the address the message was sent from.</param>
public sealed record StoredItem(MessageKey Key, MailFolder Folder, byte[] Mime, bool Unread, DateTimeOffset Received, string Recipient);

/// <summary>
/// A complete fictional mail service in one folder on this computer. It has no networking code and accepts only reserved addresses,
/// so nothing that happens here can reach a real person. Safe to use from any thread.
/// </summary>
public sealed class ControlledService : IDisposable
{
    static readonly TimeSpan Pulse = TimeSpan.FromSeconds(5);

    readonly Database database;
    readonly TimeProvider clock;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource closing = new();
    readonly Lock sync = new();
    readonly List<Session> sessions = [];
    readonly Dictionary<(string Item, Aspect Aspect), (Session Session, long Change)> edits = [];
    DateTimeOffset advanced;
    volatile bool closed;

    ControlledService(string directory, TimeProvider clock)
    {
        this.clock = clock;
        database = new(directory);
        advanced = clock.GetUtcNow();
        try { Id = "practice-" + database.Transact(false, Now, w => w.Meta("epoch")![..8], default).Result; }
        catch { database.Dispose(); throw; }
        Faults.ConnectionMayHaveChanged += TellConnection;
        // With a clock of its own, whoever holds the clock decides when things fall due.
        if (ReferenceEquals(clock, TimeProvider.System)) _ = PulseAsync();
    }

    /// <summary>Opens the service in this folder, creating an empty one if there's none.</summary>
    public static ControlledService Open(string directory, TimeProvider clock) => new(directory, clock);

    public FaultPlan Faults { get; } = new();
    internal string Id { get; }
    internal DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>Every mailbox in the world, the practice owner's first.</summary>
    public IReadOnlyList<string> AccountIds => Read(Mailboxes.All);

    /// <summary>Everything a mailbox holds, oldest first. This is the evidence view: faults don't affect it.</summary>
    public IReadOnlyList<StoredItem> Inspect(string account) => Read(w => Items.Evidence(w, Known(w, account)));

    /// <summary>Opens a client session for these mailboxes, by address or alias. Without any, opens the practice owner's own.</summary>
    /// <returns>A session that also implements the directory, recall, automatic reply, rule and calendar interfaces.</returns>
    public IMailProvider Connect(params string[] accounts)
    {
        string[] ids = Read(w => (accounts.Length > 0 ? accounts : w.Meta("owner")?.Split(' ') ?? throw new MailException(MailError.NotFound, "Name the mailboxes to connect to."))
            .Select(a => Known(w, a)).Distinct().ToArray());
        var session = new Session(this, ids);
        lock (sync) sessions.Add(session);
        return session;
    }

    static string Known(Work w, string account) => Mailboxes.Find(w, account) ?? throw new MailException(MailError.NotFound, "There's no such mailbox in the practice world.");

    /// <summary>Processes everything that's due: deferred mail, recalls, automatic reply schedules, reminders and old sync history.</summary>
    public Task AdvanceAsync() => WriteAsync(w =>
    {
        Delivery.ReleaseDue(w);
        Recalls.Process(w, Faults.IsDenied);
        AutomaticAnswers.EndDue(w);
        foreach (var key in w.Rows("SELECT mailbox, id FROM item WHERE remind_at<=$1", r => new MessageKey(r.GetString(0), r.GetString(1)), w.Now))
            Items.Set(w, key, "remind_at", null);
        string[] watched;
        lock (sync) watched = [.. sessions.SelectMany(s => s.Accounts).Distinct()];
        w.Touched.UnionWith(watched.Where(a => Calendars.ReminderDue(w, a, advanced, w.Now)));
        Sync.Prune(w);
        advanced = w.Now;
        return 0;
    }, null, default);

    async Task PulseAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(Pulse);
            while (await timer.WaitForNextTickAsync(closing.Token).ConfigureAwait(false))
                try { await AdvanceAsync().ConfigureAwait(false); }
                catch (Exception ex) when (ex is MailException or SqliteException) { /* The store is busy or the disk is full. Nothing was half done, and the next pulse tries again. */ }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { /* closing */ }
    }

    // One caller at a time reaches the database, always on a pool thread.

    internal Task<T> ReadAsync<T>(Func<Work, T> body, CancellationToken cancel) => RunAsync(false, body, null, cancel);
    internal Task<T> WriteAsync<T>(Func<Work, T> body, Session? author, CancellationToken cancel) => RunAsync(true, body, author, cancel);

    async Task<T> RunAsync<T>(bool write, Func<Work, T> body, Session? author, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        HashSet<string> touched;
        T result;
        try
        {
            (result, touched) = await Task.Run(() =>
            {
                ObjectDisposedException.ThrowIf(closed, this);
                return Execute(write, body, author, cancel);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { gate.Release(); }
        Tell(touched);
        return result;
    }

    T Read<T>(Func<Work, T> body)
    {
        gate.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(closed, this);
            return Execute(false, body, null, default).Result;
        }
        finally { gate.Release(); }
    }

    (T Result, HashSet<string> Touched) Execute<T>(bool write, Func<Work, T> body, Session? author, CancellationToken cancel)
    {
        try
        {
            var (result, work) = database.Transact(write, Now, body, cancel);
            if (author != null) foreach (var (item, aspect, change) in work.Edits) edits[(item, aspect)] = (author, change);
            return (result, work.Touched);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) { throw new MailException(MailError.Timeout, "The practice mailbox is busy in another window.", ex); }
    }

    /// <summary>True when somebody else changed this part of the item after the session last synchronised. Call within a unit of work.</summary>
    internal bool Overtaken(Session session, MessageKey key, Aspect aspect) =>
        session.Seen(key.Account) is { } seen && edits.TryGetValue((key.Id, aspect), out var last) && last.Session != session && last.Change > seen;

    void Tell(HashSet<string> touched)
    {
        if (touched.Count == 0) return;
        Session[] all;
        lock (sync) all = [.. sessions];
        foreach (var session in all) foreach (var account in session.Accounts.Where(touched.Contains)) session.RaiseChanged(account);
    }

    void TellConnection()
    {
        Session[] all;
        lock (sync) all = [.. sessions];
        foreach (var session in all) session.CheckConnection();
    }

    internal void Leave(Session session) { lock (sync) sessions.Remove(session); }

    public void Dispose()
    {
        if (closed) return;
        closing.Cancel();
        gate.Wait(); // Lets the unit of work in progress finish. It never waits for anything outside the database.
        try
        {
            if (closed) return;
            closed = true;
            database.Dispose();
        }
        finally { gate.Release(); }
        Faults.ConnectionMayHaveChanged -= TellConnection;
    }
}
