using Microsoft.Data.Sqlite;

namespace Correspo.Outgoing;

/// <summary>One SQLite file used by one caller at a time, off the caller's thread. Each call is a transaction that is on disk when it returns.</summary>
sealed class Database(string directory, string file, string schema) : IDisposable
{
    readonly SemaphoreSlim gate = new(1, 1);
    SqliteConnection? connection;
    bool closed;

    /// <summary>Cancellation applies while waiting for a turn. Work that has started always finishes, so a caller never has to guess.</summary>
    public async Task<T> RunAsync<T>(Func<Session, T> work, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(closed, this);
            return await Task.Run(() => Execute(work), CancellationToken.None).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public Task RunAsync(Action<Session> work, CancellationToken cancel) => RunAsync(s => { work(s); return true; }, cancel);

    T Execute<T>(Func<Session, T> work)
    {
        try
        {
            connection ??= Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            T result = work(new Session(connection, transaction));
            transaction.Commit();
            return result;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // The next call starts from a fresh connection and whatever was last committed.
            connection?.Dispose();
            connection = null;
            throw ex switch
            {
                SqliteException { SqliteErrorCode: 13 } => new MailException(MailError.TooLarge, "There isn't enough disk space to save this.", ex),
                SqliteException { SqliteErrorCode: 5 or 6 } => new MailException(MailError.Timeout, "Another copy of Correspo is using these drafts. Close it and try again.", ex),
                SqliteException { SqliteErrorCode: 11 or 26 } => new MailException(MailError.Invalid, "The local store of outgoing mail is damaged and can't be read.", ex),
                _ => new MailException(MailError.AccessDenied, "The local store of outgoing mail can't be opened or written.", ex)
            };
        }
    }

    SqliteConnection Open()
    {
        Directory.CreateDirectory(directory);
        var opened = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, file), Pooling = false, DefaultTimeout = 10
        }.ToString());
        try
        {
            opened.Open();
            using var command = opened.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF;" + schema;
            command.ExecuteNonQuery();
            return opened;
        }
        catch { opened.Dispose(); throw; }
    }

    public void Dispose()
    {
        gate.Wait();
        try
        {
            closed = true;
            connection?.Dispose();
            connection = null;
        }
        finally { gate.Release(); }
    }
}

readonly struct Session(SqliteConnection connection, SqliteTransaction transaction)
{
    SqliteCommand Command(string sql, (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public int Execute(string sql, params (string, object?)[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery();
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] values)
    {
        using var command = Command(sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    public bool Any(string sql, params (string, object?)[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteScalar() != null;
    }
}
