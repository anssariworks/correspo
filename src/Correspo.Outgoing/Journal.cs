using Microsoft.Data.Sqlite;

namespace Correspo.Outgoing;

/// <summary>
/// Where one queued message stands. Queued means its token has never been handed to the mail service, so stopping it is certain.
/// Sending and Checking mean it may have been. Scheduled means the service accepted it and holds it until its time.
/// </summary>
enum Stage { Queued, Sending, Checking, Scheduled, Failed, Sent }

/// <param name="Token">Identifies this queued revision to the mail service for as long as it exists.</param>
/// <param name="Fingerprint">What the draft contained when the user pressed Send.</param>
/// <param name="Release">End of the undo period.</param>
/// <param name="Version">Counts transitions. A transition only happens from the exact version its author saw.</param>
sealed record Entry(Guid Draft, string Account, string Token, string Fingerprint, Stage Stage, DateTimeOffset Queued, DateTimeOffset Release,
    DateTimeOffset? Defer, int Recipients, string? Problem, int Version);

/// <summary>The durable truth about sending. Drafts and progress events only mirror it.</summary>
sealed class Journal(string directory) : IDisposable
{
    readonly Database db = new(directory, "outbox.db", """
        CREATE TABLE IF NOT EXISTS queue(draft TEXT PRIMARY KEY, account TEXT NOT NULL, token TEXT NOT NULL, fingerprint TEXT NOT NULL, stage TEXT NOT NULL,
            queued INTEGER NOT NULL, release INTEGER NOT NULL, defer INTEGER, recipients INTEGER NOT NULL, problem TEXT, version INTEGER NOT NULL) WITHOUT ROWID;
        """);
    const string Select = "SELECT draft, account, token, fingerprint, stage, queued, release, defer, recipients, problem, version FROM queue";
    const string Exactly = " WHERE draft=$draft AND token=$token AND version=$version";

    static Entry Read(SqliteDataReader r) => new(Guid.ParseExact(r.GetString(0), "N"), r.GetString(1), r.GetString(2), r.GetString(3), Enum.Parse<Stage>(r.GetString(4)),
        Time(r.GetInt64(5)), Time(r.GetInt64(6)), r.IsDBNull(7) ? null : Time(r.GetInt64(7)), r.GetInt32(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetInt32(10));
    static DateTimeOffset Time(long ticks) => new(ticks, TimeSpan.Zero);
    static (string, object?)[] Key(Entry e) => [("$draft", e.Draft.ToString("N")), ("$token", e.Token), ("$version", e.Version)];

    public Task<List<Entry>> AllAsync(CancellationToken cancel) => db.RunAsync(s => s.Query(Select + " ORDER BY queued, draft", Read), cancel);
    public Task<Entry?> FindAsync(Guid draft, CancellationToken cancel) => db.RunAsync(s => Find(s, draft), cancel);
    static Entry? Find(Session s, Guid draft) => s.Query(Select + " WHERE draft=$draft", Read, ("$draft", draft.ToString("N"))) is [var found] ? found : null;

    /// <summary>Adds an entry, or returns the one that already stands for this message. Pressing Send twice therefore queues once.</summary>
    public Task<(Entry Entry, bool Added)> AddAsync(Entry entry, CancellationToken cancel) => db.RunAsync(s =>
    {
        if (Find(s, entry.Draft) is { } old && old.Stage != Stage.Failed && !(old.Stage == Stage.Queued && old.Fingerprint != entry.Fingerprint)) return (old, false);
        s.Execute("""
            INSERT OR REPLACE INTO queue(draft, account, token, fingerprint, stage, queued, release, defer, recipients, problem, version)
            VALUES($draft, $account, $token, $fingerprint, $stage, $queued, $release, $defer, $recipients, $problem, $version)
            """, [.. Key(entry), ("$account", entry.Account), ("$fingerprint", entry.Fingerprint), ("$stage", entry.Stage.ToString()), ("$queued", entry.Queued.UtcTicks),
            ("$release", entry.Release.UtcTicks), ("$defer", entry.Defer?.UtcTicks), ("$recipients", entry.Recipients), ("$problem", entry.Problem)]);
        return (entry, true);
    }, cancel);

    /// <summary>Null when someone else moved or removed the entry first.</summary>
    public Task<Entry?> MoveAsync(Entry seen, Stage stage, string? problem = null) => db.RunAsync(s =>
        s.Execute("UPDATE queue SET stage=$stage, problem=$problem, version=version+1" + Exactly, [.. Key(seen), ("$stage", stage.ToString()), ("$problem", problem)]) == 1
            ? seen with { Stage = stage, Problem = problem, Version = seen.Version + 1 } : null, CancellationToken.None);

    public Task<bool> RemoveAsync(Entry entry) => db.RunAsync(s => s.Execute("DELETE FROM queue" + Exactly, Key(entry)) == 1, CancellationToken.None);

    public void Dispose() => db.Dispose();
}
