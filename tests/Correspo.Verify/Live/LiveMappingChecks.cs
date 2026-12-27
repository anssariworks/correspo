using Correspo.Live;

namespace Correspo.Verify;

/// <summary>Pure translation from MAPI values. No Outlook involved.</summary>
public sealed class LiveMappingChecks : IChecks
{
    public string Area => "Live mapping";
    public int Minimum => 53;

    static readonly TimeZoneInfo Riyadh = TimeZoneInfo.FindSystemTimeZoneById("Arab Standard Time"), Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
    static readonly HashSet<string> Mine = new(StringComparer.OrdinalIgnoreCase) { "omar@meridian.example", "/o=ExampleOrg/cn=me" };

    static MessageHeader Map(Dictionary<string, object?> values, FolderKind folder = FolderKind.Inbox, TimeZoneInfo? zone = null, Detail? detail = null) =>
        Mapping.Header(Shape.Header.Row(Shape.Header.Tags.Select(t => values.GetValueOrDefault(t)).ToArray()), "00AA", new("box", "F1", folder, zone ?? Riyadh, Mine, p => p.EndsWith("cn=layla") ? "layla@cove.example" : null), detail);

    public Task RunAsync(Suite suite)
    {
        suite.Equal("http://schemas.microsoft.com/mapi/proptag/0x0E070003", Tag.Flags, "message flags tag is spelled the way Outlook expects");
        suite.Equal("http://schemas.microsoft.com/mapi/id/{00062003-0000-0000-C000-000000000046}/81050040", Tag.Due, "due date tag names the task property set");
        suite.Check(Shape.Header.Tags.Distinct().Count() == Shape.Header.Tags.Length && Shape.Header[Tag.Subject] == Array.IndexOf(Shape.Header.Tags, Tag.Subject) && Shape.Header[Tag.Title] == -1, "a shape finds every tag at its own position");

        foreach (var (type, kind) in new[]
        {
            ("IPM.Note", ItemKind.Mail), ("IPM.Note.SMIME.MultipartSigned", ItemKind.Mail), ("IPM.Schedule.Meeting.Request", ItemKind.MeetingRequest), ("IPM.Schedule.Meeting.Resp.Tent", ItemKind.MeetingResponse),
            ("IPM.Schedule.Meeting.Canceled", ItemKind.MeetingCancelled), ("REPORT.IPM.Note.NDR", ItemKind.DeliveryReport), ("REPORT.IPM.Note.IPNRN", ItemKind.ReadReceipt), ("REPORT.IPM.Note.IPNNRN", ItemKind.ReadReceipt),
            ("IPM.Outlook.Recall", ItemKind.RecallRequest), ("IPM.Recall.Report.Failure", ItemKind.RecallReport), ("ipm.schedule.meeting.request", ItemKind.MeetingRequest), ("IPM.Schedule.Meeting.Notification.Forward", ItemKind.MeetingResponse), ("IPM.Schedule.Meeting", ItemKind.MeetingResponse), ("IPM.Schedule.MeetingRoom", ItemKind.Mail)
        }) suite.Equal(kind, ItemKinds.OfClass(type), "class " + type);
        suite.Check(new[] { "IPM.Appointment", "IPM.Contact", "IPM.Task", "IPM.DistList", "IPM.StickyNote" }.All(t => !Mapping.IsMail(t)), "calendar, contact and task items are not mail");
        suite.Check(new[] { "IPM.Note", "IPM.TaskRequest", "IPM.Post", "REPORT.IPM.Note.NDR", "IPM.Note.Rules.OofTemplate.Microsoft", "" }.All(Mapping.IsMail), "requests, posts and reports are mail");
        suite.Check(Mapping.IsMailFolder(1, false, "IPF.Note", false) && Mapping.IsMailFolder(1, false, "", true) && !Mapping.IsMailFolder(2, false, "IPF.Note", true)
            && !Mapping.IsMailFolder(1, true, "IPF.Note", true) && !Mapping.IsMailFolder(1, false, "IPF.Contact", false) && !Mapping.IsMailFolder(1, false, "", false), "only real, visible mail folders count");

        var known = Mapping.Person("Layla Haddad", "EX", "/o=ExampleOrg/cn=layla", "", _ => "layla@cove.example");
        suite.Equal(new MailAddress("Layla Haddad", "layla@cove.example"), known, "a directory path resolves to its SMTP address");
        var unknown = Mapping.Person("/o=ExampleOrg/cn=ghost", "EX", "/o=ExampleOrg/cn=ghost", "", _ => null);
        suite.Equal(new MailAddress("", ""), unknown, "an unresolved directory path never reaches the UI");
        suite.Equal("real@cove.example", Mapping.Person("X", "EX", "/o=A/cn=x", "real@cove.example", _ => "stale@cove.example").Address, "the stored SMTP address beats the lookup");
        suite.Equal(new MailAddress("sales@cove.example", "sales@cove.example"), Mapping.Person("'sales@cove.example'", "SMTP", "'sales@cove.example'", "", _ => null), "quotes around an address are removed");
        suite.Check(!Mapping.IsSmtp("@") && !Mapping.IsSmtp("a@") && !Mapping.IsSmtp("a b@c.example") && !Mapping.IsSmtp("/o=x/cn=a@b") && Mapping.IsSmtp("a@b.example"), "address shapes at the boundary");

        var names = Mapping.Names("Layla Haddad; سارة العلي; ops@cove.example", false);
        suite.Check(names.Count == 3 && names[1] == new MailAddress("سارة العلي", "") && names[2].Address == "ops@cove.example", "display names split with Arabic intact");
        string cut = string.Join("; ", Enumerable.Range(0, 60).Select(i => "Person " + i))[..255];
        suite.Check(Mapping.Names(cut, true).All(n => cut.Contains(n.Name + ";")) && Mapping.Names(cut, false).Count == Mapping.Names(cut, true).Count + 1, "a name cut off by the table limit is dropped");

        suite.Check(Mapping.MessageIds("<a@x.example>\r\n\t<b@x.example> <a@x.example>").SequenceEqual(["<a@x.example>", "<b@x.example>"]), "references keep order and lose duplicates");
        suite.Check(Mapping.MessageIds("<a@x.example> <b@x.exam", true).SequenceEqual(["<a@x.example>"]) && Mapping.MessageIds("bare@x.example").SequenceEqual(["bare@x.example"]) && Mapping.MessageIds("").Count == 0, "cut, bare and empty references");
        string longId = "<" + new string('q', 300) + "@x.example>";
        suite.Equal("", Map(new() { [Tag.MessageId] = longId[..255] }).InternetMessageId, "a message id cut by the table limit is withheld");
        suite.Equal(longId, Map(new() { [Tag.MessageId] = longId }, detail: new([], [], [], [], [])).InternetMessageId, "the opened item supplies the whole message id");

        var index = Enumerable.Range(0, 27).Select(i => (byte)i).ToArray();
        suite.Equal("060708090A0B0C0D0E0F101112131415", Mapping.Conversation(null, index), "conversation id falls back to the conversation index");
        suite.Check(Mapping.Conversation(index[..16], index) == "000102030405060708090A0B0C0D0E0F" && Mapping.Conversation(null, index[..21]) == null, "stored conversation id wins and a short index is ignored");

        var sample = new Dictionary<string, object?>
        {
            [Tag.Class] = "IPM.Note", [Tag.Subject] = "مراجعة النسخة العربية | AR26", [Tag.Flags] = 0, [Tag.Received] = new DateTime(2026, 7, 1, 21, 30, 0), [Tag.Sent] = new DateTime(2026, 7, 1, 21, 29, 0),
            [Tag.Modified] = new DateTime(2026, 7, 2, 1, 2, 3, 456), [Tag.Importance] = 2, [Tag.Sensitivity] = 3, [Tag.LastVerb] = 103, [Tag.FlagStatus] = 2, [Tag.Due] = new DateTime(2026, 7, 5),
            [Tag.ReminderSet] = true, [Tag.Reminder] = new DateTime(2026, 7, 5, 6, 0, 0), [Tag.Categories] = new[] { "Client", "عاجل" }, [Tag.SenderName] = "Assistant", [Tag.SenderType] = "SMTP", [Tag.SenderAddress] = "assistant@cove.example",
            [Tag.FromName] = "Layla Haddad", [Tag.FromType] = "EX", [Tag.FromAddress] = "/o=ExampleOrg/cn=layla", [Tag.Transport] = "Received: x", [Tag.Preview] = "First line\r\n\tsecond \u200B\u200C line", [Tag.Size] = 999, [Tag.ReceiptRequested] = true
        };
        var h = Map(sample);
        suite.Equal(new DateTimeOffset(2026, 7, 2, 0, 30, 0, TimeSpan.FromHours(3)), h.Received, "received time lands on the next local day");
        suite.Equal(TimeSpan.FromHours(3), h.Received.Offset, "times carry the local offset");
        suite.Check(Map(sample, zone: Berlin).Received.Offset == TimeSpan.FromHours(2) && Map(new(sample) { [Tag.Received] = new DateTime(2026, 1, 10, 12, 0, 0) }, zone: Berlin).Received.Offset == TimeSpan.FromHours(1), "summer and winter each get their own offset");
        suite.Check(h is { Unread: true, Importance: Importance.High, Sensitivity: Sensitivity.Confidential, Replied: true, Forwarded: false, ReadReceiptRequested: true, Size: 999, Outgoing: false, Draft: false }, "flags, importance, sensitivity and reply state");
        suite.Equal(new FollowUp(FlagState.Flagged, new DateTimeOffset(2026, 7, 5, 0, 0, 0, TimeSpan.FromHours(3)), new DateTimeOffset(2026, 7, 5, 9, 0, 0, TimeSpan.FromHours(3))), h.Flag, "due day stays a day and the reminder is a moment");
        suite.Check(h.From.Address == "layla@cove.example" && h.Sender == new MailAddress("Assistant", "assistant@cove.example"), "a delegate shows as sender beside the author");
        suite.Check(h.Subject == "مراجعة النسخة العربية | AR26" && h.Categories.SequenceEqual(["Client", "عاجل"]) && Mapping.Categories("A, B; A").SequenceEqual(["A", "B"]), "Arabic subject and categories survive");
        suite.Equal("First line second line", h.Preview, "preview is one clean line");
        suite.Equal("می\u200Cخواهم", Mapping.Snippet(" می\u200Cخواهم "), "a joiner inside a Persian word is kept");
        suite.Check(Map(new(sample) { [Tag.LastVerb] = 104 }) is { Forwarded: true, Replied: false } && Map(new(sample) { [Tag.LastVerb] = 0 }) is { Forwarded: false, Replied: false }, "forwarded and untouched states");
        suite.Check(h.Stamp != Map(new(sample) { [Tag.Flags] = 1 }).Stamp && h.Stamp != Map(new(sample) { [Tag.Modified] = new DateTime(2026, 7, 2, 1, 2, 4) }).Stamp && h.Stamp == Map(new(sample)).Stamp, "the stamp follows read state and modification time");

        var own = new Dictionary<string, object?>(sample) { [Tag.SenderAddress] = "OMAR@meridian.example", [Tag.Transport] = null };
        suite.Check(Map(own, FolderKind.Deleted).Outgoing && !Map(new(own) { [Tag.Transport] = "Received: x" }).Outgoing && Map(new(sample), FolderKind.Sent).Outgoing, "own mail is outgoing wherever it is filed, and a copy sent to myself is not");
        var draft = Map(new(sample) { [Tag.Flags] = 9 }, FolderKind.Drafts);
        suite.Check(draft is { Draft: true, Outgoing: false } && draft.Date == new DateTimeOffset(2026, 7, 2, 4, 2, 3, 456, TimeSpan.FromHours(3)), "a draft is dated by its last edit");
        var bare = Map(new() { [Tag.Received] = new DateTime(4501, 1, 1), [Tag.Subject] = null, [Tag.Importance] = unchecked((int)0x8004010F) });
        suite.Check(bare is { Subject: "", Importance: Importance.Normal, Unread: false } && bare.Received == DateTimeOffset.UnixEpoch && bare.From.Address == "", "missing and placeholder values read as absent");

        bool asked = false;
        string Body() { asked = true; return "<img src=\"cid:logo%40cove.example\">"; }
        suite.Check(Mapping.IsInline(true, "", "", "x.png", Body) && !Mapping.IsInline(false, "", "image/png", "photo.png", Body) && !Mapping.IsInline(false, "id1", "application/pdf", "report.pdf", Body) && !asked, "hidden, ordinary and document attachments are told apart without the body");
        suite.Check(Mapping.IsInline(false, "logo@cove.example", "image/png", "logo.png", Body) && !Mapping.IsInline(false, "other@cove.example", "", "scan.JPG", Body) && asked, "an unmarked picture is inline only when the body refers to it");
        suite.Check(Mapping.Native(1) == BodyFormat.PlainText && Mapping.Native(2) == BodyFormat.RichText && Mapping.Native(3) == BodyFormat.Html && Mapping.Native(null) == BodyFormat.Html, "native body format");

        Array byRow = new object[2, 3] { { 1, 2, 3 }, { 4, 5, 6 } }, byColumn = new object[3, 2] { { 1, 4 }, { 2, 5 }, { 3, 6 } };
        suite.Check(new[] { byRow, byColumn }.All(b => OutlookTable.Rows(b, 3) is { Count: 2 } r && r[0].SequenceEqual([1, 2, 3]) && r[1].SequenceEqual([4, 5, 6])), "table blocks are read in either orientation");

        Cursor(suite);
        return Task.CompletedTask;
    }

    static void Cursor(Suite suite)
    {
        var state = new SyncState();
        var random = new Random(7);
        string folder = FakeWorld.FolderId(1), other = FakeWorld.FolderId(2), head = new('C', 124);
        for (int i = 0; i < 20_000; i++) state.Folder(folder)[head + (0x1000L + i * 3).ToString("X12") + "0000"] = new(random.Next(1 << 23), i % 2 == 0);
        state.Folder(other)["0011223344556677"] = new(5, true);
        state.Folder(other)["FFFFFFFFFFFFFFFF"] = new(6, false);
        state.Folder(other)[new string('E', 48)] = new((1 << 23) - 1, true);
        string cursor = state.Encode("box");
        var back = SyncState.Decode("box", cursor);
        suite.Check(back != null && back.Folders.Count == 2 && back.Folders.All(f => f.Value.Count == state.Folders[f.Key].Count && f.Value.All(i => state.Folders[f.Key][i.Key] == i.Value)), "a cursor restores every id and fingerprint");
        suite.Check(cursor.Length < 20_000 * 6, "a cursor costs under six characters per message", cursor.Length.ToString());
        suite.Metric("cursor size for 20,000 messages", $"{cursor.Length / 1024.0:N0} KB");
        suite.Check(SyncState.Decode("another", cursor) == null, "a cursor from another mailbox is refused");
        suite.Check(new[] { null, "", "olk1:", "olk1:%%%", "olk9:" + cursor[5..], cursor[..^400], cursor[..200] + (cursor[200] == 'A' ? 'B' : 'A') + cursor[201..] }.All(c => SyncState.Decode("box", c) == null), "missing, foreign, truncated and altered cursors are refused");
        var when = new DateTime(2026, 1, 2, 3, 4, 5);
        int basis = SyncState.Digest(when, 1, 0, 0);
        suite.Check(new[] { SyncState.Digest(when.AddMilliseconds(1), 1, 0, 0), SyncState.Digest(when, 0, 0, 0), SyncState.Digest(when, 1, 102, 0), SyncState.Digest(when, 1, 0, 2) }.All(d => d != basis) && basis == SyncState.Digest(when, 0x11, 0, 0),
            "a fingerprint notices time, read state, reply and flag");
    }
}
