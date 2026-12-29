using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>Interruptions, forgotten links and answers that fail or say nothing. Whatever happens, nothing the user has may ever be reported as removed.</summary>
public sealed class GraphMailTroubleChecks : IChecks
{
    public string Area => "Graph mail · sync in trouble";
    public int Minimum => 65;

    public async Task RunAsync(Suite suite)
    {
        await InterruptedAsync(suite);
        await MovingAsync(suite);
        await FailuresAsync(suite);
        await ExpiredAsync(suite);
        await SilentAsync(suite);
        await PartlyAsync(suite);
        await SignInAsync(suite);
    }

    static Item[] Fill(World world)
    {
        var project = world.Graph.Add("Harbour");
        return [.. Enumerable.Range(0, 330).Select(i => world.Mail("Mail " + i, i % 5 == 4 ? "archive" : i % 5 == 3 ? project.Id : "inbox", mime: i % 40 == 0 ? m => m.Body = new MimeKit.BodyBuilder { TextBody = "x", Attachments = { { "a.txt", new byte[] { 1 } } } }.ToMessageBody() : null))];
    }

    static async Task InterruptedAsync(Suite suite)
    {
        int total;
        await using (var world = new World()) { Fill(world); total = (await world.SyncAsync()).Count; }
        suite.Check(total > 5, "The mailbox takes several pages", total.ToString());
        List<string> wrong = [];
        for (int stop = 1; stop < total; stop++)
        {
            await using var world = new World();
            Fill(world);
            await world.SyncAsync(stop);
            await world.RestartAsync();
            var rest = await world.SyncAsync();
            int starts = world.Graph.All("GET", "me/mailFolders/inbox/messages/delta").Count(r => r.Query.Contains("$select"));
            if (world.Wrong() is { } problem) wrong.Add($"after {stop}: {problem}");
            if (rest.Any(p => p.Reset) || starts != 1) wrong.Add($"after {stop} it started over");
            if (world.Removals.Count > 0) wrong.Add($"after {stop} it removed something");
        }
        suite.Check(wrong.Count == 0, "Closed after any page, the next start goes on where it was", string.Join(" | ", wrong.Take(4)));

        wrong.Clear();
        for (int stop = 1; stop < total; stop++)
        {
            await using var world = new World();
            var items = Fill(world);
            await world.SyncAsync(stop);
            await world.RestartAsync();
            // While the program was closed: from read to unread folders and back, gone, new, and a new folder.
            world.Graph.Shift(items[0], "archive"); world.Graph.Shift(items[4], "inbox"); world.Graph.Shift(items[225], "deleteditems"); world.Graph.Shift(items[229], world.Graph.Add("New one").Id);
            world.Graph.Destroy(items[226]); world.Graph.Destroy(items[9]);
            var fresh = world.Mail("Fresh");
            await world.SyncAsync();
            if (world.Wrong() is { } problem) wrong.Add($"after {stop}: {problem}");
            if (world.Removals.Except([items[226].Lasting, items[9].Lasting]).Any()) wrong.Add($"after {stop} it removed too much");
        }
        suite.Check(wrong.Count == 0, "What changed while it was closed in the middle of the first pass is right in the end", string.Join(" | ", wrong.Take(4)));
    }

    static async Task MovingAsync(Suite suite)
    {
        // A message can slip from a folder that is still to be read into one that has been read already.
        List<string> wrong = [];
        for (int at = 1; at < 14; at++)
        {
            await using var world = new World();
            var items = Fill(world);
            int seen = 0;
            world.Graph.Trouble = a =>
            {
                if (++seen == at) { world.Graph.Shift(items[4], "inbox"); world.Graph.Shift(items[3], "sentitems"); world.Graph.Shift(items[2], "junkemail"); }
                return null;
            };
            await world.SyncAsync();
            if (world.Wrong() is { } problem) wrong.Add($"at {at}: {problem}");
            if (world.Removals.Count > 0) wrong.Add($"at {at} something was removed");
        }
        suite.Check(wrong.Count == 0, "Messages that move during the first pass are found, whenever they move", string.Join(" | ", wrong.Take(4)));
    }

    static readonly (string Name, Mishap Mishap)[] failures = [("no connection", new(Loss.Unsent)), ("cut off", new(Loss.Before)), ("answer lost", new(Loss.After)), ("error 500", new(Status: 500)), ("error 503", new(Status: 503)), ("too many requests", new(Status: 429, Wait: 7)),
        ("a long wait", new(Status: 429, Wait: 900)), ("refused", new(Status: 403)), ("not found", new(Status: 404)), ("bad request", new(Status: 400)), ("nothing at all", new(Say: "")), ("not JSON", new(Say: "<html>")), ("an empty object", new(Say: "{}")), ("an empty list", new(Say: "{\"value\":[]}"))];

    /// <summary>Each request of a sync fails in each way, once and then for as long as the sync lasts.</summary>
    static async Task FailuresAsync(Suite suite)
    {
        var runs = failures.SelectMany(f => new[] { false, true }.Select(lasting => (f.Name, f.Mishap, Lasting: lasting))).ToArray();
        var results = await Task.WhenAll(runs.Select(run => Task.Run(async () =>
        {
            List<string> wrong = [];
            int failed = 0;
            for (int at = 1; at <= 60; at++)
            {
                await using var world = new World();
                var items = Fill(world);
                await world.SyncAsync();
                for (int i = 1; i < 6; i++) world.Graph.Touch(items[i], _ => { });
                world.Graph.Destroy(items[10]); world.Graph.Shift(items[11], "archive"); world.Graph.Shift(items[14], "inbox"); world.Mail("Fresh", mime: m => m.Body = new MimeKit.BodyBuilder { TextBody = "x", Attachments = { { "b.txt", new byte[] { 1 } } } }.ToMessageBody());
                int seen = 0;
                world.Graph.Trouble = a =>
                {
                    // Losing an answer is something that happens to a whole batch. An odd answer of a batch as a whole is one of its own.
                    if (a.Inner && (run.Mishap.Loss != Loss.None || run.Mishap.Say is "" or "<html>")) return null;
                    int now = ++seen;
                    return now == at || run.Lasting && now > at ? run.Mishap : null;
                };
                var problem = await world.Fails(() => world.SyncAsync());
                if (problem != null) failed++;
                if (world.Removals.Except([items[10].Lasting]).Any()) wrong.Add($"request {at}: something was removed that is still there");
                // Where only one message couldn't be looked up, its removal waits for the next sync.
                if (problem == null && seen >= at && !run.Lasting && world.Wrong() is { } half && half != "left over Mail 10; ") wrong.Add($"request {at}: it ended well but {half}");
                if (problem is { Message: var said } && (said.Length < 15 || said.Contains('{') || said.Contains("Exception"))) wrong.Add($"request {at}: «{said}»");
                bool over = seen < at;
                world.Graph.Trouble = _ => null;
                world.Clock.Advance(TimeSpan.FromMinutes(20));
                await world.SyncAsync();
                if (world.Wrong() is { } left) wrong.Add($"request {at}: afterwards {left}");
                if (over) break;
            }
            return (run, wrong, failed);
        })));
        foreach (var (run, wrong, failed) in results)
            suite.Check(wrong.Count == 0 && (failed > 0 || !run.Lasting), $"Any request that meets {run.Name}{(run.Lasting ? " and goes on doing so" : "")} costs time but no mail", wrong.Count == 0 ? "It was never noticed" : $"{wrong.Count}: {string.Join(" | ", wrong.Take(3))}");
    }

    static async Task ExpiredAsync(Suite suite)
    {
        foreach (var (what, status, code) in new[] { ("410", 410, "syncStateNotFound"), ("a refusal that names the reason", 400, "SyncStateNotFound"), ("410 with another reason", 410, "resyncRequired"), ("a refusal without a known reason", 400, "ErrorInvalidUrlQuery") })
        {
            await using var world = new World();
            var items = Fill(world);
            await world.SyncAsync();
            world.Graph.Expiry = (status, code);
            world.Graph.Expire("inbox");
            world.Graph.Destroy(items[0]); world.Graph.Shift(items[1], "archive"); world.Graph.Shift(items[4], "inbox"); world.Mail("Fresh");
            world.Graph.Requests.Clear();
            var pages = await world.SyncAsync();
            suite.Check(world.Wrong() == null && world.Removals.SequenceEqual([items[0].Lasting]) && pages.All(p => !p.Reset), $"A forgotten link ({what}): what was deleted meanwhile is found, and nothing else is lost", world.Wrong());
            suite.Check(world.Graph.All("GET", ".+delta").Where(r => r.Query.Contains("$select")).All(r => r.Path.Contains("inbox")), $"A forgotten link ({what}): only that folder is read again");
        }
        await using (var world = new World())
        {
            var items = Fill(world);
            await world.SyncAsync();
            await world.RestartAsync();
            world.Clock.Advance(TimeSpan.FromDays(40));
            world.Graph.ExpireAll();
            world.Graph.Destroy(items[7]); world.Graph.Shift(items[8], "deleteditems");
            await world.SyncAsync();
            suite.Check(world.Wrong() == null && world.Removals.SequenceEqual([items[7].Lasting]), "After a long absence every link is forgotten, and the picture is right all the same", world.Wrong());
        }
        // Forgotten in the middle of a first reading, and again in the middle of the second.
        List<string> wrong = [];
        for (int stop = 1; stop < 7; stop++)
        {
            await using var world = new World();
            var items = Fill(world);
            await world.SyncAsync(stop);
            await world.RestartAsync();
            world.Graph.ExpireAll();
            world.Graph.Destroy(items[229]); world.Graph.Destroy(items[227]);
            await world.SyncAsync(1);
            await world.RestartAsync();
            world.Graph.ExpireAll();
            world.Graph.Destroy(items[222]);
            await world.SyncAsync();
            if (world.Wrong() is { } problem) wrong.Add($"after {stop}: {problem}");
        }
        suite.Check(wrong.Count == 0, "Links forgotten during a first pass don't leave anything behind", string.Join(" | ", wrong.Take(4)));
    }

    static async Task SilentAsync(Suite suite)
    {
        await using var world = new World();
        var items = Fill(world);
        // The answer has the right form and says that a full folder is empty.
        world.Graph.Trouble = a => a.Is("GET", "me/mailFolders/inbox/messages/delta") ? new(Say: "{\"value\":[],\"@odata.deltaLink\":\"https://graph.microsoft.com/v1.0/me/mailFolders/inbox/messages/delta?$deltatoken=0.0.d..\"}") : null;
        suite.Check(await world.Fails(() => world.SyncAsync()) != null && world.View.Count > 0, "A full folder that is said to be empty isn't believed, and the others still arrive");
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "Afterwards everything is there");

        foreach (var elsewhere in new[] { "https://elsewhere.example/v1.0/me/messages", "http://graph.microsoft.com/v1.0/me/messages" })
        {
            world.Graph.Trouble = a => a.Is("GET", "me/mailFolders/archive/messages/delta") ? new(Say: "{\"value\":[],\"@odata.nextLink\":\"" + elsewhere + "\"}") : null;
            suite.Check(await world.Fails(() => world.SyncAsync()) is { Error: MailError.Rejected } && world.Graph.Offences.Count == 0, $"A link to {elsewhere.Split("/v1")[0]} isn't followed");
        }
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "And it doesn't stay in the way");

        world.Graph.Add("Conversation history").Others = 12;
        world.Cursor = null;
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Cursor != null, "A folder that counts items that aren't mail doesn't keep the sync from finishing", world.Wrong());

        // A folder list that forgets one.
        string full = "";
        world.Graph.Trouble = a => a.Is("GET", "me/mailFolders") ? new(Say: full) : null;
        full = $$"""{"value":[{"id":"inbox","displayName":"Posteingang","childFolderCount":0,"totalItemCount":1,"unreadItemCount":0}]}""";
        await world.Fails(() => world.SyncAsync());
        suite.Check(world.Removals.Count == 0, "A folder list with gaps doesn't cost the messages of the folders it forgot");
        full = """{"value":[]}""";
        suite.Check(await world.Fails(() => world.Provider.FoldersAsync("m365", None)) != null && await world.Fails(() => world.SyncAsync()) != null && world.Removals.Count == 0, "An empty folder list is an error, not an empty mailbox");
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "And again everything is there");

        world.Graph.Trouble = a => a.Is("GET", "me/mailFolders/.+/childFolders") ? new(Status: 500) : null;
        world.Graph.Add("Child", world.Graph.Places.First(p => p.Name == "Harbour").Id);
        suite.Check(await world.Fails(() => world.Provider.FoldersAsync("m365", None)) != null, "A part of the tree that can't be read makes the list fail instead of coming short");
        world.Graph.Trouble = a => a.Path == "me/mailFolders/archive" ? new(Status: 404) : null;
        suite.Check((await world.Run(world.Provider.FoldersAsync("m365", None))).Any(f => f.Kind == FolderKind.Sent), "A mailbox without an archive lists its other folders");
    }

    static async Task PartlyAsync(Suite suite)
    {
        await using var world = new World(TimeSpan.FromSeconds(30));
        var items = Fill(world);
        await world.SyncAsync();
        world.Graph.Trouble = a => a.Is("GET", "me/mailFolders/archive/messages/delta") ? new(Status: 500) : null;
        var fresh = world.Mail("Fresh");
        world.Graph.Shift(items[4], "junkemail");
        var problem = await world.Fails(() => world.SyncAsync());
        suite.Check(problem != null && world.Seen(fresh) != null && world.Seen(items[4])?.FolderId == "junkemail" && world.Removals.Count == 0, "One folder in trouble is reported, and the others are up to date");
        suite.Check(problem!.Message.Contains("\u201CArchiv\u201D", StringComparison.Ordinal), "and the message says which folder", problem.Message);
        int told = 0; void Hear(string _) => Interlocked.Increment(ref told); world.Provider.Changed += Hear;
        world.Mail("While the archive can't be read"); await world.Run(Task.Delay(TimeSpan.FromSeconds(90), world.Clock)); await Task.Delay(40); world.Provider.Changed -= Hear;
        suite.Check(told > 0, "New mail in the Inbox is still noticed while another folder is in trouble");

        world.Graph.Trouble = a => a.Is("GET", "me/messages/.+") && a.Path.Contains(items[6].Lasting) ? new(Status: 500) : null;
        world.Graph.Touch(items[6], i => i.Fields["isRead"] = true);
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(items[5])], true));
        world.Graph.Shift(items[6], "junkemail"); world.Graph.Shift(items[6], "inbox");
        var other = world.Mail("After it");
        await world.SyncAsync();
        suite.Check(world.Seen(other) != null && world.Seen(items[6]) != null, "One message that can't be read doesn't hold up its folder");
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "It is right as soon as it can be read again, although nothing more happened to it");
        world.Graph.Trouble = a => a.Is("GET", "me/messages/.+/attachments") ? new(Status: 500) : null;
        var full = world.Mail("With a file", mime: m => m.Body = new MimeKit.BodyBuilder { TextBody = "x", Attachments = { { "c.txt", new byte[] { 1 } } } }.ToMessageBody());
        await world.SyncAsync();
        suite.Check(world.Seen(full) is { AttachmentNames.Count: 0 }, "A message whose files can't be listed arrives without their names");
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Check(world.Seen(full)!.AttachmentNames.SequenceEqual(["c.txt"]), "The names follow as soon as they can be listed");
        world.Graph.Requests.Clear();
        await world.SyncAsync();
        suite.Check(world.Graph.Count("GET", "me/messages/.+") == 0, "After that nobody asks about them again");

        // A service that brings changes only as ids, and one of the messages can't be read at that moment.
        world.Graph.Expands = false;
        var unlucky = world.Mail("Unlucky");
        world.Graph.Trouble = a => a.Is("GET", "me/messages/.+") && a.Path.Contains(unlucky.Lasting) ? new(Status: 500) : null;
        world.Cursor = null;
        await world.SyncAsync();
        world.Graph.Trouble = _ => null;
        await world.SyncAsync();
        suite.Check(world.Seen(unlucky) != null && world.Wrong() == null, "A new message that couldn't be read at first isn't forgotten", world.Wrong());

        using var stop = new CancellationTokenSource();
        bool stopped = false;
        world.Cursor = null;
        try { await foreach (var page in world.Provider.SyncAsync("m365", null, stop.Token)) stop.Cancel(); }
        catch (OperationCanceledException) { stopped = true; }
        suite.Check(stopped, "A sync that is told to stop, stops");
    }

    static async Task SignInAsync(Suite suite)
    {
        await using var world = new World();
        var items = Fill(world);
        await world.SyncAsync();
        world.Graph.Secret = "second";
        world.Mail("Fresh");
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.SignIn.Renewed is > 0 and <= 4 && world.Provider.Connection == Connection.Online, "A sign-in that ran out is renewed once, and the sync goes on", world.SignIn.Renewed.ToString());

        (world.Graph.Secret, world.SignIn.Renews) = ("third", false);
        var problem = await world.Fails(() => world.SyncAsync());
        suite.Check(problem is { Error: MailError.SignInRequired } && world.Provider.Connection == Connection.SignInRequired && world.Removals.Count == 0, "A sign-in that is refused for good is told as such");
        world.SignIn.Refusal = new(MailError.SignInRequired, "Sign in to Microsoft 365 again.");
        problem = await world.Fails(() => world.SyncAsync());
        suite.Check(problem is { Error: MailError.SignInRequired, Message: "Sign in to Microsoft 365 again." }, "What the sign-in says itself reaches the user");
        (world.SignIn.Refusal, world.SignIn.Renews) = (null, true);
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Provider.Connection == Connection.Online, "After signing in again everything goes on");
    }
}
