using Microsoft.Data.Sqlite;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>
/// Which mail forms a subject folder. Meeting messages and mail without a subject belong to none, notices go with the email they
/// speak about, and an index that 0.1.0 wrote is brought to the same rule.
/// </summary>
public sealed class StoreSubjectRuleChecks : IChecks
{
    public string Area => "Store subject rule";
    public int Minimum => 100;

    static readonly MailAddress Post = new("Mail Delivery", "postmaster@beacon.example");

    public async Task RunAsync(Suite suite)
    {
        await Outside(suite);
        await Notices(suite);
        await Alike(suite);
        await Upgrade(suite);
        await BreakSubjects(suite);
        await Whoever(suite);
        await Corrected(suite);
    }

    /// <summary>
    /// An index that took meeting messages for mail, because their service hadn't said clearly enough what they are. The service names them
    /// by their ids, and nothing is read again. Mail that the earlier rule kept out for its words comes back.
    /// </summary>
    static async Task Corrected(Suite suite)
    {
        await using var w = new StoreWorld(suite, "corrected");
        var mail = w.Mail("Planning call", Nora, body: "agenda for the call");
        var cancelled = w.Mail("Canceled: Planning call", Nora, body: "the call is postponed", with: h => h with { Unread = true });
        var french = w.Mail("Annulé : réunion de chantier", Omar, body: "le chantier attend");
        var answered = w.Mail("Zugesagt: Kick-off", Tala);
        var written = w.Mail("RE: Zugesagt: Kick-off", Me, [Tala], reply: answered.InternetMessageId);
        var proposal = w.Mail("Accepted: the proposal", Omar);
        await w.OpenAsync(suite);
        string planning = await w.SubjectOf(mail);
        suite.Equal("Accepted: the proposal 1 0|Annulé : réunion de chantier 1 0|Planning call 2 1|Zugesagt: Kick-off 2 0", await Listed(w), "taken for mail, a cancellation and an answer are among the subjects");
        int fetched = w.Provider.Fetched.Count;
        await w.Box.DisposeAsync();
        using (var c = Raw(w))
        {
            Run(c, StoreWorld.Unthreaded);
            // As the version before left it: it kept "Accepted: the proposal" out because the mailbox knew a meeting of that title.
            Run(c, "UPDATE message SET subject=0 WHERE item=$1", proposal.Key.Id);
            Run(c, "INSERT INTO evidence(topic, kind, value, letter, subject) VALUES(1, 'v', '', '', 0), (1, 'a', 'x', '', 0)");
            Later(c); Run(c, "PRAGMA user_version=2");
        }
        var hold = new TaskCompletionSource();
        w.Provider.BeforePage = (_, _) => hold.Task;
        await w.Create().StartAsync(None);
        suite.Equal("none 0", $"{await w.SubjectOf(proposal)} {w.Stored("SELECT count(*) FROM evidence WHERE kind IN ('a', 'v')")}", "until the service has been asked, mail that an earlier version kept out stays out");
        w.Provider.KindsNext = new Dictionary<string, ItemKind> { [cancelled.Key.Id] = ItemKind.MeetingCancelled, [french.Key.Id] = ItemKind.MeetingCancelled, [answered.Key.Id] = ItemKind.MeetingResponse, ["never-seen"] = ItemKind.MeetingRequest };
        w.Provider.BeforePage = null;
        hold.SetResult();
        await w.Box.SyncAsync(None);
        suite.Equal("Accepted: the proposal 1 0|Planning call 1 0|Zugesagt: Kick-off 1 0", await Listed(w), "named by the service, they leave the subjects in any language, and one that held nothing else disappears");
        suite.Equal("none none none", $"{await w.SubjectOf(cancelled)} {await w.SubjectOf(french)} {await w.SubjectOf(answered)}", "none of them belongs to a subject any more");
        suite.Check(await w.SubjectOf(mail) == planning && await w.SubjectOf(written) != "none", "the email beside the cancellation keeps its subject, and what a person wrote about the meeting stays correspondence");
        suite.Check(await w.SubjectOf(proposal) != "none", "a real email 'Accepted: the proposal' is among the subjects");
        suite.Equal("6|m1 m2|m2|m2", $"{(await w.Ids(ListScope.Latest)).Length}|{await w.Find("planning")}|{await w.Find("postponed")}|{string.Join(' ', await w.Ids(new(ScopeKind.Unread)))}", "meeting messages stay in Latest mail, in search by subject and text, and in Unread");
        suite.Check((await w.Ids(ListScope.Folder("a", "inbox"))).Contains(cancelled.Key.Id) && (await w.Box.HeaderAsync(cancelled.Key, None))!.Kind == ItemKind.MeetingCancelled, "and in their folder, as what they are");
        suite.Equal(fetched, w.Provider.Fetched.Count, "no text is read again for it");
        suite.Equal("0 0", $"{w.Stored("SELECT count(*) FROM message WHERE notice < 0")} {w.Stored("SELECT count(*) FROM evidence e WHERE NOT EXISTS(SELECT 1 FROM message m WHERE m.thread=e.thread)")}", "every row is filed, and the empty subject draws no mail any more");
        // A change the service hasn't confirmed yet, and what the service says about the kind, both hold.
        var late = w.Mail("Verschoben: Baustelle", Omar);
        await w.Box.SyncAsync(None);
        var slow = new TaskCompletionSource();
        w.Provider.BeforeApply = (_, _) => slow.Task;
        var change = w.Box.ApplyAsync(new MailChange.SetFlag([late.Key], new(FlagState.Flagged)), None);
        await suite.Until(() => w.Box.HeaderAsync(late.Key, None).Result!.Flag.State == FlagState.Flagged, "the flag to show", 10);
        w.Provider.KindsNext = new Dictionary<string, ItemKind> { [late.Key.Id] = ItemKind.MeetingRequest };
        await w.Box.SyncAsync(None);
        suite.Check(await w.Box.HeaderAsync(late.Key, None) is { Kind: ItemKind.MeetingRequest, Flag.State: FlagState.Flagged } && await w.SubjectOf(late) == "none", "a flag that is still on its way stays when the kind is put right");
        w.Provider.Refuse = key => new(key, false, MailError.Rejected, "No.");
        slow.SetResult();
        await change;
        suite.Check(await w.Box.HeaderAsync(late.Key, None) is { Kind: ItemKind.MeetingRequest, Flag.State: FlagState.None }, "and the kind stays when the flag is refused");
    }

    /// <summary>
    /// Only the kind of an item says that it is a meeting message: neither its words nor a meeting of the same title in the mailbox do.
    /// And a notice finds its email in whatever order and wording the two arrive.
    /// </summary>
    static async Task Whoever(Suite suite)
    {
        {
            await using var w = new StoreWorld(suite, "whoever-plain");
            MailAddress airline = new("Skyline Air", "bookings@skyline.example"), bank = new("Souq Bank", "alerts@souqbank.example");
            string[] titles = ["Accepted: quote Q-118 for the brochure", "Declined: card payment at Souq", "Tentative: agenda for Thursday", "Cancelled: flight to Doha on 14 March", "تم القبول: عرض السعر للتقرير السنوي"];
            MailAddress[] senders = [Nora, bank, Omar, airline, Tala];
            var plain = titles.Select((title, i) => w.Mail(title, senders[i])).ToArray();
            // The mailbox knows two meetings: one by an update to its invitation, one by the owner's own answer.
            w.Mail("Updated: Site visit", Omar, with: As(ItemKind.MeetingRequest));
            w.Mail("Accepted: Board dinner", Me, [Nora], with: As(ItemKind.MeetingResponse));
            var visit = w.Mail("Zugesagt: Site visit", Tala, with: As(ItemKind.MeetingResponse));
            var dinner = w.Mail("Board dinner, no longer on", Omar, with: As(ItemKind.MeetingCancelled));
            var early = w.Mail("Accepted: Planning call", Omar);
            await w.OpenAsync(suite);
            suite.Equal(string.Join('|', titles.Append("Accepted: Planning call").Order(StringComparer.Ordinal)), string.Join('|', (await w.Subjects()).Select(f => f.Name).Order(StringComparer.Ordinal)),
                "plain mail that begins like an answer to an invitation has a subject under its whole title");
            suite.Equal("none none", $"{await w.SubjectOf(visit)} {await w.SubjectOf(dinner)}", "an answer and a cancellation belong to no subject whatever words they come in and whoever sent them");
            var reply = w.Mail("RE: Declined: card payment at Souq", Me, [bank], reply: plain[1].InternetMessageId);
            var invited = w.Mail("Planning call", Omar, with: As(ItemKind.MeetingRequest));
            await w.Box.SyncAsync(None);
            suite.Equal("one subject of 2", await Together(w, plain[1], reply), "the owner's reply to such an email is filed with it");
            suite.Check(await Together(w, early) == "one subject of 1" && await w.SubjectOf(invited) == "none" && (await w.Ids(ListScope.Latest)).Contains(invited.Key.Id),
                "an invitation of the same title that arrives later takes no email out of the subjects and joins none, and stays in Latest mail", await Listed(w));
            var own = w.Mail("Cancelled: Site visit", Me, [Omar, Tala]);
            var away = w.Mail("Automatic reply: Cancelled: Site visit", Tala, with: h => h with { Unread = true });
            await w.Box.SyncAsync(None);
            suite.Check(await Together(w, own, away) == "one subject of 2" && (await w.Subjects()).Any(f => f.Name == "Cancelled: Site visit" && f.Unread == 1),
                "an email the owner wrote is mail even about a meeting the mailbox knows, and an automatic reply to it is filed with it", $"{await Together(w, own, away)}: {await Listed(w)}");
        }
        {
            // A receipt in words nobody listed is indexed before the email it names.
            await using var w = new StoreWorld(suite, "whoever-early");
            var read = w.Mail("Gelesen: Budget review", Nora, reply: "<budget@mail.example>", with: As(ItemKind.ReadReceipt));
            var failed = w.Mail("Delivery Status Notification (Failure)", Post, reply: "<budget@mail.example>", with: As(ItemKind.DeliveryReport));
            await w.OpenAsync(suite);
            suite.Equal("none none|", $"{await w.SubjectOf(read)} {await w.SubjectOf(failed)}|{await Listed(w)}", "a receipt and a report that name an email which isn't here belong to no subject and make none");
            var sent = w.Mail("Budget review", Me, [Nora], mid: "<budget@mail.example>");
            await w.Box.SyncAsync(None);
            suite.Check(await w.SubjectOf(read) == await w.SubjectOf(sent) && await w.SubjectOf(failed) == await w.SubjectOf(sent) && await Listed(w) == "Budget review 3 0",
                "when that email arrives it takes them in, whatever language they are worded in", await Listed(w));
        }
        {
            // A colleague is copied on two chains of one name. Nothing she or her mailbox sends about one of them joins the two.
            await using var w = new StoreWorld(suite, "whoever-copied");
            var a = w.Mail("Budget review", Me, [Nora], cc: [Lina]);
            var b = w.Mail("Budget review", Me, [Omar], cc: [Lina]);
            var receipt = w.Mail("Read: Budget review", Lina, reply: b.InternetMessageId, with: As(ItemKind.ReadReceipt));
            var away = w.Mail("Automatic reply: Budget review", Lina);
            await w.OpenAsync(suite);
            suite.Check(await w.SubjectOf(a) != await w.SubjectOf(b) && await w.SubjectOf(receipt) == await w.SubjectOf(b), "a read receipt from a colleague in copy is filed with the email it names and joins nothing", await Listed(w));
            suite.Check(await w.SubjectOf(away) == await w.SubjectOf(b) && await Listed(w) == "Budget review 3 0|Budget review 1 0", "her automatic reply that names no email goes to the subject she was last written to, and to that one only", await Listed(w));
        }
    }

    // ---- Review "BreakSubjects": attacks on the subject rule ----------------------------------------------------------
    // Added by the adversarial review of this round. The checks marked DEFECT failed when they were written and describe what the
    // owner must find; the others are attacks the rule withstood and stay as protection. None of them may be weakened to pass.

    /// <summary>The subject both belong to and how many emails it counts, or what is wrong.</summary>
    static async Task<string> Together(StoreWorld w, params MessageHeader[] mail)
    {
        var ids = new List<string>();
        foreach (var h in mail) ids.Add(await w.SubjectOf(h));
        if (ids.Contains("none")) return "outside the subjects: " + string.Join(' ', mail.Zip(ids).Where(p => p.Second == "none").Select(p => p.First.Key.Id));
        if (ids.Distinct().Count() > 1) return "in " + ids.Distinct().Count() + " subjects";
        var listed = (await w.Subjects()).SingleOrDefault(f => f.Id == ids[0]);
        return listed == null ? "in a subject that is not listed" : $"one subject of {listed.Count}";
    }

    static async Task BreakSubjects(Suite suite)
    {
        await BreakSubjectsPeople(suite);
        await BreakSubjectsNotices(suite);
        await BreakSubjectsCounts(suite);
        await BreakSubjectsUpgrade(suite);
    }

    /// <summary>Mail that a person wrote and that begins with a word a calendar or a mail system uses.</summary>
    static async Task BreakSubjectsPeople(Suite suite)
    {
        await using var w = new StoreWorld(suite, "review-people");
        MailAddress airline = new("Skyline Air", "bookings@skyline.example");
        // DEFECT. The owner cancels a workshop by email. It is plain mail from the owner, not an answer from anybody's calendar.
        var own = w.Mail("Cancelled: Friday's workshop", Me, [Nora, Omar], body: "I am sorry, the room is not free");
        var ownReply = w.Mail("RE: Cancelled: Friday's workshop", Nora, reply: own.InternetMessageId, body: "what a pity, shall we move it");
        var away = w.Mail("Out of office: who covers whom in August", Me, [Lina, Hadi], body: "here is the plan for August");
        // DEFECT. An airline cancels a flight, the owner answers, the airline answers again: three emails of one correspondence.
        var flight = w.Mail("Cancelled: flight to Doha on 14 March", airline, body: "we are sorry to tell you");
        var asked = w.Mail("RE: Cancelled: flight to Doha on 14 March", Me, [airline], reply: flight.InternetMessageId, body: "please rebook me");
        var rebooked = w.Mail("RE: Cancelled: flight to Doha on 14 March", airline, reply: asked.InternetMessageId, body: "you are rebooked");
        // Held. Titles that only begin with such a word, without the colon after it or with more words before it.
        string[] alike = ["Accepted manuscript: chapter 3", "Declined cards report", "Tentative agenda", "Out of office policy", "Read: this first", "Delivered: AR26 printed copies", "Undeliverable budget lines", "Cancelled flights: what to do"];
        var plain = alike.Select(n => w.Mail(n, Nora)).ToArray();
        await w.OpenAsync(suite);

        suite.Equal("one subject of 2", await Together(w, own, ownReply), "review: the owner's own email 'Cancelled: Friday's workshop' is correspondence, in one subject with the reply to it");
        suite.Equal("one subject of 1", await Together(w, away), "review: the owner's own email 'Out of office: who covers whom in August' is correspondence and has a subject");
        suite.Equal("one subject of 3", await Together(w, flight, asked, rebooked), "review: a cancellation from an airline, the answer to it and the airline's reply are one subject of three emails");
        var folders = await w.Subjects();
        var owners = new List<string>();
        foreach (var h in plain) owners.Add(await w.SubjectOf(h));
        suite.Equal(string.Join('|', alike.Order(StringComparer.Ordinal)), string.Join('|', folders.Where(f => owners.Contains(f.Id)).Select(f => f.Name).Order(StringComparer.Ordinal)),
            "review: 'Accepted manuscript: chapter 3', 'Tentative agenda', 'Read: this first' and their like each keep a subject under the full title");
        suite.Equal(14, (await w.Ids(ListScope.Latest)).Length, "review: whatever the rule makes of them, all fourteen emails are in Latest mail");

        // Held. Prefixes are dropped, and what tells two reports apart is kept.
        suite.Equal("", string.Join(" / ", new[] { "RE: RE: FW: AW: TR: SV: Budget", "re:fw:Budget", "RE : Budget", "Re[2]: Fwd(3): Budget", "  Re:   BUDGET  ", "رد: إعادة توجيه: Budget" }.Where(s => SubjectText.Key(s) != "budget")),
            "review: repeated prefixes of several languages, Arabic ones, counters, case and spacing all lead to the same subject");
        string[] apart = ["Report 2025", "Report 2026", "Invoice 2026-118", "Invoice 2026-119", "Budget v1.2", "Budget v1.20", "Budget", "Budget?", "Budget!", "Budget.", "AR26 (draft)", "AR26 (final)", "Budget 12/03", "Budget 13/03", "Budget - final", "Budget – final"];
        suite.Equal(apart.Length, apart.Select(SubjectText.Key).Distinct().Count(), "review: years, invoice numbers, versions, dates and punctuation keep two subjects apart");
    }

    /// <summary>Notices beside two chains of one name, and notices worded in a way nobody listed.</summary>
    static async Task BreakSubjectsNotices(Suite suite)
    {
        {
            // Held. Two unrelated chains of one name, each with a notice that names its email.
            await using var w = new StoreWorld(suite, "review-two");
            var a = w.Mail("Budget review", Nora);
            var b = w.Mail("Budget review", Omar);
            var toA = w.Mail("RE: Budget review", Me, [Nora], reply: a.InternetMessageId);
            var auto = w.Mail("Automatic reply: Budget review", Nora, reply: toA.InternetMessageId);
            var toB = w.Mail("RE: Budget review", Me, [Omar], reply: b.InternetMessageId);
            var bounce = w.Mail("Undeliverable: Budget review", Post, reply: toB.InternetMessageId, with: As(ItemKind.DeliveryReport));
            await w.OpenAsync(suite);
            suite.Check(await Together(w, a, toA, auto) == "one subject of 3" && await Together(w, b, toB, bounce) == "one subject of 3" && await w.SubjectOf(a) != await w.SubjectOf(b),
                "review: of two unrelated chains with one name, each keeps its own automatic reply and its own delivery failure", $"{await Together(w, a, toA, auto)} / {await Together(w, b, toB, bounce)}");
            suite.Equal("m5|m6 m2", $"{string.Join(' ', await w.Ids(ListScope.Subject(await w.SubjectOf(b)), BoxFilter.Sent))}|{string.Join(' ', await w.Ids(ListScope.Subject(await w.SubjectOf(b)), BoxFilter.Inbox))}",
                "review: a delivery failure whose email is in Sent only is filed with it, the email under Sent and the failure under Inbox");
        }
        {
            // DEFECT. A colleague was copied on two unrelated chains of one name. Her automatic reply names the email it answers.
            await using var w = new StoreWorld(suite, "review-glue");
            var a = w.Mail("Budget review", Me, [Nora], cc: [Lina]);
            var b = w.Mail("Budget review", Me, [Omar], cc: [Lina]);
            await w.OpenAsync(suite);
            suite.Check(await w.SubjectOf(a) != await w.SubjectOf(b), "review: two chains of one name with different clients and the same colleague in copy are two subjects");
            var auto = w.Mail("Automatic reply: Budget review", Lina, reply: a.InternetMessageId);
            await w.Box.SyncAsync(None);
            suite.Check(await w.SubjectOf(a) != await w.SubjectOf(b) && await w.SubjectOf(auto) == await w.SubjectOf(a),
                "review: the colleague's automatic reply is filed with the email it answers and does not join the two subjects into one", $"a and b {(await w.SubjectOf(a) == await w.SubjectOf(b) ? "joined" : "apart")}: {await Listed(w)}");
        }
        {
            // DEFECT. The same when the automatic reply is indexed first, as in a first sync that brings the newest mail first.
            await using var w = new StoreWorld(suite, "review-early");
            w.Mail("Automatic reply: Budget review", Lina, date: new(2026, 3, 5, 0, 0, 0, TimeSpan.Zero));
            await w.OpenAsync(suite);
            var a = w.Mail("Budget review", Me, [Nora], cc: [Lina]);
            var b = w.Mail("Budget review", Me, [Omar], cc: [Lina]);
            await w.Box.SyncAsync(None);
            suite.Check(await w.SubjectOf(a) != "none" && await w.SubjectOf(b) != "none" && await w.SubjectOf(a) != await w.SubjectOf(b),
                "review: an automatic reply that was indexed before the two emails does not join their subjects into one either", await Listed(w));
        }
        {
            // DEFECT. The item itself says that it is a receipt or a report, and it names its email. Its wording is the other side's.
            await using var w = new StoreWorld(suite, "review-words");
            var sent = w.Mail("Budget review", Me, [Nora]);
            var read = w.Mail("Gelesen: Budget review", Nora, reply: sent.InternetMessageId, with: As(ItemKind.ReadReceipt));
            var failed = w.Mail("Delivery Status Notification (Failure)", Post, reply: sent.InternetMessageId, with: As(ItemKind.DeliveryReport));
            // Held. The same without a link says nothing about which email it means.
            var loose = w.Mail("Delivery Status Notification (Failure)", Post, with: As(ItemKind.DeliveryReport));
            // Held. A receipt for an email that has since been removed for good.
            var gone = w.Mail("Old plan", Me, [Omar]);
            var receipt = w.Mail("Read: Old plan", Omar, reply: gone.InternetMessageId, with: As(ItemKind.ReadReceipt));
            await w.OpenAsync(suite);
            suite.Equal(await w.SubjectOf(sent), await w.SubjectOf(read), "review: a read receipt worded in another language that names its email is filed with that email");
            suite.Equal(await w.SubjectOf(sent), await w.SubjectOf(failed), "review: a delivery report in words of its own that names its email is filed with that email");
            suite.Equal("none", await w.SubjectOf(loose), "review: a delivery report that names no email is filed nowhere, not by a guess");
            w.Provider.Remove(gone.Key);
            await w.Box.SyncAsync(None);
            suite.Check(await w.SubjectOf(receipt) == "none" && (await w.Subjects()).All(f => f.Name != "Old plan") && (await w.Ids(ListScope.Latest)).Contains(receipt.Key.Id) && (await w.Ids(ListScope.Folder("a", "inbox"))).Contains(receipt.Key.Id),
                "review: a read receipt for an email that was removed since belongs to no subject, makes none, and stays in Latest mail and the Inbox");
        }
    }

    /// <summary>What a folder counts and where it stands in the list when notices are in it.</summary>
    static async Task BreakSubjectsCounts(Suite suite)
    {
        string Order(IEnumerable<SubjectFolder> folders) => string.Join('|', folders.Select(f => $"{f.Name} {f.Count} {f.Unread}"));
        {
            await using var w = new StoreWorld(suite, "review-counts");
            var one = w.Mail("Alpha plan", Nora);
            var two = w.Mail("Beta plan", Me, [Omar]);
            var auto = w.Mail("Automatic reply: Alpha plan", Nora, with: h => h with { Unread = true });
            var three = w.Mail("Gamma plan", Tala);
            var bounce = w.Mail("Undeliverable: Beta plan", Post, reply: two.InternetMessageId, with: As(ItemKind.DeliveryReport, unread: true));
            await w.OpenAsync(suite);
            suite.Equal("Beta plan 2 1|Gamma plan 1 0|Alpha plan 2 1", Order(await w.Subjects()), "review: by latest activity a subject stands where its newest email or notice puts it, and counts both");
            suite.Equal("Alpha plan 2 1|Beta plan 2 1|Gamma plan 1 0", Order(await w.Subjects(SubjectOrder.Alphabetical)), "review: A to Z lists the same subjects with the same counts");
            suite.Check((await w.Subjects()).Single(f => f.Name == "Alpha plan").Latest == auto.Received && (await w.Subjects()).Single(f => f.Name == "Beta plan").Latest == bounce.Received, "review: the latest activity of each is the time of its notice");
            await w.Box.ApplyAsync(new MailChange.SetUnread([bounce.Key], false), None);
            suite.Equal("Beta plan 2 0|Gamma plan 1 0|Alpha plan 2 1", Order(await w.Subjects()), "review: marking a notice as read lowers the unread count of its subject and changes nothing else");
            await w.Box.ApplyAsync(new MailChange.SetFlag([bounce.Key], new(FlagState.Flagged)), None);
            suite.Equal("m5|m5|m2 m5", $"{string.Join(' ', await w.Ids(new(ScopeKind.Flagged)))}|{await w.Find("undeliverable")}|{await w.Find("subject:beta")}", "review: a notice inside a subject is flagged, found by its own words and found with its email");
            await w.Box.ApplyAsync(new MailChange.Move([auto.Key], "deleted"), None);
            suite.Check(Order(await w.Subjects()) == "Beta plan 2 0|Gamma plan 1 0|Alpha plan 1 0" && (await w.Subjects()).Single(f => f.Name == "Alpha plan").Latest == one.Received,
                "review: deleting the notice takes it out of the count and the subject's latest activity is its email's again", Order(await w.Subjects()));
        }
        {
            // DEFECT. The usual way to delete is a move to Deleted Items. The folder then holds a notice alone.
            await using var w = new StoreWorld(suite, "review-deleted");
            var sent = w.Mail("Old address", Me, [Omar]);
            var bounce = w.Mail("Undeliverable: Old address", Post, reply: sent.InternetMessageId, with: As(ItemKind.DeliveryReport, unread: true));
            await w.OpenAsync(suite);
            string home = await w.SubjectOf(sent);
            await w.Box.ApplyAsync(new MailChange.Move([sent.Key], "deleted"), None);
            await w.Box.SyncAsync(None);
            suite.Equal("", Order(await w.Subjects()), "review: when its only email goes to Deleted Items, a folder of notices is no longer listed");
            var row = (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows.Single(r => r.Key == bounce.Key);
            suite.Check(await w.SubjectOf(bounce) == "none" && row.SubjectId.Length == 0 && row.SubjectName.Length == 0,
                "review: and its notice belongs to no subject then, exactly as when the email is removed for good", $"subject of the notice: {(await w.SubjectOf(bounce) == home ? "the folder that is not listed" : await w.SubjectOf(bounce))}, its row names '{row.SubjectName}', and that folder counts {(await w.Box.SubjectAsync(home, None))?.Count}");
            await w.Box.ApplyAsync(new MailChange.Move([sent.Key], "sent"), None);
            await w.Box.SyncAsync(None);
            suite.Check(Order(await w.Subjects()) == "Old address 2 1" && await w.SubjectOf(bounce) == home && await w.SubjectOf(sent) == home, "review: the folder is back under its id, with the notice, when the email is restored", Order(await w.Subjects()));
        }
    }

    /// <summary>An index of 0.1.0 whose re-filing was cut short, and one that held real mail in a folder the new rule takes apart.</summary>
    static async Task BreakSubjectsUpgrade(Suite suite)
    {
        await using var w = new StoreWorld(suite, "review-upgrade");
        MailAddress airline = new("Skyline Air", "bookings@skyline.example");
        var flight = w.Mail("Cancelled: flight to Doha on 14 March", airline, body: "we are sorry to tell you");
        var asked = w.Mail("RE: Cancelled: flight to Doha on 14 March", Me, [airline], reply: flight.InternetMessageId, body: "please rebook me");
        var rebooked = w.Mail("RE: Cancelled: flight to Doha on 14 March", airline, reply: asked.InternetMessageId, body: "you are rebooked");
        var first = w.Mail("Quarterly numbers", Nora, body: "the cobalt figures");
        var invite = w.Mail("Quarterly numbers", Nora, with: As(ItemKind.MeetingRequest));
        var auto = w.Mail("Automatic reply: Quarterly numbers", Nora);
        var blank = w.Mail("", Nora);
        await w.OpenAsync(suite);
        string fresh = Whole(await w.Subjects()), numbers = await w.SubjectOf(first);
        int fetched = w.Provider.Fetched.Count;
        await w.Box.DisposeAsync();
        Age(w, (invite, first), ("Cancelled: flight to Doha on 14 March", [flight, asked, rebooked]), ("", [blank]), ("Automatic reply: Quarterly numbers", [auto]));
        string old;
        using (var c = Raw(w))
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT uid FROM subject WHERE name='Cancelled: flight to Doha on 14 March' AND count=3";
            old = command.ExecuteScalar() as string ?? "";
            // The program is stopped after the schema step is on disk and before a single row is filed again.
            using var step = c.CreateCommand();
            step.CommandText = $"BEGIN IMMEDIATE; {Schema.Steps[1]} PRAGMA user_version=2; COMMIT;";
            step.ExecuteNonQuery();
        }
        suite.Equal("2 7", $"{w.Stored("PRAGMA user_version")} {w.Stored("SELECT count(*) FROM message WHERE notice < 0")}", "review: stopped between the schema step and the re-filing, the index has the new version and seven rows still to file");
        await w.OpenAsync(suite);
        suite.Check(fresh == Whole(await w.Subjects()) && w.Stored("SELECT count(*) FROM message WHERE notice < 0") == 0 && await w.SubjectOf(first) == numbers && await w.SubjectOf(auto) == numbers && await w.SubjectOf(invite) == "none" && await w.SubjectOf(blank) == "none",
            "review: the next start finishes the re-filing: same subjects as a fresh index, ordinary mail in its old folder, nothing left to file", Show(await w.Subjects()));
        suite.Check(w.Stored("SELECT count(*) FROM message") == 7 && (await w.Ids(ListScope.Latest)).Length == 7 && w.Provider.Fetched.Count == fetched && await w.Find("cobalt") == first.Key.Id, "review: with every email still there and no text read again");
        // DEFECT. 0.1.0 kept the airline's cancellation and the two answers in one folder. The owner may have had it open when 0.1.0 closed.
        var kept = old.Length == 0 ? null : await w.Box.SubjectAsync(old, None);
        string[] inside = old.Length == 0 ? [] : await w.Ids(ListScope.Subject(old));
        suite.Check(kept is { Count: 3 } && inside.Order(StringComparer.Ordinal).SequenceEqual(new[] { flight.Key.Id, asked.Key.Id, rebooked.Key.Id }.Order(StringComparer.Ordinal)),
            "review: the 0.1.0 folder that held a cancellation from an airline and two answers still opens with its three emails after the upgrade", $"folder: {(kept == null ? "gone" : kept.Count)}, lists: {string.Join(' ', inside)}");
    }

    static Func<MessageHeader, MessageHeader> As(ItemKind kind, bool unread = false) => h => h with { Kind = kind, Unread = unread };
    static string Show(IEnumerable<SubjectFolder> folders) => string.Join('|', folders.Select(f => $"{f.Name} {f.Count} {f.Unread}"));
    /// <summary>Everything a folder shows, in the order given. The id is left out, because a folder that is made again gets a new one.</summary>
    static string Whole(IEnumerable<SubjectFolder> folders) => string.Join('|', folders.Select(f => f with { Id = "" }));
    static async Task<string> Listed(StoreWorld w) => Show(await w.Subjects(SubjectOrder.Alphabetical));
    static async Task<string> NotIn(StoreWorld w, string subject, params MessageHeader[] mail)
    {
        var wrong = new List<string>();
        foreach (var h in mail) if (await w.SubjectOf(h) != subject) wrong.Add(h.Key.Id);
        return string.Join(' ', wrong);
    }

    static async Task Outside(Suite suite)
    {
        await using var w = new StoreWorld(suite, "outside");
        var mail = w.Mail("Planning call", Nora, body: "agenda for the call");
        var invite = w.Mail("Planning call", Nora, body: "invitation to the call", with: h => h with { Kind = ItemKind.MeetingRequest, Unread = true, Flag = new(FlagState.Flagged) });
        var update = w.Mail("Updated: Planning call", Nora, with: As(ItemKind.MeetingRequest));
        var accepted = w.Mail("Accepted: Planning call", Me, [Nora], with: As(ItemKind.MeetingResponse));
        var cancelled = w.Mail("Cancelled: Planning call", Nora, with: As(ItemKind.MeetingCancelled));
        var declined = w.Mail("Declined: Site visit", Omar, with: As(ItemKind.MeetingResponse));
        var proposed = w.Mail("New Time Proposed: Site visit", Omar, with: As(ItemKind.MeetingResponse));
        var tentative = w.Mail("Tentatively Accepted: Site visit", Tala, with: As(ItemKind.MeetingResponse));
        var arabic = w.Mail("تم القبول: مراجعة الفصل المالي", Omar, with: As(ItemKind.MeetingResponse));
        var alone = w.Mail("Kick-off", Omar, with: As(ItemKind.MeetingRequest));
        var blank = w.Mail("", Nora, with: h => h with { Unread = true });
        var answer = w.Mail("RE:", Me, [Nora], reply: blank.InternetMessageId);
        var marks = w.Mail(" \u200F ", Omar);
        // The meetings those answers are about, indexed after them.
        var visit = w.Mail("Site visit", Omar, with: As(ItemKind.MeetingRequest));
        var chapter = w.Mail("مراجعة الفصل المالي", Omar, with: As(ItemKind.MeetingRequest));
        await w.OpenAsync(suite);
        MessageHeader[] outside = [invite, update, accepted, cancelled, declined, proposed, tentative, arabic, alone, blank, answer, marks, visit, chapter];

        suite.Equal("Planning call 1 0", await Listed(w), "meeting messages and mail without a subject make no subject folder, and are not counted in one");
        suite.Equal("", await NotIn(w, "none", outside), "none of them belongs to a subject, so there is no correspondence to offer");
        string folder = await w.SubjectOf(mail);
        suite.Equal(mail.Received, (await w.Subjects()).Single().Latest, "an invitation that came later is not activity in the subject");
        suite.Equal(15, (await w.Ids(ListScope.Latest)).Length, "all of them stay in Latest mail");
        suite.Equal(13, (await w.Ids(ListScope.Folder("a", "inbox"))).Length, "and in their mail folder");
        suite.Equal("m11 m2|m2", $"{string.Join(' ', await w.Ids(new(ScopeKind.Unread)))}|{string.Join(' ', await w.Ids(new(ScopeKind.Flagged)))}", "and in Unread and Flagged");
        suite.Equal("m1 m2 m3 m4 m5|m2", $"{await w.Find("planning")}|{await w.Find("invitation")}", "and in search, by subject and by text");
        var rows = (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows;
        suite.Check(rows.Count(r => r.SubjectId.Length == 0 && r.SubjectName.Length == 0) == 14 && rows.Single(r => r.SubjectId.Length > 0) is { SubjectName: "Planning call" } row && row.Key == mail.Key && row.SubjectId == folder,
            "in a list they carry no subject, and the email beside them carries its own");
        var nothing = await w.Box.ListAsync(ListScope.Subject(""), BoxFilter.All, None);
        suite.Check(nothing.Rows.Count == 0 && nothing.Notice == "This subject no longer exists." && await w.Box.SubjectAsync("", None) == null, "mail outside the folders can't be opened as one subject of its own", $"{nothing.Rows.Count} {nothing.Notice}");

        w.Mail("RE: Declined: Site visit", Me, [Omar], reply: declined.InternetMessageId);
        await w.Box.SyncAsync(None);
        suite.Equal("Planning call 1 0|Site visit 1 0", await Listed(w), "what a person writes back about a declined meeting is correspondence, under the meeting's own name");
        suite.Equal("none", await w.SubjectOf(declined), "and the answer it replies to still belongs to no subject");

        w.Provider.Put(alone with { Kind = ItemKind.Mail });
        await w.Box.SyncAsync(None);
        suite.Check(await Listed(w) == "Kick-off 1 0|Planning call 1 0|Site visit 1 0" && await w.SubjectOf(alone) != "none", "an item that turns out to be ordinary mail gets its folder", await Listed(w));
        w.Provider.Put(alone);
        await w.Box.SyncAsync(None);
        suite.Check(await Listed(w) == "Planning call 1 0|Site visit 1 0" && await w.SubjectOf(alone) == "none", "and loses it again when it is an invitation after all", await Listed(w));
        w.Provider.Put(blank with { Subject = "Lunch on Friday" });
        await w.Box.SyncAsync(None);
        suite.Check(await Listed(w) == "Lunch on Friday 1 1|Planning call 1 0|Site visit 1 0" && await w.SubjectOf(answer) == "none", "mail gets a folder once it has a subject, and takes nothing else with it", await Listed(w));
        suite.Equal(0L, w.Stored("SELECT count(*) FROM subject WHERE (key='' OR name='') AND (items > 0 OR count > 0)"), "the index holds no folder without a name");
    }

    static async Task Notices(Suite suite)
    {
        await using var w = new StoreWorld(suite, "notices");
        var sent = w.Mail("Budget review", Me, [Nora]);
        var auto = w.Mail("Automatic reply: Budget review", Nora, reply: sent.InternetMessageId, with: h => h with { Unread = true });
        // A receipt with no link to its email, dated before it by a clock that runs behind.
        var read = w.Mail("Read: Budget review", Nora, date: new(2026, 2, 27, 9, 0, 0, TimeSpan.Zero), with: As(ItemKind.ReadReceipt));
        var bounce = w.Mail("Undeliverable: Budget review", Post, reply: sent.InternetMessageId, with: As(ItemKind.DeliveryReport));
        // The same subject with somebody else. The postmaster reports on both.
        var other = w.Mail("Budget review", Me, [Omar]);
        var otherBounce = w.Mail("Undeliverable: Budget review", Post, reply: other.InternetMessageId, with: As(ItemKind.DeliveryReport));
        var loose = w.Mail("Delivered: Budget review", Post, with: As(ItemKind.DeliveryReport));
        var recall = w.Mail("Message Recall Report for message [Budget review]", Post, reply: sent.InternetMessageId, with: As(ItemKind.RecallReport));
        // Notices whose email isn't in this mailbox.
        var orphan = w.Mail("Automatic reply: Holiday rota", Nora, body: "back on Monday", with: h => h with { Unread = true });
        var status = w.Mail("Delivery Status Notification (Failure)", Post, with: As(ItemKind.DeliveryReport));
        var early = w.Mail("Undeliverable: Proof run", Post, reply: "<later@mail.example>", with: As(ItemKind.DeliveryReport));
        var review = w.Mail("مراجعة النسخة العربية", Me, [Omar]);
        var away = w.Mail("رد تلقائي: مراجعة النسخة العربية", Omar);
        await w.OpenAsync(suite);

        string mine = await w.SubjectOf(sent), theirs = await w.SubjectOf(other);
        suite.Equal("Budget review 5 1|Budget review 2 0|مراجعة النسخة العربية 2 0", await Listed(w), "notices are counted in the folder of their email, and notices alone make no folder");
        suite.Equal("", await NotIn(w, mine, auto, read, bounce, recall), "an automatic reply, a receipt, a delivery failure and a recall report belong to the subject of their email");
        suite.Check(theirs != mine && await w.SubjectOf(otherBounce) == theirs, "one postmaster reports on two unrelated emails without joining their folders");
        var folders = await w.Subjects();
        var first = folders.Single(f => f.Id == mine);
        suite.Equal("Budget review: Nora Haddad | Budget review: Omar Nasser", $"{first.Name}: {first.Context} | {folders.Single(f => f.Id == theirs).Name}: {folders.Single(f => f.Id == theirs).Context}",
            "a notice never names a folder, however early its date, and a postmaster is nobody's correspondent");
        suite.Equal(recall.Received, first.Latest, "a notice is the latest activity of its subject");
        suite.Equal("m1 m2 m3 m4 m8", string.Join(' ', (await w.Ids(ListScope.Subject(mine))).Order(StringComparer.Ordinal)), "the subject lists its notices, so its count agrees with its list");
        suite.Equal(await w.SubjectOf(review), await w.SubjectOf(away), "an Arabic automatic reply goes with its email");
        suite.Equal("", await NotIn(w, "none", loose, orphan, status, early), "a notice whose email isn't here, or that says nothing of which email it means, belongs to no subject");
        suite.Equal("13|m9|m9 m2", $"{(await w.Ids(ListScope.Latest)).Length}|{await w.Find("monday")}|{string.Join(' ', await w.Ids(new(ScopeKind.Unread)))}", "and stays in Latest mail, in search and in Unread");

        // The order of arrival doesn't matter: a first sync delivers the newest mail first.
        var rota = w.Mail("Holiday rota", Me, [Nora]);
        var proof = w.Mail("Proof run", Me, [Omar], mid: "<later@mail.example>");
        await w.Box.SyncAsync(None);
        suite.Check(await w.SubjectOf(orphan) == await w.SubjectOf(rota) && (await Listed(w)).Contains("Holiday rota 2 1"), "an email that arrives after its automatic reply brings the folder, with both in it", await Listed(w));
        suite.Check(await w.SubjectOf(early) == await w.SubjectOf(proof) && (await Listed(w)).Contains("Proof run 2 0"), "and so does an email that arrives after its delivery report", await Listed(w));

        var human = w.Mail("RE: Automatic reply: Budget review", Me, [Nora], reply: auto.InternetMessageId);
        await w.Box.SyncAsync(None);
        suite.Check(await w.SubjectOf(human) == mine && (await w.Box.SubjectAsync(mine, None))?.Count == 6, "a reply that a person wrote to an automatic reply is mail in the same subject");

        w.Provider.Remove(other.Key);
        await w.Box.SyncAsync(None);
        suite.Check((await w.Subjects()).Count(f => f.Name == "Budget review") == 1 && await w.Box.SubjectAsync(theirs, None) == null && await w.SubjectOf(otherBounce) == "none",
            "when its only email is removed, a folder of notices is no longer listed, counted or offered", await Listed(w));
        suite.Check((await w.Ids(ListScope.Folder("a", "inbox"))).Contains("m6") && (await w.Ids(ListScope.Latest)).Contains("m6"), "and the notice itself is still in its mail folder and in Latest mail");
        w.Provider.Put(other);
        await w.Box.SyncAsync(None);
        suite.Check(await w.SubjectOf(other) == theirs && await w.SubjectOf(otherBounce) == theirs && (await w.Box.SubjectAsync(theirs, None))?.Count == 2, "and the folder is back under its old id when the email returns");
        suite.Equal(0L, w.Stored("SELECT count(*) FROM subject s WHERE (s.items > 0 OR s.count > 0) AND NOT EXISTS(SELECT 1 FROM message m WHERE m.subject=s.id AND m.notice=0 AND m.gone=0)"), "the index counts no folder that holds notices alone");
    }

    static async Task Alike(Suite suite)
    {
        await using var w = new StoreWorld(suite, "alike");
        string[] names = ["Accepted offer for the venue", "Accepted", "Declined to comment: our statement", "Tentative plan: autumn list", "Updated: price list", "Read: chapter 3 before Friday",
            "Delivered: the parcel is here", "Recall: what we agreed", "Cancellation policy: 2027", "Automatic replies: how to set them up", "Acceptance: terms and dates"];
        var mail = names.Select(n => w.Mail(n, Nora)).ToArray();
        await w.OpenAsync(suite);
        var folders = await w.Subjects();
        suite.Equal(string.Join('|', names.Order(StringComparer.Ordinal)), string.Join('|', folders.Select(f => f.Name).Order(StringComparer.Ordinal)), "mail that only begins with a word a notice uses keeps a folder under its own full subject");
        var owners = new List<string>();
        foreach (var h in mail) owners.Add(await w.SubjectOf(h));
        suite.Check(folders.All(f => f.Count == 1) && owners.Order().SequenceEqual(folders.Select(f => f.Id).Order()), "each of them is counted, and each belongs to its own subject");
        var reply = w.Mail("Re: Updated: price list", Me, [Nora], reply: mail[4].InternetMessageId);
        await w.Box.SyncAsync(None);
        suite.Check(await w.SubjectOf(reply) == await w.SubjectOf(mail[4]) && (await w.Subjects()).Single(f => f.Name == "Updated: price list").Count == 2, "and a reply stays with it");
    }

    // ---- An index written by 0.1.0 -------------------------------------------------------------------------------------

    static long Run(SqliteConnection c, string sql, params object[] values)
    {
        using var command = c.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (i + 1), values[i]);
        return command.ExecuteScalar() is long n ? n : 0;
    }

    static SqliteConnection Raw(StoreWorld w)
    {
        var c = new SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False");
        c.Open();
        return c;
    }

    /// <summary>
    /// Turns the closed index into what 0.1.0 wrote for the same mail. 0.1.0 gave every item a subject folder by its whole subject:
    /// blank ones a folder without a name, prefixed ones a folder with the prefix in it, and an invitation the folder of the mail
    /// with the same title. It knew neither the notice column nor schema version 2.
    /// </summary>
    static void Age(StoreWorld w, (MessageHeader Guest, MessageHeader Host) together, params (string Name, MessageHeader[] Items)[] folders)
    {
        using var c = Raw(w); Run(c, StoreWorld.Unthreaded);
        foreach (var (name, items) in folders)
        {
            string key = SubjectText.Key(name);
            Run(c, "INSERT OR IGNORE INTO topic(text) VALUES($1)", key);
            long subject = Run(c, "INSERT INTO subject(uid, name, key) VALUES($1, $2, $3) RETURNING id", Guid.NewGuid().ToString("N"), name, key);
            foreach (var h in items)
            {
                Run(c, "UPDATE message SET subject=$1 WHERE item=$2", subject, h.Key.Id);
                Run(c, "DELETE FROM evidence WHERE kind='m' AND value=$1", Chains.CleanId(h.InternetMessageId));
                Run(c, "INSERT INTO evidence(topic, kind, value, letter, subject) VALUES((SELECT id FROM topic WHERE text=$1), 'm', $2, '', $3)", key, Chains.CleanId(h.InternetMessageId), subject);
            }
        }
        Run(c, "UPDATE message SET subject=(SELECT subject FROM message WHERE item=$1) WHERE item=$2", together.Host.Key.Id, together.Guest.Key.Id);
        // Folders that only this version made are unknown to 0.1.0.
        Run(c, "DELETE FROM evidence WHERE subject NOT IN (SELECT subject FROM message)");
        Run(c, "DELETE FROM subject WHERE id NOT IN (SELECT subject FROM message)");
        Run(c, """
            UPDATE subject SET items=(SELECT count(*) FROM message m WHERE m.subject=subject.id AND m.gone=0),
              (count, unread, latest)=(SELECT count(DISTINCT m.mid), count(DISTINCT CASE WHEN m.unread=1 THEN m.mid END), coalesce(max(m.date), 0)
                FROM message m WHERE m.subject=subject.id AND m.gone=0 AND m.zone=0 AND m.draft=0)
            """);
        Later(c);
        Run(c, "DROP INDEX message_unfiled");
        Run(c, "ALTER TABLE message DROP COLUMN notice");
        Run(c, "PRAGMA user_version=1");
    }

    /// <summary>
    /// What 0.1.0 does with the index when it starts, as its Database.TryOpen has it: a file with a higher version than its own is set
    /// aside as index.old.db and a new one is made from its one schema step. It then reads all mail from the service again.
    /// </summary>
    /// <returns>False when 0.1.0 would have opened the file as it is.</returns>
    static bool StartEarlier(StoreWorld w)
    {
        string path = Path.Combine(w.Directory, "index.db");
        using (var c = Raw(w)) if (Run(c, "PRAGMA user_version") <= 1) return false;
        foreach (string suffix in (string[])["-wal", "-shm", ""])
            if (File.Exists(path + suffix)) File.Move(path + suffix, Path.ChangeExtension(path, ".old.db") + suffix, overwrite: true);
        using var made = Raw(w);
        using var script = made.CreateCommand();
        script.CommandText = $"PRAGMA journal_mode=WAL; BEGIN IMMEDIATE; {Schema.Steps[0]} PRAGMA user_version=1; COMMIT;";
        script.ExecuteNonQuery();
        return true;
    }

    /// <summary>Takes away what only a later version brought.</summary>
    static void Later(Microsoft.Data.Sqlite.SqliteConnection c) { foreach (string table in (string[])["kept", "picture", "shown"]) Run(c, "DROP TABLE " + table); Run(c, StoreWorld.UndividedOnly); }

    static async Task Upgrade(Suite suite)
    {
        await using var w = new StoreWorld(suite, "upgrade");
        var first = w.Mail("Quarterly numbers", Nora, body: "the cobalt figures");
        var second = w.Mail("Re: Quarterly numbers", Me, [Nora], reply: first.InternetMessageId);
        var blank = w.Mail("", Nora, with: h => h with { Unread = true });
        var answer = w.Mail("Re:", Me, [Nora], reply: blank.InternetMessageId);
        var invite = w.Mail("Quarterly numbers", Nora, with: As(ItemKind.MeetingRequest, unread: true));
        var update = w.Mail("Updated: Planning call", Omar, with: As(ItemKind.MeetingRequest, unread: true));
        var cancelled = w.Mail("Cancelled: Planning call", Omar, with: As(ItemKind.MeetingCancelled));
        var accepted = w.Mail("Accepted: Site visit", Omar, with: As(ItemKind.MeetingResponse));
        var auto = w.Mail("Automatic reply: Quarterly numbers", Nora, reply: second.InternetMessageId, with: h => h with { Unread = true });
        var old = w.Mail("Old address", Me, [Omar]);
        var bounce = w.Mail("Undeliverable: Old address", Post, reply: old.InternetMessageId, with: As(ItemKind.DeliveryReport));
        var orphan = w.Mail("Automatic reply: Holiday rota", Nora);
        var written = w.Mail("RE: Accepted: Site visit", Me, [Omar], reply: accepted.InternetMessageId);
        // The meeting that answer is about.
        var visit = w.Mail("Site visit", Omar, with: As(ItemKind.MeetingRequest));
        await w.OpenAsync(suite);
        w.Box.RememberRecipients([Nora]);
        string fresh = Whole(await w.Subjects());
        suite.Equal("Old address 2 0|Quarterly numbers 3 1|Site visit 1 0", await Listed(w), "an index built by this version files the mail by the new rule");
        string numbers = await w.SubjectOf(first), address = await w.SubjectOf(old);
        int latest = (await w.Ids(ListScope.Latest)).Length, fetched = w.Provider.Fetched.Count;
        await w.Box.DisposeAsync();

        Age(w, (invite, first), ("", [blank, answer]), ("Updated: Planning call", [update]), ("Cancelled: Planning call", [cancelled]), ("Accepted: Site visit", [accepted, written]),
            ("Automatic reply: Quarterly numbers", [auto]), ("Undeliverable: Old address", [bounce]), ("Automatic reply: Holiday rota", [orphan]), ("Site visit", [visit]));
        using (var c = Raw(w))
        {
            using var command = c.CreateCommand();
            command.CommandText = "SELECT group_concat(name || ' ' || count || ' ' || unread, '|') FROM (SELECT name, count, unread FROM subject WHERE count > 0 ORDER BY name)";
            suite.Equal(" 2 1|Accepted: Site visit 2 0|Automatic reply: Holiday rota 1 0|Automatic reply: Quarterly numbers 1 1|Cancelled: Planning call 1 0|Old address 1 0|Quarterly numbers 3 1|Site visit 1 0|Undeliverable: Old address 1 0|Updated: Planning call 1 1",
                command.ExecuteScalar() as string, "the index is as 0.1.0 left it: a folder for every prefix, one without a name, and the invitation among the mail");
            suite.Check(Run(c, "PRAGMA user_version") == 1 && Run(c, "SELECT count(*) FROM pragma_table_info('message') WHERE name='notice'") == 0, "with the schema of 0.1.0");
        }

        await w.OpenAsync(suite);
        suite.Equal("Old address 2 0|Quarterly numbers 3 1|Site visit 1 0", await Listed(w), "opened by this version, an index from 0.1.0 lists the subjects of the new rule");
        suite.Equal(fresh, Whole(await w.Subjects()), "with the same counts, unread counts, latest activity and order as an index that was never anything else");
        suite.Check(await w.SubjectOf(first) == numbers && await w.SubjectOf(second) == numbers && await w.SubjectOf(old) == address, "ordinary mail keeps its folder, and the folder its id");
        suite.Equal("", await NotIn(w, "none", blank, answer, invite, update, cancelled, accepted, orphan, visit), "meeting messages, mail without a subject and a notice without its email have left the folders");
        suite.Check(await w.SubjectOf(auto) == numbers && await w.SubjectOf(bounce) == address && await w.SubjectOf(written) != "none", "and the notices have joined the emails they speak about");
        suite.Equal($"14 {latest}", $"{w.Stored("SELECT count(*) FROM message")} {(await w.Ids(ListScope.Latest)).Length}", "no mail is lost on the way");
        suite.Check(w.Provider.Fetched.Count == fetched && await w.Find("cobalt") == "m1", "no text has to be read again to search it", $"{w.Provider.Fetched.Count} of {fetched}");
        suite.Check(w.Box.RecentRecipients("nora", 5).Any(p => p.Address == Nora.Address), "remembered recipients are kept");
        suite.Equal($"{Schema.Steps.Length} 0 0", $"{w.Stored("PRAGMA user_version")} {w.Stored("SELECT count(*) FROM message WHERE notice < 0")} {w.Stored("SELECT count(*) FROM evidence e JOIN topic t ON t.id = e.topic WHERE t.text IN ('', 'updated: planning call', 'automatic reply: quarterly numbers')")}",
            "the index carries the new version, every row is filed, and the old folders draw no mail any more");

        await w.Box.DisposeAsync();
        await w.OpenAsync(suite);
        suite.Check(fresh == Whole(await w.Subjects()) && await w.SubjectOf(first) == numbers && w.Stored("SELECT count(*) FROM subject WHERE count > 0") == 3, "opening it again changes nothing: the move happens once");

        // The other direction: 0.1.0 is started on the profile again.
        await w.Box.DisposeAsync();
        suite.Check(StartEarlier(w) && File.Exists(Path.Combine(w.Directory, "index.old.db")) && w.Stored("PRAGMA user_version") == 1 && w.Stored("SELECT count(*) FROM message") == 0,
            "0.1.0 doesn't read an index of this version by its old rule: it sets the file aside and builds its own from the mail service");
        await w.OpenAsync(suite);
        suite.Equal("Old address 2 0|Quarterly numbers 3 1|Site visit 1 0", await Listed(w), "and this version opens what 0.1.0 made in its place and files the mail by the new rule again");
        suite.Equal($"14 {latest} {Schema.Steps.Length}", $"{w.Stored("SELECT count(*) FROM message")} {(await w.Ids(ListScope.Latest)).Length} {w.Stored("PRAGMA user_version")}", "with every email back");
    }
}
