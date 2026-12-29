using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Correspo.Imap;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>What a list row says about a message, read from the server without its body, and the folders it stands in.</summary>
sealed class ImapMappingChecks : IChecks
{
    public string Area => "Imap mapping";
    public int Minimum => 61;

    const string Mixed = "MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"m\"\r\n";
    static string Part(string type, string body, string extra = "") => $"--m\r\nContent-Type: {type}\r\n{extra}\r\n{body}\r\n";

    public async Task RunAsync(Suite s)
    {
        await HeadersAsync(s);
        await FilesAsync(s);
        await FoldersAsync(s);
        Categories(s);
        Cursors(s);
        Certificates(s);
        LocalNotes(s);
    }

    static async Task HeadersAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "map", new Traits());
        w.Post("INBOX", "Plain", flags: "\\Seen \\Answered $Forwarded", minute: 1, body: "The boats  leave\r\nat nine.");
        await w.SyncAsync();
        s.Equal(true, w.Pages[0].Reset, "a first sync starts a complete pass");
        w.Post("INBOX", "Rich", minute: 2, to: "Mira Chen <mira@cove.example>, Omar <omar@reef.example>", flags: "\\Flagged Red Correspo-52656420626f6174 $label1 NonJunk",
            extra: "Cc: Zoë <zoe@reef.example>\r\nReply-To: Desk <desk@cove.example>\r\nSender: Assistant <pa@cove.example>\r\nIn-Reply-To: <first@cove.example>\r\nReferences: <zero@cove.example>\r\n <first@cove.example>\r\nImportance: high\r\nSensitivity: Company-Confidential\r\n");
        w.Post("INBOX", "=?utf-8?q?Gr=C3=BC=C3=9Fe_=E2=80=93_=D9=85=D8=B1=D8=AD=D8=A8=D8=A7?=", minute: 3, id: "enc@cove.example", from: "=?utf-8?q?J=C3=B6rg?= <joerg@cove.example>");
        w.Post("INBOX", "Low", minute: 4, extra: "X-Priority: 5\r\n");
        w.Post("INBOX", "No id", minute: 5, id: "");
        w.Post("INBOX", "Asks", minute: 6, extra: "Disposition-Notification-To: Lena <lena@cove.example>\r\n");
        w.Post("INBOX", "Asks for another", minute: 7, extra: "Disposition-Notification-To: other@reef.example\r\n");
        w.Post("INBOX", "List asks", minute: 8, extra: "Disposition-Notification-To: lena@cove.example\r\nList-Id: <all.cove.example>\r\n");
        w.Post("INBOX", "Answered receipt", minute: 9, flags: "$MDNSent", extra: "Disposition-Notification-To: lena@cove.example\r\n");
        w.Post("Junk", "Junk asks", minute: 9, extra: "Disposition-Notification-To: lena@cove.example\r\n");
        w.Post("Sent", "From me", minute: 10, from: "Mira Chen <mira@cove.example>", to: "omar@reef.example", flags: "\\Seen", extra: "Bcc: Hidden <hidden@reef.example>\r\n");
        w.Post("Archive", "Filed by me", minute: 11, from: "Mira Chen <mira@cove.example>", to: "omar@reef.example", flags: "\\Seen");
        w.Post("INBOX", "To myself", minute: 12, from: "Mira Chen <mira@cove.example>", extra: "Return-Path: <mira@cove.example>\r\n");
        w.Post("INBOX", "Leaked Bcc", minute: 13, extra: "Bcc: hidden@reef.example\r\n");
        w.Post("Drafts", "Unfinished", minute: 14, from: "Mira Chen <mira@cove.example>", flags: "\\Draft \\Seen");
        await w.SyncAsync();

        var h = w.Header("Plain");
        s.Equal("Lena Ortiz <lena@cove.example>", h.From.ToString(), "sender with name");
        s.Equal("The boats leave at nine.", h.Preview, "preview in one line");
        s.Check(h is { Unread: false, Replied: true, Forwarded: true, Outgoing: false, Draft: false, Sender: null }, "read, replied and forwarded");
        s.Equal("plain@cove.example", h.InternetMessageId, "message id without brackets");
        s.Equal(ImapWorld.Day.AddMinutes(1), h.Received, "arrival comes from the server");
        s.Equal((long)w.Letter("Plain").Bytes.Length, h.Size, "size in bytes");
        s.Check(h.ReplyTo.Count == 0, "no reply address when it is the sender");
        s.Check(h.Key.Id == "INBOX|1000|1", "key from folder, numbering and number", h.Key.Id);

        h = w.Header("Rich");
        s.Equal("mira@cove.example,omar@reef.example", string.Join(',', h.To.Select(a => a.Address)), "all recipients");
        s.Equal("Zoë <zoe@reef.example>", h.Cc.Single().ToString(), "copy recipient with accent");
        s.Equal("desk@cove.example", h.ReplyTo.Single().Address, "reply address");
        s.Equal("pa@cove.example", h.Sender?.Address, "delegate");
        s.Equal("first@cove.example", h.InReplyTo, "answers a message");
        s.Equal("zero@cove.example first@cove.example", string.Join(' ', h.References), "folded references");
        s.Check(h is { Importance: Importance.High, Sensitivity: Sensitivity.Confidential, Unread: true }, "importance and sensitivity");
        s.Equal(FlagState.Flagged, h.Flag.State, "flag");
        s.Equal("Red,Red boat", string.Join(',', h.Categories), "categories from keywords, and no keyword of another program");
        s.Equal("Grüße – مرحبا", w.Shown.Values.Single(m => m.InternetMessageId == "enc@cove.example").Subject, "encoded subject");
        s.Equal("Jörg", w.Shown.Values.Single(m => m.InternetMessageId == "enc@cove.example").From.Name, "encoded name");
        s.Equal(Importance.Low, w.Header("Low").Importance, "low priority");
        s.Equal("", w.Header("No id").InternetMessageId, "a message without an id");
        s.Check(w.Header("Asks").ReadReceiptRequested, "a receipt is asked for");
        s.Check(!w.Header("Asks for another").ReadReceiptRequested, "no receipt to somebody who didn't write");
        s.Check(!w.Header("List asks").ReadReceiptRequested, "no receipt for a list");
        s.Check(!w.Header("Answered receipt").ReadReceiptRequested, "another program already answered");
        s.Check(!w.Header("Junk asks").ReadReceiptRequested, "no receipt for junk");
        s.Check(w.Header("From me") is { Outgoing: true, Bcc: [{ Address: "hidden@reef.example" }] }, "own copy shows Bcc");
        s.Check(w.Header("Filed by me").Outgoing, "own mail stays own in another folder");
        s.Check(!w.Header("To myself").Outgoing, "mail to myself arrives as mail");
        s.Check(w.Header("Leaked Bcc").Bcc.Count == 0, "Bcc of somebody else isn't shown");
        s.Check(w.Header("Unfinished") is { Draft: true, Outgoing: false, Stamp.Length: > 0 }, "draft with a stamp");
        s.Equal(0, w.Server.Said("BODY["), "nothing was fetched in a way that marks as read");
        s.Check(!w.Letter("Rich").Flags.Contains("\\Seen"), "syncing doesn't mark as read");
    }

    static async Task FilesAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "files", new Traits());
        string picture = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
        w.Post("INBOX", "Files", extra: Mixed, body: Part("text/plain", "See both.") + Part("application/pdf; name=\"tide table.pdf\"", "JVBERg==", "Content-Disposition: attachment; filename=\"tide table.pdf\"\r\nContent-Transfer-Encoding: base64\r\n")
            + Part("message/rfc822", "Subject: Inner note\r\nFrom: a@cove.example\r\nContent-Type: text/plain\r\n\r\nInner") + "--m--");
        w.Post("INBOX", "Inline", extra: "MIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"m\"\r\n", body: Part("text/html", "<html><body><p>Look <img src=\"cid:pic\"></p></body></html>") + Part("image/png; name=\"pic.png\"", picture, "Content-ID: <pic>\r\nContent-Disposition: inline; filename=\"pic.png\"\r\nContent-Transfer-Encoding: base64\r\n") + "--m--");
        w.Post("INBOX", "Invite", extra: "MIME-Version: 1.0\r\nContent-Type: multipart/alternative; boundary=\"m\"\r\n", body: Part("text/plain", "Join us") + Part("text/calendar; method=REQUEST; charset=utf-8", "BEGIN:VCALENDAR\r\nEND:VCALENDAR") + "--m--");
        w.Post("INBOX", "Called off", extra: "MIME-Version: 1.0\r\nContent-Type: text/calendar; method=CANCEL\r\n", body: "BEGIN:VCALENDAR\r\nEND:VCALENDAR");
        w.Post("INBOX", "Une date de plus", extra: "MIME-Version: 1.0\r\nContent-Type: text/calendar; method=ADD\r\n", body: "BEGIN:VCALENDAR\r\nEND:VCALENDAR");
        w.Post("INBOX", "Accepted: the proposal");
        w.Post("INBOX", "Coming", extra: "MIME-Version: 1.0\r\nContent-Type: text/calendar; method=REPLY\r\n", body: "BEGIN:VCALENDAR\r\nEND:VCALENDAR");
        w.Post("INBOX", "Bounce", extra: "MIME-Version: 1.0\r\nContent-Type: multipart/report; report-type=delivery-status; boundary=\"m\"\r\n", body: Part("text/plain", "Failed") + Part("message/delivery-status", "Reporting-MTA: dns; cove.example\r\n\r\nFinal-Recipient: rfc822; x@cove.example\r\nAction: failed\r\nStatus: 5.1.1") + "--m--");
        w.Post("INBOX", "Receipt", extra: "MIME-Version: 1.0\r\nContent-Type: multipart/report; report-type=disposition-notification; boundary=\"m\"\r\n", body: Part("text/plain", "Read") + Part("message/disposition-notification", "Final-Recipient: rfc822; x@cove.example\r\nDisposition: manual-action/MDN-sent-manually; displayed") + "--m--");
        w.Post("INBOX", "Nameless", extra: Mixed, body: Part("text/plain", "One") + Part("application/octet-stream", "abc") + "--m--");
        await w.SyncAsync();
        s.Equal("tide table.pdf|Inner note.eml", string.Join('|', w.Header("Files").AttachmentNames), "file and attached message");
        s.Equal(0, w.Header("Inline").AttachmentNames.Count, "a picture in the text is no attachment");
        s.Equal("Look", w.Header("Inline").Preview, "preview of a formatted message");
        s.Equal(ItemKind.MeetingRequest, w.Header("Invite").Kind, "invitation");
        s.Equal(0, w.Header("Invite").AttachmentNames.Count, "the calendar part is no attachment");
        s.Equal(ItemKind.MeetingCancelled, w.Header("Called off").Kind, "cancelled meeting");
        s.Equal(ItemKind.MeetingResponse, w.Header("Coming").Kind, "answer to an invitation");
        s.Equal("MeetingRequest Mail", $"{w.Header("Une date de plus").Kind} {w.Header("Accepted: the proposal").Kind}", "one more date is an invitation, and mail that only reads like an answer is mail");
        s.Check(w.Header("Bounce") is { Kind: ItemKind.DeliveryReport, AttachmentNames.Count: 0 }, "delivery report");
        s.Check(w.Header("Receipt") is { Kind: ItemKind.ReadReceipt, AttachmentNames.Count: 0 }, "read receipt");
        s.Equal("Attachment.dat", string.Join('|', w.Header("Nameless").AttachmentNames), "a file without a name");

        var raw = await w.Provider.ContentAsync(w.Key("Files"), default);
        s.Check(raw.Mime!.AsSpan().SequenceEqual(w.Letter("Files").Bytes), "content is the message byte for byte");
        s.Check(!w.Letter("Files").Flags.Contains("\\Seen"), "reading doesn't mark as read");
        var formats = new Formats.MessageFormats();
        var content = formats.Read(w.Key("Files"), raw);
        var pdf = content.Attachments.Single(a => a.Name == "tide table.pdf");
        s.Equal("%PDF", Encoding.ASCII.GetString(await w.Provider.AttachmentAsync(w.Key("Files"), pdf.Id, default)), "attachment by the id the reader uses");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.AttachmentAsync(w.Key("Files"), "99", default)))?.Error, "an attachment that isn't there");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.ContentAsync(new("mira", "INBOX|1000|999"), default)))?.Error, "a message that isn't there");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.ContentAsync(new("mira", "nonsense"), default)))?.Error, "a key that means nothing");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.ContentAsync(new("mira", "INBOX|7|1"), default)))?.Error, "a number from another numbering isn't read as another message");
    }

    static async Task FoldersAsync(Suite s)
    {
        await using (var w = new ImapWorld(s, "tree", new Traits { Trash = "Papierkorb" }))
        {
            w.Server.Mail.Create("Projects"); w.Server.Mail.Create("Projects/Pier"); w.Server.Mail.Create("Übersee"); w.Server.Mail.Create("Everything", "\\All");
            w.Post("INBOX", "One"); w.Post("INBOX", "Two", flags: "\\Seen");
            await w.SyncAsync();
            s.Equal("Inbox,Papierkorb", string.Join(',', w.Folder(FolderKind.Inbox).Name, w.Folder(FolderKind.Deleted).Name), "purpose from the server, name as it is there");
            s.Check(w.Folder(FolderKind.Inbox) is { Total: 2, Unread: 1 }, "counters");
            s.Equal(w.Folder("Projects").Id, w.Folder("Pier").ParentId, "folder in a folder");
            s.Equal("Übersee", w.Folder("Übersee").Id, "name in another alphabet");
            s.Check(!w.Folders.Any(f => f.Name == "Everything"), "a view of all mail isn't shown twice");
            s.Equal(1, w.Folders.Count(f => f.Kind == FolderKind.Archive), "one archive");
        }
        await using (var w = new ImapWorld(s, "names", new Traits { SpecialUse = false, Trash = "Deleted Items" }))
        {
            await w.SyncAsync();
            s.Check(w.Folder(FolderKind.Sent).Name == "Sent" && w.Folder(FolderKind.Deleted).Name == "Deleted Items" && w.Folder(FolderKind.Junk).Name == "Junk", "well-known names when the server says nothing");
        }
        foreach (var (language, trash, names) in new[] { ("German", "Papierkorb", new[] { "Entw\u00FCrfe", "Gesendet", "Spamverdacht", "Archiv" }), ("French", "Corbeille", ["Brouillons", "Messages envoy\u00E9s", "Ind\u00E9sirables", "Archives"]), ("Arabic", "المهملات", ["المسودات", "العناصر المرسلة", "البريد العشوائي", "الأرشيف"]) })
        {
            await using var w = new ImapWorld(s, "names", new Traits { SpecialUse = false, Trash = trash, Names = names }); await w.SyncAsync();
            s.Equal(string.Join(',', names.Append(trash)), string.Join(',', new[] { FolderKind.Drafts, FolderKind.Sent, FolderKind.Junk, FolderKind.Archive, FolderKind.Deleted }.Select(k => w.Folders.FirstOrDefault(f => f.Kind == k)?.Name ?? "none")), $"{language} names when the server says nothing");
        }
        await using (var w = new ImapWorld(s, "gmailtree", new Traits { Gmail = true, AllMail = "Alle Nachrichten", Trash = "Papierkorb" }))
        {
            w.Server.Mail.Create("Work"); w.Server.Mail.Create("Work/Pier");
            w.Post("", "One", labels: "\\Inbox|Work"); w.Post("", "Two", labels: "\\Inbox", flags: "\\Seen");
            await w.SyncAsync();
            s.Equal("Inbox:Inbox,Drafts:Drafts,Sent Mail:Sent,Alle Nachrichten:Archive,Papierkorb:Deleted,Spam:Junk,Work:Other,Pier:Other", string.Join(',', w.Folders.Select(f => $"{f.Name}:{f.Kind}")), "Gmail's folders without container, Starred and Important");
            s.Equal("Work", w.Folder("Pier").ParentId, "label below a label");
            s.Check(w.Folder(FolderKind.Inbox) is { Total: 2, Unread: 1 } && w.Folder("Work") is { Total: 0, Unread: 0 }, "a message with two labels is counted once");
            s.Check(w.Shown.Values.All(h => h.Key.Id.StartsWith('g') && h.ConversationId?.StartsWith('g') == true), "Gmail's own numbers for message and conversation");
        }
        await using (var w = new ImapWorld(s, "hidden", new Traits { Gmail = true, Hidden = "\\All" }))
        {
            var trouble = await ImapChecks.Trouble(() => w.Provider.FoldersAsync("mira", default));
            s.Check(trouble is { Error: MailError.AccessDenied } && trouble.Message.Contains("Show in IMAP", StringComparison.Ordinal), "a hidden All Mail is explained", trouble?.Message);
        }
    }

    static void Categories(Suite s)
    {
        foreach (var name in new[] { "Red", "Red category", "Straße", "a(b)*", "Correspo-52", "$odd", "NonJunk", "Follow_up.1" })
        {
            string keyword = Mapping.Categories.Keyword(name);
            s.Check(keyword.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && Mapping.Categories.Name(keyword) == name, "category survives as a keyword: " + name, keyword);
        }
    }

    static void Cursors(Suite s)
    {
        var state = new SyncState(true) { Turn = 3 };
        var shelf = state.Shelves["\\All"] = new(7) { Next = 90, Change = 1234567890123, Complete = true };
        foreach (uint uid in new uint[] { 5, 88, 12 }) shelf.Items[uid] = new(uid * 77, 1_700_000_000_000_000_000UL - uid);
        state.Leaving.Add("g5");
        string cursor = state.Write();
        var again = SyncState.Read(cursor, true)!;
        s.Check(again.Turn == 3 && again.Leaving.SetEquals(["g5"]) && again.Shelves["\\All"] is { Validity: 7, Next: 90, Change: 1234567890123, Complete: true } back && back.Items.OrderBy(i => i.Key).SequenceEqual(shelf.Items.OrderBy(i => i.Key)), "a cursor comes back as it was");
        s.Check(SyncState.Read(cursor, false) == null && SyncState.Read(null, true) == null && SyncState.Read("gmail:abc", true) == null && SyncState.Read(cursor[..^6], true) == null, "a foreign, damaged or cut cursor starts over");
        char[] broken = cursor.ToCharArray(); broken[cursor.Length / 2] = broken[cursor.Length / 2] == 'A' ? 'B' : 'A';
        s.Check(SyncState.Read(new(broken), true) == null, "one wrong character is noticed");
        var large = new SyncState(true); var items = (large.Shelves["\\All"] = new(1)).Items;
        var random = new Random(4); ulong id = 1_500_000_000_000_000_000;
        for (uint uid = 1; uid <= 100_000; uid++) items[uid] = new(random.Next(12) == 0 ? 0xABCDEF01 : 0x12345678, id += (ulong)random.NextInt64(10_000_000_000));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int size = large.Write().Length;
        s.Metric("cursor of 100,000 Gmail messages", $"{size / 1000} KB in {clock.ElapsedMilliseconds} ms");
        s.Check(size < 1_500_000, "the cursor of a large mailbox stays small", size.ToString());
    }

    static void Certificates(Suite s)
    {
        s.Check(Imap.SignIn.Trusted(SslPolicyErrors.None, []), "a good certificate");
        s.Check(!Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateNameMismatch, []) && !Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateNotAvailable, []), "another name or no certificate");
        s.Check(!Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateChainErrors, [X509ChainStatusFlags.UntrustedRoot]) && !Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateChainErrors, []), "an unknown issuer");
        s.Check(!Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateChainErrors, [X509ChainStatusFlags.RevocationStatusUnknown, X509ChainStatusFlags.Revoked]), "a withdrawn certificate");
        s.Check(!Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, [X509ChainStatusFlags.OfflineRevocation]), "another name isn't excused by a missing list");
        s.Check(Imap.SignIn.Trusted(SslPolicyErrors.RemoteCertificateChainErrors, [X509ChainStatusFlags.RevocationStatusUnknown, X509ChainStatusFlags.OfflineRevocation]), "a list of withdrawn certificates that can't be fetched");
    }

    static void LocalNotes(Suite s)
    {
        string path = Path.Combine(s.Folder("imap-notes"), "notes.log");
        var clock = new ImapClock(ImapWorld.Day);
        using (var notes = new Notes(path, clock)) { s.Check(notes.Incomplete, "new notes know that they are new"); notes["a"] = "1"; notes["b"] = "2"; notes["a"] = "3"; notes["b"] = null; }
        using (var notes = new Notes(path, clock)) s.Check(notes.Incomplete, "and still do after a restart");
        clock.Advance(TimeSpan.FromDays(31));
        using (var notes = new Notes(path, clock)) s.Check(notes is { Incomplete: false } && notes["a"] == "3" && notes["b"] == null, "notes survive a restart");
        File.AppendAllText(path, "0badc0de [\"c\",\"4");
        using (var notes = new Notes(path, clock)) { s.Check(notes is { Incomplete: false } && notes["a"] == "3" && notes["c"] == null, "a line cut by a crash is left out, and nothing else is missing"); notes["d"] = "5"; }
        using (var notes = new Notes(path, clock)) s.Check(notes["d"] == "5" && notes["a"] == "3", "writing goes on after a cut line");
        var lines = File.ReadAllLines(path); lines[0] = lines[0].Replace('3', '9'); File.WriteAllText(path, string.Join('\n', lines) + "\n");
        using (var notes = new Notes(path, clock)) s.Check(notes.Incomplete && notes["d"] == "5", "a damaged line is noticed and doubted");
        using (var notes = new Notes(path, clock)) s.Check(notes.Incomplete, "the doubt outlives the repair");
        using (var notes = new Notes(path, clock))
        {
            notes.Write([("x", "1")], ["m1", "m2"]);
            long first = notes.Touched(0).Now;
            notes.Write([("x", "1")], ["m1"]);
            s.Check(notes.Touched(first).Messages.Count == 0 && notes.Touched(0).Messages.Count == 2, "a note that says the same touches nothing");
            notes.Write([("x", "2")], ["m3"]);
            s.Check(notes.Touched(first).Messages is ["m3"], "only what is newer than the cursor");
            notes.Settle(notes.Touched(0).Now);
            s.Check(notes.Touched(0).Messages is ["m3"], "what the index has is forgotten, except for the newest");
        }
        using (var notes = new Notes(path, new ImapClock(ImapWorld.Day.AddYears(-1)))) { long before = notes.Touched(0).Now; notes.Write([("x", "3")], ["m4"]); s.Check(notes.Touched(before).Messages is ["m4"], "a clock set back hides nothing"); }
    }
}
