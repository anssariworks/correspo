using System.Text;
using System.Text.Json.Nodes;
using MimeKit;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

public sealed class GraphMailChangeChecks : IChecks
{
    public string Area => "Graph mail · changes and receipts";
    public int Minimum => 85;

    public async Task RunAsync(Suite suite)
    {
        await StatesAsync(suite);
        await PlacesAsync(suite);
        await PartlyAsync(suite);
        await LostAsync(suite);
        await PurgeAsync(suite);
        await ReceiptsAsync(suite);
        await ReceiptTroubleAsync(suite);
        foreach (var guard in new[] { (403, "ErrorAccessDenied"), (400, "ErrorInvalidPropertySet"), (405, "ErrorMethodNotAllowed"), (409, "ErrorIrresolvableConflict"), (422, "ErrorUnprocessable"), (501, "NotImplemented") }) await GuardedAsync(suite, guard);
        await LoudAsync(suite);
        await GuardedTroubleAsync(suite);
    }

    static async Task StatesAsync(Suite suite)
    {
        await using var world = new World();
        var items = Enumerable.Range(0, 45).Select(i => world.Mail("Mail " + i)).ToArray();
        MessageKey[] keys = [.. items.Select(world.Key)];
        var results = await world.ApplyAsync(new MailChange.SetUnread(keys, false));
        suite.Check(results.Length == 45 && results.All(r => r.Ok) && results.Select(r => r.Key).SequenceEqual(keys) && items.All(i => i.Read), "Forty-five messages are marked as read, each with an outcome in the order of the request");
        suite.Equal(6, world.Graph.Count("POST", @"\$batch"), "Messages are changed twenty at a time");
        await world.ApplyAsync(new MailChange.SetUnread([keys[0]], true));
        suite.Check(!items[0].Read, "Marked as unread again");
        suite.Check((await world.ApplyAsync(new MailChange.SetUnread([keys[0], keys[0]], false))) is [{ Ok: true }], "A message named twice has one outcome");

        var due = new DateTimeOffset(2026, 3, 27, 0, 0, 0, TimeSpan.FromHours(4));
        var reminder = new DateTimeOffset(2026, 3, 27, 9, 15, 0, TimeSpan.FromHours(4));
        foreach (var flag in new[] { new FollowUp(FlagState.Flagged, due, reminder), new FollowUp(FlagState.Flagged, due), new FollowUp(FlagState.Flagged), new FollowUp(FlagState.Flagged, null, reminder), new FollowUp(FlagState.Complete), FollowUp.None })
        {
            var result = await world.ApplyAsync(new MailChange.SetFlag([keys[1], keys[2]], flag));
            await world.SyncAsync();
            suite.Check(result.All(r => r.Ok) && world.Seen(items[1])!.Flag == flag && world.Seen(items[2])!.Flag == flag, $"A flag comes back as it was set: {flag.State}{(flag.Due != null ? ", due" : "")}{(flag.Reminder != null ? ", reminder" : "")}", world.Seen(items[1])!.Flag.ToString());
        }
        // Taking the old flag off works, and putting the new one on is refused at first.
        await world.ApplyAsync(new MailChange.SetFlag([keys[2]], new(FlagState.Flagged, due))); int refusals = 0; var plain = new FollowUp(FlagState.Flagged);
        world.Graph.Trouble = a => a.Method == "PATCH" && a.Body?["flag"]?["flagStatus"]?.ToString() == "flagged" && refusals++ == 0 ? new(Status: 409) : null;
        var second = await world.ApplyAsync(new MailChange.SetFlag([keys[2]], plain)); world.Graph.Trouble = _ => null; await world.SyncAsync();
        suite.Check(second.All(r => r.Ok) && refusals == 2 && world.Seen(items[2])!.Flag == plain, "A flag that gets a new date never ends without any flag because of one refusal", $"{refusals}, {world.Seen(items[2])!.Flag}");
        await world.ApplyAsync(new MailChange.SetCategories([keys[1]], ["Client", " Site ", "client", ""]));
        await world.SyncAsync();
        suite.Check(world.Seen(items[1])!.Categories.SequenceEqual(["Client", "Site"]), "Categories are set once each");
        await world.ApplyAsync(new MailChange.SetCategories([keys[1]], []));
        await world.SyncAsync();
        suite.Check(world.Seen(items[1])!.Categories.Count == 0, "Categories can be taken off again");
        // Given elsewhere since this device last looked.
        items[1].Fields["categories"] = new JsonArray("Client", "Proofs"); await world.ApplyAsync(new MailChange.SetCategories([keys[1]], ["Client", "Site"], ["Client"])); await world.SyncAsync();
        suite.Equal("Client, Proofs, Site", string.Join(", ", world.Seen(items[1])!.Categories.Order()), "A category given here leaves the one that was given elsewhere");
        await world.ApplyAsync(new MailChange.SetCategories([keys[1]], ["Site"], ["Client", "Site"])); await world.SyncAsync();
        suite.Equal("Proofs, Site", string.Join(", ", world.Seen(items[1])!.Categories.Order()), "And taking one off takes off only that");
        suite.Check(world.Graph.Offences.Count == 0, "Every request kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
    }

    static async Task PlacesAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var items = Enumerable.Range(0, 30).Select(i => world.Mail("Mail " + i)).ToArray();
        await world.SyncAsync();
        var results = await world.ApplyAsync(new MailChange.Move([.. items.Take(25).Select(world.Key)], project.Id));
        suite.Check(results.All(r => r.Ok && r.NewKey == null) && world.Graph.In(project.Id).Length == 25, "Messages are moved and keep their keys");
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Removals.Count == 0, "The sync agrees", world.Wrong());
        suite.Check((await world.ApplyAsync(new MailChange.Move([world.Key(items[0])], project.Id)))[0].Ok, "Moving a message to where it is already changes nothing and works");
        suite.Check((await world.ApplyAsync(new MailChange.Copy([world.Key(items[1])], "archive"))) is [{ Ok: true, NewKey: null }] && world.Graph.In("archive").Length == 1 && items[1].Folder == project.Id, "A copy is made, and the message stays");
        suite.Check((await world.ApplyAsync(new MailChange.Move([world.Key(items[1])], "nowhere"))) is [{ Ok: false, Error: MailError.NotFound, Message: "That folder no longer exists." }], "A folder that doesn't exist is named as the reason");
        suite.Check((await world.ApplyAsync(new MailChange.Move([world.Key(items[1])], "outbox"))) is [{ Ok: false, Error: MailError.Invalid }], "Nothing is moved into the Outbox");
        // The folder is deleted between the look at the list and the move.
        var doomed = world.Graph.Add("Doomed");
        world.Graph.Trouble = a => { if (a.Path.EndsWith("/move")) world.Graph.Drop(doomed.Id); return null; };
        suite.Check((await world.ApplyAsync(new MailChange.Move([world.Key(items[26])], doomed.Id))) is [{ Ok: false, Message: "That folder no longer exists." }] && items[26].Folder == "inbox", "A folder that goes at the last moment is told apart from a message that is gone");
    }

    static async Task PartlyAsync(Suite suite)
    {
        await using var world = new World();
        var items = Enumerable.Range(0, 24).Select(i => world.Mail("Mail " + i)).ToArray();
        MessageKey[] keys = [.. items.Select(world.Key)];
        world.Graph.Destroy(items[3]);
        world.Graph.Trouble = a => a.Method == "PATCH" && a.Path.Contains(items[4].Lasting) ? new(Status: 409) : a.Method == "PATCH" && a.Path.Contains(items[5].Lasting) ? new(Status: 403) : null;
        var results = await world.ApplyAsync(new MailChange.SetUnread([.. keys, new("other", "elsewhere-1")], false));
        suite.Check(results[3] is { Ok: false, Error: MailError.NotFound } && results[4] is { Ok: false, Error: MailError.Conflict } && results[5] is { Ok: false, Error: MailError.AccessDenied } && results[24] is { Ok: false, Error: MailError.NotFound }, "Gone, changed elsewhere, forbidden and foreign are told apart, one by one");
        suite.Check(results.Count(r => r.Ok) == 21 && items.Count(i => i.Read) == 21, "The others are done, and their outcome says so");
        suite.Check(results.Where(r => !r.Ok).All(r => r.Message is { Length: > 15 } m && !m.Contains(r.Key.Id) && r.Error != null), "Each failure has a sentence of its own");

        int busy = 0;
        world.Graph.Trouble = a => a.Method == "PATCH" && a.Path.Contains(items[7].Lasting) && busy++ < 2 ? new(Status: 429, Wait: 20) : null;
        var before = world.Clock.GetUtcNow();
        results = await world.ApplyAsync(new MailChange.SetCategories(keys[6..9], ["Site"]));
        suite.Check(results.All(r => r.Ok) && busy == 3 && world.Clock.GetUtcNow() - before >= TimeSpan.FromSeconds(40), "One message told to wait inside a batch is tried again after that time", (world.Clock.GetUtcNow() - before).ToString());
        suite.Check(world.Graph.All("PATCH", ".+").Count(r => r.Path.Contains(items[6].Lasting)) == 2, "The others of its batch aren't repeated");

        foreach (bool done in new[] { false, true })
        {
            int failed = 0;
            world.Graph.Trouble = a => a.Method == "PATCH" && a.Path.Contains(items[8].Lasting) && failed++ == 0 ? new(Status: 500, Done: done) : null;
            results = await world.ApplyAsync(new MailChange.SetCategories(keys[6..9], ["Again"]));
            suite.Check(results.All(r => r.Ok) && failed == 2, $"One message that fails inside a batch {(done ? "after" : "before")} the work is tried once more");
        }

        int out1 = 0;
        world.Graph.Trouble = a => a.Method == "PATCH" && a.Path.Contains(items[8].Lasting) && out1++ == 0 ? new(Status: 401) : null;
        suite.Check((await world.ApplyAsync(new MailChange.SetCategories(keys[6..9], ["Signed"]))).All(r => r.Ok), "A sign-in that runs out inside a batch is renewed without a word");
        world.Graph.Trouble = a => a.Method == "PATCH" && a.Path.Contains(items[8].Lasting) ? new(Status: 503) : null;
        results = await world.ApplyAsync(new MailChange.SetCategories(keys[6..9], ["Busy"]));
        suite.Check(results is [{ Ok: true }, { Ok: true }, { Ok: false, Error: MailError.Timeout }] && world.Provider.Connection == Connection.Online, "One message the service can't deal with isn't a lost connection");

        // The connection goes after the first of two batches.
        int batches = 0;
        world.Graph.Trouble = a => a.Path == "$batch" && a.Body!.ToJsonString().Contains("PATCH") && ++batches > 1 ? new(Loss.Unsent) : null;
        results = await world.ApplyAsync(new MailChange.SetCategories([.. keys.Where(k => k != keys[3])], ["Late"]));
        suite.Check(results.Take(20).All(r => r.Ok) && results.Skip(20).All(r => r is { Ok: false, Error: MailError.Offline }) && world.Provider.Connection == Connection.Offline, "When the connection goes in the middle, what was done counts as done");
        world.Graph.Trouble = a => a.Path == "$batch" ? new(Status: 401) : null;
        results = await world.ApplyAsync(new MailChange.SetCategories(keys[..2], ["Late"]));
        suite.Check(results.All(r => r is { Ok: false, Error: MailError.SignInRequired }), "Being signed out is the outcome of every message");
    }

    /// <summary>Every request of every change loses its answer once, before or after the work was done. What is reported has to be what the mailbox holds.</summary>
    static async Task LostAsync(Suite suite)
    {
        (string Name, Func<World, MessageKey, MailChange> Make, Func<World, Item, bool> Done)[] changes =
        [
            ("Marking as read", (_, k) => new MailChange.SetUnread([k], false), (_, i) => i.Read), ("A flag", (_, k) => new MailChange.SetFlag([k], new(FlagState.Flagged)), (_, i) => (string)i.Fields["flag"]!["flagStatus"]! == "flagged" && i.Fields["flag"]!["dueDateTime"] == null),
            ("Moving", (_, k) => new MailChange.Move([k], "archive"), (_, i) => i.Folder == "archive"), ("Deleting for good", (_, k) => new MailChange.Purge([k]), (w, i) => !w.Graph.Places.Any(p => p.Id == i.Folder)),
            ("Copying", (_, k) => new MailChange.Copy([k], "archive"), (w, _) => w.Graph.In("archive").Length == 1), ("Refusing a receipt", (_, k) => new MailChange.AnswerReceipt([k], false), (_, i) => i.Extra.Any(e => e.Value == "answered"))
        ];
        foreach (var (name, make, done) in changes)
        {
            List<string> wrong = [];
            foreach (var loss in new[] { Loss.Unsent, Loss.Before, Loss.After })
                foreach (bool toBin in new[] { false, true })
                    for (int at = 1; at < 12; at++)
                    {
                        await using var world = new World();
                        world.Graph.DeleteToBin = toBin;
                        var item = world.Mail("Mail", with: i => { i.Fields["isReadReceiptRequested"] = true; i.Fields["flag"] = JsonNode.Parse("""{"flagStatus":"flagged","dueDateTime":{"dateTime":"2026-03-20T00:00:00","timeZone":"UTC"}}"""); });
                        int seen = 0;
                        world.Graph.Trouble = a => !a.Inner && ++seen == at ? new(loss) : null;
                        ItemResult? result = null;
                        var problem = await world.Fails(async () => result = (await world.Provider.ApplyAsync(make(world, world.Key(item)), None))[0]);
                        bool ok = result?.Ok == true;
                        if (ok != done(world, item) && !(result is { Ok: false, Message: var m } && (name == "Copying" && m!.Contains("isn't certain") || name == "Deleting for good"))) wrong.Add($"{loss} at {at}: reported {ok}, {result?.Message ?? problem?.Message}");
                        if (world.Graph.OwnReceipts > 0) wrong.Add($"{loss} at {at}: Exchange sent a receipt");
                        if (seen < at) break;
                    }
            suite.Check(wrong.Count == 0, $"{name}: with an answer lost anywhere, the outcome says what really happened", string.Join(" | ", wrong.Take(4)));
        }
    }

    static async Task PurgeAsync(Suite suite)
    {
        foreach (bool toBin in new[] { false, true })
        {
            await using var world = new World();
            world.Graph.DeleteToBin = toBin;
            var items = Enumerable.Range(0, 22).Select(i => world.Mail("Mail " + i, i < 2 ? "deleteditems" : "inbox", with: m => m.Fields["isReadReceiptRequested"] = i == 5)).ToArray();
            await world.SyncAsync();
            world.Graph.Destroy(items[7]);
            var results = await world.ApplyAsync(new MailChange.Purge([.. items.Select(world.Key)]));
            await world.SyncAsync();
            suite.Check(results.Count(r => r.Ok) == 21 && results[7] is { Error: MailError.NotFound } && world.View.Count == 0 && world.Graph.In("deleteditems").Length == 0, $"Deleting for good leaves nothing behind{(toBin ? ", also when the service puts it into Deleted Items first" : "")}", world.Wrong());
            suite.Equal(0, world.Graph.OwnReceipts, $"Throwing away an unread message sends no receipt{(toBin ? " either way" : "")}");
        }
        // The phone took one out of Deleted Items after this PC had last heard from the mailbox.
        await using var two = new World(); var stays = two.Mail("Brought back on the phone", "deleteditems"); var goes = two.Mail("Really gone", "deleteditems"); await two.SyncAsync(); string bin = two.Seen(goes)!.FolderId; two.Graph.Shift(stays, "inbox");
        MessageKey[] both = [two.Key(stays), two.Key(goes)]; var done = await two.ApplyAsync(new MailChange.Purge(both, both.ToDictionary(k => k, _ => bin)));
        suite.Check(done is [{ Ok: false, Error: MailError.Conflict, Message: { } why }, { Ok: true }] && why.Contains("moved on another device", StringComparison.Ordinal) && two.Graph.In("inbox").Length == 1 && two.Graph.In("deleteditems").Length == 0, "What was taken out of the folder on another device isn't deleted for good, and the rest is", string.Join(", ", done.Select(r => $"{r.Ok} {r.Message}")));
    }

    static Item Asking(World world, string subject = "Please confirm", string folder = "inbox", string to = "Receipts <receipts@beacon.example>") => world.Mail(subject, folder, mime: m => { m.Headers.Add(HeaderId.DispositionNotificationTo, to); m.MessageId = "asks@post.example"; });

    static async Task ReceiptsAsync(Suite suite)
    {
        await using var world = new World();
        var asks = Asking(world);
        var plain = world.Mail("Plain");
        await world.SyncAsync();
        suite.Check(world.Seen(asks)!.ReadReceiptRequested, "The question arrives with the message");
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks), world.Key(plain)], false));
        await world.SyncAsync();
        suite.Check(world.Graph is { OwnReceipts: 0, Deliveries.Count: 0 } && asks.Read && world.Seen(asks) is { Unread: false, ReadReceiptRequested: true }, "Marking as read sends nothing, and the question stays open");
        suite.Check(world.Graph.All("PATCH", "me/messages/.+").Where(r => r.Path.Contains(asks.Lasting)).Select(r => r.Body!.AsObject()).ToArray() is [var first, var then] && first["isReadReceiptRequested"]?.GetValue<bool>() == false && !first.ContainsKey("isRead")
            && then["isRead"]?.GetValue<bool>() == true, "The request is taken off first, and only then is the message marked as read");
        suite.Check(!world.Graph.All("PATCH", "me/messages/.+").Single(r => r.Path.Contains(plain.Lasting)).Body!.AsObject().ContainsKey("singleValueExtendedProperties"), "A message that asks for nothing gets no note");
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], true));
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], false));
        await world.RestartAsync();
        await world.SyncAsync();
        suite.Check(world.Seen(asks)!.ReadReceiptRequested && world.Graph.OwnReceipts == 0, "It is still open after unread, read and a restart");

        var result = await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true));
        suite.Check(result is [{ Ok: true }] && world.Graph.Deliveries is [var receipt] && receipt.Everybody.SequenceEqual(["receipts@beacon.example"]) && receipt.From == Mira.Address, "A yes sends one receipt to the address that asked for it", result[0].Message + string.Join("\n", world.Graph.Requests.TakeLast(12).Select(r => $"{r.Method} {r.Path} {r.Body?.ToJsonString()}")));
        var mime = Encoding.UTF8.GetString(world.Graph.Deliveries[0].Copy.Mime);
        suite.Check(mime.Contains("multipart/report") && mime.Contains("disposition-notification") && mime.Contains("asks@post.example"), "It is a real receipt that names the message");
        await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true));
        await world.RestartAsync();
        await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true));
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], true));
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], false));
        await world.SyncAsync();
        suite.Check(world.Graph is { OwnReceipts: 0, Deliveries.Count: 1 } && !world.Seen(asks)!.ReadReceiptRequested, "The answer is final: no second receipt, also after a restart");

        var refuse = Asking(world, "Refused");
        suite.Check((await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(refuse)], false))) is [{ Ok: true }], "A no is accepted");
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(refuse)], false));
        await world.SyncAsync();
        suite.Check(world.Graph is { OwnReceipts: 0, Deliveries.Count: 1 } && !world.Seen(refuse)!.ReadReceiptRequested, "A no sends nothing, and nobody asks again");

        var junk = Asking(world, "Junk", "junkemail");
        suite.Check((await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(junk)], true))) is [{ Ok: false, Error: MailError.Invalid, Message: "Receipts aren't sent for junk mail." }] && world.Graph.Deliveries.Count == 1, "Junk mail gets no receipt");
        var inside = world.Mail("From a colleague", with: i => i.Fields["isReadReceiptRequested"] = true);
        await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(inside)], true));
        suite.Check(world.Graph.Deliveries is [_, var second] && second.Everybody.SequenceEqual([Layla.Address]), "Without a header the receipt goes to the sender");
        suite.Check(world.Graph.Deliveries.All(d => !d.Receipt), "A receipt doesn't ask for a receipt");
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Graph.In("drafts").Length == 0, "Nothing is left in Drafts", world.Wrong());
    }

    /// <summary>The answer yes with an answer lost at each step, asked again and again by an impatient user.</summary>
    static async Task ReceiptTroubleAsync(Suite suite)
    {
        List<string> wrong = [];
        var runs = from loss in new Mishap[] { new(Loss.Unsent), new(Loss.Before), new(Loss.After), new(Status: 503), new(Status: 503, Done: true) } from at in Enumerable.Range(1, 11) select (loss, at);
        await Parallel.ForEachAsync(runs, async (run, _) =>
        {
            await using var world = new World(TimeSpan.FromSeconds(30));
            world.Graph.SentDelay = TimeSpan.FromSeconds(4);
            var asks = Asking(world);
            await world.SyncAsync();
            int seen = 0;
            world.Graph.Trouble = a => !a.Inner && ++seen == run.at ? run.loss : null;
            await world.Fails(() => world.Provider.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true), None));
            world.Graph.Trouble = _ => null;
            await world.Fails(() => world.Provider.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true), None));
            for (int i = 0; i < 12 && (world.Graph.Deliveries.Count == 0 || !asks.Extra.ContainsValue("answered")); i++)
            {
                await world.Run(Task.Delay(TimeSpan.FromMinutes(1), world.Clock));
                await world.Fails(() => world.Provider.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true), None));
            }
            await world.Run(Task.Delay(TimeSpan.FromMinutes(12), world.Clock));
            lock (wrong) if (world.Graph.Deliveries.Count != 1 || world.Graph.OwnReceipts > 0 || !asks.Extra.ContainsValue("answered") || world.Graph.In("drafts").Length + world.Graph.In("deleteditems").Length > 0)
                wrong.Add($"{run.loss} at {run.at}: {world.Graph.Deliveries.Count} sent, {world.Graph.In("drafts").Length} drafts left");
        });
        suite.Check(wrong.Count == 0, "With an answer lost at any step and an impatient user, exactly one receipt goes out", string.Join(" | ", wrong.Take(4)));
    }

    static readonly string[] notesOnly = ["singleValueExtendedProperties"], everything = ["singleValueExtendedProperties", "isReadReceiptRequested"];

    /// <summary>From the end of 2026 the service refuses notes in messages that aren't drafts. What Correspo would have noted there stays on this PC.</summary>
    static async Task GuardedAsync(Suite suite, (int Status, string Code) guard)
    {
        string when = $" (refused with {guard.Status})";
        await using var world = new World(directory: suite.Folder("graph-notes-" + guard.Status));
        (world.Graph.Guarded, world.Graph.Guard) = (notesOnly, guard);
        var asks = Asking(world); var refuse = Asking(world, "Refused"); var plain = world.Mail("Plain"); var tossed = Asking(world, "Tossed");
        await world.SyncAsync();
        suite.Check((await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks), world.Key(plain)], false))).All(r => r.Ok) && asks.Read && plain.Read && world.Graph.OwnReceipts == 0, "Without a note, a message that asks is still marked as read, and nothing is sent" + when);
        await world.RestartAsync(); await world.SyncAsync();
        suite.Check(world.Seen(asks) is { Unread: false, ReadReceiptRequested: true } && world.Seen(plain)!.ReadReceiptRequested == false, "The question stays open, also after a restart" + when);
        suite.Check((await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true))) is [{ Ok: true }] && world.Graph.Deliveries.Count == 1, "A yes sends one receipt" + when);
        await world.RestartAsync();
        await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true)); await world.SyncAsync();
        suite.Check(world.Graph is { OwnReceipts: 0, Deliveries.Count: 1 } && !world.Seen(asks)!.ReadReceiptRequested, "That answer is final, also after a restart" + when);
        suite.Check((await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(refuse)], false))) is [{ Ok: true }], "A no is accepted" + when);
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(refuse)], false)); await world.RestartAsync(); await world.SyncAsync();
        suite.Check(world.Graph is { OwnReceipts: 0, Deliveries.Count: 1 } && world.Seen(refuse) is { Unread: false, ReadReceiptRequested: false }, "A no sends nothing, and nobody asks again" + when);
        suite.Check((await world.ApplyAsync(new MailChange.Purge([world.Key(tossed)]))) is [{ Ok: true }] && world.Graph.OwnReceipts == 0, "An unread message that asks can be deleted for good without a word to its sender" + when);

        DateTimeOffset due = new(2026, 3, 27, 0, 0, 0, TimeSpan.FromHours(4)), reminder = new(2026, 3, 27, 9, 15, 0, TimeSpan.FromHours(4));
        foreach (var flag in new[] { new FollowUp(FlagState.Flagged, due, reminder), new FollowUp(FlagState.Flagged, due), new FollowUp(FlagState.Flagged, null, reminder), new FollowUp(FlagState.Complete), FollowUp.None, new FollowUp(FlagState.Flagged, due, reminder) })
        {
            var result = await world.ApplyAsync(new MailChange.SetFlag([world.Key(plain)], flag)); await world.RestartAsync(); await world.SyncAsync();
            if (!result[0].Ok || world.Seen(plain)!.Flag != flag) suite.Check(false, "A flag and its reminder" + when, $"{flag}: {world.Seen(plain)!.Flag} {result[0].Message}");
        }
        suite.Check(world.Seen(plain)!.Flag.Reminder == reminder, "A flag comes back as it was set, and its reminder stays here" + when);
        world.Graph.Touch(plain, i => { i.Extra["Boolean {00062008-0000-0000-C000-000000000046} Id 0x8503"] = "true"; i.Extra["SystemTime {00062008-0000-0000-C000-000000000046} Id 0x8502"] = "2026-04-02T06:00:00Z"; });
        await world.SyncAsync();
        suite.Check(world.Seen(plain)!.Flag.Reminder == new DateTimeOffset(2026, 4, 2, 6, 0, 0, TimeSpan.Zero), "A reminder that Outlook sets later wins over the one kept here" + when, world.Seen(plain)!.Flag.ToString());
        int asked = world.Graph.All("PATCH", "me/messages/.+").Length;
        await world.ApplyAsync(new MailChange.SetFlag([world.Key(plain)], FollowUp.None));
        int first = world.Graph.All("PATCH", "me/messages/.+").Length - asked;
        await world.ApplyAsync(new MailChange.SetFlag([world.Key(plain)], new(FlagState.Complete)));
        suite.Check(world.Graph.All("PATCH", "me/messages/.+").Length - asked - first == 1, "Once refused, a note isn't offered again in the same session" + when, $"{first}, {world.Graph.All("PATCH", "me/messages/.+").Length - asked - first}");
    }

    /// <summary>If the service won't even take the request off, telling it that a message was read would send a receipt. So it isn't told.</summary>
    static async Task LoudAsync(Suite suite)
    {
        await using var world = new World(directory: suite.Folder("graph-notes-loud"));
        world.Graph.Guarded = everything;
        var asks = Asking(world); var plain = world.Mail("Plain"); var tossed = Asking(world, "Tossed"); var refuse = Asking(world, "Refused");
        await world.SyncAsync();
        async Task<int> Unread() => (await world.Run(world.Provider.FoldersAsync(Owner.Id, None))).First(f => f.Id == "inbox").Unread;
        int before = await Unread();
        suite.Check((await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks), world.Key(plain)], false))).All(r => r.Ok) && !asks.Read && plain.Read && world.Graph.OwnReceipts == 0, "A request that can't be taken off: the message is read here, Microsoft 365 isn't told, and no receipt leaves");
        await world.RestartAsync(); await world.SyncAsync();
        suite.Check(world.Seen(asks) is { Unread: false, ReadReceiptRequested: true } && await Unread() == before - 2, "It stays read after a restart, and the folder's number agrees");
        suite.Check((await world.ApplyAsync(new MailChange.Purge([world.Key(tossed), world.Key(plain)]))) is [{ Ok: false, Error: MailError.NotSupported, Message: { } why }, { Ok: true }] && why.Contains("read receipt") && world.Graph.OwnReceipts == 0 && tossed.Folder == "inbox", "Deleting one for good would tell the sender, so it isn't done, and the reason is given");
        suite.Check((await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(asks)], true))) is [{ Ok: true }] && world.Graph is { Deliveries.Count: 1, OwnReceipts: 0 }, "A yes sends the receipt that Correspo writes");
        await world.ApplyAsync(new MailChange.AnswerReceipt([world.Key(refuse)], false));
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(refuse), world.Key(asks)], false)); await world.RestartAsync(); await world.SyncAsync();
        suite.Check(world.Graph is { Deliveries.Count: 1, OwnReceipts: 0 } && new[] { asks, refuse }.All(i => world.Seen(i) is { Unread: false, ReadReceiptRequested: false }), "Both answers are final, and still nothing else is sent");
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], true)); await world.SyncAsync();
        suite.Check(world.Seen(asks)!.Unread, "It can be marked as unread again");
        world.Graph.Guarded = [.. everything, "isRead"];
        suite.Check((await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], false))) is [{ Ok: false, Error: MailError.AccessDenied }], "A mailbox that takes no changes at all is reported as one");
        // Read in Outlook, it is read for everybody. Marked as unread there afterwards, it is unread here too.
        world.Graph.Guarded = everything;
        await world.ApplyAsync(new MailChange.SetUnread([world.Key(asks)], false));
        foreach (bool read in new[] { true, false }) { world.Graph.Touch(asks, i => i.Fields["isRead"] = read); await world.SyncAsync(); }
        suite.Check(world.Seen(asks)!.Unread, "What Outlook says later counts");
    }

    /// <summary>The same refusals with an answer lost at each step.</summary>
    static async Task GuardedTroubleAsync(Suite suite)
    {
        List<string> wrong = [];
        var runs = from guarded in new[] { notesOnly, everything } from loss in new Mishap[] { new(Loss.Unsent), new(Loss.Before), new(Loss.After), new(Status: 503, Done: true) } from at in Enumerable.Range(1, 9) from what in Enumerable.Range(0, 3) select (guarded, loss, at, what);
        await Parallel.ForEachAsync(runs, async (run, _) =>
        {
            await using var world = new World();
            world.Graph.Guarded = run.guarded;
            var asks = Asking(world);
            await world.SyncAsync();
            int seen = 0; world.Graph.Trouble = a => !a.Inner && ++seen == run.at ? run.loss : null;
            MailChange change = run.what switch { 0 => new MailChange.SetUnread([world.Key(asks)], false), 1 => new MailChange.Purge([world.Key(asks)]), _ => new MailChange.AnswerReceipt([world.Key(asks)], false) };
            await world.Fails(() => world.Provider.ApplyAsync(change, None));
            world.Graph.Trouble = _ => null;
            await world.Fails(() => world.Provider.ApplyAsync(change, None));
            lock (wrong) if (world.Graph.OwnReceipts + world.Graph.Deliveries.Count > 0) wrong.Add($"{change.GetType().Name}, {run.loss} at {run.at}");
        });
        suite.Check(wrong.Count == 0, "With an answer lost at any step and either refusal, no receipt leaves by itself", string.Join(" | ", wrong.Take(4)));
    }
}
