namespace Correspo;

/// <summary>Everything the interface can read without asking the database, taken in the transaction that changed it.</summary>
internal sealed record Snapshot(IReadOnlyList<Account> Accounts, IReadOnlyList<MailFolder> Folders, bool Complete, DateTimeOffset? LastSync, Tally Tally)
{
    public static readonly Snapshot Empty = new([], [], false, null, default);

    public static Snapshot Take(Db db)
    {
        var accounts = db.All("SELECT json, complete, synced FROM account ORDER BY position", r =>
            (Account: Headers.Parse<Account>(r.GetString(0)), Complete: r.GetInt64(1) == 1, Synced: r.IsDBNull(2) ? (DateTimeOffset?)null : new(r.GetInt64(2), TimeSpan.Zero)));
        var folders = db.All("""
            SELECT a.name, f.name, f.parent, f.title, f.kind, f.total + coalesce(n.total, 0) - f.base_total, f.unread + coalesce(n.unread, 0) - f.base_unread
            FROM folder f JOIN account a ON a.id = f.account
            LEFT JOIN (SELECT folder, count(*) AS total, sum(unread) AS unread FROM message WHERE gone=0 GROUP BY folder) n ON n.folder = f.id
            WHERE f.position >= 0 ORDER BY a.position, f.position
            """, r => new MailFolder(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), (FolderKind)r.GetInt32(4), Math.Max(0, r.GetInt32(5)), Math.Max(0, r.GetInt32(6))));
        // Only as fresh as the account that was synced longest ago.
        bool all = accounts.Count > 0 && accounts.All(a => a.Synced != null);
        return new(accounts.ConvertAll(a => a.Account), folders, accounts.Count > 0 && accounts.All(a => a.Complete), all ? accounts.Min(a => a.Synced) : null, IndexWriter.Count(db));
    }
}

public sealed partial class Mailbox
{
    sealed record Progress(bool Busy, int Done, int Total, string? Problem);

    readonly Worker accountWorker, bodyWorker, keeper;
    DateTimeOffset opened;
    readonly Dictionary<string, (Worker Worker, CancellationTokenSource Stop)> workers = new(StringComparer.Ordinal);
    readonly List<Task> loops = [];
    readonly Dictionary<string, Progress> progress = new(StringComparer.Ordinal);
    volatile Snapshot snapshot = Snapshot.Empty;
    volatile SyncStatus status;
    // Kept here because asking the provider while holding a lock could deadlock with one that raises its event inside its own.
    volatile Connection connection;
    /// <summary>Set while the mail service refuses to hand over message text. Only the user can start the reading again then.</summary>
    volatile string? refusal;

    public async Task SyncAsync(CancellationToken cancel)
    {
        _ = Store;
        refusal = null;
        await accountWorker.Request().WaitAsync(cancel).ConfigureAwait(false);
        Task[] runs;
        lock (workers) runs = [.. workers.Values.Select(w => w.Worker.Request())];
        await Task.WhenAll(runs).WaitAsync(cancel).ConfigureAwait(false);
    }

    void OnProviderChanged(string account)
    {
        lock (workers) if (workers.TryGetValue(account, out var known)) { known.Worker.Notify(); return; }
        accountWorker.Notify();
    }

    void OnConnectionChanged(Connection value)
    {
        connection = value;
        Report();
        if (value != Connection.Online) return;
        accountWorker.Request();
        lock (workers) foreach (var (worker, _) in workers.Values) worker.Request();
        bodyWorker.Request();
    }

    void Run(Worker worker, CancellationToken stop)
    {
        lock (workers) loops.Add(Task.Run(() => worker.LoopAsync(stop), CancellationToken.None));
    }

    /// <summary>One sync loop for each account, so a slow or refused account doesn't hold up the others.</summary>
    void Watch(IReadOnlyList<Account> accounts)
    {
        lock (workers)
        {
            foreach (string gone in workers.Keys.Except(accounts.Select(a => a.Id)).ToArray())
            {
                workers.Remove(gone, out var old);
                old.Stop.Cancel();
                lock (progress) progress.Remove(gone);
            }
            foreach (string id in accounts.Select(a => a.Id).Where(id => !workers.ContainsKey(id)))
            {
                var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var ended = stop.Token;
                var worker = new Worker(token => SyncAccountAsync(id, token), clock, problem => Report(id, problem, ended));
                workers[id] = (worker, stop);
                Run(worker, ended);
                worker.Request();
            }
        }
        Report();
    }

    async Task<TimeSpan?> SyncAccountsAsync(CancellationToken cancel)
    {
        var accounts = await Provider.AccountsAsync(cancel).ConfigureAwait(false);
        // A profile that is still loading can look empty for a moment. That is no reason to throw the index away.
        if (accounts.Count == 0 && Accounts.Count > 0) throw new MailException(MailError.Offline, "The mail service didn't list any accounts.");
        await MutateAsync((db, delta) => { index.SaveAccounts(db, delta, accounts); return true; }, cancel).ConfigureAwait(false);
        Watch(accounts);
        return null;
    }

    async Task<TimeSpan?> SyncAccountAsync(string account, CancellationToken cancel)
    {
        Advance(account, new(true, 0, 0, null), cancel);
        await SaveFoldersAsync(account, cancel).ConfigureAwait(false);
        string? cursor = await Store.ReadAsync((db, _) => index.Cursor(db, account), cancel).ConfigureAwait(false), from;
        bool more, resetting = false;
        do
        {
            (from, more) = (cursor, false);
            await foreach (var page in Provider.SyncAsync(account, cursor, cancel).WithCancellation(cancel).ConfigureAwait(false))
            {
                // A complete pass may mark every page as a reset. Only the first one starts it.
                bool fresh = page.Reset && !resetting;
                resetting = page.Reset;
                await MutateAsync((db, delta) => { index.Apply(db, delta, account, page, fresh); return true; }, cancel).ConfigureAwait(false);
                (cursor, more) = (page.Cursor, page.More);
                Advance(account, new(true, page.Done, page.Total, null), cancel);
            }
        }
        while (more && cursor != from);
        if (more) throw new MailException(MailError.Invalid, "The mail service stopped before the end of the mailbox.");
        bool unlisted = await MutateAsync((db, delta) => index.Finish(db, delta, account, clock.GetUtcNow()), cancel).ConfigureAwait(false);
        if (unlisted) await SaveFoldersAsync(account, cancel).ConfigureAwait(false);
        return null;
    }

    async Task SaveFoldersAsync(string account, CancellationToken cancel)
    {
        var folders = await Provider.FoldersAsync(account, cancel).ConfigureAwait(false);
        await MutateAsync((db, delta) => { index.SaveFolders(db, delta, account, folders); return true; }, cancel).ConfigureAwait(false);
    }

    /// <summary>One transaction, then the snapshot, the cache and the event that go with it, in commit order.</summary>
    async Task<T> MutateAsync<T>(Func<Db, Delta, T> work, CancellationToken cancel, bool now = false, bool background = false, long starting = 0)
    {
        var (result, _, _) = await Store.WriteAsync(db =>
        {
            var delta = new Delta();
            T value = work(db, delta);
            index.Settle(db, delta);
            return (value, delta, Snapshot.Take(db));
        }, cancel, background, Publish, db => index.Restore(db, starting)).ConfigureAwait(false);
        return result;

        void Publish((T, Delta Delta, Snapshot Snapshot) done)
        {
            var (_, delta, next) = done;
            var before = snapshot;
            if (!before.Folders.SequenceEqual(next.Folders)) delta.Aspects |= MailboxAspect.Folders;
            snapshot = next;
            cache.Invalidate(delta.Stale);
            if (delta.Aspects != MailboxAspect.None) events.Raise(delta.ToChange(), now);
            Report();
            if (next.Tally.Waiting > next.Tally.Unreadable && next.Tally != before.Tally) bodyWorker.Notify();
        }
    }

    // Status

    /// <param name="ended">Set before a removed account's progress is dropped, so a late report can't bring it back.</param>
    void Advance(string account, Progress value, CancellationToken ended)
    {
        lock (progress)
        {
            if (ended.IsCancellationRequested) return;
            progress[account] = value;
        }
        Report();
    }

    void Report(string account, Exception? problem, CancellationToken ended)
    {
        string? text = problem switch
        {
            null => null,
            MailException known => known.Message,
            Microsoft.Data.Sqlite.SqliteException => "The local index couldn't be updated.",
            _ => "The mail service returned something unexpected.",
        };
        Advance(account, new(false, 0, 0, text), ended);
        // A sync that worked proves the connection, so bodies needn't wait for their own retry.
        if (problem == null && refusal == null && snapshot.Tally.Waiting > 0) bodyWorker.Request();
    }

    void Report()
    {
        lock (progress)
        {
            var now = snapshot;
            var busy = progress.Values.Where(p => p.Busy).ToArray();
            var trouble = progress.Where(p => p.Value.Problem != null).OrderBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
            string? name = now.Accounts.Count > 1 ? now.Accounts.FirstOrDefault(a => a.Id == trouble.Key)?.Name : null;
            // A body that can't be read is tried again later. Waiting for it would never end, so the index counts as complete, and searches name it.
            // While nothing is syncing, the numbers show how much of the mail can be searched.
            var (done, total) = busy.Length > 0 ? (busy.Sum(p => p.Done), busy.Sum(p => p.Total)) : (now.Tally.Messages - now.Tally.Waiting, now.Tally.Messages);
            var next = new SyncStatus(connection, busy.Length > 0, done, total, now.Complete && now.Tally.Waiting <= now.Tally.Unreadable, now.LastSync,
                name == null ? trouble.Value?.Problem ?? refusal : $"{name}: {trouble.Value.Problem}");
            if (next == status) return;
            status = next;
            events.Raise(next);
        }
    }
}
