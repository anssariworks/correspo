using Microsoft.Data.Sqlite;

namespace Correspo;

/// <summary>
/// Keeps the phrases of one mailbox in a file of their own. It learns from the texts that the index has already read, a few emails at a time on a thread of the lowest priority, and rests while mail is being fetched or somebody types.
/// </summary>
public sealed class PhraseBook(Mailbox mailbox, IMessageFormats formats, IDraftStore? drafts, string folder, TimeProvider clock) : IPhrases
{
    const int Bite = 12;
    static readonly TimeSpan settle = TimeSpan.FromSeconds(10), recent = TimeSpan.FromDays(14);
    readonly SemaphoreSlim turn = new(1, 1), wake = new(0, 1);
    volatile Database? store;
    CancellationTokenSource? stop;
    Task loop = Task.CompletedTask;
    long asked;
    bool closed;

    /// <summary>The rest between two bites. At this length 20,000 emails take about six minutes.</summary>
    internal TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(200);
    /// <summary>How long nobody has to have been writing.</summary>
    internal TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>Rises each time everything that is there has been learned.</summary>
    internal int Rounds { get; private set; }
    internal Database? Store => store;

    public async Task UseAsync(bool on)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (closed || on && store != null) return;
            await StopAsync().ConfigureAwait(false);
            if (on) await StartAsync().ConfigureAwait(false); else await RestAsync(folder, clock.GetUtcNow()).ConfigureAwait(false);
        }
        finally { turn.Release(); }
    }

    async Task StartAsync()
    {
        var opened = await Database.OpenAsync(folder, PhraseModel.Kind).ConfigureAwait(false); long now = clock.GetUtcNow().UtcTicks;
        await opened.WriteAsync(db => db.Run("UPDATE gap SET until=$1 WHERE until IS NULL", now), CancellationToken.None).ConfigureAwait(false);
        store = opened; stop = new(); mailbox.Changed += OnChanged; mailbox.StatusChanged += OnStatus;
        var token = stop.Token; loop = Task.Run(() => LearnAsync(opened, token), CancellationToken.None);
    }
    async Task StopAsync()
    {
        if (store is not { } open) return;
        mailbox.Changed -= OnChanged; mailbox.StatusChanged -= OnStatus; store = null;
        await stop!.CancelAsync().ConfigureAwait(false); await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); stop.Dispose();
        await open.DisposeAsync().ConfigureAwait(false);
    }
    /// <summary>Notes that mail sent from now on stays unknown, until the mailbox is used with suggestions again. Also for a mailbox that isn't open.</summary>
    public static Task RestAsync(string folder, DateTimeOffset now) => NoteAsync(folder, "INSERT INTO gap(since, until) SELECT $1, NULL WHERE NOT EXISTS (SELECT 1 FROM gap WHERE until IS NULL)", now);
    static async Task NoteAsync(string folder, string sql, DateTimeOffset now)
    {
        await using var open = await Database.OpenAsync(folder, PhraseModel.Kind).ConfigureAwait(false);
        await open.WriteAsync(db => db.Run(sql, now.UtcTicks), CancellationToken.None).ConfigureAwait(false);
    }

    public async Task ForgetAsync()
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            bool on = store != null; await StopAsync().ConfigureAwait(false);
            try { await ForgetAsync(folder, clock.GetUtcNow()).ConfigureAwait(false); }
            finally { if (!closed && on) await StartAsync().ConfigureAwait(false); }
            if (!on) await RestAsync(folder, clock.GetUtcNow()).ConfigureAwait(false);
        }
        finally { turn.Release(); }
    }
    /// <summary>The same for a mailbox that isn't open. The files go, so nothing is left in them either.</summary>
    public static async Task ForgetAsync(string folder, DateTimeOffset now)
    {
        await ClearAsync(folder).ConfigureAwait(false);
        await NoteAsync(folder, "INSERT INTO gap(since, until) VALUES(0, $1)", now).ConfigureAwait(false);
    }

    /// <summary>Drops every word of a mailbox that isn't open, and learns again from the mail that is still there when it opens. What was once forgotten stays unknown.</summary>
    public static async Task AnewAsync(string folder)
    {
        if (!Directory.Exists(folder)) return;
        List<(long Since, long? Until)> gaps;
        await using (var open = await Database.OpenAsync(folder, PhraseModel.Kind).ConfigureAwait(false))
            gaps = [.. await open.ReadAsync((db, _) => db.All("SELECT since, until FROM gap", r => (r.GetInt64(0), r.IsDBNull(1) ? (long?)null : r.GetInt64(1))), CancellationToken.None).ConfigureAwait(false)];
        await ClearAsync(folder).ConfigureAwait(false);
        if (gaps.Count == 0) return;
        await using var fresh = await Database.OpenAsync(folder, PhraseModel.Kind).ConfigureAwait(false);
        await fresh.WriteAsync(db => { foreach (var (since, until) in gaps) db.Run("INSERT INTO gap(since, until) VALUES($1, $2)", since, (object?)until ?? DBNull.Value); return true; }, CancellationToken.None).ConfigureAwait(false);
    }
    static async Task ClearAsync(string folder)
    {
        for (int tries = 0; Directory.Exists(folder); tries++)
            try { Directory.Delete(folder, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 20) { await Task.Delay(50).ConfigureAwait(false); } // a virus scanner may be reading it
    }

    public async ValueTask DisposeAsync()
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try { closed = true; await StopAsync().ConfigureAwait(false); }
        finally { turn.Release(); }
    }

    // ---- Learning ----------------------------------------------------------------------------------------------------

    void OnChanged(MailboxChange change) { if (change.Added.Count > 0) Wake(); }
    void OnStatus(SyncStatus status) { if (!status.Busy) Wake(); }
    void Wake() { lock (wake) if (wake.CurrentCount == 0) wake.Release(); }

    async Task LearnAsync(Database open, CancellationToken cancel)
    {
        for (bool whole = false; ;)
        {
            try
            {
                // Texts arrive one after another at first. Once all are here, only the latest mail can be new.
                bool complete = mailbox.Status.IndexComplete;
                await SweepAsync(open, whole ? clock.GetUtcNow() - recent : DateTimeOffset.MinValue, cancel).ConfigureAwait(false);
                whole |= complete; Rounds++;
            }
            catch (Exception ex) when (ex is SqliteException or MailException or ObjectDisposedException or IOException) { } // the next mail brings another try
            await wake.WaitAsync(cancel).ConfigureAwait(false);
            await Task.Delay(settle, clock, cancel).ConfigureAwait(false);
        }
    }

    async Task SweepAsync(Database open, DateTimeOffset since, CancellationToken cancel)
    {
        var own = await mailbox.OwnAsync(since, cancel).ConfigureAwait(false);
        var known = await open.ReadAsync((db, _) => db.All("SELECT id FROM learned", r => r.GetInt64(0)).ToHashSet(), cancel).ConfigureAwait(false);
        var left = own.Where(m => !known.Contains(m.Id)).ToList(); if (left.Count == 0) return;
        var gaps = await open.ReadAsync((db, _) => db.All("SELECT since, until FROM gap", r => (Since: r.GetInt64(0), Until: r.IsDBNull(1) ? long.MaxValue : r.GetInt64(1))), cancel).ConfigureAwait(false);
        var signatures = await SignaturesAsync(cancel).ConfigureAwait(false);
        var harvest = new PhraseModel.Harvest();
        for (int at = 0; at < left.Count; at += Bite)
        {
            // Mail is being fetched, or somebody is writing. Neither may notice this.
            do await Task.Delay(Pause, clock, cancel).ConfigureAwait(false);
            while (mailbox.Status.Busy || asked != 0 && clock.GetElapsedTime(asked) < Quiet);
            var part = left.GetRange(at, Math.Min(Bite, left.Count - at)); var now = clock.GetUtcNow(); var mail = (await mailbox.OwnAsync(part, cancel).ConfigureAwait(false)).ToDictionary(m => m.Id);
            foreach (var (_, id) in part)
                if (mail.TryGetValue(id, out var m) && !gaps.Any(g => m.Sent.UtcTicks >= g.Since && m.Sent.UtcTicks < g.Until)) harvest.Add(m, formats.Unquoted(m.Text), signatures, now);
                else harvest.Skip(id);
            if (!harvest.Full && at + Bite < left.Count) continue;
            var full = harvest; harvest = new();
            await open.WriteAsync(db => { PhraseModel.Save(db, full); PhraseModel.Prune(db); return true; }, cancel, background: true).ConfigureAwait(false);
        }
    }

    async Task<HashSet<string>> SignaturesAsync(CancellationToken cancel)
    {
        if (drafts == null) return [];
        var all = await drafts.SignaturesAsync(cancel).ConfigureAwait(false);
        return [.. all.SelectMany(s => (formats.PlainText(s.Html) + "\n" + s.Sealed?.Text).Split('\n')).Select(l => Folding.Fold(l).TrimEnd(',', '،', '.', '!', ' '))];
    }

    // ---- Suggesting --------------------------------------------------------------------------------------------------

    public async Task<string?> SuggestAsync(string line, IReadOnlyList<MailAddress> to, CancellationToken cancel)
    {
        asked = clock.GetTimestamp();
        if (store is not { } open) return null;
        try { return await open.ReadAsync((db, _) => PhraseModel.Next(db, clock.GetUtcNow(), line, to), cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is ObjectDisposedException or SqliteException) { return null; }
    }

    public void Answer(string line, string words, int taken, IReadOnlyList<MailAddress> to)
    {
        if (store is not { } open) return;
        try { _ = open.WriteAsync(db => { PhraseModel.Answer(db, clock.GetUtcNow(), line, words, taken, to); return true; }, CancellationToken.None).ContinueWith(t => _ = t.Exception, TaskScheduler.Default); }
        catch (ObjectDisposedException) { }
    }
}
