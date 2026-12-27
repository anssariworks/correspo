using System.Diagnostics;
using System.Text.Json.Nodes;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

public sealed class GraphMailSyncChecks : IChecks
{
    public string Area => "Graph mail · sync";
    public int Minimum => 53;

    public async Task RunAsync(Suite suite)
    {
        await FirstAsync(suite);
        await LaterAsync(suite);
        await FoldersAsync(suite);
        await DraftsAsync(suite);
        await OddAnswersAsync(suite);
        await CursorAsync(suite);
        await MeetingsAsync(suite);
        await NamedAsync(suite);
        await LargeAsync(suite);
    }

    static async Task FirstAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var drawings = world.Graph.Add("Drawings", project.Id);
        for (int i = 0; i < 130; i++) world.Mail("Inbox " + i);
        for (int i = 0; i < 12; i++) { world.Mail("Sent " + i, "sentitems", Mira, [Layla]); world.Mail("Drawing " + i, drawings.Id); world.Mail("Bin " + i, "deleteditems"); }
        var pages = await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.View.Count == 166, "A first sync brings every message of every folder", world.Wrong());
        var first = pages[0].Upserts;
        suite.Check(first.Count == 50 && first.All(h => h.FolderId == "inbox") && first[0].Subject == "Inbox 129" && first.Select(h => h.Received).SequenceEqual(first.Select(h => h.Received).OrderDescending()), "The first page is small and holds the newest mail of the Inbox");
        suite.Check(pages.TakeWhile(p => p.Upserts.All(h => h.FolderId == "inbox")).Sum(p => p.Upserts.Count) == 130, "The whole Inbox comes before anything else");
        suite.Check(pages[0].Reset && pages.Skip(1).All(p => !p.Reset), "Only the first page says that everything starts over");
        suite.Check(pages[^1] is { More: false } && pages.SkipLast(1).All(p => p.More), "Only the last page says that it is the last");
        suite.Check(pages.All(p => p.Upserts.Count <= 100) && pages.All(p => p.Total >= p.Done) && pages[0].Total == 166, "Pages are bounded and say how much is left");
        suite.Check(world.Graph.Peak <= 4, "Never more than four requests at a time");
        suite.Check(world.Graph.All("GET", "me/mailFolders/.+/messages/delta").Where(r => r.Query.Contains("select")).All(r => r.Query.Contains("$orderby=receivedDateTime%20desc")), "The first reading asks for the newest first");

        world.Graph.Requests.Clear();
        var second = await world.SyncAsync();
        suite.Check(second is [{ Upserts.Count: 0, Removed.Count: 0, More: false, Reset: false }], "Nothing new means one empty page");
        suite.Check(world.Graph.Requests.Count(r => !r.Inner) <= 6, "Asking eleven folders whether anything is new takes a handful of requests", world.Graph.Requests.Count(r => !r.Inner).ToString());
        suite.Check(world.Graph.Offences.Count == 0, "Every request kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
    }

    static async Task LaterAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var items = Enumerable.Range(0, 8).Select(i => world.Mail("Inbox " + i)).ToArray();
        var old = world.Mail("Filed", project.Id);
        await world.SyncAsync();

        var fresh = world.Mail("New");
        world.Graph.Touch(items[0], i => i.Fields["flag"] = new JsonObject { ["flagStatus"] = "flagged" });
        var pages = await world.SyncAsync();
        suite.Check(pages.SelectMany(p => p.Upserts).Select(h => h.Subject).Order().SequenceEqual(["Inbox 0", "New"]) && world.Seen(items[0])!.Flag.State == FlagState.Flagged && world.Seen(fresh) != null, "A later sync brings only what is new or changed");

        await world.ApplyAsync(new MailChange.SetUnread([world.Key(items[1])], false));
        await world.SyncAsync();
        suite.Check(world.Seen(items[1]) is { Unread: false, Subject: "Inbox 1", AttachmentNames.Count: 0 } read && read.From == Layla, "A change reported with an id and little else is completed before it is passed on");

        foreach (var (what, item, target) in new[] { ("into a folder that is read later", items[2], project.Id), ("into a folder that was read before", old, "inbox"), ("to Deleted Items", items[3], "deleteditems") })
        {
            world.Graph.Shift(item, target);
            pages = await world.SyncAsync();
            suite.Check(pages.All(p => p.Removed.Count == 0) && world.Seen(item)!.FolderId == target && world.Seen(item)!.Key.Id == item.Lasting, $"A message moved {what} keeps its key and is never reported as removed");
        }

        world.Graph.Destroy(items[4]);
        world.Graph.Shift(items[5], "archive");
        var another = world.Mail("Newer");
        pages = await world.SyncAsync();
        var removing = pages.Single(p => p.Removed.Count > 0);
        suite.Check(removing.Removed.SequenceEqual([items[4].Lasting]) && pages.IndexOf(removing) > pages.FindLastIndex(p => p.Upserts.Count > 0) && world.Seen(another) != null, "A deleted message is reported after everything else");
        suite.Equal(null, world.Wrong(), "The picture is right after all of it");

        world.Graph.Shift(items[6], "archive");
        world.Graph.Shift(items[6], "inbox");
        world.Graph.Shift(items[7], "archive");
        world.Graph.Destroy(items[7]);
        pages = await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Seen(items[6])!.FolderId == "inbox" && pages.SelectMany(p => p.Removed).SequenceEqual([items[7].Lasting]), "Moved there and back, and moved then deleted, both end well", world.Wrong());

        // Exchange keeps deleted messages for a while in a place that no folder list shows.
        world.Graph.Shift(items[6], FakeGraph.Recoverable);
        await world.SyncAsync();
        suite.Check(world.Seen(items[6]) == null, "A message that can only be recovered counts as deleted");
    }

    static async Task FoldersAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var inner = world.Graph.Add("Inner", project.Id);
        var stays = world.Mail("Moves out", inner.Id);
        var goes = world.Mail("Goes with it", inner.Id);
        var inbox = world.Mail("Inbox");
        await world.SyncAsync();

        var made = world.Graph.Add("Brand new");
        world.Graph.Shift(inbox, made.Id);
        var pages = await world.SyncAsync();
        suite.Check(world.Seen(inbox)!.FolderId == made.Id && pages.All(p => p.Removed.Count == 0), "A message in a folder that was made since then is found there");

        world.Graph.Shift(stays, "archive");
        world.Graph.Drop(project.Id);
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Removals.SequenceEqual([goes.Lasting]), "When folders were deleted, only what went with them is removed", world.Wrong());

        // The folder goes while the sync is on its way to it.
        var doomed = world.Graph.Add("Doomed");
        var safe = world.Mail("Rescued", doomed.Id);
        await world.SyncAsync();
        world.Graph.Trouble = a =>
        {
            if (a.Path != $"me/mailFolders/{doomed.Id}/messages/delta" || world.Graph.Places.All(p => p != doomed)) return null;
            world.Graph.Shift(safe, "inbox"); world.Graph.Drop(doomed.Id);
            return null;
        };
        await world.SyncAsync();
        world.Graph.Trouble = _ => null;
        suite.Check(world.Seen(safe)?.FolderId == "inbox" && world.Wrong() == null, "A folder deleted during the sync takes nothing with it that was moved out", world.Wrong());
        await world.SyncAsync();
        suite.Equal(null, world.Wrong(), "The next sync finds nothing left to put right");

        world.Graph.FolderPage = 2;
        var many = Enumerable.Range(0, 7).Select(i => world.Graph.Add("Sub " + i, made.Id)).ToArray();
        var deep = world.Mail("Deep", world.Graph.Add("Deeper", many[5].Id).Id);
        await world.SyncAsync();
        suite.Check(world.Seen(deep) != null && world.Wrong() == null, "Folder lists that come in pages are read to their end", $"{world.Wrong()} {(await world.Run(world.Provider.FoldersAsync("m365", None))).Count}/{world.Graph.Places.Count}");
    }

    static async Task DraftsAsync(Suite suite)
    {
        await using var world = new World();
        const string Token = "0123456789abcdef0123456789abcdef", Mark = "String {7f0c5f0e-3b1e-4a57-9a53-5b7c1c0f6e21} Name CorrespoToken";
        var mine = world.Mail("My draft", "drafts", Mira, [Layla], draft: true);
        var marked = world.Mail("On its way", "drafts", Mira, [Layla], draft: true, with: i => i.Extra[Mark] = Token);
        var unmarked = world.Mail("Just made", "drafts", Mira, [Layla], draft: true, mime: m => m.MessageId = Token + "@cove.example");
        await world.SyncAsync();
        suite.Check(world.View.Values.Select(h => h.Subject).SequenceEqual(["My draft"]), "Drafts that exist only while Correspo sends stay out of the list", string.Join(", ", world.View.Values.Select(h => h.Subject)));
        world.Graph.Touch(marked, i => i.Fields["isDraft"] = false);
        world.Graph.Shift(marked, "sentitems");
        world.Graph.Destroy(unmarked);
        var pages = await world.SyncAsync();
        suite.Check(world.Seen(marked) is { FolderId: "sentitems", Outgoing: true } && pages.All(p => p.Removed.Count == 0), "Once sent, the message is there, and what was never shown isn't reported as removed");
    }

    static async Task OddAnswersAsync(Suite suite)
    {
        await using (var world = new World())
        {
            world.Graph.Repeats = true;
            var items = Enumerable.Range(0, 70).Select(i => world.Mail("Inbox " + i)).ToArray();
            var pages = await world.SyncAsync();
            foreach (var i in items.Take(5)) world.Graph.Touch(i, _ => { });
            world.Graph.Destroy(items[9]);
            pages.AddRange(await world.SyncAsync());
            suite.Check(world.Wrong() == null && pages.All(p => p.Upserts.Select(h => h.Key).Distinct().Count() == p.Upserts.Count && p.Removed.Distinct().Count() == p.Removed.Count), "Items the service reports twice count once", world.Wrong());
        }
        foreach (bool strict in new[] { false, true })
        {
            await using var world = new World();
            (world.Graph.Expands, world.Graph.Strict) = (false, strict);
            var item = world.Mail("Answered", with: i => i.Extra["Integer 0x1081"] = "102");
            world.Mail("Filed", "archive");
            await world.SyncAsync();
            suite.Check(world.Seen(item)!.Replied && world.Wrong() == null, $"When the list of changes {(strict ? "refuses to bring" : "leaves out")} extended properties, they are asked for");
        }
    }

    static async Task CursorAsync(Suite suite)
    {
        await using var world = new World();
        var items = Enumerable.Range(0, 60).Select(i => world.Mail("Inbox " + i)).ToArray();
        await world.SyncAsync();
        string good = world.Cursor!;
        await world.RestartAsync();
        world.Graph.Destroy(items[3]);
        world.Graph.Shift(items[4], "archive");
        world.Graph.Requests.Clear();
        var pages = await world.SyncAsync();
        suite.Check(world.Wrong() == null && pages.All(p => !p.Reset) && world.Graph.All("GET", ".+delta").All(r => !r.Query.Contains("$select")), "After a restart the cursor alone is enough to go on", world.Wrong());

        foreach (var (what, bad) in new (string, string?)[] { ("lost", null), ("empty", ""), ("cut off", good[..^40]), ("altered", good.Replace("inbox", "inbix")), ("from another program", "a:12345") })
        {
            world.Cursor = bad;
            world.Graph.Destroy(world.Graph.In("inbox")[0]);
            pages = await world.SyncAsync();
            suite.Check(pages[0].Reset && pages.Count(p => p.Reset) == 1 && world.Wrong() == null, $"A cursor that is {what} means a complete pass", world.Wrong());
        }
        await using var other = new Graph.GraphProvider(Owner with { Id = "second" }, world.SignIn, world.Clock, world.Graph, TimeSpan.FromDays(30));
        SyncPage? first = null;
        await world.Run(Task.Run(async () => { await foreach (var page in other.SyncAsync("second", world.Cursor, None)) first ??= page; }));
        suite.Check(first!.Reset, "The cursor of another account isn't used");
    }

    static bool Right(World world, (Item Item, ItemKind Kind)[] mail) => world.Wrong() == null && mail.All(m => world.Seen(m.Item)?.Kind == m.Kind);
    static (Item, ItemKind)[] Post(World world) => [(world.Meeting("Annulé : chantier", "Canceled", said: "meetingCancelled"), ItemKind.MeetingCancelled), (world.Meeting("Baustelle", "Request", "eventMessageRequest", "meetingRequest"), ItemKind.MeetingRequest),
        (world.Meeting("Zugesagt: Baustelle", "Resp.Pos", "eventMessageResponse", "meetingAccepted"), ItemKind.MeetingResponse), (world.Meeting("Passed on", "Notification.Forward", folder: "archive"), ItemKind.MeetingResponse), (world.Mail("Canceled: the order"), ItemKind.Mail)];

    /// <summary>A service that refuses to say what a meeting message is still gives its class, and no message is left out over it.</summary>
    static async Task MeetingsAsync(Suite suite)
    {
        const string Asking = "eventMessage/meetingMessageType";
        await using (var world = new World())
        {
            var mail = Post(world);
            await world.SyncAsync();
            suite.Check(Right(world, mail) && world.Graph.All("GET", ".+/messages/delta").Where(r => r.Query.Contains("select")).All(r => Uri.UnescapeDataString(r.Query).Contains("microsoft.graph." + Asking)), "Meeting messages are recognised by what they are, and mail that reads like one is mail", world.Wrong());
        }
        foreach (bool strict in new[] { false, true })
        {
            await using var world = new World();
            (world.Graph.Casts, world.Graph.Strict, world.Graph.Expands) = (false, strict, !strict);
            var mail = Post(world);
            var read = mail[0].Item1;
            await world.SyncAsync();
            suite.Check(Right(world, mail), $"Refused the question, the service is asked without it, and the kinds are right{(strict ? ", also when it brings no classes in a list" : "")}", world.Wrong());
            suite.Equal(1, world.Graph.Requests.Count(r => Uri.UnescapeDataString(r.Query).Contains(Asking)), $"The question isn't asked again in this session{(strict ? " either" : "")}");
            await world.RestartAsync();
            world.Graph.Requests.Clear();
            world.Graph.Touch(read, i => { });
            await world.ApplyAsync(new MailChange.SetUnread([world.Key(mail[1].Item1)], false));
            var pages = await world.SyncAsync();
            suite.Check(Right(world, mail) && pages.All(p => !p.Reset) && world.Graph.Requests.Count(r => Uri.UnescapeDataString(r.Query).Contains(Asking)) is 1 or 2, $"The next session finds out for itself when it completes one message, and loses nothing{(strict ? " either" : "")}", $"{world.Wrong()} {world.Graph.Requests.Count(r => Uri.UnescapeDataString(r.Query).Contains(Asking))}");
        }
    }

    /// <summary>A cursor from a version that took meeting messages for mail. The service names them once, by their ids.</summary>
    static async Task NamedAsync(Suite suite)
    {
        await using var world = new World();
        var mail = Post(world);
        var many = Enumerable.Range(0, 30).Select(i => world.Meeting("Rendez-vous " + i, "Request", "eventMessageRequest", "meetingRequest")).ToArray();
        await world.SyncAsync();
        void Earlier()
        {
            var state = Graph.GraphMailState.Decode(Owner.Id, world.Cursor)!;
            state.Kinds = false;
            world.Cursor = state.Encode(Owner.Id);
            foreach (var id in world.View.Keys.ToArray()) world.View[id] = world.View[id] with { Kind = ItemKind.Mail };
        }
        Earlier();
        await world.RestartAsync();
        world.Graph.MostListed = 7;
        world.Graph.Requests.Clear();
        bool Asks(Asked r) => r.Path == "me/messages" && r.Query.Contains("filter");
        var pages = await world.SyncAsync();
        suite.Check(Right(world, mail) && many.All(m => world.Seen(m)!.Kind == ItemKind.MeetingRequest) && pages.All(p => p.Upserts.Count + p.Removed.Count == 0 && !p.Reset), "An index from before is told once which messages are meeting messages, and nothing is read again", world.Wrong());
        suite.Check(world.Graph.Requests.Where(Asks).All(r => r.Query.Contains("$select=id&") || r.Query.Contains("select=id")) && world.Graph.Requests.Count(r => r.Path.StartsWith("me/messages/")) == 0, "Only their ids are asked for");
        world.Graph.Requests.Clear();
        await world.SyncAsync();
        await world.RestartAsync();
        await world.SyncAsync();
        suite.Equal(0, world.Graph.Requests.Count(Asks), "The question is never asked again");

        Earlier();
        world.Graph.Trouble = r => Asks(r) ? new(Status: 400) : null;
        var fresh = world.Mail("New mail");
        pages = await world.SyncAsync();
        suite.Check(pages[^1] is { More: false } && world.Seen(fresh) != null && world.Provider.Connection == Connection.Online, "A service that can't answer it doesn't hold up the mail");
        world.Graph.Trouble = _ => null;
        world.Graph.Requests.Clear();
        await world.SyncAsync();
        suite.Equal(0, world.Graph.Requests.Count(Asks), "It isn't asked at every sync then");
        await world.RestartAsync();
        await world.SyncAsync();
        suite.Check(Right(world, mail), "And the next start asks again", world.Wrong());
        suite.Check(world.Graph.Offences.Count == 0, "Every request about meeting messages kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
    }

    static async Task LargeAsync(Suite suite)
    {
        await using var world = new World();
        for (int i = 0; i < 6000; i++) world.Mail("Message " + i, i % 3 == 0 ? "archive" : "inbox", text: "x");
        var time = Stopwatch.StartNew();
        await world.SyncAsync();
        suite.Metric("first sync of 6,000 messages", $"{time.Elapsed.TotalSeconds:N1} s, cursor of {world.Cursor!.Length / 1024:N0} KB");
        suite.Check(world.Wrong() == null && time.Elapsed.TotalSeconds < 25, "Thousands of messages arrive in a reasonable time", world.Wrong() ?? time.Elapsed.ToString());
        suite.Check(world.Cursor.Length < 6000 * 20, "The cursor takes a few characters for each message", world.Cursor.Length.ToString());
    }
}
