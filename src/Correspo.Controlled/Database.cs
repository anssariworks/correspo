using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Correspo.Controlled;

/// <summary>The service's file on disk. One connection, used by one caller at a time under the service's gate.</summary>
sealed class Database : IDisposable
{
    const string Schema = """
        CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS mailbox(id TEXT PRIMARY KEY, position INTEGER NOT NULL, name TEXT NOT NULL, shared INTEGER NOT NULL,
            service_signature INTEGER NOT NULL, person TEXT NOT NULL, replies TEXT, period INTEGER NOT NULL DEFAULT 0) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS address(address TEXT PRIMARY KEY, mailbox TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS delegate(mailbox TEXT, person TEXT, on_behalf INTEGER NOT NULL, PRIMARY KEY(mailbox, person)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS list(address TEXT PRIMARY KEY, name TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS list_member(list TEXT, position INTEGER, name TEXT NOT NULL, address TEXT NOT NULL, PRIMARY KEY(list, position)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS folder(id TEXT PRIMARY KEY, mailbox TEXT NOT NULL, parent TEXT, name TEXT NOT NULL, kind INTEGER NOT NULL, position INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS folder_mailbox ON folder(mailbox, position);
        CREATE TABLE IF NOT EXISTS item(seq INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, mailbox TEXT NOT NULL, folder TEXT NOT NULL,
            received INTEGER NOT NULL, unread INTEGER NOT NULL, flag INTEGER NOT NULL DEFAULT 0, due TEXT, reminder TEXT, remind_at INTEGER,
            categories TEXT, replied INTEGER NOT NULL DEFAULT 0, forwarded INTEGER NOT NULL DEFAULT 0, receipt TEXT,
            envelope TEXT NOT NULL, internet_id TEXT NOT NULL, conversation TEXT NOT NULL, head TEXT NOT NULL, change INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS item_change ON item(mailbox, change);
        CREATE INDEX IF NOT EXISTS item_received ON item(mailbox, received, seq);
        CREATE INDEX IF NOT EXISTS item_internet ON item(mailbox, internet_id);
        CREATE INDEX IF NOT EXISTS item_folder ON item(folder, unread);
        CREATE INDEX IF NOT EXISTS item_remind ON item(remind_at) WHERE remind_at IS NOT NULL;
        CREATE TABLE IF NOT EXISTS mime(seq INTEGER PRIMARY KEY, bytes BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS gone(change INTEGER PRIMARY KEY, mailbox TEXT NOT NULL, id TEXT NOT NULL, at INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS gone_mailbox ON gone(mailbox, change);
        CREATE TABLE IF NOT EXISTS submission(account TEXT, token TEXT, state INTEGER NOT NULL, item TEXT, due INTEGER, envelope TEXT, PRIMARY KEY(account, token)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS submission_due ON submission(due) WHERE due IS NOT NULL;
        CREATE TABLE IF NOT EXISTS delivered(item TEXT, name TEXT NOT NULL, address TEXT NOT NULL, mailbox TEXT, PRIMARY KEY(item, address)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS contact(id TEXT PRIMARY KEY, mailbox TEXT NOT NULL, person TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS rule(id TEXT PRIMARY KEY, mailbox TEXT NOT NULL, position INTEGER NOT NULL, body TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS answered(mailbox TEXT, sender TEXT, period INTEGER, PRIMARY KEY(mailbox, sender, period)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS recall(item TEXT PRIMARY KEY, mailbox TEXT NOT NULL, delete_read INTEGER NOT NULL, finished INTEGER NOT NULL, original TEXT NOT NULL, status TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS event(mailbox TEXT, uid TEXT, id TEXT NOT NULL, series TEXT NOT NULL, PRIMARY KEY(mailbox, uid)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS eventfile(mailbox TEXT NOT NULL, uid TEXT NOT NULL, id TEXT PRIMARY KEY, content BLOB NOT NULL);
        CREATE INDEX IF NOT EXISTS eventfile_event ON eventfile(mailbox, uid);
        """;

    readonly SqliteConnection connection;
    readonly Dictionary<string, SqliteCommand> commands = [];

    public Database(string directory)
    {
        Directory.CreateDirectory(directory);
        // No pooling: closing the service must release the file at once.
        connection = new(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "service.db"), Pooling = false }.ToString());
        try
        {
            connection.Open();
            foreach (var sql in (string[])["PRAGMA journal_mode=WAL", "PRAGMA synchronous=FULL", "PRAGMA trusted_schema=OFF", Schema,
                $"INSERT OR IGNORE INTO meta VALUES('epoch', '{Guid.NewGuid():N}'), ('change', '0'), ('floor', '0'), ('format', '1')"])
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }
        catch { connection.Dispose(); throw; }
    }

    /// <summary>Runs one unit of work. Everything it wrote is kept together or not at all.</summary>
    public (T Result, Work Work) Transact<T>(bool write, DateTimeOffset now, Func<Work, T> body, CancellationToken cancel)
    {
        Execute(write ? "BEGIN IMMEDIATE" : "BEGIN", []);
        try
        {
            var work = new Work(this, now);
            var result = body(work);
            work.Settle();
            // The last moment a caller can still withdraw. After COMMIT the work has happened, so it is reported as done.
            cancel.ThrowIfCancellationRequested();
            Execute("COMMIT", []);
            return (result, work);
        }
        catch
        {
            try { Execute("ROLLBACK", []); } catch (SqliteException) { /* SQLite already rolled back */ }
            throw;
        }
    }

    internal int Execute(string sql, object?[] args) => Prepare(sql, args).ExecuteNonQuery();

    /// <summary>Rows are read to the end before returning, so a cached command is never busy when it's needed again.</summary>
    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, object?[] args)
    {
        using var reader = Prepare(sql, args).ExecuteReader();
        List<T> rows = [];
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    SqliteCommand Prepare(string sql, object?[] args)
    {
        if (!commands.TryGetValue(sql, out var command))
        {
            command = connection.CreateCommand();
            command.CommandText = sql;
            for (int i = 0; i < args.Length; i++) command.Parameters.Add(new SqliteParameter { ParameterName = "$" + (i + 1).ToString(CultureInfo.InvariantCulture) });
            commands[sql] = command;
        }
        for (int i = 0; i < args.Length; i++)
            command.Parameters[i].Value = args[i] switch
            {
                null => DBNull.Value,
                bool b => b ? 1L : 0L,
                Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture),
                DateTimeOffset t => t.UtcTicks,
                var other => other
            };
        return command;
    }

    public void Dispose()
    {
        foreach (var command in commands.Values) command.Dispose();
        connection.Dispose();
    }
}

/// <summary>One transaction in progress: the moment it happens at, who it touches and what must follow it.</summary>
sealed class Work
{
    // Defaults are written out in full: several model defaults aren't zero, so leaving them out would change them on the way back.
    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly Database database;
    readonly long opening;
    readonly Queue<Action> after = [];

    public Work(Database database, DateTimeOffset now)
    {
        this.database = database;
        Now = now.ToUniversalTime();
        Change = opening = long.Parse(Meta("change")!, CultureInfo.InvariantCulture);
    }

    public DateTimeOffset Now { get; set; }
    /// <summary>The newest change number. Every visible change to an item takes the next one, and sync cursors are positions in this sequence.</summary>
    public long Change { get; private set; }
    public HashSet<string> Touched { get; } = [];
    public List<(string Item, Aspect Aspect, long Change)> Edits { get; } = [];

    public long Stamp(string mailbox)
    {
        Touched.Add(mailbox);
        return ++Change;
    }
    public string NewId(string prefix, string mailbox) => prefix + Stamp(mailbox).ToString("x8", CultureInfo.InvariantCulture);

    /// <summary>Queues a consequence, such as an automatic reply, until the current delivery is complete.</summary>
    public void Then(Action consequence) => after.Enqueue(consequence);
    public void Follow() { while (after.TryDequeue(out var next)) next(); }
    public void Settle()
    {
        Follow();
        if (Change != opening) SetMeta("change", Change.ToString(CultureInfo.InvariantCulture));
    }

    public int Run(string sql, params object?[] args) => database.Execute(sql, args);
    public List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args) => database.Query(sql, read, args);
    public T? First<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args) => database.Query(sql, read, args).FirstOrDefault();
    public string? Text(string sql, params object?[] args) => First(sql, r => r.IsDBNull(0) ? null : r.GetString(0), args);
    public long Number(string sql, params object?[] args) => First(sql, r => r.IsDBNull(0) ? 0 : r.GetInt64(0), args);

    public string? Meta(string key) => Text("SELECT value FROM meta WHERE key=$1", key);
    public void SetMeta(string key, string value) => Run("INSERT INTO meta VALUES($1, $2) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value);

    public static string Pack<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static T Unpack<T>(string json) => JsonSerializer.Deserialize<T>(json, Json)!;
}

/// <summary>The independently editable parts of an item. Two sessions conflict only when they change the same one.</summary>
enum Aspect { Unread, Flag, Categories, Folder }
