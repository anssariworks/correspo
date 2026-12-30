using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StoreSubjectTextChecks : IChecks
{
    public string Area => "Store subject text";
    public int Minimum => 57;

    /// <summary>Which subjects are filed where: the kind of filing and the name of the subject it is filed under, as the folder would show it.</summary>
    static void Notices(Suite suite)
    {
        static string As(string subject, ItemKind kind = ItemKind.Mail) => SubjectText.Filed(subject, kind) is var (filing, about) && filing != Filing.None ? $"{filing} {SubjectText.Display(about)}" : "None";
        static string Not(string expected, ItemKind kind, params string[] subjects) => string.Join(" / ", subjects.Where(s => As(s, kind) != expected));

        // The words of a calendar prove nothing. Only an item that says it is a meeting message is one, in whatever language.
        suite.Equal("", Not("Mail Planning call", ItemKind.Mail, "Accepted: Planning call", "Declined: Planning call", "Tentative: Planning call", "Tentatively Accepted: Planning call", "New Time Proposed: Planning call", "Canceled: Planning call", "Cancelled: Planning call"),
            "ordinary mail that reads like an answer to an invitation or a cancellation is mail, filed under the title after the word");
        suite.Equal("", Not("Mail Planning call", ItemKind.Mail, "  accepted :Planning call", "DECLINED：Planning call", "\u200FTentative\u200F: Planning call", "Meeting Forward Notification: Planning call"), "whatever their case, spacing, colon or marks");
        suite.Equal("Mail Planning call @ Thu 15 Oct|Mail Planning call @ Thu 15 Oct|Mail Accepted:|Mail Cancelled :", $"{As("Updated invitation: Planning call @ Thu 15 Oct")}|{As("Canceled event: Planning call @ Thu 15 Oct")}|{As("Accepted:")}|{As("Cancelled :")}", "the forms of other calendars are read the same way, and a title that is nothing but the word is kept");
        suite.Equal("", Not("Mail مراجعة الفصل المالي", ItemKind.Mail, "تم القبول: مراجعة الفصل المالي", "تم الرفض: مراجعة الفصل المالي", "مبدئي: مراجعة الفصل المالي", "اقتراح وقت جديد: مراجعة الفصل المالي", "تم الإلغاء: مراجعة الفصل المالي", "تمّ الإلغاء : مراجعة الفصل المالي"),
            "and so are the Arabic ones, with or without tashkeel");
        suite.Equal("None None None None", $"{As("Planning call", ItemKind.MeetingRequest)} {As("Updated: Planning call", ItemKind.MeetingRequest)} {As("Planning call", ItemKind.MeetingResponse)} {As("FW: Planning call", ItemKind.MeetingCancelled)}",
            "an invitation, its update, an answer and a cancellation are filed nowhere whatever their subject says");
        suite.Equal("None None None None", $"{As("Abgesagt: Besprechung", ItemKind.MeetingCancelled)} {As("Annulé : réunion de chantier", ItemKind.MeetingCancelled)} {As("予定をキャンセルしました", ItemKind.MeetingCancelled)} {As("Zugesagt: Besprechung", ItemKind.MeetingResponse)}",
            "the same in languages whose words nobody listed");
        suite.Equal("MeetingRequest MeetingRequest MeetingCancelled MeetingResponse MeetingResponse Mail Mail Mail", string.Join(' ', new[] { "REQUEST", "add", "Cancel", "reply", " COUNTER ", "PUBLISH", "", null }.Select(ItemKinds.OfMethod)),
            "the method of a calendar part says which it is, and a calendar that is only published is mail");
        suite.Equal("", Not("None", ItemKind.Mail, "", "RE:", "  ", "Fwd: RE: \u200F", "Automatic reply:", "Undeliverable: RE:"), "nothing is filed without a subject, and prefixes alone are no subject");

        string[] alike = ["Accepted offer for the venue", "Accepted", "Declined to comment: our statement", "Tentative plan: autumn list", "Updated: price list", "Read: chapter 3 before Friday", "Delivered: the parcel is here",
            "Recall: what we agreed", "Cancellation policy: 2027", "Automatic replies: how to set them up", "Acceptance: terms and dates", "Not read: the small print"];
        suite.Equal("", string.Join(" / ", alike.Where(s => As(s) != "Mail " + s)), "mail that only begins like a notice is mail under its own full subject");
        suite.Equal("Mail Updated: price list", As("Re: Updated: price list"), "and so is a reply to it");

        suite.Equal("Notice Budget review", As("Automatic reply: Budget review"), "an automatic reply is filed under the subject it answers");
        suite.Equal("", Not("Notice Budget review", ItemKind.Mail, "Out of Office: Budget review", "Out of Office AutoReply: Budget review", "AUTOMATIC REPLY : RE: Budget review", "Auto-Reply: FW: Re: Budget review"), "in each of its forms, and without the reply prefix it answered");
        suite.Equal("Notice مراجعة النسخة العربية", As("رد تلقائي: مراجعة النسخة العربية"), "an Arabic automatic reply too");
        suite.Equal("Notice Budget review|Notice Budget review|Notice Budget review", $"{As("Read: Budget review", ItemKind.ReadReceipt)}|{As("Not read: Budget review", ItemKind.ReadReceipt)}|{As("Recall: Budget review", ItemKind.RecallRequest)}",
            "a receipt and a recall are notices when the item says that it is one");
        suite.Equal("Report Budget review|Report Budget review|Report Budget review", $"{As("Undeliverable: Budget review", ItemKind.DeliveryReport)}|{As("Delivered: Budget review", ItemKind.DeliveryReport)}|{As("Undeliverable: Budget review")}",
            "a delivery report is filed under its email, and 'Undeliverable:' is one even as ordinary mail");
        suite.Equal("Report Glossary: ESG terms|Report Budget review", $"{As("Message Recall Report for message [Glossary: ESG terms]", ItemKind.RecallReport)}|{As("Message Recall Success: Budget review")}", "a recall report names its email in brackets or after a colon");
        suite.Equal("Report Delivery Status Notification (Failure)", As("Delivery Status Notification (Failure)", ItemKind.DeliveryReport), "a report in words nobody listed is still a report, under its own words");
        suite.Equal("Mail Planning call|Mail Budget review|Mail Budget review", $"{As("RE: Accepted: Planning call")}|{As("FW: Automatic reply: Budget review")}|{As("Re: Undeliverable: Budget review")}",
            "what a person writes back about a notice is mail about the same subject");
        suite.Equal("budget review", SubjectText.Parse(SubjectText.Filed("Automatic reply: RE: Budget  Review", ItemKind.Mail).Subject).Key, "the subject a notice is filed under folds to the key of its email");

        // The account's own calendar and mail system speak through items of their own kind. Plain mail the account wrote is a person writing.
        static string Own(string subject, ItemKind kind = ItemKind.Mail) => SubjectText.Filed(subject, kind, own: true) is var (filing, about) && filing != Filing.None ? $"{filing} {SubjectText.Display(about)}" : "None";
        suite.Equal("Mail Friday's workshop|Mail who covers whom in August|Mail quote Q-118|Mail parcel 4411", $"{Own("Cancelled: Friday's workshop")}|{Own("Out of office: who covers whom in August")}|{Own("Accepted: quote Q-118")}|{Own("Undeliverable: parcel 4411")}",
            "plain mail that the account itself wrote is mail whatever word it begins with, filed where the replies to it are filed");
        suite.Equal("None None|None", $"{Own("Accepted: Planning call", ItemKind.MeetingResponse)} {Own("Cancelled: Planning call", ItemKind.MeetingCancelled)}|{Own("")}", "the account's own answer to an invitation is still calendar business, and its mail without a subject still has none");
        suite.Equal("Notice Friday's workshop|Notice Budget review|Notice Read: this first", $"{As("Automatic reply: Cancelled: Friday's workshop")}|{As("Read: RE: Accepted: Budget review", ItemKind.ReadReceipt)}|{As("Automatic reply: Read: this first")}",
            "a notice about an email whose own title begins with such a word is filed where that email is, and words that only a receipt uses stay part of the title");
        var titled = new MessageHeader { Key = new("a", "t1"), FolderId = "sent", Subject = "Cancelled: Friday's workshop", From = Me, Outgoing = true };
        suite.Equal("Cancelled: Friday's workshop|Friday's workshop|Budget review", $"{SubjectText.Named(titled)}|{SubjectText.Named(titled with { Subject = "RE: Cancelled: Friday's workshop", From = Nora, Outgoing = false })}|{SubjectText.Named(titled with { Subject = "FW: Automatic reply: Budget review" })}",
            "an email that is itself titled 'Cancelled: ...' gives its folder the whole title, and a reply to an answer gives what the answer was about");
    }

    public Task RunAsync(Suite suite)
    {
        Notices(suite);
        const string route = "cove energy | ar26 | design route 03";
        suite.Equal(route, SubjectText.Key("Re: Fwd: Cove Energy | AR26 | Design route 03"), "nested Re and Fwd are dropped");
        suite.Equal(route, SubjectText.Key("RE:FW:re : Fwd:  AW: SV: TR : Cove Energy | AR26 | Design route 03"), "prefixes from several languages are dropped, spaced or not");
        suite.Equal(route, SubjectText.Key("Re[2]: RE (3): Re[١٢]: Cove Energy | AR26 | Design route 03"), "counters in brackets are dropped, in Arabic digits too");
        suite.Equal(route, SubjectText.Key("回复：转发：Cove Energy | AR26 | Design route 03"), "full-width colons and Chinese prefixes are dropped");
        const string arabic = "مراجعة النسخة العربية | ar26 | الفصل المالي";
        suite.Equal(arabic, SubjectText.Key("رد: ردّ: إعادة توجيه: تحويل: مراجعة النسخة العربية | AR26 | الفصل المالي"), "Arabic prefixes are dropped");
        suite.Equal(arabic, SubjectText.Key("\u200Fرد\u200F : \u202Bرـــد\u202C:  اعاده   تـوجيه :\u200E مراجعة النسخة العربية | AR26 | الفصل المالي"), "Arabic prefixes survive bidi marks, tatweel, bare alef and odd spacing");
        suite.Check(SubjectText.Key("Design route 03") != SubjectText.Key("Design route 3"), "route 03 and route 3 differ");
        suite.Check(SubjectText.Key("Cove | AR26") != SubjectText.Key("Cove | AR25"), "AR26 and AR25 differ");
        suite.Equal("budget v1.10 (final) – 12/03/2026?", SubjectText.Key("FW: Budget v1.10 (final) – 12/03/2026?"), "versions, dates and punctuation are kept");
        suite.Equal("i: introduction", SubjectText.Key("I: Introduction"), "a lone I: stays part of the title");
        suite.Equal("r: results", SubjectText.Key("R: Results"), "a lone R: stays part of the title");
        suite.Equal("preventivo", SubjectText.Key("R: I: Re: Preventivo"), "R: and I: count beside another prefix");
        suite.Equal("results", SubjectText.Key("R[3]: Results"), "R with a counter is a prefix");
        suite.Equal("i: introduction", SubjectText.Parse("I: Introduction").Key + "", "the index keeps the title apart from its topic");
        suite.Equal("introduction", SubjectText.Parse("I: Introduction").Topic, "the topic of a lone I: is the rest of the title");
        suite.Equal(SubjectText.Key("Cafe\u0301 \uFF21\uFF3226"), SubjectText.Key("  CAFÉ\u00A0\u00A0AR26 "), "case, white space and Unicode forms are folded");
        suite.Equal("", SubjectText.Key("Re: FW: \u200F "), "nothing but prefixes is a blank subject");
        suite.Equal("Cove Energy | AR26 – Design Route 03 (5 March)", SubjectText.Display("RE: Fwd: Cove Energy |\r\n AR26 – Design Route 03 (5 March) "), "the display name keeps spelling and dates, on one line");
        suite.Equal("Regarding: the plan", SubjectText.Display("Regarding: the plan"), "ordinary words before a colon are not prefixes");
        suite.Equal("مراجعه اللغه 26 ارسال", SubjectText.Normalise("مُرَاجَعَة اللّـــغة ٢٦ إرسال"), "search folding covers tashkeel, tatweel, teh marbuta, hamza and digits");
        suite.Equal("Invoice gnp.exe", SubjectText.Display("Re: Invoice \u202Egnp.exe\u202C"), "a subject can't turn its own text around");
        suite.Equal("مراجعة AR26", SubjectText.Display("\u2067مراجعة\u2069 AR26"), "an Arabic subject keeps its letters without isolates");
        suite.Equal("Dana gro.evil", new MailAddress("Dana \u202Egro.evil", "x@example.com").Display, "a sender's name can't either");
        suite.Equal("Please wait. Sam", PreviewText.Own("Please wait. Sam ________________________________ From: Tom <tom@example.com> Sent: Friday"), "a preview ends where the quoted history begins");
        suite.Equal("Layout", PreviewText.Own("Layout From: Jonas <j@example.com> Sent: Monday, December 21"), "with or without a line above it");
        suite.Equal("", PreviewText.Own("From: Jonas <j@example.com> Sent: Monday", true), "a draft that only holds a quote has nothing to show");
        suite.Equal("From: Jonas <j@example.com> Sent: Monday Hello", PreviewText.Own("From: Jonas <j@example.com> Sent: Monday Hello"), "a bare forward shows what it forwards");
        suite.Equal("Notes from: the workshop, name: _____ and date: _____ please", PreviewText.Own("Notes from: the workshop, name: _____ and date: _____ please"), "ordinary words and blanks to fill in are not history");
        suite.Equal("Weekly news Read more here", PreviewText.Own("Weekly news\r\n<https://news.example/logo.png?a=1&b=2> Read more <https://news.example/go> here"), "web addresses left over from pictures and links are no text");
        suite.Equal("Video meeting Join now", PreviewText.Own("________________________________________________________________ Video meeting Join now"), "neither is a drawn line above an invitation");
        suite.Equal("Hello", PreviewText.Own("[cid:logo@brand.example] Hello <https://news.example/a-long-addre"), "nor the name of an embedded picture, nor an address that was cut off");
        suite.Equal("<https://news.example/only>", PreviewText.Own("<https://news.example/only>"), "an email that is only an address shows it");
        suite.Equal("See https://news.example/a and a <b> - fine", PreviewText.Own("See https://news.example/a and a <b> - fine"), "an address somebody typed stays");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string broken = string.Concat(Enumerable.Repeat("Re: ", 50_000)) + "\uD800 broken \uDC00\uFFFF " + new string('x', 200_000);
        suite.Check(SubjectText.Key(broken).StartsWith("\uFFFD broken \uFFFD") && SubjectText.Display(broken).Length > 200_000 && SubjectText.Normalise(broken).Length > 200_000 && clock.Elapsed.TotalSeconds < 3,
            "broken surrogates and a 400,000 character subject are survived", clock.Elapsed.ToString());
        return Task.CompletedTask;
    }
}

public sealed class StoreSubjectFolderChecks : IChecks
{
    public string Area => "Store subject folders";
    public int Minimum => 42;

    public async Task RunAsync(Suite suite)
    {
        await Grouping(suite);
        await Clients(suite);
        await AnyOrder(suite);
        await Letters(suite);
        await Persistence(suite);
        await Folders(suite);
    }

    static async Task Grouping(Suite suite)
    {
        await using var w = new StoreWorld(suite, "grouping");
        // Unrelated people, same subject.
        var cove = w.Mail("Annual report | AR26", Nora);
        var meridian = w.Mail("Annual report | AR26", Omar);
        var reply = w.Mail("Re: Annual report | AR26", Me, [Nora]);
        var colleague = w.Mail("RE: annual  report | ar26", Tala);
        var internalNote = w.Mail("Fw: Annual report | AR26", Lina, [Me], reply: cove.InternetMessageId);
        // Lina is on both chains, but outside people decide when both messages have them.
        var ccA = w.Mail("Proof", Nora, cc: [Lina]);
        var ccB = w.Mail("Proof", Omar, cc: [Lina]);
        // Two inside messages compare colleagues.
        var insideA = w.Mail("Lunch", Lina);
        var insideB = w.Mail("Re: Lunch", Me, [Lina]);
        var insideC = w.Mail("Lunch", Hadi);
        // Public domains prove nothing.
        var mailA = w.Mail("Invoice", new("Rami", "rami@gmail.com"));
        var mailB = w.Mail("Invoice", new("Dana", "dana@gmail.com"));
        var renamed = w.Mail("A new name for the report", Nora, reply: cove.InternetMessageId);
        var byConversation = w.Mail("Shared thread", Nora, conversation: "conv-1");
        var sameConversation = w.Mail("Shared thread", Omar, conversation: "conv-1");
        var noteA = w.Mail("Reading list", Me, [Me]);
        var noteB = w.Mail("Reading list", Me, [Me]);
        await w.OpenAsync(suite);

        string a = await w.SubjectOf(cove);
        suite.Check(a != await w.SubjectOf(meridian), "one subject from unrelated people makes two folders");
        suite.Equal(a, await w.SubjectOf(reply), "a sent reply joins its correspondent's folder");
        suite.Equal(a, await w.SubjectOf(colleague), "someone else at the same company joins, whatever the case and spacing");
        suite.Equal(a, await w.SubjectOf(internalNote), "an inside comment joins through the message it answers");
        suite.Check(await w.SubjectOf(ccA) != await w.SubjectOf(ccB), "a colleague copied on both doesn't join two outside chains");
        suite.Equal(await w.SubjectOf(insideA), await w.SubjectOf(insideB), "inside messages join by colleague");
        suite.Check(await w.SubjectOf(insideA) != await w.SubjectOf(insideC), "inside messages between different colleagues stay apart");
        suite.Check(await w.SubjectOf(mailA) != await w.SubjectOf(mailB), "a shared public mail domain is no link");
        suite.Check(a != await w.SubjectOf(renamed), "a renamed thread gets its own folder");
        suite.Equal(await w.SubjectOf(byConversation), await w.SubjectOf(sameConversation), "a shared conversation id joins");
        suite.Equal(await w.SubjectOf(noteA), await w.SubjectOf(noteB), "notes to self with one title stay together");

        string b = await w.SubjectOf(meridian);
        var folders = await w.Subjects();
        var first = folders.Single(f => f.Id == a);
        var other = folders.Single(f => f.Id == b);
        suite.Check(first is { Ambiguous: true, Name: "Annual report | AR26", Count: 4 } && other is { Ambiguous: true, Count: 1 }, "folders with one name are marked as ambiguous", first + " / " + other);
        suite.Equal("Nora Haddad, Tala Darwish | Omar Nasser", first.Context + " | " + other.Context, "the context names the outside correspondents");
        suite.Check(!folders.Single(f => f.Name == "A new name for the report").Ambiguous, "a name used once isn't ambiguous");

        // This message ties the two chains together.
        w.Mail("Re: Annual report | AR26", Me, [Nora, Omar]);
        await w.Box.SyncAsync(None);
        string merged = await w.SubjectOf(cove);
        suite.Equal(merged, await w.SubjectOf(meridian), "a message to both sides merges the folders");
        var viaA = await w.Box.SubjectAsync(a, None);
        var viaB = await w.Box.SubjectAsync(other.Id, None);
        suite.Check(viaA == viaB && viaA is { Count: 6 } && viaA.Id == merged, "both old ids lead to the merged folder", viaA + " / " + viaB);
        suite.Equal(6, (await w.Box.ListAsync(ListScope.Subject(other.Id), BoxFilter.All, None)).Rows.Count, "a list asked for by an old id shows the merged folder");
        suite.Equal(null, await w.Box.SubjectAsync("not-an-id", None), "an unknown id resolves to nothing");
    }

    /// <summary>Two clients who both write "Invoice", in every order in which four emails can arrive. A first sync brings the newest first, so the answers often come before what they answer.</summary>
    static async Task Clients(Suite suite)
    {
        await using var w = new StoreWorld(suite, "clients");
        var orders = Orders([0, 1, 2, 3]).ToArray();
        // Every story: the two emails of the clients, and two more. Each order of each story has a title of its own.
        (string Name, bool Apart, Func<string, string, (string Title, MailAddress From, MailAddress[] To, MailAddress[] Cc, string Id, string? Reply)[]> Mail)[] stories =
        [
            ("both are passed on to the same colleague", true, (t, n) => [(t, Nora, [Me], [], n + "a", null), (t, Omar, [Me], [], n + "b", null), ("Fw: " + t, Me, [Lina], [], n + "c", n + "a"), ("Fw: " + t, Me, [Lina], [], n + "d", n + "b")]),
            ("one is passed on, and the other client writes with that colleague in Cc", true, (t, n) => [(t, Nora, [Me], [], n + "a", null), (t, Omar, [Me], [Lina], n + "b", null), ("Fw: " + t, Me, [Lina], [], n + "c", n + "a"), ("Re: " + t, Lina, [Me], [], n + "d", n + "c")]),
            ("the colleague is in Cc of both, and one is passed on", true, (t, n) => [(t, Nora, [Me], [Lina], n + "a", null), (t, Omar, [Me], [Lina], n + "b", null), ("Fw: " + t, Me, [Lina], [], n + "c", n + "a"), ("Re: " + t, Me, [Omar], [Lina], n + "d", n + "b")]),
            ("the colleague is in Cc of both, and writes about it without answering either", true, (t, n) => [(t, Nora, [Me], [Lina], n + "a", null), (t, Omar, [Me], [Lina], n + "b", null), (t, Lina, [Me], [], n + "c", null), ("Re: " + t, Me, [Nora], [Lina], n + "d", n + "a")]),
            ("they are passed on to two colleagues", true, (t, n) => [(t, Nora, [Me], [], n + "a", null), (t, Omar, [Me], [], n + "b", null), ("Fw: " + t, Me, [Lina], [], n + "c", n + "a"), ("Fw: " + t, Me, [Hadi], [], n + "d", n + "b")]),
        ];
        var placed = stories.SelectMany((s, i) => orders.Select((o, j) => (Story: i, Order: o, Mail: s.Mail($"Invoice {i} {j}", $"<{i}.{j}."), Sent: new MessageHeader[4]))).ToArray();
        await w.OpenAsync(suite);
        for (int step = 0; step < 4; step++)
        {
            foreach (var p in placed) { var m = p.Mail[p.Order[step]]; p.Sent[p.Order[step]] = w.Mail(m.Title, m.From, m.To, cc: m.Cc, mid: m.Id + "@mail.example>", reply: m.Reply is { } r ? r + "@mail.example>" : null); }
            await w.Box.SyncAsync(None);
        }
        var torn = new List<string>();
        foreach (var group in placed.GroupBy(p => p.Story))
        {
            int together = 0; string example = "";
            foreach (var p in group)
            {
                string[] at = new string[4]; for (int i = 0; i < 4; i++) at[i] = await w.SubjectOf(p.Sent[i]);
                if (at[0] == at[1]) { together++; example = string.Join(' ', p.Order); }
                // Whatever answers or passes on an email stands with it.
                for (int i = 2; i < 4; i++) if (p.Mail[i].Reply is { } to && Array.FindIndex(p.Mail, m => m.Id == to) is >= 0 and var known && at[i] != at[known]) torn.Add($"{stories[group.Key].Name}: {string.Join(' ', p.Order)}");
            }
            suite.Equal(0, together, $"two clients with one title stay apart when {stories[group.Key].Name}, in each of 24 orders{(together > 0 ? ", for example " + example : "")}");
        }
        suite.Equal("", string.Join(" | ", torn.Take(4)), "and every answer stands with the email it answers");

        // What I begin on my own goes to the client it is for, also when the address came last.
        var old = w.Mail("Brochure", Nora); var other = w.Mail("Brochure", Omar); await w.Box.SyncAsync(None);
        var begun = w.Mail("Brochure", Me, [], folder: "drafts", id: "mine", mid: "<mine@mail.example>", with: h => h with { Draft = true, Outgoing = false }); await w.Box.SyncAsync(None);
        w.Provider.Put(begun with { To = [Nora] }); await w.Box.SyncAsync(None); w.Provider.Put(begun with { To = [Nora], Draft = false, Outgoing = true, FolderId = "sent" }); await w.Box.SyncAsync(None);
        suite.Check(await w.SubjectOf(begun) == await w.SubjectOf(old) && await w.SubjectOf(old) != await w.SubjectOf(other), "an email I begin without an address stands with its client once it is sent");

        static IEnumerable<int[]> Orders(int[] of) => of.Length == 1 ? [of] : of.SelectMany(x => Orders([.. of.Where(y => y != x)]).Select(rest => (int[])[x, .. rest]));
    }

    /// <summary>
    /// What stands together must not depend on the order in which it arrived. Made-up correspondence, always the same, reaches the PC in its first sync the way it really does (the newest first), the other way round, and shuffled.
    /// Until 1.3.0 an answer among colleagues that came before what it answers stayed in a folder of its own, beside one with the same people. No check saw that, because each knew only its own order.
    /// </summary>
    static async Task AnyOrder(Suite suite)
    {
        await using var w = new StoreWorld(suite, "any-order");
        const int Stories = 240, Ways = 5; var random = new Random(20261229);
        MailAddress[] colleagues = [Lina, Hadi], outside = [Nora, Tala, Omar];
        var stories = Enumerable.Range(0, Stories).Select(_ =>
        {
            int mails = random.Next(2, 8), threads = random.Next(1, 4); var last = new int[threads]; Array.Fill(last, -1);
            return Enumerable.Range(0, mails).Select(i =>
            {
                int thread = random.Next(threads), before = last[thread]; last[thread] = i;
                // A thread keeps to colleagues, or it is with one of the clients, with a colleague in Cc now and then.
                MailAddress other = thread == 0 ? colleagues[random.Next(2)] : thread == 1 ? outside[random.Next(2)] : outside[2]; bool mine = random.Next(2) == 0;
                return (Mine: mine, Other: other, Copy: thread > 0 && random.Next(3) == 0 ? colleagues[random.Next(2)] : null, Answers: before, Draft: i == mails - 1 && random.Next(4) == 0);
            }).ToArray();
        }).ToArray();
        var sent = new MessageHeader[Stories, Ways, 8]; var waiting = new List<(int Story, int Way, int[] Order)>();
        for (int s = 0; s < Stories; s++)
            for (int way = 0; way < Ways; way++)
            {
                int[] order = [.. Enumerable.Range(0, stories[s].Length)]; if (way == 0) Array.Reverse(order); else if (way > 1) random.Shuffle(order);
                waiting.Add((s, way, order));
            }
        for (int step = 0; step < 8; step++)
            foreach (var (s, way, order) in waiting)
                if (step < order.Length)
                {
                    int i = order[step]; var m = stories[s][i]; string id(int n) => $"<{s}.{way}.{n}@mail.example>"; bool draft = m.Draft;
                    sent[s, way, i] = w.Mail((m.Answers >= 0 ? "Re: " : "") + $"Story {s} {way}", m.Mine || draft ? Me : m.Other, m.Mine || draft ? [m.Other] : [Me], cc: m.Copy == null ? [] : [m.Copy], mid: id(i), reply: m.Answers >= 0 ? id(m.Answers) : null,
                        date: new(2026, 3, 1 + i, 9, 0, 0, TimeSpan.Zero), folder: draft ? "drafts" : m.Mine ? "sent" : "inbox", with: h => h with { Draft = draft, Outgoing = m.Mine && !draft });
                }
        await w.OpenAsync(suite, indexed: false);

        var differ = new List<string>(); var torn = new List<string>(); int several = 0;
        for (int s = 0; s < Stories; s++)
        {
            string? first = null;
            for (int way = 0; way < Ways; way++)
            {
                var at = new List<string>(); for (int i = 0; i < stories[s].Length; i++) at.Add(await w.SubjectOf(sent[s, way, i]) ?? "none");
                string parts = string.Join("", at.Select(a => (char)('A' + at.IndexOf(a)))); if (parts.Distinct().Count() > 1 && way == 0) several++;
                for (int i = 0; i < at.Count; i++) if (stories[s][i].Answers is >= 0 and var to && at[i] != at[to]) torn.Add($"story {s}, way {way}: {i} away from {to}");
                first ??= parts; if (parts != first) differ.Add($"story {s}: {first} the newest first, {parts} in way {way}");
            }
        }
        suite.Equal("", string.Join(" | ", differ.Take(3)), $"{Stories} pieces of correspondence are filed the same in each of {Ways} orders of arrival ({differ.Count} differ)");
        suite.Equal("", string.Join(" | ", torn.Take(3)), "and an answer always stands with what it answers");
        suite.Check(several > 20, "some of them really are several subjects under one title", several.ToString());
        var twins = (await w.Subjects()).Where(f => f.Ambiguous).GroupBy(f => f.Name + " / " + f.Context).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        suite.Equal("", string.Join(" | ", twins.Take(3)), $"and no title stands there twice with the same people beside it ({twins.Count} do)");

        // The two of 29 December 2026: a long exchange among colleagues, answered in two threads, and a draft that came before everything.
        await using var real = new StoreWorld(suite, "two-threads");
        var late = real.Mail("Re: Yearbook | Content", Me, [Lina, Hadi], mid: "<late@mail.example>", reply: "<early@mail.example>"); var draft2 = real.Mail("Re: Yearbook | Content", Me, [Lina], folder: "drafts", mid: "<draft@mail.example>", reply: "<other@mail.example>", with: h => h with { Draft = true, Outgoing = false });
        var other = real.Mail("Yearbook | Content", Lina, [Me], cc: [Hadi], mid: "<other@mail.example>"); var early = real.Mail("Yearbook | Content", Hadi, [Me], cc: [Lina], mid: "<early@mail.example>");
        await real.OpenAsync(suite); await real.Box.SyncAsync(None); string whole = (await real.SubjectOf(early))!;
        suite.Check(await real.SubjectOf(late) == whole && await real.SubjectOf(other) == whole, "two threads of the same colleagues under one title are one subject");
        suite.Equal(whole, await real.SubjectOf(draft2), "and a draft that came before the email it answers goes to it");

        // An index that 1.3.0 left torn heals with the first sync after the update. Its folders keep leading to the right place.
        await real.Box.DisposeAsync(); long parted = real.Tear("other@mail.example");
        await real.OpenAsync(suite); suite.Check(parted == 2 && await real.SubjectOf(other) == await real.SubjectOf(early), "a subject that 1.3.0 left in two parts is whole after the first sync", $"{parted} parts before");

        // A draft belongs to whoever it is for when it goes, not to whoever it was for first.
        var nora = real.Mail("Offer", Nora); var omar = real.Mail("Offer", Omar); await real.Box.SyncAsync(None);
        var begun = real.Mail("Offer", Me, [Nora], folder: "drafts", id: "offer", mid: "<offer@mail.example>", with: h => h with { Draft = true, Outgoing = false }); await real.Box.SyncAsync(None);
        suite.Equal(await real.SubjectOf(nora), await real.SubjectOf(begun), "a draft stands with the client it is for");
        real.Provider.Put(begun with { To = [Omar] }); await real.Box.SyncAsync(None); real.Provider.Put(begun with { To = [Omar], Draft = false, Outgoing = true, FolderId = "sent" }); await real.Box.SyncAsync(None);
        suite.Check(await real.SubjectOf(begun) == await real.SubjectOf(omar) && await real.SubjectOf(nora) != await real.SubjectOf(omar), "and with the other one, when it is sent there instead");
    }

    static async Task Letters(Suite suite)
    {
        await using var w = new StoreWorld(suite, "letters");
        var chapter = w.Mail("I: Introduction", Nora);
        var chapterReply = w.Mail("Re: I: Introduction", Me, [Nora], reply: chapter.InternetMessageId);
        // Newest first, so the reply is met before the message it answers.
        var italian = w.Mail("R: Preventivo", Omar, date: new(2026, 3, 9, 0, 0, 0, TimeSpan.Zero));
        var original = w.Mail("Preventivo", Me, [Omar], date: new(2026, 3, 8, 0, 0, 0, TimeSpan.Zero));
        var results = w.Mail("R: Results", Nora);
        var index = w.Mail("I: Results", Nora);
        await w.OpenAsync(suite);
        suite.Equal(await w.SubjectOf(chapter), await w.SubjectOf(chapterReply), "a reply to 'I: Introduction' stays with it");
        suite.Check((await w.Subjects()).Any(f => f is { Name: "I: Introduction", Count: 2 }), "the title keeps its I:");
        suite.Equal(await w.SubjectOf(original), await w.SubjectOf(italian), "R: is a reply when a known chain matches, in either order of arrival");
        suite.Check(await w.SubjectOf(results) != await w.SubjectOf(index), "R: Results and I: Results are different titles");
    }

    static async Task Persistence(Suite suite)
    {
        await using var w = new StoreWorld(suite, "persistence");
        var first = w.Mail("Quarterly numbers", Nora);
        var second = w.Mail("Re: Quarterly numbers", Me, [Nora], reply: first.InternetMessageId);
        await w.OpenAsync(suite);
        string id = await w.SubjectOf(first);
        suite.Check(!id.Contains("quarterly", StringComparison.OrdinalIgnoreCase) && id.Length == 32, "ids say nothing about the text", id);
        await w.Box.DisposeAsync();
        await w.OpenAsync(suite);
        suite.Equal(id, await w.SubjectOf(first), "ids survive a restart");

        // Everything leaves, then one message comes back in another folder under another key.
        w.Provider.Remove(first.Key);
        w.Provider.Remove(second.Key);
        await w.Box.SyncAsync(None);
        suite.Equal(null, await w.Box.SubjectAsync(id, None), "an emptied folder no longer exists");
        w.Provider.Bodies[new("a", "back")] = "";
        w.Provider.Put(first with { Key = new("a", "back"), FolderId = "archive" });
        await w.Box.SyncAsync(None);
        suite.Equal(id, await w.Box.SubjectOfAsync(new("a", "back"), None), "the folder keeps its id when its mail returns");
    }

    static async Task Folders(Suite suite)
    {
        await using var w = new StoreWorld(suite, "folders");
        var blankA = w.Mail("", Nora);
        var blankB = w.Mail("Re:", Me, [Nora], reply: blankA.InternetMessageId);
        var blankC = w.Mail("  ", Omar);
        var received = w.Mail("Zebra layout", Nora, with: h => h with { Unread = true });
        // The same internet message twice: my own copy and the one that came back to me.
        var mine = w.Mail("Zebra layout", Me, [Me, Nora], mid: "<same@mail.example>");
        w.Mail("Zebra layout", Me, [Me, Nora], mid: "same@mail.example", folder: "inbox", with: h => h with { Outgoing = false, Unread = true });
        w.Mail("Page 10", Omar);
        w.Mail("Page 9", Omar);
        w.Mail("Only junk", Omar, folder: "junk");
        var last = w.Mail("alpha", Me, [Omar]);
        await w.OpenAsync(suite);
        var folders = await w.Subjects();
        suite.Equal(0, folders.Count(f => f.Name.Trim().Length == 0 || f.Name == "(No subject)"), "mail without a subject makes no folder, linked or not");
        suite.Equal("none none none", $"{await w.SubjectOf(blankA)} {await w.SubjectOf(blankB)} {await w.SubjectOf(blankC)}", "mail without a subject belongs to no subject, 'Re:' with nothing after it included");
        var zebra = folders.Single(f => f.Name == "Zebra layout");
        suite.Equal("2 of which 2 unread", $"{zebra.Count} of which {zebra.Unread} unread", "each internet message counts once");
        suite.Equal("alpha", folders[0].Name, "my own sent message is the latest activity");
        suite.Equal(last.Sent, folders[0].Latest, "latest activity carries the time of the sent message");
        suite.Equal("alpha|Page 9|Page 10|Zebra layout", string.Join('|', (await w.Subjects(SubjectOrder.Alphabetical)).Select(f => f.Name)), "alphabetical order counts numbers as numbers and lists no blank subject");
        suite.Check(folders.All(f => f.Name != "Only junk"), "junk doesn't make a subject folder");

        w.Provider.Put(received with { Unread = false });
        await w.Box.SyncAsync(None);
        suite.Equal(1, (await w.Subjects()).Single(f => f.Name == "Zebra layout").Unread, "the unread count follows the messages");
    }
}
