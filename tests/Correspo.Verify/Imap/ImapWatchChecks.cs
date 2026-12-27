using System.Diagnostics;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>New mail is announced without being asked for, few connections are used, and the way back is found after everything that can happen to a network.</summary>
sealed class ImapWatchChecks : IChecks
{
    public string Area => "Imap listening";
    public int Minimum => 25;

    public Task RunAsync(Suite s) => Task.WhenAll(AnnounceAsync(s), RenewAsync(s), PollAsync(s), SleepAsync(s), BackAsync(s), BesideAsync(s), RestAsync(s));

    static async Task AnnounceAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "idle", new Traits());
        w.Post("INBOX", "First");
        await w.SyncAsync();
        await s.Until(() => w.Server.Log.Any(l => l.EndsWith(" IDLE", StringComparison.Ordinal)), "listening");
        int before = w.Changes;
        var watch = Stopwatch.StartNew();
        w.Post("INBOX", "Second", minute: 1);
        await s.Until(() => w.Changes > before, "new mail in the Inbox is announced");
        s.Check(watch.ElapsedMilliseconds < 3000, "within seconds", watch.ElapsedMilliseconds + " ms");
        await w.SyncAsync();
        s.Equal("Inbox", w.FolderOf("Second"), "and is there when asked for");
        await Task.Delay(300);
        before = w.Changes;
        w.Server.Mail.Flag(w.Letter("First"), "\\Seen", true);
        await s.Until(() => w.Changes > before, "a message read elsewhere is announced");
        await Task.Delay(300);
        before = w.Changes;
        w.Server.CutAll();
        w.Post("INBOX", "Third", minute: 2);
        await s.Until(() => w.Changes > before, "a dropped connection is made again, and what came meanwhile is announced", 15);
        await w.SyncAsync();
        s.Check(w.Differences() == "" && w.Server.Open <= 3, "with three connections at most", w.Server.Open.ToString());
        before = w.Changes;
        await Task.Delay(1500);
        s.Equal(before, w.Changes, "silence when nothing happens");
    }

    /// <summary>Lets the time go on step by step, so that every timer of the provider can run in between.</summary>
    static async Task PassAsync(ImapClock clock, TimeSpan time)
    {
        for (var left = time; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(15))
        {
            for (int i = 0; i < 200 && clock.Waiting == 0; i++) await Task.Delay(5);
            clock.Advance(TimeSpan.FromSeconds(15));
            await Task.Delay(8);
        }
    }

    static async Task RenewAsync(Suite s)
    {
        var clock = new ImapClock(ImapWorld.Day);
        await using var w = new ImapWorld(s, "renew", new Traits(), clock);
        w.Server.Mail.Create("Work");
        await w.SyncAsync();
        await s.Until(() => w.Server.Said(" IDLE") > 0, "listening again");
        w.Server.ClearLog();
        await PassAsync(clock, TimeSpan.FromMinutes(31));
        int renewed = w.Server.Log.Count(l => l.EndsWith(" IDLE", StringComparison.Ordinal));
        s.Check(renewed is >= 8 and <= 12, "in half an hour IDLE is renewed long before a server would hang up", renewed.ToString());
        s.Check(w.Server.Said("AUTHENTICATE") == 0, "on the same connection");
        int before = w.Changes;
        w.Post("Work", "Filed elsewhere");
        await PassAsync(clock, TimeSpan.FromMinutes(4));
        s.Check(w.Changes == before + 1, "mail in another folder is noticed by its counters, once", (w.Changes - before).ToString());
    }

    static async Task PollAsync(Suite s)
    {
        var clock = new ImapClock(ImapWorld.Day);
        await using var w = new ImapWorld(s, "poll", new Traits { Idle = false, CondStore = false }, clock);
        w.Post("INBOX", "First");
        await w.SyncAsync();
        await PassAsync(clock, TimeSpan.FromMinutes(1));
        int before = w.Changes;
        w.Post("INBOX", "Second", minute: 1);
        await PassAsync(clock, TimeSpan.FromSeconds(75));
        s.Equal(before + 1, w.Changes, "without IDLE new mail is found within about a minute");
        s.Equal(0, w.Server.Said(" IDLE"), "and IDLE is never sent");
        before = w.Changes;
        await PassAsync(clock, TimeSpan.FromMinutes(21));
        s.Check(w.Changes - before == 2, "without change numbers a sync has a look every ten minutes", (w.Changes - before).ToString());
    }

    static async Task SleepAsync(Suite s)
    {
        var clock = new ImapClock(ImapWorld.Day);
        await using var w = new ImapWorld(s, "sleep", new Traits(), clock);
        w.Post("INBOX", "First");
        await w.SyncAsync();
        await s.Until(() => w.Server.Said(" IDLE") > 0, "listening before the PC sleeps");
        w.Server.ClearLog();
        // The server has long forgotten these connections, but nothing on this PC says so.
        clock.Jump(TimeSpan.FromHours(3));
        await PassAsync(clock, TimeSpan.FromSeconds(30));
        await s.Until(() => w.Server.Said("AUTHENTICATE") > 0, "after sleep the listening connection is a new one");
        await s.Until(() => w.Server.Said(" IDLE") > 0, "and listens");
        int before = w.Server.Said("AUTHENTICATE");
        await w.SyncAsync();
        s.Equal(before + 1, w.Server.Said("AUTHENTICATE"), "the sync doesn't trust its old connection either");
        w.Post("INBOX", "Second", minute: 1);
        await s.Until(() => w.Changes > 1, "and new mail is announced again");
    }

    static async Task BackAsync(Suite s)
    {
        var clock = new ImapClock(ImapWorld.Day);
        await using var w = new ImapWorld(s, "back", new Traits(), clock);
        await w.SyncAsync();
        w.Server.Down = true;
        await s.Until(() => w.Provider.Connection == Connection.Offline, "offline is noticed", 15);
        List<double> tries = [];
        int seen = w.Server.Turned;
        for (int i = 0; i < 80; i++)
        {
            await PassAsync(clock, TimeSpan.FromSeconds(15));
            for (int n = 0; n < 20 && clock.Waiting == 0; n++) await Task.Delay(5);
            if (w.Server.Turned != seen) { seen = w.Server.Turned; tries.Add((clock.GetUtcNow() - ImapWorld.Day).TotalSeconds); }
        }
        s.Check(tries.Count is >= 8 and <= 25, "in twenty minutes offline it tries a few times, with growing waits", string.Join(' ', tries.Select(t => t.ToString("0"))));
        w.Server.Down = false;
        w.Post("INBOX", "Meanwhile");
        int before = w.Changes;
        await PassAsync(clock, TimeSpan.FromMinutes(3));
        s.Check(w.Provider.Connection == Connection.Online && w.Changes > before, "the way back is found alone, with news of what came meanwhile", w.Provider.Connection.ToString());
        s.Equal("Online,Offline,Online", string.Join(',', w.States), "told once each");
    }

    /// <summary>Opening a message while a first sync of a large mailbox is under way.</summary>
    static async Task BesideAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "beside", new Traits());
        for (int i = 0; i < 900; i++) w.Post("INBOX", $"Mail {i}", minute: i);
        await w.SyncAsync(1);
        w.Server.Pause = TimeSpan.FromSeconds(2);
        w.Server.Break("BODYSTRUCTURE", Fault.Slow, times: 3);
        var sync = w.SyncAsync();
        await s.Until(() => w.Server.Said("BODYSTRUCTURE") > 1, "a slow sync is under way");
        var key = w.Key("Mail 899");
        await w.Provider.ContentAsync(key, default);
        var watch = Stopwatch.StartNew();
        await w.Provider.ContentAsync(key, default); await w.DoAsync(new MailChange.SetUnread([key], false));
        s.Check(watch.ElapsedMilliseconds < 500 && !sync.IsCompleted, "a message opens and changes without waiting for the sync", watch.ElapsedMilliseconds + " ms");
        s.Check(w.Server.Open <= 3, "still on three connections", w.Server.Open.ToString());
        await sync; await w.SyncAsync();
        s.Equal("", w.Differences(), "and the sync ends well");

        var big = Enumerable.Range(0, 6).Select(_ => w.Provider.ContentAsync(key, default)).ToArray();
        await Task.WhenAll(big);
        s.Check(w.Server.Open <= 3, "many readers share one connection");
        using var gone = new CancellationTokenSource(100);
        w.Server.Break("BODY.PEEK", Fault.Slow);
        bool stopped = false;
        watch.Restart();
        try { await w.Provider.ContentAsync(key, gone.Token); } catch (OperationCanceledException) { stopped = true; }
        s.Check(stopped && watch.ElapsedMilliseconds < 1000, "a reader who leaves doesn't wait", watch.ElapsedMilliseconds + " ms");
        s.Check((await w.Provider.ContentAsync(key, default)).Mime!.Length > 0, "and the next one is served");
        w.Server.Break("BODY.PEEK", Fault.CutInAnswer);
        s.Check((await w.Provider.ContentAsync(key, default)).Mime!.AsSpan().SequenceEqual(w.Letter("Mail 899").Bytes), "a message cut in the middle is asked for again and complete");
        w.Server.Break("BODY.PEEK", Fault.CutInAnswer, times: 2);
        s.Equal(MailError.Offline, (await ImapChecks.Trouble(() => w.Provider.ContentAsync(key, default)))?.Error, "cut twice it is an error, never half a message");
    }

    /// <summary>Closing the app in the middle of things.</summary>
    static async Task RestAsync(Suite s)
    {
        var w = new ImapWorld(s, "rest", new Traits());
        for (int i = 0; i < 400; i++) w.Post("INBOX", $"Mail {i}", minute: i);
        await w.SyncAsync(1);
        w.Server.Pause = TimeSpan.FromSeconds(4);
        w.Server.Break("BODYSTRUCTURE", Fault.Slow, times: 3);
        var sync = ImapChecks.Trouble(() => w.SyncAsync());
        await Task.Delay(200);
        var watch = Stopwatch.StartNew();
        await w.Provider.DisposeAsync();
        s.Check(watch.ElapsedMilliseconds < 3500, "closing doesn't wait for a slow server", watch.ElapsedMilliseconds + " ms");
        Exception? ended = null;
        try { ended = await sync; } catch (Exception ex) { ended = ex; }
        s.Check(ended is MailException or OperationCanceledException or ObjectDisposedException, "whoever was waiting is told", ended?.GetType().Name);
        int before = w.Changes;
        w.Post("INBOX", "After");
        await Task.Delay(200);
        s.Equal(before, w.Changes, "nothing is announced after closing");
        await w.DisposeAsync();
    }
}
