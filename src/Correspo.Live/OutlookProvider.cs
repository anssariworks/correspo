using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Win32;

namespace Correspo.Live;

/// <param name="Message">One sentence for the user, whatever the state is.</param>
public sealed record OutlookAvailability(bool Installed, bool Running, string Message);

/// <summary>
/// The real mailbox, read through the classic Outlook that is already open on this PC. It never starts Outlook and never changes
/// anything: every write in the contract is refused here, and the layer below has no way to express one.
/// </summary>
public sealed class OutlookProvider : IMailProvider, IDirectory
{
    static readonly TimeSpan Interval = TimeSpan.FromSeconds(30), Patience = TimeSpan.FromMinutes(2), ContactsAge = TimeSpan.FromMinutes(5), MarksAge = TimeSpan.FromMinutes(10);

    const int TreeEvery = 10;

    readonly TimeProvider clock;
    readonly Func<object?> attach;
    readonly OutlookThread thread;
    readonly ITimer timer;
    readonly CancellationTokenSource closing = new();
    readonly Lock gate = new();
    readonly Dictionary<string, Finished> finished = [];
    readonly Dictionary<string, int> syncing = [];
    readonly Dictionary<string, (long At, IReadOnlyList<Person> People)> contacts = [];
    OutlookSession? session; // touched on the Outlook thread only
    Connection connection = Connection.Connecting;
    Task events = Task.CompletedTask;
    int polling, polls; // polls is only touched by the poll that holds polling
    bool disposed;
    volatile bool refused; // Outlook or the user said no to a read nobody had asked for by hand

    public OutlookProvider(TimeProvider clock) : this(clock, RunningOutlook.Attach, Interval) { }

    /// <param name="attach">Returns Outlook's application object, or null when it isn't open. Called on the Outlook thread.</param>
    internal OutlookProvider(TimeProvider clock, Func<object?> attach, TimeSpan interval)
    {
        (this.clock, this.attach) = (clock, attach);
        thread = new(clock, Drop);
        timer = clock.CreateTimer(static p => _ = ((OutlookProvider)p!).PollAsync(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(TimeSpan.Zero, interval);
    }

    public ProviderInfo Info { get; } = new("outlook", "Outlook on this PC", true, Capability.Read,
        "Read only. Shows the mail classic Outlook holds on this PC while Outlook is open. Correspo can't send, move, mark or change anything in this mailbox.");
    public Connection Connection { get { lock (gate) return connection; } }
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed;

    public static OutlookAvailability Check()
    {
        bool running = IsRunning(), installed = running || IsInstalled();
        return new(installed, running, running ? "Classic Outlook is open, so Correspo can read your mailbox."
            : installed ? "Open classic Outlook to read your mailbox in Correspo."
            : "Correspo reads your mailbox through classic Outlook, which isn't installed on this PC. The new Outlook app doesn't offer this.");
    }
    internal static bool IsRunning()
    {
        using var self = Process.GetCurrentProcess();
        var found = Process.GetProcessesByName("OUTLOOK");
        try { return found.Any(p => p.SessionId == self.SessionId); }
        finally { foreach (var p in found) p.Dispose(); }
    }
    static bool IsInstalled()
    {
        if (RunningOutlook.ClassId() is not { } id) return false;
        using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id:B}\LocalServer32");
        return key?.GetValue(null) is string { Length: > 0 };
    }

    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) =>
        AskAsync<IReadOnlyList<Account>>(Lane.Normal, (s, _) => s.Mailboxes(true).Select(m => m.Account).ToArray(), cancel);
    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => AskAsync(Lane.Normal, (s, c) => s.Folders(account, c), cancel);

    public async IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, [EnumeratorCancellation] CancellationToken cancel)
    {
        lock (gate) syncing[account] = syncing.GetValueOrDefault(account) + 1;
        try
        {
            await foreach (var page in new MailSync(this, clock, account, cursor).RunAsync(cancel).ConfigureAwait(false)) yield return page;
        }
        finally { lock (gate) if (--syncing[account] == 0) syncing.Remove(account); }
    }

    public Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel) => AskAsync(Lane.Visible, (s, c) => s.Content(key.Account, key.Id, c), cancel);
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel) =>
        AskAsync(Lane.Visible, (s, c) => s.AttachmentBytes(key.Account, key.Id, attachmentId, c), cancel);

    public Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel) => Refuse<IReadOnlyList<ItemResult>>();
    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => Refuse<MailFolder>();
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => Refuse<MailFolder>();
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => Refuse<bool>();
    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel) => Refuse<SubmitResult>();
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => Refuse<SubmissionState>();
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => Refuse<bool>();
    public Task<Person> SaveContactAsync(string account, Person person, CancellationToken cancel, Person? opened = null) => Refuse<Person>();
    public Task DeleteContactAsync(string account, string id, CancellationToken cancel) => Refuse<bool>();
    static Task<T> Refuse<T>() => Task.FromException<T>(new MailException(MailError.ReadOnly, "Correspo only reads this Outlook mailbox. Make this change in Outlook."));

    public async Task<IReadOnlyList<Person>> ContactsAsync(string account, CancellationToken cancel)
    {
        lock (gate) if (contacts.TryGetValue(account, out var kept) && clock.GetElapsedTime(kept.At) < ContactsAge) return kept.People;
        var people = await AskAsync(Lane.Normal, (s, c) => s.Contacts(account, c), cancel).ConfigureAwait(false);
        lock (gate) contacts[account] = (clock.GetTimestamp(), people);
        return people;
    }

    /// <summary>Searches the mailbox's own contacts. People who appear only in the organisation's directory are not included.</summary>
    public async Task<IReadOnlyList<Person>> FindPeopleAsync(string account, string text, int limit, CancellationToken cancel)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || limit <= 0) return [];
        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        const System.Globalization.CompareOptions Loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        return (await ContactsAsync(account, cancel).ConfigureAwait(false)).Where(p => words.All(w =>
            new[] { p.Address.Name, p.Address.Address, p.Company ?? "" }.Any(field => compare.IndexOf(field, w, Loose) >= 0))).Take(limit).ToArray();
    }

    /// <summary>Runs one unit of work on the Outlook thread and turns every failure into a sentence the user can read.</summary>
    internal async Task<T> AskAsync<T>(Lane lane, Func<OutlookSession, CancellationToken, T> work, CancellationToken cancel)
    {
        using var limit = new CancellationTokenSource(Patience, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
        try
        {
            var result = await thread.RunAsync(lane, c => Use(work, c), either.Token).ConfigureAwait(false);
            if (lane == Lane.Visible) refused = false;
            return result;
        }
        catch (MailException e) when (e.Error == MailError.AccessDenied && lane != Lane.Visible) { refused = true; throw; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new MailException(MailError.Timeout, "Outlook is taking too long to answer. Correspo will try again.");
        }
    }

    T Use<T>(Func<OutlookSession, CancellationToken, T> work, CancellationToken cancel)
    {
        for (int attempt = 0; ; attempt++)
            try
            {
                cancel.ThrowIfCancellationRequested();
                if (session == null)
                {
                    if (attach() is not { } application) { Become(Connection.Offline); throw new MailException(MailError.Offline, Check() is { Running: false } c ? c.Message : "Outlook is open but isn't answering yet. Correspo will try again."); }
                    session = new(application, clock);
                }
                var result = work(session, cancel);
                Become(Connection.Online);
                return result;
            }
            catch (Exception e) when (Hr.IsDisconnected(e))
            {
                Drop();
                if (attempt == 0) continue; // Outlook may have been restarted since
                Become(Connection.Offline);
                throw Hr.Explain(e);
            }
            catch (Exception e) when (e is not (OperationCanceledException or MailException)) { throw Hr.Explain(e); }
    }
    void Drop() { var old = session; session = null; old?.Dispose(); }

    internal bool Urgent => thread.Urgent;
    /// <summary>Releases a table on the thread that owns it. The table is looked up there, because a cancelled caller may leave one just opened.</summary>
    internal void LetGo(Func<OutlookTable?> table) => _ = thread.RunAsync(Lane.Normal, _ => { table()?.Dispose(); return true; }, CancellationToken.None)
        .ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    internal void Finish(string account, Finished sync) { refused = false; lock (gate) finished[account] = sync; }
    internal IReadOnlyDictionary<string, FolderMark>? Trusted(string account, string cursor)
    {
        lock (gate) return finished.TryGetValue(account, out var last) && last.Cursor == cursor && clock.GetElapsedTime(last.At) < MarksAge ? last.Marks : null;
    }

    /// <summary>Every half minute: is Outlook there, and does any folder look different from the last finished sync?</summary>
    async Task PollAsync()
    {
        if (Interlocked.Exchange(ref polling, 1) == 1) return;
        try
        {
            bool returned = Connection == Connection.Offline;
            await AskAsync(Lane.Background, (s, _) => { s.Ping(); return true; }, closing.Token).ConfigureAwait(false);
            KeyValuePair<string, Finished>[] known;
            lock (gate) known = finished.Where(f => !syncing.ContainsKey(f.Key)).ToArray();
            if (returned)
            {
                foreach (var account in await AccountsAsync(closing.Token).ConfigureAwait(false)) Raise(() => Changed?.Invoke(account.Id));
                return;
            }
            // Looking again by itself could make Outlook ask the user the same question every half minute.
            if (refused) return;
            foreach (var (account, last) in known)
                if (await DiffersAsync(account, last).ConfigureAwait(false)) Raise(() => Changed?.Invoke(account));
        }
        catch (Exception e) when (e is MailException or OperationCanceledException or ObjectDisposedException) { } // shown through Connection, and tried again next time
        finally { Volatile.Write(ref polling, 0); }
    }

    async Task<bool> DiffersAsync(string account, Finished last)
    {
        // Walking the whole folder tree costs more than looking at the folders already known, so it happens less often.
        if (polls++ % TreeEvery == 0 && !(await AskAsync(Lane.Background, (s, c) => s.Folders(account, c), closing.Token).ConfigureAwait(false)).All(f => last.Marks.ContainsKey(f.Id))) return true;
        foreach (var (folder, mark) in last.Marks)
            if (await AskAsync(Lane.Background, (s, _) => s.Mark(account, folder), closing.Token).ConfigureAwait(false) != mark) return true;
        return false;
    }

    void Become(Connection now)
    {
        lock (gate)
        {
            if (connection == now) return;
            connection = now;
        }
        Raise(() => ConnectionChanged?.Invoke(now));
    }

    /// <summary>Events keep their order and never run on the Outlook thread, so a handler may call straight back.</summary>
    void Raise(Action notify)
    {
        lock (gate) if (!disposed) events = events.ContinueWith(_ => notify(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        await closing.CancelAsync().ConfigureAwait(false);
        await timer.DisposeAsync().ConfigureAwait(false);
        await thread.DisposeAsync().ConfigureAwait(false);
        closing.Dispose();
    }
}
