using System.Globalization;

namespace Correspo;

/// <summary>
/// The local index of one provider: lists, subject folders, search and optimistic changes. The caller keeps ownership of
/// the provider and the draft store, and disposes them after the mailbox.
/// </summary>
public sealed partial class Mailbox : IMailbox
{
    readonly IMessageFormats formats;
    readonly IDraftStore? draftStore;
    readonly string directory;
    readonly TimeProvider clock;
    readonly Headers headers = new();
    readonly IndexWriter index;
    readonly Recipients recipients;
    readonly Events events;
    readonly KeptFiles files;
    readonly CancellationTokenSource lifetime = new();
    Database? store;
    LocalDrafts? drafts;
    int started, disposed;

    /// <param name="directory">Holds the index of this provider and nothing else.</param>
    public Mailbox(IMailProvider provider, IMessageFormats formats, IDraftStore? drafts, string directory, TimeProvider clock)
    {
        (Provider, this.formats, draftStore, this.directory, this.clock) = (provider, formats, drafts, directory, clock);
        index = new(headers); files = new(Path.Combine(directory, "files"));
        recipients = new(clock);
        events = new(change => Changed?.Invoke(change), status => StatusChanged?.Invoke(status));
        accountWorker = new(SyncAccountsAsync, clock, problem => Report("", problem, lifetime.Token));
        bodyWorker = new(IndexBodiesAsync, clock, problem => { refusal = problem is MailException { Error: MailError.AccessDenied } denied ? denied.Message : null; Report(); });
        // Nothing that anybody asked for, so it isn't worth a word when it fails.
        keeper = new(KeepMoreAsync, clock, _ => { });
        connection = provider.Connection;
        status = new(connection, false, 0, 0, false, null, null);
    }

    public IMailProvider Provider { get; }
    public IReadOnlyList<Account> Accounts => snapshot.Accounts;
    public IReadOnlyList<MailFolder> Folders => snapshot.Folders;
    public SyncStatus Status => status;
    public event Action<SyncStatus>? StatusChanged;
    public event Action<MailboxChange>? Changed;

    internal Database Store
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            return store ?? throw new InvalidOperationException("Start the mailbox first");
        }
    }

    public async Task StartAsync(CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        cancel.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("The mailbox has already started");
        try { await OpenIndexAsync().ConfigureAwait(false); }
        catch (Microsoft.Data.Sqlite.SqliteException) when (store is { Damaged: true })
        {
            // Disposing sets the damaged file aside, and the provider still has all the mail.
            await store.DisposeAsync().ConfigureAwait(false);
            await OpenIndexAsync().ConfigureAwait(false);
        }
        drafts = new(draftStore, formats, change => events.Raise(change));
        events.Start();
        Provider.Changed += OnProviderChanged;
        Provider.ConnectionChanged += OnConnectionChanged;
        connection = Provider.Connection;
        Run(accountWorker, lifetime.Token);
        Run(bodyWorker, lifetime.Token);
        opened = clock.GetUtcNow();
        Run(keeper, lifetime.Token);
        Watch(Accounts);
        _ = accountWorker.Request();
        _ = bodyWorker.Request();
    }

    /// <summary>Takes the mail of accounts that were removed out of an index nobody has open.</summary>
    public static async Task KeepOnlyAsync(string directory, IReadOnlyList<Account> accounts)
    {
        if (!Directory.Exists(directory)) return;
        KeptFiles.KeepOnly(Path.Combine(directory, "files"), accounts.Select(a => a.Id));
        var index = new IndexWriter(new Headers());
        await using var store = await Database.OpenAsync(directory).ConfigureAwait(false);
        await store.WriteAsync(db =>
        {
            var delta = new Delta(); index.Recover(db, delta);
            // An account that was never synced here has nothing to be kept, and is added when the mailbox opens.
            var known = db.All("SELECT name FROM account ORDER BY position", r => r.GetString(0)).ToHashSet();
            index.SaveAccounts(db, delta, [.. accounts.Where(a => known.Contains(a.Id))]); index.Settle(db, delta); return true;
        }, CancellationToken.None).ConfigureAwait(false);
    }

    async Task OpenIndexAsync()
    {
        store = await Database.OpenAsync(directory).ConfigureAwait(false);
        if (disposed != 0)
        {
            // Closed while the file was being opened. Disposal may have come too early to see it.
            await store.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(typeof(Mailbox).FullName);
        }
        await MutateAsync((db, delta) => { index.Recover(db, delta); recipients.Load(db); return true; }, CancellationToken.None).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<SubjectFolder>> SubjectsAsync(SubjectOrder order, string? account, CancellationToken cancel) =>
        AskAsync((reader, db, local, _) => reader.Subjects(db, order, local, account), cancel);

    public Task<MessageList> ListAsync(ListScope scope, BoxFilter filter, CancellationToken cancel) =>
        AskAsync((reader, db, local, token) => reader.List(db, scope, filter, local, token), cancel);

    public Task<SubjectFolder?> SubjectAsync(string id, CancellationToken cancel) =>
        AskAsync((reader, db, local, _) => reader.Subject(db, id, local), cancel);

    public Task<string?> SubjectOfAsync(MessageKey key, CancellationToken cancel) =>
        AskAsync((reader, db, local, _) => reader.SubjectOf(db, key, local), cancel);

    public Task<IReadOnlyList<MessageHeader?>> QuotedAsync(MessageKey key, IReadOnlyList<QuotedHead> heads, CancellationToken cancel) =>
        AskAsync((_, db, _, _) => Quoted.Find(db, headers, key, heads), cancel);

    public Task<bool> WrittenToAsync(string address, CancellationToken cancel)
    {
        var written = recipients.Everyone(); return AskAsync((_, db, _, _) => Familiar.WrittenTo(db, headers, written, address), cancel);
    }
    public Task<Unfamiliar?> UnfamiliarAsync(MessageHeader message, CancellationToken cancel)
    {
        var written = recipients.Everyone(); var accounts = Accounts; return AskAsync((_, db, _, _) => Familiar.Look(db, headers, written, accounts, message), cancel);
    }
    public Task<MessageHeader?> SameAsync(string account, string internetId, CancellationToken cancel) =>
        AskAsync((_, db, _, _) => Quoted.Same(db, headers, account, internetId), cancel);

    public Task<MessageHeader?> HeaderAsync(MessageKey key, CancellationToken cancel) =>
        AskAsync((reader, db, local, _) => key.IsLocalDraft
            ? local.Items.Where(d => d.Draft.Id == key.DraftId).Select(d => DraftSet.Header(d.Draft, d.Text, "")).FirstOrDefault()
            : reader.Header(db, key), cancel);

    async Task<T> AskAsync<T>(Func<IndexReader, Db, DraftSet, CancellationToken, T> question, CancellationToken cancel)
    {
        var database = Store;
        var reader = new IndexReader(headers, new(clock.GetUtcNow(), clock.LocalTimeZone, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, DateWords.MonthFirst(CultureInfo.CurrentCulture)), formats.Unquoted);
        var local = await drafts!.CurrentAsync(cancel).ConfigureAwait(false);
        return await database.ReadAsync((db, token) => question(reader, db, local, token), cancel).ConfigureAwait(false);
    }

    public IReadOnlyList<MailAddress> RecentRecipients(string text, int limit) => recipients.Find(text, limit);
    public void RememberRecipients(IEnumerable<MailAddress> people) => Save(recipients.Remember, people);
    public void ForgetRecipient(string address) => Save(recipients.Forget, address);

    void Save<T>(Func<T, Action<Db>> update, T value)
    {
        var database = Store;
        // Both steps under one lock, so what is stored can't end up in another order than what is remembered.
        lock (recipients)
        {
            var write = update(value);
            _ = database.WriteAsync(db => { write(db); return true; }, CancellationToken.None, background: true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Provider.Changed -= OnProviderChanged;
        Provider.ConnectionChanged -= OnConnectionChanged;
        await lifetime.CancelAsync().ConfigureAwait(false);
        Task[] running;
        lock (workers) running = [.. loops];
        // A provider that ignores cancellation must not keep the application from closing.
        try { await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
        lock (workers) foreach (var (_, stop) in workers.Values) stop.Dispose();
        drafts?.Dispose();
        if (store != null) await store.DisposeAsync().ConfigureAwait(false);
        await events.DisposeAsync().ConfigureAwait(false);
    }
}
