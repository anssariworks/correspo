using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>The regular look for something new, and the connection as the rest of the app sees it.</summary>
public sealed class GraphMailWatchChecks : IChecks
{
    public string Area => "Graph mail · watching and connection";
    public int Minimum => 31;

    public async Task RunAsync(Suite suite)
    {
        await ChangedAsync(suite);
        await ConnectionAsync(suite);
        await WaitingAsync(suite);
        await TogetherAsync(suite);
        await ClosingAsync(suite);
    }

    static async Task TogetherAsync(Suite suite)
    {
        await using var world = new World();
        var items = Enumerable.Range(0, 12).Select(i => world.Mail("Mail " + i)).ToArray();
        TaskCompletionSource open = new();
        world.Graph.Gate = open.Task;
        var reading = items.Select(i => world.Provider.ContentAsync(world.Key(i), None)).ToArray();
        await suite.Until(() => world.Graph.Inside >= 4, "the first requests");
        await Task.Delay(120);
        suite.Equal(4, world.Graph.Inside, "Of twelve questions at the same time, four are on their way");
        open.SetResult();
        suite.Check((await world.Run(Task.WhenAll(reading))).Select(r => r.Mime!.Length).SequenceEqual(items.Select(i => i.Mime.Length)) && world.Graph.Peak == 4, "The others follow, and each has its own answer");
        open = new(); world.Graph.Gate = open.Task; int before = world.Graph.Inside;
        var busy = Enumerable.Range(0, 8).Select(_ => world.Provider.Client.GetAsync("me/mailFolders/inbox", None)).ToArray();
        await suite.Until(() => world.Graph.Inside >= before + 3, "the other requests"); await Task.Delay(120); int others = world.Graph.Inside - before;
        var opened = world.Provider.ContentAsync(world.Key(items[0]), None); await suite.Until(() => world.Graph.Inside > before + others, "the opened message");
        suite.Check(others == 3 && world.Graph.Inside == before + 4, "However much else is asked, one place stays free for the message the user opens"); open.SetResult(); await world.Run(Task.WhenAll([.. busy, opened]));
        world.Graph.Trouble = _ => new(Say: "");
        Graph.GraphException? silent = null;
        try { await world.Run(world.Provider.Client.GetAsync("me/mailFolders/inbox", None)); } catch (Graph.GraphException ex) { silent = ex; }
        suite.Check(silent is { Error: MailError.Rejected, Lost: false }, "Silence isn't an answer to a question");
    }

    static async Task ChangedAsync(Suite suite)
    {
        await using var world = new World(TimeSpan.FromSeconds(30));
        int told = 0;
        world.Provider.Changed += account => { if (account == "m365") Interlocked.Increment(ref told); };
        Task Pass(double minutes) => world.Run(Task.Delay(TimeSpan.FromMinutes(minutes), world.Clock));
        async Task<bool> Tells(double minutes) { await Pass(minutes); await Task.Delay(40); bool any = Volatile.Read(ref told) > 0; await world.SyncAsync(); Volatile.Write(ref told, 0); return any; }
        var project = world.Graph.Add("Harbour");
        var item = world.Mail("One");
        await Pass(2);
        suite.Check(told == 0, "Before the first sync there is nothing to compare with");
        await world.SyncAsync();
        world.Graph.Requests.Clear();
        suite.Check(!await Tells(20), "A quiet mailbox stays quiet");
        var asked = world.Graph.Requests.Where(r => !r.Inner).ToArray();
        suite.Check(asked.Length < 65, "Twenty quiet minutes cost about three requests a minute", asked.Length.ToString());
        suite.Check(world.Graph.All("GET", "me/mailFolders/inbox/messages/delta").Length >= 38 && world.Graph.All("GET", "me/mailFolders/archive/messages/delta").Length is > 1 and < 8, "The Inbox is asked twice a minute, the others every few minutes");
        suite.Check(world.Graph.All("GET", ".+/delta").Take(30).All(r => r.Prefer.Contains("odata.maxpagesize=1")), "Such a question brings back one item at most");

        world.Mail("New");
        suite.Check(await Tells(0.6), "New mail in the Inbox is noticed within half a minute");
        await world.SyncAsync();
        suite.Check(!await Tells(12), "Once synced, it isn't announced again");
        world.Mail("Filed by a rule", project.Id);
        suite.Check(!await Tells(0.6) | await Tells(6), "New mail in another folder is noticed within a few minutes");
        project.Name = "Harbour West";
        suite.Check(await Tells(6), "A folder that was renamed is noticed");
        world.Graph.Add("Another");
        suite.Check(await Tells(6), "A new folder is noticed");
        world.Graph.Destroy(item);
        suite.Check(await Tells(0.6), "A deleted message is noticed");
        world.Graph.Expire("inbox");
        suite.Check(await Tells(0.6), "A forgotten link is a reason to sync");

        world.Graph.Trouble = a => a.Path.EndsWith("/delta") ? new(Status: 500) : null;
        suite.Check(!await Fails(world, Pass(6)) && Volatile.Read(ref told) == 0, "An error is no news");
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        Volatile.Write(ref told, 0);

        // The copy in Sent Items takes a moment, and shouldn't have to wait for the next look at all folders.
        world.Graph.SentDelay = TimeSpan.FromSeconds(5);
        await world.Run(world.Provider.SubmitAsync(GraphMailSendingChecks.Message("0123456789abcdef0123456789abcdef"), None));
        var before = world.Clock.GetUtcNow();
        await world.Until(() => Volatile.Read(ref told) > 0, "the sent copy to be noticed");
        suite.Check(world.Clock.GetUtcNow() - before < TimeSpan.FromSeconds(20), "After sending, the copy is noticed within seconds", (world.Clock.GetUtcNow() - before).ToString());
    }

    static async Task<bool> Fails(World _, Task work) { try { await work; return false; } catch (MailException) { return true; } }

    static async Task ConnectionAsync(Suite suite)
    {
        await using var world = new World(TimeSpan.FromSeconds(30));
        List<Connection> heard = [];
        world.Provider.ConnectionChanged += c => { lock (heard) heard.Add(c); _ = world.Provider.Connection; };
        Task Pass(double minutes) => world.Run(Task.Delay(TimeSpan.FromMinutes(minutes), world.Clock));
        suite.Equal(Connection.Connecting, world.Provider.Connection, "At first nobody knows");
        await world.Until(() => world.Provider.Connection == Connection.Online, "the first look");
        suite.Check(world.Graph.Requests.Count == 1, "The connection shows itself without anybody asking for mail");
        await world.SyncAsync();
        world.Graph.Trouble = _ => new(Loss.Unsent);
        var problem = await world.Fails(() => world.SyncAsync());
        suite.Check(problem is { Error: MailError.Offline } && world.Provider.Connection == Connection.Offline, "Without a connection the provider is offline and says so in a sentence", problem?.Message);
        await Pass(3);
        world.Graph.Trouble = _ => null;
        await Pass(1);
        suite.Check(world.Provider.Connection == Connection.Online, "When the connection is back, so is the provider, without being asked");
        (world.Graph.Secret, world.SignIn.Renews) = ("other", false);
        await Pass(1);
        suite.Equal(Connection.SignInRequired, world.Provider.Connection, "A sign-in that no longer works is noticed by itself");
        world.SignIn.Renews = true;
        await Pass(1);
        suite.Equal(Connection.Online, world.Provider.Connection, "After signing in again it is online by itself");
        await suite.Until(() => { lock (heard) return heard.Count >= 5; }, "all events");
        lock (heard) suite.Check(heard.SequenceEqual([Connection.Online, Connection.Offline, Connection.Online, Connection.SignInRequired, Connection.Online]), "Each change was announced once and in order", string.Join(", ", heard));
    }

    static async Task WaitingAsync(Suite suite)
    {
        await using var world = new World();
        world.Mail("One");
        int first = 0;
        world.Graph.Trouble = a => first++ == 0 ? new(Status: 429, Wait: 45) : null;
        var from = world.Clock.GetUtcNow();
        await world.SyncAsync();
        suite.Check(world.Clock.GetUtcNow() - from >= TimeSpan.FromSeconds(45) && world.Wrong() == null, "Told to wait, it waits that long and goes on");
        world.Graph.Trouble = a => new(Status: 429, Wait: 1800);
        var problem = await world.Fails(() => world.SyncAsync());
        suite.Check(problem is { Error: MailError.Timeout } && world.Provider.Connection == Connection.Online, "A very long wait is told in a sentence and isn't a lost connection", problem?.Message);
        world.Graph.Requests.Clear();
        world.Graph.Trouble = _ => null;
        await world.Fails(() => world.SyncAsync());
        suite.Equal(0, world.Graph.Requests.Count, "Until the time is over nothing more is asked");
        world.Clock.Advance(TimeSpan.FromMinutes(31));
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "Then everything goes on");
    }

    static async Task ClosingAsync(Suite suite)
    {
        var world = new World(TimeSpan.FromSeconds(30));
        await world.SyncAsync();
        await world.DisposeAsync();
        world.Graph.Requests.Clear();
        world.Clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50);
        suite.Equal(0, world.Graph.Requests.Count, "Once closed, it asks for nothing more");
        bool refused = false;
        try { await world.Provider.FoldersAsync("m365", None); } catch (ObjectDisposedException) { refused = true; }
        suite.Check(refused, "And it doesn't answer any more");
        await world.DisposeAsync();
    }
}
