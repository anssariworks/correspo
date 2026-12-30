using System.Text.Json.Nodes;
using MimeKit;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>Every field of a header, taken through a real sync from what the service says.</summary>
public sealed class GraphMailMappingChecks : IChecks
{
    public string Area => "Graph mail · mapping";
    public int Minimum => 55;

    public async Task RunAsync(Suite suite)
    {
        await PeopleAsync(suite);
        await StatesAsync(suite);
        await KindsAsync(suite);
        await ContentAsync(suite);
    }

    static JsonObject At(MailAddress p) => new() { ["emailAddress"] = new JsonObject { ["name"] = p.Name, ["address"] = p.Address } };

    static async Task PeopleAsync(Suite suite)
    {
        await using var world = new World();
        var plain = world.Mail("Façade study", text: "Line one\r\n\r\n   line two\u200B\u200B with \u00AD gaps", at: Start.AddHours(-2), mime: m =>
        {
            m.MessageId = "study@post.example"; m.InReplyTo = "older@post.example"; m.References.AddRange(["first@post.example", "older@post.example"]);
            m.Cc.Add(new MailboxAddress("Omar Aziz", "omar@meridian.example")); m.ReplyTo.Add(new MailboxAddress("Desk", "desk@beacon.example")); m.Importance = MessageImportance.High;
        });
        var assistant = world.Mail("On behalf", with: i => i.Fields["sender"] = At(Omar));
        var internalOne = world.Mail("From inside", with: i => { foreach (var name in (string[])["from", "sender"]) i.Fields[name] = At(new("/O=EXCHANGELABS/OU=GROUP/CN=RECIPIENTS/CN=ABC-LAYLA", "/O=EXCHANGELABS/OU=GROUP/CN=RECIPIENTS/CN=ABC-LAYLA")); });
        var sent = world.Mail("Answered", "sentitems", Mira, [Layla], with: i => i.Extra.Remove("String 0x0040"));
        var filed = world.Mail("Filed by me", "archive", Mira, [Layla], with: i => i.Extra.Remove("String 0x0040"));
        var toMyself = world.Mail("Note to myself", "inbox", Mira);
        var draft = world.Mail("Unfinished", "drafts", Mira, [Layla], draft: true, with: i => { i.Fields["lastModifiedDateTime"] = "2026-03-18T07:15:00Z"; i.Fields["bccRecipients"] = new JsonArray(At(Hidden)); });
        var bare = world.Mail("No sender", with: i => { i.Fields["from"] = null; i.Fields["sender"] = null; i.Fields["internetMessageId"] = null; i.Fields["conversationId"] = null; });
        await world.SyncAsync();

        var h = world.Seen(plain)!;
        suite.Equal(new MessageKey("m365", plain.Lasting), h.Key, "The key is the lasting id");
        suite.Check(h is { FolderId: "inbox", Subject: "Façade study", InternetMessageId: "<study@post.example>", ConversationId: not null }, "Folder, subject, message id and conversation arrive");
        suite.Check(h.From == Layla && h.Sender == null && h.To.SequenceEqual([Mira]) && h.Cc.SequenceEqual([Omar]) && h.ReplyTo.Single().Address == "desk@beacon.example", "People arrive with name and address, and a sender only when it is somebody else");
        suite.Check(h.InReplyTo == "<older@post.example>" && h.References.SequenceEqual(["<first@post.example>", "<older@post.example>"]), "In-Reply-To and References arrive as separate message ids", $"{h.InReplyTo} / {string.Join(' ', h.References)}");
        suite.Equal("Line one line two with gaps", h.Preview, "The preview is one line without invisible padding");
        suite.Check(h.Received == Start.AddHours(-2) && h.Received.Offset == TimeSpan.FromHours(4) && h.Sent == new DateTimeOffset(2026, 3, 17, 9, 0, 0, TimeSpan.FromHours(4)) && h.Sent.Offset == TimeSpan.FromHours(4), "Times are the right moments in the time of this PC");
        suite.Check(h is { Importance: Importance.High, Unread: true, Draft: false, Outgoing: false } && h.Stamp.Length > 0 && h.Size == plain.Mime.Length, "Importance, unread, size and stamp arrive");
        suite.Check(world.Seen(assistant) is { Sender: { } s, From: { } f } && s == Omar && f == Layla, "A message sent on behalf of somebody shows both");
        suite.Check(world.Seen(internalOne)!.From is { Address: "", Name: "" }, "A directory path is never shown as an address");
        suite.Check(world.Seen(sent)!.Outgoing && world.Seen(filed)!.Outgoing, "What this account sent is outgoing, also after it was filed elsewhere");
        suite.Check(!world.Seen(toMyself)!.Outgoing, "A message to myself counts as received where it arrived");
        suite.Check(world.Seen(draft) is { Draft: true, Outgoing: false, Unread: false } d && d.Sent == new DateTimeOffset(2026, 3, 18, 7, 15, 0, TimeSpan.Zero) && d.Bcc.SequenceEqual([Hidden]), "A draft shows its last edit and its hidden recipients");
        suite.Check(world.Seen(bare) is { From: { Name: "", Address: "" }, InternetMessageId: "", ConversationId: null }, "A message without sender or ids arrives all the same");
    }

    static async Task StatesAsync(Suite suite)
    {
        await using var world = new World();
        Item With(string subject, Action<Item> change) => world.Mail(subject, with: change);
        JsonObject Day(string at, string zone = "UTC") => new() { ["dateTime"] = at, ["timeZone"] = zone };
        var replied = With("a", i => i.Extra["Integer 0x1081"] = "102");
        var all = With("b", i => i.Extra["Integer 0x1081"] = "103");
        var forwarded = With("c", i => i.Extra["Integer 0x1081"] = "104");
        var secret = With("d", i => i.Extra["Integer 0x0036"] = "3");
        var personal = With("e", i => { i.Extra["Integer 0x0036"] = "1"; i.Fields["importance"] = "low"; });
        var due = With("f", i => i.Fields["flag"] = new JsonObject { ["flagStatus"] = "flagged", ["startDateTime"] = Day("2026-03-20T00:00:00.0000000"), ["dueDateTime"] = Day("2026-03-20T00:00:00.0000000") });
        var evening = With("g", i => i.Fields["flag"] = new JsonObject { ["flagStatus"] = "flagged", ["dueDateTime"] = Day("2026-03-19T20:00:00.0000000") });
        var done = With("h", i => i.Fields["flag"] = new JsonObject { ["flagStatus"] = "complete", ["completedDateTime"] = Day("2026-03-19T20:00:00.0000000") });
        var remind = With("i", i => { i.Fields["flag"] = new JsonObject { ["flagStatus"] = "flagged" }; i.Extra["Boolean {00062008-0000-0000-C000-000000000046} Id 0x8503"] = "true"; i.Extra["SystemTime {00062008-0000-0000-C000-000000000046} Id 0x8502"] = "2026-03-19T05:30:00Z"; });
        var tidy = With("j", i => i.Fields["categories"] = new JsonArray("Client", " Site ", "", "Client"));
        var large = With("k", i => { i.Extra.Remove("Integer 0x0E08"); i.Extra["Long 0x0E08"] = "5000000000"; });
        var asks = With("l", i => i.Fields["isReadReceiptRequested"] = true);
        var askedAndRead = With("m", i => { i.Fields["isReadReceiptRequested"] = true; i.Fields["isRead"] = true; });
        await world.SyncAsync();

        MessageHeader H(Item i) => world.Seen(i)!;
        suite.Check(H(replied) is { Replied: true, Forwarded: false } && H(all).Replied && H(forwarded) is { Replied: false, Forwarded: true }, "Replied and forwarded are told apart");
        suite.Check(H(secret).Sensitivity == Sensitivity.Confidential && H(personal) is { Sensitivity: Sensitivity.Personal, Importance: Importance.Low } && H(replied).Sensitivity == Sensitivity.Normal, "Sensitivity arrives");
        suite.Equal(new FollowUp(FlagState.Flagged, new(2026, 3, 20, 0, 0, 0, TimeSpan.FromHours(4))), H(due).Flag, "A due date is that calendar day here");
        suite.Equal(new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.FromHours(4)), H(evening).Flag.Due!.Value, "A due date stored as a moment is the day it falls on here");
        suite.Check(H(done).Flag is { State: FlagState.Complete } && H(replied).Flag == FollowUp.None, "Complete and unflagged are told apart");
        suite.Equal(new DateTimeOffset(2026, 3, 19, 9, 30, 0, TimeSpan.FromHours(4)), H(remind).Flag.Reminder!.Value, "A reminder is a moment");
        suite.Check(H(tidy).Categories.SequenceEqual(["Client", "Site"]), "Categories arrive once each");
        suite.Equal(5_000_000_000, H(large).Size, "Very large sizes arrive");
        suite.Check(H(asks).ReadReceiptRequested && !H(askedAndRead).ReadReceiptRequested && !H(replied).ReadReceiptRequested, "An open question about a receipt is shown until it was dealt with");
    }

    static async Task KindsAsync(Suite suite)
    {
        await using var world = new World();
        Item Of(string type, string? shape = null, string? said = null) => world.Mail(type + shape, with: i => { if (type.Length > 0) i.Extra["String 0x001A"] = type; else i.Extra.Remove("String 0x001A"); if (shape != null) i.Fields["@odata.type"] = "#microsoft.graph." + shape; if (said != null) i.Fields["meetingMessageType"] = said; });
        (string Type, string? Shape, ItemKind Kind)[] kinds = [("IPM.Schedule.Meeting.Request", "eventMessageRequest", ItemKind.MeetingRequest), ("IPM.Schedule.Meeting.Resp.Pos", "eventMessageResponse", ItemKind.MeetingResponse),
            ("IPM.Schedule.Meeting.Resp.Tent", "eventMessage", ItemKind.MeetingResponse), ("IPM.Schedule.Meeting.Canceled", "eventMessage", ItemKind.MeetingCancelled), ("REPORT.IPM.Note.NDR", null, ItemKind.DeliveryReport),
            ("REPORT.IPM.Note.DR", null, ItemKind.DeliveryReport), ("REPORT.IPM.Note.IPNRN", null, ItemKind.ReadReceipt), ("REPORT.IPM.Note.IPNNRN", null, ItemKind.ReadReceipt), ("IPM.Outlook.Recall", null, ItemKind.RecallRequest),
            ("IPM.Recall.Report.Success", null, ItemKind.RecallReport), ("IPM.Note.SMIME", null, ItemKind.Mail), ("", "eventMessageRequest", ItemKind.MeetingRequest), ("", "eventMessageResponse", ItemKind.MeetingResponse), ("", null, ItemKind.Mail), ("", "eventMessage", ItemKind.MeetingCancelled), ("IPM.Schedule.Meeting.Notification.Forward", "eventMessage", ItemKind.MeetingResponse)];
        var items = kinds.Select(k => (k, Item: Of(k.Type, k.Shape))).ToArray();
        // Without a class, what the service calls the meeting message is enough. It has spelled one of these in two ways.
        (string? Shape, string Said, ItemKind Kind)[] said = [("eventMessage", "meetingCancelled", ItemKind.MeetingCancelled), ("eventMessage", "meetingRequest", ItemKind.MeetingRequest), (null, "meetingAccepted", ItemKind.MeetingResponse),
            ("eventMessage", "meetingTentativelyAccepted", ItemKind.MeetingResponse), ("eventMessage", "meetingTenativelyAccepted", ItemKind.MeetingResponse), ("eventMessage", "meetingDeclined", ItemKind.MeetingResponse), (null, "none", ItemKind.Mail)];
        var others = said.Select(k => (k, Item: Of("", k.Shape, k.Said))).ToArray();
        await world.SyncAsync();
        foreach (var (k, item) in others) suite.Equal(k.Kind, world.Seen(item)!.Kind, $"Kind of an item that says {k.Said}");
        foreach (var (k, item) in items) suite.Equal(k.Kind, world.Seen(item)!.Kind, $"Kind of {(k.Type.Length > 0 ? k.Type : "an item without a class")} {k.Shape}");
    }

    static async Task ContentAsync(Suite suite)
    {
        await using var world = new World();
        byte[] picture = [137, 80, 78, 71, 1, 2, 3], plan = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];
        var item = world.Mail("With files", mime: m =>
        {
            var body = new BodyBuilder { HtmlBody = "<p>See <img src=\"cid:logo@cove\"></p>" };
            body.LinkedResources.Add("logo.png", picture, new ContentType("image", "png")).ContentId = "logo@cove";
            body.LinkedResources.Add("image010.png", picture, new ContentType("image", "png")).ContentId = "image010.png@01DC6E1A.5B0C2D30";
            body.Attachments.Add("Plan مخطط.pdf", plan, new ContentType("application", "pdf"));
            m.Body = body.ToMessageBody();
        }, with: i => { foreach (var f in i.Files.Where(f => (string?)f["name"] == "image010.png")) f["isInline"] = false; i.Files.Add(new() { ["@odata.type"] = "#microsoft.graph.itemAttachment", ["id"] = "x", ["name"] = "Earlier letter", ["isInline"] = false, ["size"] = 10 }); });
        var none = world.Mail("Without");
        var phone = world.Mail("From a phone", with: i => { i.Fields["hasAttachments"] = true; foreach (var (name, type, inline) in new[] { ("Scan 1.pdf", "application/pdf", true), ("Budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", false), ("photo.jpg", "image/jpeg", true) }) i.Files.Add(new() { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["id"] = name, ["name"] = name, ["contentType"] = type, ["isInline"] = inline, ["size"] = 10, ["contentBytes"] = "AAAA" }); });
        await world.SyncAsync();
        suite.Equal("Scan 1.pdf, Budget.xlsx", string.Join(", ", world.Seen(phone)!.AttachmentNames), "A PDF that the service calls a part of the text is a file, and a picture in the text isn't");
        suite.Check(world.Seen(item)!.AttachmentNames.SequenceEqual(["Plan مخطط.pdf", "Earlier letter.eml"]), "Attachment names leave out inline pictures and name attached messages", string.Join(", ", world.Seen(item)!.AttachmentNames));
        suite.Equal(0, world.Graph.All("GET", "me/messages/.+/attachments").Count(r => r.Path.Contains(none.Lasting)), "Only messages with attachments are asked for their names");
        suite.Check(world.Graph.All("GET", "me/messages/.+/attachments").All(r => r.Query.Contains("$select=") && !r.Query.Contains("contentBytes")), "Names are asked for without the files themselves");

        var raw = await world.Run(world.Provider.ContentAsync(world.Key(item), None));
        suite.Check(raw.Mime!.SequenceEqual(item.Mime), "The content is the complete MIME");
        var formats = new Formats.MessageFormats();
        var content = formats.Read(world.Key(item), raw);
        var file = content.Attachments.Single(a => a.Name.StartsWith("Plan"));
        var inline = content.Attachments.Single(a => a.ContentId == "logo@cove");
        suite.Check(file.Size == plan.Length && inline.ContentId!.Trim('<', '>') == "logo@cove", "Sizes and content ids arrive");
        suite.Check((await world.Run(world.Provider.AttachmentAsync(world.Key(item), file.Id, None))).SequenceEqual(plan) && (await world.Run(world.Provider.AttachmentAsync(world.Key(item), inline.Id, None))).SequenceEqual(picture), "An attachment id from the content brings that file");
        suite.Check(await world.Fails(() => world.Provider.AttachmentAsync(world.Key(item), "99", None)) is { Error: MailError.NotFound }, "An unknown attachment is said to be missing");
        suite.Check(await world.Fails(() => world.Provider.ContentAsync(new("m365", "nothing"), None)) is { Error: MailError.NotFound }, "A message that is gone is said to be missing");
        world.Graph.Trouble = a => a.Path.EndsWith("$value") ? new(Status: 500) : null;
        suite.Check(await world.Fails(() => world.Provider.ContentAsync(world.Key(item), None)) is { Error: MailError.Rejected } && world.Provider.Connection == Connection.Online, "One damaged message doesn't count as a lost connection");
        world.Graph.Trouble = _ => null;
        suite.Check(await world.Fails(() => world.Provider.ContentAsync(new("other", item.Lasting), None)) is { Error: MailError.NotFound }, "A question about another account isn't answered from this one");
        suite.Check(world.Graph.Offences.Count == 0, "Every request kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
    }
}
