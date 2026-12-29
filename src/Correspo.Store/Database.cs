using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;

namespace Correspo;

/// <summary>What tells one kind of file from another: its name, its schema, and how much of this PC it may take.</summary>
internal sealed record DatabaseKind(string File, string[] Steps, int Readers, int CacheKb, ThreadPriority Priority = ThreadPriority.Normal)
{
    public static readonly DatabaseKind Index = new(Database.FileName, Schema.Steps, 4, 32_000);
}

/// <summary>
/// The index file, or another one kept the same way: one writer on its own thread, and a few read-only connections. Reads run in a snapshot and are
/// interrupted inside SQLite when cancelled. The writer is never interrupted, because that would lose its transaction.
/// </summary>
internal sealed class Database : IAsyncDisposable
{
    const int SqliteInterrupt = 9, SqliteCorrupt = 11, SqliteNotADatabase = 26;
    public const string FileName = "index.db";

    readonly string path;
    readonly DatabaseKind kind;
    readonly object gate = new();
    readonly PriorityQueue<Action<Db>, (int Rank, long Order)> queue = new();
    // The one that was used last goes out first. Its pages are still in memory, and the others stay small as long as nobody needs them.
    readonly ConcurrentStack<Db> idle = [];
    readonly SemaphoreSlim readers;
    readonly CancellationTokenSource stopping = new();
    readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long order;
    bool closing;
    volatile bool damaged;

    Database(string directory, DatabaseKind kind) => (path, this.kind, readers) = (Path.Combine(directory, kind.File), kind, new(kind.Readers));

    /// <summary>SQLite has found the file to be corrupt. It's set aside on disposal, so the next start builds a new one.</summary>
    public bool Damaged => damaged;

    public static async Task<Database> OpenAsync(string directory, DatabaseKind? kind = null)
    {
        var database = new Database(directory, kind ?? DatabaseKind.Index);
        new Thread(database.Write) { IsBackground = true, Name = "Correspo index writer", Priority = database.kind.Priority }.Start();
        await database.opened.Task.ConfigureAwait(false);
        return database;
    }

    /// <summary>Runs <paramref name="work"/> in one transaction. <paramref name="committed"/> runs right after the commit, still on the writer
    /// thread, so whatever it publishes appears in commit order. Background work waits behind everything the user asked for.
    /// <paramref name="failed"/> runs after a rollback, to bring whatever is kept in memory back in line with the file.</summary>
    public Task<T> WriteAsync<T>(Func<Db, T> work, CancellationToken cancel, bool background = false, Action<T>? committed = null, Action<Db>? failed = null)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, typeof(Mailbox));
            queue.Enqueue(db =>
            {
                if (cancel.IsCancellationRequested) { done.TrySetCanceled(cancel); return; }
                try
                {
                    T result;
                    db.Run("BEGIN IMMEDIATE");
                    try { result = work(db); db.Run("COMMIT"); }
                    catch (Exception ex)
                    {
                        Inspect(ex);
                        Abandon(db);
                        try { failed?.Invoke(db); } catch (SqliteException again) { Inspect(again); }
                        throw;
                    }
                    committed?.Invoke(result);
                    done.TrySetResult(result);
                }
                catch (Exception ex) { done.TrySetException(ex); }
            }, (background ? 1 : 0, order++));
            Monitor.Pulse(gate);
        }
        return done.Task;
    }

    /// <summary>Gives back the room of what was removed, once that is worth the work. It waits behind everything else, and nothing is written meanwhile.</summary>
    /// <param name="always">Somebody has just cleared something and expects the room.</param>
    public Task<bool> TidyAsync(bool always = false)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closing, typeof(Mailbox));
            queue.Enqueue(db =>
            {
                try
                {
                    long pages = db.Number("PRAGMA page_count"), free = db.Number("PRAGMA freelist_count"), size = db.Number("PRAGMA page_size");
                    bool worth = !closing && (always ? free * size > 1L << 20 : free * size > 16L << 20 && free > pages / 4);
                    if (worth) db.Script("INSERT INTO words(words) VALUES('optimize'); INSERT INTO own(own) VALUES('optimize'); VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
                    done.TrySetResult(worth);
                }
                // Another reader or a full disk. The next time will do.
                catch (SqliteException ex) { Inspect(ex); done.TrySetResult(false); }
            }, (2, order++));
            Monitor.Pulse(gate);
        }
        return done.Task;
    }

    public async Task<T> ReadAsync<T>(Func<Db, CancellationToken, T> work, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(stopping.IsCancellationRequested, typeof(Mailbox));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, stopping.Token);
        try
        {
            await readers.WaitAsync(linked.Token).ConfigureAwait(false);
            try { return await Task.Run(() => Read(work, linked.Token), CancellationToken.None).ConfigureAwait(false); }
            finally { readers.Release(); }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            cancel.ThrowIfCancellationRequested();
            throw new ObjectDisposedException(typeof(Mailbox).FullName);
        }
    }

    T Read<T>(Func<Db, CancellationToken, T> work, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var db = idle.TryPop(out var free) ? free : OpenReader();
        ExceptionDispatchInfo? failure = null;
        T? result = default;
        // Disposing the registration waits for a running callback, so an interrupt can't reach a closed or reused connection.
        using (cancel.UnsafeRegister(static state => SQLitePCL.raw.sqlite3_interrupt(((Db)state!).Connection.Handle!), db))
        {
            try { db.Run("BEGIN"); result = work(db, cancel); db.Run("COMMIT"); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }
        Inspect(failure?.SourceException);
        if (failure == null || Abandon(db)) idle.Push(db); else db.Dispose();
        if (failure?.SourceException is SqliteException { SqliteErrorCode: SqliteInterrupt }) cancel.ThrowIfCancellationRequested();
        failure?.Throw();
        return result!;
    }

    static bool IsDamage(Exception? ex) => ex is SqliteException { SqliteErrorCode: SqliteCorrupt or SqliteNotADatabase };
    void Inspect(Exception? ex) { if (IsDamage(ex)) damaged = true; }

    static bool Abandon(Db db)
    {
        try
        {
            if (SQLitePCL.raw.sqlite3_get_autocommit(db.Connection.Handle!) == 0) db.Run("ROLLBACK");
            return true;
        }
        catch (SqliteException) { return false; }
    }

    void Write()
    {
        Db db;
        try { db = OpenWriter(); }
        catch (Exception ex) { opened.SetException(ex); finished.SetResult(); return; }
        opened.SetResult();
        using (db)
            while (true)
            {
                Action<Db> work;
                lock (gate)
                {
                    while (queue.Count == 0 && !closing) Monitor.Wait(gate);
                    if (queue.Count == 0) break;
                    work = queue.Dequeue();
                }
                work(db);
            }
        finished.SetResult();
    }

    Db OpenWriter()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { if (TryOpen() is { } db) return db; }
        catch (SqliteException ex) when (IsDamage(ex)) { }
        // Damaged, or written by a newer version before a rollback. Mail can be read again from the provider, so start afresh.
        SetAside();
        return TryOpen() ?? throw new InvalidOperationException("A new index has the wrong version");
    }

    /// <summary>Keeps the old file beside the new one.</summary>
    void SetAside()
    {
        foreach (string suffix in (string[])["-wal", "-shm", ""])
            if (File.Exists(path + suffix)) File.Move(path + suffix, Path.ChangeExtension(path, ".old.db") + suffix, overwrite: true);
    }

    Db? TryOpen()
    {
        var db = Connect(SqliteOpenMode.ReadWriteCreate);
        try
        {
            long version = db.Number("PRAGMA user_version");
            if (version > kind.Steps.Length) { db.Dispose(); return null; }
            db.Script("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA trusted_schema=OFF;");
            for (; version < kind.Steps.Length; version++)
                db.Script($"BEGIN IMMEDIATE; {kind.Steps[version]} PRAGMA user_version={version + 1}; COMMIT;");
            OpenReaders(db);
            return db;
        }
        catch
        {
            while (idle.TryPop(out var reader)) reader.Dispose();
            db.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens the readers while the write-ahead log is still empty. Measured on Windows 11 with Defender: when a second handle is opened on a
    /// log that already has content, every later write that extends it takes milliseconds instead of microseconds.
    /// </summary>
    void OpenReaders(Db writer)
    {
        writer.Script("PRAGMA wal_checkpoint(TRUNCATE);");
        for (int i = 0; i < kind.Readers; i++)
        {
            var reader = OpenReader();
            idle.Push(reader);
            reader.Number("SELECT count(*) FROM sqlite_schema");
        }
    }

    Db OpenReader()
    {
        var db = Connect(SqliteOpenMode.ReadOnly);
        db.Script("PRAGMA query_only=1; PRAGMA trusted_schema=OFF;");
        return db;
    }

    Db Connect(SqliteOpenMode mode)
    {
        // Pooling would keep the file open after disposal.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString());
        var db = new Db(connection);
        try
        {
            connection.Open();
            db.Script($"PRAGMA cache_size=-{kind.CacheKb}; PRAGMA temp_store=MEMORY;");
        }
        catch { db.Dispose(); throw; }
        return db;
    }

    /// <summary>Stops reads, finishes every write already accepted, then closes the file.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (gate) { if (closing) return; closing = true; }
        await stopping.CancelAsync().ConfigureAwait(false);
        for (int i = 0; i < kind.Readers; i++) await readers.WaitAsync().ConfigureAwait(false);
        while (idle.TryPop(out var db)) db.Dispose();
        lock (gate) Monitor.Pulse(gate);
        await finished.Task.ConfigureAwait(false);
        if (!damaged) return;
        // Another program may be holding the file. Then the next start finds the damage again.
        try { SetAside(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
