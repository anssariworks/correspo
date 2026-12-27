using System.Text.Json.Nodes;
using Correspo.Formats;
using Correspo.Outgoing;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>The real index, the real formats and the real Outbox on top of the provider, as the app puts them together.</summary>
public sealed class GraphMailIndexChecks : IChecks
{
    public string Area => "Graph mail · with the index on top";
    public int Minimum => 20;

    sealed class Desk(string folder) : IAsyncDisposable
    {
        public readonly World World = new(TimeSpan.FromSeconds(30));
        public Mailbox Box = null!;
        public DraftStore Drafts = null!;
        public Outbox Outbox = null!;
        public readonly List<MessageKey> Gone = [];

        public async Task OpenAsync()
        {
            var formats = new MessageFormats();
            Drafts = new(Path.Combine(folder, "drafts"), World.Clock);
            Box = new(World.Provider, formats, Drafts, Path.Combine(folder, "index"), World.Clock);
            Outbox = new(World.Provider, Drafts, formats, Path.Combine(folder, "outbox"), World.Clock);
            Box.Changed += c => { lock (Gone) Gone.AddRange(c.Removed); };
            await World.Run(Box.StartAsync(None));
            await World.Run(Outbox.StartAsync(None));
        }
        public async Task CloseAsync() { Outbox.Dispose(); await Box.DisposeAsync(); Drafts.Dispose(); }
        public Task IndexedAsync() => World.Until(() => Box.Status is { IndexComplete: true, Busy: false }, "the index");
        public async Task<string[]> List(ListScope scope) => [.. (await World.Run(Box.ListAsync(scope, BoxFilter.All, None))).Rows.Select(r => r.Header.Subject)];
        /// <summary>Waits until a list says what it should. The provider's own look finds out about changes.</summary>
        public Task Shows(ListScope scope, params string[] subjects) => World.Until(() => Box.ListAsync(scope, BoxFilter.All, None).GetAwaiter().GetResult().Rows.Select(r => r.Header.Subject).Order().SequenceEqual(subjects.Order()), string.Join(", ", subjects), 20);
        public async ValueTask DisposeAsync() { await CloseAsync(); await World.DisposeAsync(); }
    }

    public async Task RunAsync(Suite suite)
    {
        await using var desk = new Desk(suite.Folder("desk"));
        var world = desk.World;
        var project = world.Graph.Add("Harbour");
        var study = world.Mail("Façade study", text: "The travertine samples arrive on Tuesday");
        var reply = world.Mail("Re: Façade study", from: Omar, text: "Thank you, the limestone too?", mime: m => m.InReplyTo = "x@post.example");
        var filed = world.Mail("Harbour minutes", project.Id, text: "Decisions about the breakwater");
        var drawing = world.Mail("Drawings", mime: m => m.Body = new MimeKit.BodyBuilder { TextBody = "Attached", Attachments = { { "Section A.pdf", new byte[] { 1, 2, 3 } } } }.ToMessageBody());
        for (int i = 0; i < 160; i++) world.Mail("Archive " + i, "archive", text: "Old number " + i);
        await desk.OpenAsync();
        await desk.IndexedAsync();
        ListScope inbox = ListScope.Folder("m365", "inbox"), harbour = ListScope.Folder("m365", project.Id), bin = ListScope.Folder("m365", "deleteditems"), sentItems = ListScope.Folder("m365", "sentitems");

        suite.Check((await desk.List(inbox)).SequenceEqual(["Drawings", "Re: Façade study", "Façade study"]), "The Inbox is listed, newest first", string.Join(", ", await desk.List(inbox)));
        suite.Check(desk.Box.Folders.Single(f => f.Id == "archive") is { Total: 160, Kind: FolderKind.Archive } && desk.Box.Accounts.Single().Id == "m365", "Folders have their counts");
        suite.Check((await desk.List(ListScope.Search("travertine"))).SequenceEqual(["Façade study"]) && (await desk.List(ListScope.Search("breakwater"))).SequenceEqual(["Harbour minutes"]), "Words in the text are found, in every folder");
        suite.Check((await desk.List(ListScope.Search("Section"))).Contains("Drawings"), "Attachments are found by their name");
        var content = await world.Run(desk.Box.ContentAsync(world.Key(drawing), None));
        suite.Check(content.Text!.Contains("Attached") && content.Attachments is [{ Name: "Section A.pdf" } file] && (await world.Run(desk.Box.AttachmentAsync(world.Key(drawing), file.Id, None))).SequenceEqual(new byte[] { 1, 2, 3 }), "A message opens with its file");

        var results = await world.Run(desk.Box.ApplyAsync(new MailChange.Move([world.Key(study)], project.Id), None));
        suite.Check(results is [{ Ok: true }] && study.Folder == project.Id && (await desk.List(harbour)).Order().SequenceEqual(["Façade study", "Harbour minutes"]), "A move is shown at once and made in the mailbox");
        await world.Run(desk.Box.SyncAsync(None));
        suite.Check((await desk.List(inbox)).Length == 2 && (await desk.List(harbour)).Length == 2 && desk.Gone.Count == 0, "And it stays so after the next sync");
        suite.Check((await desk.List(ListScope.Search("travertine"))).SequenceEqual(["Façade study"]), "It is still found by its text");

        world.Mail("Late news", text: "Something new");
        await desk.Shows(inbox, "Late news", "Drawings", "Re: Façade study");
        world.Graph.Shift(reply, "archive");
        world.Graph.Touch(drawing, i => i.Fields["isRead"] = true);
        await desk.Shows(inbox, "Late news", "Drawings");
        // It did two things one after the other, so they may be heard of one after the other.
        await world.Until(() => !desk.Box.HeaderAsync(world.Key(drawing), None).GetAwaiter().GetResult()!.Unread, "the read mark", 5);
        suite.Check(desk.Gone.Count == 0, "What another program does is noticed without anybody asking");
        world.Graph.Destroy(filed);
        await desk.Shows(harbour, "Façade study");
        await suite.Until(() => { lock (desk.Gone) return desk.Gone.Count > 0; }, "the event");
        suite.Check(desk.Gone.SequenceEqual([world.Key(filed)]), "Only what was really deleted is taken out of the index", string.Join(", ", desk.Gone));

        var draft = await desk.Drafts.SaveAsync(new() { Id = Guid.NewGuid(), Account = "m365", From = Mira, To = [Layla], Bcc = [Hidden], Subject = "Basalt", Html = "<p>About the basalt</p>" }, None);
        world.Graph.SentDelay = TimeSpan.FromSeconds(4);
        await world.Run(desk.Outbox.QueueAsync(draft.Id, TimeSpan.Zero, None));
        await desk.Shows(sentItems, "Basalt");
        var gone = world.Graph.Deliveries.First();
        suite.Check(world.Graph.Deliveries.Count == 1 && gone.Everybody.SequenceEqual([Hidden.Address, Layla.Address]) && (await desk.List(ListScope.Folder("m365", "drafts"))).Length == 0, "A message sent from here appears in Sent Items by itself, and never among the drafts");
        await world.Run(desk.Box.ApplyAsync(new MailChange.Move([world.Key(gone.Copy)], "deleteditems"), None));
        await world.Run(desk.Box.ApplyAsync(new MailChange.Purge([world.Key(gone.Copy)]), None));
        await world.Run(desk.Box.SyncAsync(None));
        suite.Check((await desk.List(bin)).Length == 0 && (await desk.List(sentItems)).Length == 0, "Deleted and then deleted for good, it is gone");

        // Away for the night: the links are forgotten, some mail is new, some has moved.
        await desk.CloseAsync();
        await world.RestartAsync();
        world.Graph.ExpireAll();
        world.Graph.Shift(drawing, project.Id);
        world.Mail("Morning");
        lock (desk.Gone) desk.Gone.Clear();
        world.Graph.Requests.Clear();
        await desk.OpenAsync();
        await world.Run(desk.Box.SyncAsync(None));
        await desk.IndexedAsync();
        suite.Check((await desk.List(inbox)).Order().SequenceEqual(["Late news", "Morning"]) && (await desk.List(harbour)).Contains("Drawings") && desk.Gone.Count == 0, "The next morning everything is right again, and nothing was reported as deleted");
        suite.Check(world.Graph.Count("GET", @"me/messages/.+/\$value") <= 2, "Texts that are known aren't fetched again", world.Graph.Count("GET", @"me/messages/.+/\$value").ToString());

        world.Graph.Trouble = _ => new(Loss.Unsent);
        try { await world.Run(desk.Box.SyncAsync(None)); } catch (MailException) { }
        await world.Until(() => desk.Box.Status.Connection == Connection.Offline, "offline");
        suite.Check(desk.Box.Status.Problem?.Contains("reached") == true && (await desk.List(inbox)).Length == 2, "Without a connection the lists stay, and the reason is told", desk.Box.Status.ToString());
        var refused = await world.Run(desk.Box.ApplyAsync(new MailChange.SetFlag([world.Key(study)], new(FlagState.Flagged)), None));
        suite.Check(refused is [{ Ok: false, Error: MailError.Offline }] && (await world.Run(desk.Box.HeaderAsync(world.Key(study), None)))!.Flag.State == FlagState.None, "A change that couldn't be made is taken back");
        world.Graph.Trouble = _ => null;
        world.Mail("Back again");
        await desk.Shows(inbox, "Late news", "Morning", "Back again");
        suite.Check(desk.Box.Status is { Connection: Connection.Online, Problem: null }, "When the connection returns, the new mail arrives by itself", desk.Box.Status.ToString());

        var damaged = world.Mail("Damaged", text: "Never read");
        world.Graph.Trouble = a => a.Path.EndsWith("$value") && a.Path.Contains(damaged.Lasting) ? new(Status: 500) : null;
        var after = world.Mail("After the damage", text: "Quartzite everywhere");
        await world.Until(() => desk.Box.ListAsync(ListScope.Search("quartzite"), BoxFilter.All, None).GetAwaiter().GetResult().Rows.Count == 1, "the text after the damaged one", 20);
        suite.Check(desk.Box.Status.Connection == Connection.Online, "One message that can't be opened doesn't stop the reading of the others");
        suite.Check(world.Graph.Offences.Count == 0 && world.Graph.Peak <= 4, "Every request kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));

        await using var meetings = new Desk(suite.Folder("meetings"));
        meetings.World.Meeting("Canceled: Harbour walk", "Canceled", said: "meetingCancelled");
        meetings.World.Meeting("Zugesagt: Harbour walk", "Resp.Pos", "eventMessageResponse", "meetingAccepted", "sentitems");
        meetings.World.Mail("Accepted: the proposal");
        await meetings.OpenAsync();
        await meetings.IndexedAsync();
        var subjects = await meetings.World.Run(meetings.Box.SubjectsAsync(SubjectOrder.Alphabetical, null, None));
        suite.Check(subjects is [{ Name: "Accepted: the proposal", Count: 1 }] && (await meetings.List(inbox)).Length == 2 && (await meetings.List(ListScope.Search("harbour"))).Length == 2, "A cancellation and an answer make no subject, and stay in their folder and in search", string.Join(", ", subjects.Select(s => s.Name)));
    }
}
