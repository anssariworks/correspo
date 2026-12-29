using System.Diagnostics;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StoreSyncChecks : IChecks
{
    public string Area => "Store sync";
    public int Minimum => 40;

    public async Task RunAsync(Suite suite)
    {
        await Engine(suite);
        await Crash(suite);
        await Incremental(suite);
        await Trouble(suite);
        await Accounts(suite);
    }

    static async Task Engine(Suite suite)
    {
        await using var w = new StoreWorld(suite, "engine");
        w.Mail("One", Nora);
        await w.OpenAsync(suite);
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:"))
        {
            c.Open();
            var version = Version.Parse(c.ServerVersion);
            suite.Metric("SQLite", c.ServerVersion);
            suite.Check(version >= new Version(3, 54, 0), "SQLite has the FTS5 fixes of 3.54.0", c.ServerVersion);
        }
        string natives = Path.Combine(AppContext.BaseDirectory, "runtimes");
        suite.Check(new[] { "win-arm64", "win-x64" }.All(r => File.Exists(Path.Combine(natives, r, "native", "e_sqlite3.dll"))), "native SQLite is there for ARM64 and x64", natives);
        suite.Equal(1L, w.Stored("SELECT count(*) FROM pragma_journal_mode WHERE journal_mode='wal'"), "the index uses a write-ahead log");
        suite.Equal((long)Schema.Steps.Length, w.Stored("PRAGMA user_version"), "the schema carries its version");

        // Cancellation has to reach into a running statement.
        var database = await Database.OpenAsync(suite.Folder("interrupt"));
        using var cancel = new CancellationTokenSource();
        var endless = database.ReadAsync((db, _) => db.Number("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT count(*) FROM n"), cancel.Token);
        await Task.Delay(100);
        suite.Check(!endless.IsCompleted, "the endless query is running");
        var clock = Stopwatch.StartNew();
        cancel.Cancel();
        bool cancelled = false;
        try { await endless.WaitAsync(TimeSpan.FromSeconds(5)); } catch (OperationCanceledException) { cancelled = true; }
        suite.Check(cancelled && clock.ElapsedMilliseconds < 1000, "cancelling interrupts a running statement", clock.ElapsedMilliseconds + " ms");
        suite.Equal(3L, await database.ReadAsync((db, _) => db.Number("SELECT 3"), None), "the interrupted connection still works");
        bool readOnly = false;
        try { await database.ReadAsync((db, _) => db.Run("DELETE FROM message"), None); } catch (Microsoft.Data.Sqlite.SqliteException) { readOnly = true; }
        suite.Check(readOnly, "a read connection can't write");
        bool rolledBack = false;
        try { await database.WriteAsync<int>(db => { db.Run("INSERT INTO topic(text) VALUES('half')"); throw new InvalidOperationException(); }, None); } catch (InvalidOperationException) { rolledBack = true; }
        suite.Check(rolledBack && await database.ReadAsync((db, _) => db.Number("SELECT count(*) FROM topic"), None) == 0, "a failed write leaves nothing behind");
        await database.DisposeAsync();
    }

    static async Task Crash(Suite suite)
    {
        await using var w = new StoreWorld(suite, "crash");
        for (int i = 0; i < 50; i++) w.Mail("Message " + i, Nora);
        w.Provider.PageSize = 10;
        w.Provider.BeforePage = (_, page) => page == 3 ? Task.FromException(new MailException(MailError.Offline, "The connection was lost.")) : Task.CompletedTask;
        await w.Create().StartAsync(None);
        await suite.Until(() => w.Box.Status.Problem != null, "the sync to fail");
        suite.Equal("30", w.Stored("SELECT count(*) FROM message") + "", "pages before the failure are kept");
        var partial = await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None);
        suite.Check(!partial.Complete && partial.Notice != null && !w.Box.Status.IndexComplete, "an unfinished mailbox never claims to be complete", partial.Notice);
        await w.Box.DisposeAsync();
        w.Provider.BeforePage = null;
        w.Provider.Cursors.Clear();
        w.Provider.FolderCalls = 0;
        await w.OpenAsync(suite);
        suite.Equal("30", w.Provider.Cursors.First(), "syncing resumes from the last page that was stored");
        suite.Equal(50, (await w.Ids(ListScope.Latest)).Length, "the rest arrives after the restart");
        suite.Check((await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Complete, "a finished mailbox says so");

        // A damaged file is replaced, because the provider still has everything.
        await w.Box.DisposeAsync();
        await File.WriteAllBytesAsync(Path.Combine(w.Directory, "index.db"), Enumerable.Repeat((byte)7, 9000).ToArray());
        await w.OpenAsync(suite);
        suite.Check((await w.Ids(ListScope.Latest)).Length == 50 && File.Exists(Path.Combine(w.Directory, "index.old.db")), "a damaged index is set aside and rebuilt");

        // Rolling back to this version after a newer one changed the schema.
        await w.Box.DisposeAsync();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False"))
        {
            c.Open();
            using var command = c.CreateCommand();
            command.CommandText = "PRAGMA user_version=999";
            command.ExecuteNonQuery();
        }
        await w.OpenAsync(suite);
        suite.Check((await w.Ids(ListScope.Latest)).Length == 50 && w.Stored("PRAGMA user_version") == Schema.Steps.Length, "an index from a newer version is rebuilt after a rollback");

        // Damage behind an intact first page: everywhere, then only in the table that recovery reads.
        await w.Box.DisposeAsync();
        Damage(w, 1, int.MaxValue);
        await w.OpenAsync(suite);
        suite.Equal(50, (await w.Ids(ListScope.Latest)).Length, "damage behind the first page is found at the start");
        int root = (int)w.Stored("SELECT rootpage FROM sqlite_schema WHERE name='message'");
        await w.Box.DisposeAsync();
        Damage(w, root - 1, 1);
        await w.OpenAsync(suite);
        suite.Equal(50, (await w.Ids(ListScope.Latest)).Length, "damage found while recovering doesn't stop the mailbox from starting");
    }

    static void Damage(StoreWorld w, int page, int count)
    {
        const int size = 4096;
        using var file = File.OpenWrite(Path.Combine(w.Directory, "index.db"));
        file.Position = (long)page * size;
        file.Write(Enumerable.Repeat((byte)7, (int)Math.Min((long)count * size, file.Length - file.Position)).ToArray());
    }

    static async Task Incremental(Suite suite)
    {
        await using var w = new StoreWorld(suite, "incremental");
        var kept = w.Mail("Kept", Nora, body: "alabaster");
        var moved = w.Mail("Moved", Nora);
        var lost = w.Mail("Lost", Nora);
        await w.OpenAsync(suite);
        await Task.Delay(250);
        w.Changes.Clear();

        w.Provider.Put(kept);
        for (int i = 0; i < 50; i++) w.Provider.Announcement("a");
        await w.Box.SyncAsync(None);
        await Task.Delay(300);
        suite.Equal(0, w.Changes.Count(c => c.Updated.Count + c.Added.Count + c.Removed.Count > 0), "repeated news changes nothing and raises nothing");
        suite.Equal(1L, w.Stored("SELECT count(*) FROM words WHERE words MATCH 'alabaster'"), "an unchanged message keeps its indexed body");

        string subject = await w.SubjectOf(moved);
        w.Provider.PageSize = 1;
        w.Provider.Remove(moved.Key);
        var elsewhere = moved with { Key = new("a", "m2b"), FolderId = "archive" };
        w.Provider.Bodies[elsewhere.Key] = "";
        w.Provider.Put(elsewhere);
        await w.Box.SyncAsync(None);
        suite.Equal("m2b", string.Join(' ', await w.Ids(ListScope.Folder("a", "archive"))), "a move that arrives as remove and add ends in the new folder");
        suite.Equal(subject, await w.SubjectOf(elsewhere), "a moved message keeps its subject folder");

        // The service has dropped its history. One message vanished without a removal, one is new.
        w.Provider.PageSize = 100;
        w.Provider.Lose(lost.Key);
        w.Mail("New", Nora, id: "new");
        w.Provider.ResetNext = true;
        bool wiped = false;
        w.Provider.BeforePage = async (_, _) => wiped |= (await w.Ids(ListScope.Latest)).Length == 0;
        await w.Box.SyncAsync(None);
        w.Provider.BeforePage = null;
        suite.Equal("new m1 | m2b", string.Join(' ', await w.Ids(ListScope.Latest)) + " | " + string.Join(' ', await w.Ids(ListScope.Folder("a", "archive"))), "a reset drops what the service no longer has");
        suite.Check(!wiped, "a reset never empties the list on the way");
        suite.Equal(1L, w.Stored("SELECT count(*) FROM words WHERE words MATCH 'alabaster'"), "a reset keeps bodies that are still right");

        await Task.Delay(250);
        w.Changes.Clear();
        w.Provider.PageSize = 5;
        for (int i = 0; i < 200; i++) w.Mail("Burst " + i, Nora);
        var burst = Stopwatch.StartNew();
        await w.Box.SyncAsync(None);
        await suite.Until(() => w.Changes.Sum(c => c.Added.Count) == 200, "every arrival to be announced");
        // One event for each 100 ms at most, however slow this machine is today.
        int told = w.Changes.Count(c => c.Added.Count > 0);
        suite.Check(told < 40 && told <= burst.ElapsedMilliseconds / 100 + 2, "40 pages are gathered into a few events", $"{told} events in {burst.ElapsedMilliseconds} ms");

        // A folder nobody has mentioned yet, inside Deleted Items.
        w.Provider.Boxes.Add(new("a", "old", "deleted", "Old things", FolderKind.Other));
        w.Mail("Thrown away", Nora, folder: "old", id: "old1");
        await w.Box.SyncAsync(None);
        suite.Check(!(await w.Ids(ListScope.Latest)).Contains("old1") && (await w.Ids(ListScope.Folder("a", "old"))) is ["old1"], "a folder inside Deleted Items stays out of the latest mail");

        w.Provider.Boxes[0] = w.Provider.Boxes[0] with { Total = 5000, Unread = 40 };
        await w.Box.SyncAsync(None);
        suite.Equal("5000/40", w.Box.Folders.Where(f => f.Id == "inbox").Select(f => f.Total + "/" + f.Unread).Single(), "folder counts come from the service");
    }

    static async Task Trouble(Suite suite)
    {
        await using var w = new StoreWorld(suite, "trouble");
        w.Mail("First", Nora);
        await w.OpenAsync(suite);
        w.Provider.BeforePage = (_, _) => Task.FromException(new MailException(MailError.Offline, "The connection was lost."));
        w.Mail("Second", Nora, id: "second");
        MailError? seen = null;
        try { await w.Box.SyncAsync(None); } catch (MailException ex) { seen = ex.Error; }
        suite.Equal(MailError.Offline, seen, "a refresh that fails says why");
        suite.Equal("The connection was lost.", w.Box.Status.Problem, "the status explains the failure");
        suite.Equal(1, (await w.Ids(ListScope.Latest)).Length, "cached mail stays readable offline");

        int calls = w.Provider.SyncCalls;
        for (int i = 0; i < 20; i++) w.Provider.Announcement("a");
        await Task.Delay(100);
        suite.Equal(calls, w.Provider.SyncCalls, "news from the service doesn't defeat the wait after a failure");
        await suite.Until(() => w.Clock.Waiting > 0, "the retry to be scheduled");
        w.Clock.Advance(TimeSpan.FromSeconds(2));
        await suite.Until(() => w.Provider.SyncCalls == calls + 1, "the first retry");
        await suite.Until(() => w.Clock.Waiting > 0 && !w.Box.Status.Busy, "the second retry to be scheduled");
        w.Clock.Advance(TimeSpan.FromSeconds(2.5));
        await Task.Delay(100);
        suite.Equal(calls + 1, w.Provider.SyncCalls, "the second wait is longer than the first");

        w.Provider.BeforePage = null;
        w.Provider.Connect(Connection.Online);
        await suite.Until(() => w.Box.Status is { Problem: null, Busy: false, IndexComplete: true }, "recovery");
        suite.Check((await w.Ids(ListScope.Latest)) is ["second", _], "a returning connection syncs at once");

        // What the service refuses today, it may allow in a minute. Only a lost sign-in waits for the user.
        async Task<int> FailAsync(MailError error)
        {
            w.Provider.BeforePage = (_, _) => Task.FromException(new MailException(error, "No.")); try { await w.Box.SyncAsync(None); } catch (MailException) { }
            await suite.Until(() => !w.Box.Status.Busy, "the failure"); return w.Provider.SyncCalls;
        }
        int asked = await FailAsync(MailError.AccessDenied); await suite.Until(() => w.Clock.Waiting > 0, "the retry after a refusal");
        w.Clock.Advance(TimeSpan.FromSeconds(20)); w.Provider.Announcement("a"); await Task.Delay(100); suite.Equal(asked, w.Provider.SyncCalls, "a refusal is no reason to hurry");
        w.Clock.Advance(TimeSpan.FromSeconds(10)); w.Provider.Announcement("a"); await suite.Until(() => w.Provider.SyncCalls > asked && !w.Box.Status.Busy, "news to get through"); suite.Check(true, "half a minute later, news from the service gets through");
        asked = await FailAsync(MailError.AccessDenied); await suite.Until(() => w.Clock.Waiting > 0, "the retry after another refusal"); w.Provider.BeforePage = null; w.Clock.Advance(TimeSpan.FromMinutes(5)); await suite.Until(() => w.Box.Status is { Problem: null, Busy: false }, "the refusal to pass"); suite.Check(w.Provider.SyncCalls > asked, "a refusal that has passed is noticed without anybody asking");
        asked = await FailAsync(MailError.SignInRequired); w.Clock.Advance(TimeSpan.FromMinutes(30)); w.Provider.Announcement("a"); await Task.Delay(120); suite.Equal(asked, w.Provider.SyncCalls, "a lost sign-in isn't tried again behind the user's back");
        w.Provider.BeforePage = null; await w.Box.SyncAsync(None); suite.Equal(null, w.Box.Status.Problem, "and it works again as soon as somebody asks");
    }

    static async Task Accounts(Suite suite)
    {
        await using var w = new StoreWorld(suite, "accounts");
        w.AddAccount("b", new("Sara (studio)", "sara@studio.example"));
        w.Mail("Shared key", Nora, id: "x");
        w.Mail("Other account", Omar, [new("Sara", "sara@studio.example")], account: "b", id: "x");
        w.Provider.BeforePage = (account, _) => account == "b" ? Task.FromException(new MailException(MailError.AccessDenied, "Access was refused.")) : Task.CompletedTask;
        await w.Create().StartAsync(None);
        await suite.Until(() => w.Box.Status.Problem != null && w.Stored("SELECT count(*) FROM message") == 1, "one account to fail and the other to sync");
        suite.Equal("Sara (studio): Access was refused.", w.Box.Status.Problem, "the status names the account in trouble");
        w.Provider.BeforePage = null;
        await w.Box.SyncAsync(None);
        suite.Equal("Other account / Shared key", (await w.Box.HeaderAsync(new("b", "x"), None))!.Subject + " / " + (await w.Box.HeaderAsync(new("a", "x"), None))!.Subject, "one item id in two accounts means two messages");
        suite.Equal("b/x", string.Join(' ', (await w.Box.ListAsync(new(ScopeKind.Latest, "b"), BoxFilter.All, None)).Rows.Select(r => r.Key)), "a list can be limited to one account");
        var people = w.Provider.People.ToArray();
        w.Provider.People.Clear();
        try { await w.Box.SyncAsync(None); } catch (MailException) { }
        suite.Equal(2, (await w.Ids(ListScope.Latest)).Length, "an empty account list for a moment deletes nothing");
        w.Provider.People.Add(people[0]);
        await w.Box.SyncAsync(None);
        suite.Equal("a/x", string.Join(' ', (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows.Select(r => r.Key)), "a removed account takes its mail with it");

        // Removed again while its sync hangs.
        w.Provider.People.Add(people[1]);
        var hang = new TaskCompletionSource();
        bool hung = false;
        w.Provider.BeforePage = (account, _) => { if (account != "b") return Task.CompletedTask; hung = true; return hang.Task; };
        w.Provider.Connect(Connection.Online);
        await suite.Until(() => hung, "the second account to hang");
        w.Provider.People.RemoveAt(1);
        await w.Box.SyncAsync(None);
        hang.SetResult();
        await suite.Until(() => w.Box.Status is { Busy: false, Problem: null, IndexComplete: true }, "the removed account to let go");
        suite.Equal(1L, w.Stored("SELECT count(*) FROM message"), "an account removed in the middle of a sync leaves neither mail nor a busy status");
    }
}
