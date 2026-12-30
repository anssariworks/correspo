using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StoreContentChecks : IChecks
{
    public string Area => "Store content";
    public int Minimum => 27;

    public async Task RunAsync(Suite suite)
    {
        await using (var w = new StoreWorld(suite, "content"))
        {
            for (int i = 1; i <= 6; i++) w.Mail("Message " + i, Nora, body: "body " + i);
            // The background fetch hangs until it's told to give way.
            w.Provider.BeforeContent = (key, cancel) => key.Id == "m6" ? Task.Delay(Timeout.Infinite, cancel) : Task.CompletedTask;
            await w.OpenAsync(suite, indexed: false);
            await suite.Until(() => w.Provider.Fetched.Contains(new("a", "m6")), "background indexing to start");
            suite.Equal("m6", w.Provider.Fetched.First().Id, "indexing starts with the newest message");
            var opened = await w.Box.ContentAsync(new("a", "m1"), None).WaitAsync(TimeSpan.FromSeconds(5 * Suite.Patience));
            suite.Equal("a/m1 body 1", opened.Key + " " + opened.Text, "an opened message doesn't wait for a stuck background fetch");

            // Two messages opened quickly, answered in the wrong order.
            var slow = new TaskCompletionSource();
            w.Provider.BeforeContent = (key, cancel) => key.Id == "m2" ? slow.Task.WaitAsync(cancel) : Task.CompletedTask;
            var second = w.Box.ContentAsync(new("a", "m2"), None);
            await suite.Until(() => w.Provider.Fetched.Contains(new("a", "m2")), "the second message to be asked for");
            var third = await w.Box.ContentAsync(new("a", "m3"), None);
            int before = w.Provider.Fetched.Count;
            await Task.Delay(150);
            suite.Equal(before, w.Provider.Fetched.Count, "background indexing pauses while the user is waiting");
            slow.SetResult();
            suite.Equal("body 3, body 2", third.Text + ", " + (await second).Text, "reordered answers keep their own bodies");
            await suite.Until(() => w.Box.Status.IndexComplete, "the index to complete");
            suite.Equal(6L, w.Stored("SELECT count(*) FROM body"), "every body is indexed in the end");
            int fetched = w.Provider.Fetched.Count;
            await w.Box.ContentAsync(new("a", "m3"), None);
            suite.Equal(fetched, w.Provider.Fetched.Count, "a body read before comes from memory");

            using var cancel = new CancellationTokenSource();
            // One that nobody has read yet: the others are on this PC by now.
            w.Provider.BeforeContent = (_, token) => Task.Delay(Timeout.Infinite, token);
            var late = w.Mail("Message 7", Nora, body: "body 7");
            await w.Box.SyncAsync(None);
            var abandoned = w.Box.ContentAsync(late.Key, cancel.Token);
            cancel.CancelAfter(50);
            bool stopped = false;
            try { await abandoned; } catch (OperationCanceledException) { stopped = true; }
            suite.Check(stopped, "opening a message can be cancelled");
            w.Provider.BeforeContent = null;
            MailError? missing = null;
            try { await w.Box.ContentAsync(new("a", "nothing"), None); } catch (MailException ex) { missing = ex.Error; }
            suite.Equal(MailError.NotFound, missing, "a missing message is reported as missing");
            suite.Equal("1,2,3 / a/m1#outside", string.Join(',', await w.Box.AttachmentAsync(new("a", "m1"), "inside", None)) + " / " + System.Text.Encoding.UTF8.GetString(await w.Box.AttachmentAsync(new("a", "m1"), "outside", None)),
                "attachments come from the message, or else from the service");

            // A draft edited elsewhere: new text under the same key.
            var changed = w.Provider[new("a", "m1")]! with { Preview = "rewritten", Size = 99 };
            w.Provider.Bodies[changed.Key] = "body rewritten";
            w.Provider.Put(changed);
            await w.Box.SyncAsync(None);
            await suite.Until(() => w.Box.Status.IndexComplete, "the change to be indexed");
            suite.Equal("body rewritten / m1", (await w.Box.ContentAsync(changed.Key, None)).Text + " / " + await w.Find("rewritten"), "a changed body replaces the old one in the reader and in search");
        }

        await using (var w = new StoreWorld(suite, "unreadable"))
        {
            var bad = w.Mail("Broken", Nora, body: "quartz");
            w.Mail("Fine", Nora, body: "marble");
            w.Provider.BeforeContent = (key, _) => key == bad.Key ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
            await w.OpenAsync(suite, indexed: false);
            await suite.Until(() => w.Box.Status is { Done: 1, Total: 2, Busy: false }, "the readable body to be indexed");
            suite.Check(w.Box.Status.IndexComplete && await w.Find("marble") == "m2", "one unreadable body doesn't stop the others, and indexing doesn't go on for ever because of it");
            async Task<MessageList> Ask(string query) => await w.Box.ListAsync(ListScope.Search(query), BoxFilter.All, None);
            var said = await Ask("marble");
            suite.Check(said.Complete && said.Notice == "The text of 1 message could not be read.", "a search of text says how many messages it couldn't read", said.Notice);
            suite.Equal(null, (await Ask("subject:fine")).Notice, "a search of subjects doesn't depend on it");
            suite.Equal(null, (await Ask("marble folder:archive")).Notice is { } n && !n.StartsWith("The text of 1 ", StringComparison.Ordinal) ? n : null, "the note counts messages and nothing else");
            w.Provider.Put(bad with { FolderId = "deleted" }); await w.Box.SyncAsync(None);
            suite.Equal(null, (await Ask("marble")).Notice, "an unreadable message outside the search isn't counted");
            w.Provider.BeforeContent = null;
            await suite.Until(() => w.Clock.Waiting > 0, "another attempt to be scheduled");
            w.Clock.Advance(TimeSpan.FromMinutes(2));
            await suite.Until(() => w.Box.Status is { Done: 2, IndexComplete: true }, "the second attempt");
            suite.Equal("m1", await w.Find("quartz folder:deleted"), "an unreadable body is tried again later");
        }

        await using (var w = new StoreWorld(suite, "refused"))
        {
            for (int i = 1; i <= 60; i++) w.Mail("Message " + i, Nora, body: "body " + i);
            w.Provider.BeforeContent = (_, _) => Task.FromException(new MailException(MailError.AccessDenied, "The mail program said no."));
            await w.OpenAsync(suite, indexed: false);
            await suite.Until(() => w.Box.Status.Problem != null, "the refusal to be reported");
            await Task.Delay(200);
            int asked = w.Provider.Fetched.Count;
            suite.Check(asked <= 6, "a row of refusals ends the reading, not a question for each message", asked + " asked");
            suite.Equal("The mail program said no.", w.Box.Status.Problem, "the status says why");
            w.Clock.Advance(TimeSpan.FromSeconds(15)); w.Mail("One more", Nora, body: "late"); w.Provider.Announcement("a");
            await suite.Until(() => w.Box.Status.Total == 61 && !w.Box.Status.Busy, "new mail");
            await Task.Delay(300);
            suite.Equal(asked, w.Provider.Fetched.Count, "new mail right after a refusal doesn't ask again at once");
            await suite.Until(() => w.Clock.Waiting > 0, "another attempt to be scheduled"); w.Clock.Advance(TimeSpan.FromMinutes(6));
            await suite.Until(() => w.Provider.Fetched.Count > asked, "the second attempt"); await Task.Delay(300); int more = w.Provider.Fetched.Count - asked;
            suite.Check(more is > 0 and <= 6 && w.Box.Status.Problem == "The mail program said no.", "after a while it asks again by itself, for a few messages only, and still says why", $"{more} asked again, {w.Box.Status.Problem}");
            // A refusal can pass: a rule of the organisation, a licence. Nobody has to press a key for it.
            w.Provider.BeforeContent = null; await suite.Until(() => { w.Clock.Advance(TimeSpan.FromMinutes(1)); return w.Box.Status is { Problem: null, Done: 61 }; }, "the bodies");
            suite.Equal("m61", await w.Find("late"), "once the refusal is over everything is read, without F9");
        }
        await using (var w = new StoreWorld(suite, "one refused"))
        {
            for (int i = 1; i <= 60; i++) w.Mail("Message " + i, Nora, body: "body " + i);
            w.Provider.BeforeContent = (key, _) => key.Id is "m30" ? Task.FromException(new MailException(MailError.AccessDenied, "Not this one.")) : Task.CompletedTask;
            await w.OpenAsync(suite, indexed: false);
            await suite.Until(() => w.Box.Status is { Done: 59, Busy: false }, "the other bodies");
            suite.Equal(60, w.Provider.Fetched.Count, "one protected message doesn't stop the other 59");
            suite.Equal(null, w.Box.Status.Problem, "and isn't reported as a refusal");
        }

        var cache = new ContentCache(100_000);
        MessageKey Key(int i) => new("a", "c" + i);
        for (int i = 0; i < 50; i++) cache.Put(Key(i), new() { Key = Key(i), Text = new string('x', 5000) }, new(), cache.Epoch);
        suite.Check(cache.Size <= 100_000 && cache.Count < 50 && cache.TryGet(Key(49), out _, out _) && !cache.TryGet(Key(0), out _, out _), "the body cache stays within its budget and drops the oldest", cache.Size + " bytes");
        long epoch = cache.Epoch;
        cache.Invalidate([Key(49)]);
        cache.Put(Key(49), new() { Key = Key(49), Text = "stale" }, new(), epoch);
        suite.Check(!cache.TryGet(Key(49), out _, out _), "a body fetched before a change isn't cached after it");
        cache.Put(Key(51), new() { Key = Key(51), Text = "fresh" }, new(), epoch); suite.Check(cache.TryGet(Key(51), out _, out _), "a change to another message doesn't throw a fetched body away");
        cache.Put(Key(49), new() { Key = Key(49), Text = "new" }, new(), cache.Epoch); suite.Check(cache.TryGet(Key(49), out var again, out _) && again.Text == "new", "and the changed one is kept again once it was fetched anew");
        cache.Invalidate([.. Enumerable.Range(100, 10_001).Select(Key)]); cache.Invalidate([Key(1)]); cache.Put(Key(52), new() { Key = Key(52) }, new(), epoch); suite.Check(!cache.TryGet(Key(52), out _, out _), "after very many changes an old fetch is distrusted rather than remembered");
    }
}

public sealed class StoreChangeChecks : IChecks
{
    public string Area => "Store changes";
    public int Minimum => 24;

    public async Task RunAsync(Suite suite)
    {
        await Optimistic(suite);
        await Moves(suite);
        await Uncertain(suite);
    }

    static async Task Optimistic(Suite suite)
    {
        await using var w = new StoreWorld(suite, "optimistic");
        w.AddAccount("b", new("Sara (studio)", "sara@studio.example"));
        var one = w.Mail("Plan", Nora, with: h => h with { Unread = true });
        var two = w.Mail("Plan", Nora, with: h => h with { Unread = true });
        var three = w.Mail("Other", Omar, account: "b", with: h => h with { Unread = true });
        await w.OpenAsync(suite);
        await Task.Delay(200);
        w.Changes.Clear();
        var answer = new TaskCompletionSource();
        var groups = new System.Collections.Concurrent.ConcurrentBag<int>();
        w.Provider.BeforeApply = (change, _) => { groups.Add(change.Items.Count); return answer.Task; };
        w.Provider.Refuse = key => key == two.Key ? new(key, false, MailError.AccessDenied, "Not allowed.") : null;
        w.Provider.Announce = false;
        var apply = w.Box.ApplyAsync(new MailChange.SetUnread([one.Key, two.Key, three.Key, one.Key], false), None);
        await suite.Until(() => groups.Count == 2, "both accounts to be asked");
        suite.Equal("", string.Join(' ', await w.Ids(new(ScopeKind.Unread))), "a change shows before the service confirms it");
        suite.Equal("1 2", string.Join(' ', groups.Order()), "a change is sent once to each account, without repeats");
        // The service repeats its old state while the change is on its way.
        w.Provider.Put(w.Provider[one.Key]!);
        await w.Box.SyncAsync(None);
        suite.Check(!(await w.Box.HeaderAsync(one.Key, None))!.Unread, "a sync in between doesn't undo a waiting change");
        answer.SetResult();
        var results = await apply;
        suite.Equal("a/m1 True, a/m2 False AccessDenied, b/m3 True", string.Join(", ", results.Select(r => $"{r.Key} {r.Ok} {r.Error}".Trim())), "results keep the order of the request");
        suite.Equal("m2", string.Join(' ', await w.Ids(new(ScopeKind.Unread))), "only the refused item is rolled back");
        await suite.Until(() => w.Changes.Count(c => c.Updated.Count > 0) >= 3, "the events");
        var updates = w.Changes.Where(c => c.Updated.Count > 0).ToArray();
        suite.Equal("3 1", $"{updates[..^1].SelectMany(c => c.Updated).Distinct().Count()} {updates[^1].Updated.Count}", "events name the changed items, then the one that went back");
        suite.Equal(0L, w.Stored("SELECT count(*) FROM pending"), "nothing is left waiting");

        // Two changes to one message at once, the first refused.
        var first = new TaskCompletionSource();
        w.Provider.BeforeApply = (change, _) => change is MailChange.SetFlag ? first.Task : Task.CompletedTask;
        w.Provider.Refuse = null;
        var flag = w.Box.ApplyAsync(new MailChange.SetFlag([two.Key], new(FlagState.Flagged)), None);
        await suite.Until(() => w.Stored("SELECT count(*) FROM pending") == 1, "the flag to wait");
        await w.Box.ApplyAsync(new MailChange.SetCategories([two.Key], ["Green"]), None);
        first.SetException(new MailException(MailError.Rejected, "Refused."));
        await flag;
        suite.Check((await w.Box.HeaderAsync(two.Key, None)) is { Flag.State: FlagState.None, Categories: ["Green"] }, "undoing one change leaves a later one in place");

        // The disk fills up at the worst moment: the change is noted, but its message can't be written.
        w.Provider.BeforeApply = null;
        Execute(w, "CREATE TRIGGER full BEFORE INSERT ON header BEGIN SELECT RAISE(ABORT, 'full'); END");
        bool failed = false;
        try { await w.Box.ApplyAsync(new MailChange.SetUnread([two.Key], false), None); } catch (Microsoft.Data.Sqlite.SqliteException) { failed = true; }
        Execute(w, "DROP TRIGGER full");
        w.Provider.Put(w.Provider[two.Key]! with { Importance = Importance.High });
        await w.Box.SyncAsync(None);
        suite.Check(failed && (await w.Box.HeaderAsync(two.Key, None)) is { Unread: true, Importance: Importance.High } && w.Stored("SELECT count(*) FROM pending") == 0,
            "a change that couldn't be stored leaves no trace, in memory or on disk");

        w.Provider.Info = w.Provider.Info with { Capabilities = Capability.Read, Limitation = "Outlook is open read-only." };
        w.Changes.Clear();
        w.Provider.BeforeApply = (_, _) => throw new InvalidOperationException("must not be called");
        var refused = await w.Box.ApplyAsync(new MailChange.SetUnread([one.Key], true), None);
        suite.Check(refused is [{ Ok: false, Error: MailError.ReadOnly, Message: "Outlook is open read-only." }] && w.Changes.IsEmpty, "a read-only service is never asked and nothing flickers");
    }

    static void Execute(StoreWorld w, string sql)
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    static async Task Moves(Suite suite)
    {
        await using var w = new StoreWorld(suite, "moves");
        var item = w.Mail("Proof", Nora, body: "ochre", mid: "");
        var other = w.Mail("Second", Nora);
        w.Provider.Boxes[0] = w.Provider.Boxes[0] with { Total = 10, Unread = 0 };
        await w.OpenAsync(suite);
        string subject = await w.SubjectOf(item);
        w.Provider.Rekey = true;
        w.Provider.Announce = false;
        await Task.Delay(200);
        w.Changes.Clear();
        int fetched = w.Provider.Fetched.Count;
        var result = (await w.Box.ApplyAsync(new MailChange.Move([item.Key], "archive"), None)).Single();
        var moved = new MessageKey("a", "m1-moved");
        suite.Equal(moved, result.NewKey, "the new key is passed on");
        suite.Equal("m1-moved", string.Join(' ', await w.Ids(ListScope.Folder("a", "archive"))), "a moved message is listed under its new key");
        suite.Equal(null, await w.Box.HeaderAsync(item.Key, None), "the old key is gone");
        suite.Equal(subject, await w.Box.SubjectOfAsync(moved, None), "a re-keyed message without a Message-ID keeps its subject folder");
        suite.Equal("9 1", string.Join(' ', w.Box.Folders.Where(f => f.Id is "inbox" or "archive").Select(f => f.Total)), "folder counts follow a move at once");
        await suite.Until(() => w.Changes.Any(c => c.Added.Contains(moved) && c.Removed.Contains(item.Key)), "the event with both keys");
        await w.Box.SyncAsync(None);
        suite.Equal("m2 | m1-moved", string.Join(' ', await w.Ids(ListScope.Latest)) + " | " + string.Join(' ', await w.Ids(ListScope.Folder("a", "archive"))), "the sync that follows adds no duplicate");
        suite.Equal("m1-moved", await w.Find("ochre"), "a moved body stays searchable");
        suite.Equal(fetched, w.Provider.Fetched.Count, "a moved body isn't fetched again");

        // The sync overtakes the answer and delivers the new key first.
        w.Provider.BeforeApply = null;
        w.Provider.Announce = true;
        w.Provider.BeforeApply = async (change, _) =>
        {
            w.Provider.Remove(other.Key);
            w.Provider.Put(other with { Key = new("a", "m2-moved"), FolderId = "archive" });
            await w.Box.SyncAsync(None);
        };
        w.Provider.Refuse = key => new(key, true, NewKey: new("a", "m2-moved"));
        await w.Box.ApplyAsync(new MailChange.Move([other.Key], "archive"), None);
        suite.Equal("m1-moved m2-moved", string.Join(' ', (await w.Ids(ListScope.Folder("a", "archive"))).Order()), "a sync that overtakes the answer leaves one copy");
        w.Provider.BeforeApply = null;
        w.Provider.Refuse = null;

        await w.Box.ApplyAsync(new MailChange.Copy([moved], "inbox"), None);
        await suite.Until(() => w.Box.HeaderAsync(new("a", "m1-moved-copy"), None).Result != null, "the copy to arrive");
        suite.Check((await w.Box.HeaderAsync(moved, None))!.FolderId == "archive" && (await w.Box.HeaderAsync(new("a", "m1-moved-copy"), None))!.FolderId == "inbox", "a copy leaves the original where it was");
    }

    static async Task Uncertain(Suite suite)
    {
        await using var w = new StoreWorld(suite, "uncertain");
        var item = w.Mail("Keep me", Nora, body: "umber", with: h => h with { Unread = true });
        await w.OpenAsync(suite);
        string subject = await w.SubjectOf(item);
        w.Provider.BeforeApply = (_, _) => Task.FromException(new MailException(MailError.Offline, "No connection."));
        var failed = await w.Box.ApplyAsync(new MailChange.Purge([item.Key]), None);
        suite.Check(failed is [{ Ok: false, Error: MailError.Offline, Message: "No connection." }] && await w.Find("umber") == "m1" && await w.SubjectOf(item) == subject, "a deletion that fails brings back the message, its body and its subject");

        using var cancel = new CancellationTokenSource();
        w.Provider.BeforeApply = (_, token) => Task.Delay(Timeout.Infinite, token);
        var stuck = w.Box.ApplyAsync(new MailChange.SetUnread([item.Key], false), cancel.Token);
        await suite.Until(() => w.Stored("SELECT count(*) FROM pending") == 1, "the change to wait");
        cancel.Cancel();
        bool stopped = false;
        try { await stuck; } catch (OperationCanceledException) { stopped = true; }
        suite.Check(stopped && (await w.Box.HeaderAsync(item.Key, None))!.Unread, "a cancelled change is taken back");

        // The application dies with a deletion on its way: copy the files as they are at that moment, and open the copy.
        var never = w.Box.ApplyAsync(new MailChange.Purge([item.Key]), None);
        await suite.Until(() => w.Stored("SELECT count(*) FROM message WHERE gone=1") == 1, "the deletion to wait");
        string crashed = suite.Folder("crashed");
        foreach (string file in Directory.GetFiles(w.Directory))
        {
            using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var to = File.Create(Path.Combine(crashed, Path.GetFileName(file)));
            await from.CopyToAsync(to);
        }
        await using (var after = new Mailbox(w.Provider, new StoreFormats(), null, crashed, w.Clock))
        {
            await after.StartAsync(None);
            suite.Equal("Keep me", (await after.HeaderAsync(item.Key, None))?.Subject, "after a crash an unconfirmed deletion is not believed");
        }
        w.Provider.BeforeApply = null;
        var purged = await w.Box.ApplyAsync(new MailChange.Purge([item.Key]), None);
        suite.Check(purged[0].Ok && w.Stored("SELECT (SELECT count(*) FROM message) + (SELECT count(*) FROM body) + (SELECT count(*) FROM words)") == 0, "a confirmed deletion leaves no text behind");
        _ = never.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }
}

public sealed class StoreRecipientChecks : IChecks
{
    public string Area => "Store recipients";
    public int Minimum => 10;

    public async Task RunAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "recipients");
        await w.OpenAsync(suite);
        string Find(string text, int limit = 10) => string.Join(' ', w.Box.RecentRecipients(text, limit).Select(p => p.Address.Split('@')[0]));
        for (int i = 0; i < 3; i++) w.Box.RememberRecipients([Nora]);
        w.Box.RememberRecipients([Omar, new("", "not an address"), new("مُنى الأحمد", "mona@cove.example")]);
        suite.Equal("nora mona omar", Find(""), "frequent people come first, then ties by address");
        suite.Equal("nora / nora / nora / omar", $"{Find("had")} / {Find("nora@co")} / {Find("had nor")} / {Find("NAS")}", "any part of a name or address matches from its start");
        suite.Equal("", Find("adda"), "the middle of a name doesn't match");
        suite.Equal("mona", Find("منى الا"), "Arabic names match without tashkeel or hamza");
        suite.Equal("nora", Find("", 1), "the limit is kept");
        w.Clock.Advance(TimeSpan.FromDays(75));
        w.Box.RememberRecipients([Omar]);
        suite.Equal("omar nora mona", Find(""), "recent use outweighs old habit");
        w.Box.RememberRecipients([new("", "NORA@cove.example")]);
        suite.Equal("Nora Haddad <nora@cove.example>", w.Box.RecentRecipients("nora", 5).Single().ToString(), "a bare address keeps the name that is known");
        w.Box.ForgetRecipient("Mona@cove.example");
        suite.Equal("", Find("mona"), "a forgotten person is no longer suggested");
        string before = Find("");
        await w.Box.DisposeAsync();
        await w.OpenAsync(suite);
        suite.Equal("nora omar | " + before, "nora omar | " + Find(""), "recipients and their order survive a restart");
        suite.Equal("2", w.Stored("SELECT count(*) FROM recipient") + "", "forgetting removes the stored address");
    }
}
