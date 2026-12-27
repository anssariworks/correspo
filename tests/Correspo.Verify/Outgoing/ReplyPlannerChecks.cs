using Correspo.Outgoing;
using Correspo.Verify.OutgoingFakes;
using static Correspo.Verify.OutgoingFakes.People;

namespace Correspo.Verify;

public sealed class ReplyPlannerChecks : IChecks
{
    public string Area => "Planning";
    public int Minimum => 70;

    int next;
    MessageHeader Message(MailAddress from, MailAddress[] to, MailAddress[]? cc = null, string subject = "Cove Energy | AR26 | Design route 03") => new()
    {
        Key = new("studio", "m" + ++next), FolderId = "inbox", InternetMessageId = $"<m{next}@cove.example>", From = from, To = to, Cc = cc ?? [], Subject = subject,
        Sent = Start, Received = Start
    };

    public async Task RunAsync(Suite suite)
    {
        var clock = new ManualClock(Start);
        using var drafts = new DraftStore(suite.Folder("planner"), clock);
        var mailbox = new FakeMailbox();
        var formats = new FakeFormats();
        var planner = new ReplyPlanner(mailbox, drafts, formats, clock);
        Task<Draft> Plan(ComposeMode mode, MessageHeader? source, Identity? from = null, string? signature = null, Account? account = null) =>
            planner.PlanAsync(mode, source, account ?? People.Account, from, signature, default);

        await ScenarioAsync(suite, mailbox, formats, drafts, Plan);

        // Recipients
        var plain = mailbox.Add(Message(Layla, [Mira, Omar], [Yusuf]), "<p>Hello</p>");
        suite.Equal("layla@cove.example|", Who(await Plan(ComposeMode.Reply, plain)), "Reply goes to the sender alone");
        suite.Equal("layla@cove.example,omar@studio.example|yusuf@cove.example", Who(await Plan(ComposeMode.ReplyAll, plain)), "Reply All keeps To and Cc roles and leaves me out");
        var directed = mailbox.Add(Message(Layla, [Mira], [Omar]) with { ReplyTo = [Tariq, Yusuf] }, "");
        suite.Equal("tariq@meridian.example,yusuf@cove.example|", Who(await Plan(ComposeMode.Reply, directed)), "Reply-To replaces the sender");
        suite.Equal("tariq@meridian.example,yusuf@cove.example|omar@studio.example", Who(await Plan(ComposeMode.ReplyAll, directed)), "Reply All honours Reply-To as well");
        var doubled = mailbox.Add(Message(Layla, [Mira, Omar, Omar with { Address = "OMAR@Studio.example" }, Alias], [Omar, Desk, Layla, Yusuf, Mira with { Address = "MIRA@STUDIO.EXAMPLE" }]), "");
        suite.Equal("layla@cove.example,omar@studio.example|yusuf@cove.example", Who(await Plan(ComposeMode.ReplyAll, doubled)), "Every identity of mine and every duplicate goes, whatever the case");
        var mine = mailbox.Add(Message(Mira, [Layla, Yusuf], [Omar, Alias]) with { Outgoing = true, Bcc = [Tariq] }, "<p>Sent</p>");
        suite.Equal("layla@cove.example,yusuf@cove.example|", Who(await Plan(ComposeMode.Reply, mine)), "Replying to my own message goes to its To recipients");
        var toAll = await Plan(ComposeMode.ReplyAll, mine);
        suite.Equal("layla@cove.example,yusuf@cove.example|omar@studio.example", Who(toAll), "Reply All to my own message keeps its roles");
        suite.Check(toAll.Bcc.Count == 0 && !System.Text.Json.JsonSerializer.Serialize(toAll).Contains("tariq", StringComparison.OrdinalIgnoreCase) && formats.Quoted[^1].Bcc.Count == 0,
            "A hidden recipient appears nowhere in the reply, not even to the quoting code");
        var onlyHidden = mailbox.Add(Message(Mira, []) with { Outgoing = true, Bcc = [Tariq] }, "");
        suite.Equal("|", Who(await Plan(ComposeMode.ReplyAll, onlyHidden)), "My message with only hidden recipients starts an empty recipient list");
        var note = mailbox.Add(Message(Mira, [Mira]) with { Outgoing = true }, "");
        suite.Equal("mira@studio.example|", Who(await Plan(ComposeMode.ReplyAll, note)), "A note to myself can still be answered");
        var viaList = mailbox.Add(Message(Layla, [new("Design list", "design@cove.example")], [Yusuf]), "<p>x</p>");
        var hiddenCopy = await Plan(ComposeMode.ReplyAll, viaList);
        suite.Check(Who(hiddenCopy) == "layla@cove.example,design@cove.example|yusuf@cove.example" && hiddenCopy.From == Mira && hiddenCopy.Problem == null && !hiddenCopy.Html.Contains("mira"),
            "Reply All works when I was a hidden or list recipient, and the text doesn't mention it");
        var nameless = mailbox.Add(Message(Layla, [Mira, new("Cove design team", "")], [new("undisclosed-recipients:;", "")]), "");
        var open = await Plan(ComposeMode.ReplyAll, nameless);
        suite.Check(open.UnresolvedTo == "Cove design team" && open.UnresolvedCc == "", "A recipient known only by name stays visible for the user to resolve", open.UnresolvedTo + "/" + open.UnresolvedCc);

        // Identity
        suite.Equal(Alias, (await Plan(ComposeMode.Reply, mailbox.Add(Message(Layla, [Omar, Alias]), ""))).From, "The alias a message was sent to answers it");
        var desk = await Plan(ComposeMode.Reply, mailbox.Add(Message(Layla, [Omar], [Desk]), ""));
        suite.Check(desk.From == Desk && desk.SharedMailbox == "reports-desk", "The shared mailbox a message was sent to answers it, with its store");
        suite.Equal(Mira, (await Plan(ComposeMode.Reply, mailbox.Add(Message(Layla, [Alias, Mira]), ""))).From, "The default identity wins when several were addressed");
        var chosen = await Plan(ComposeMode.ReplyAll, plain, People.Account.Identities[2]);
        suite.Check(chosen.From == Desk && chosen.SharedMailbox == "reports-desk", "An identity named by the caller is used");
        suite.Equal(Alias, (await Plan(ComposeMode.Reply, mailbox.Add(Message(Alias, [Layla]) with { Outgoing = true }, ""))).From, "Continuing my own message keeps the identity I sent it from");

        // Subject
        foreach (var (subject, reply, forward) in new[]
        {
            ("Budget", "RE: Budget", "FW: Budget"), ("Re: Fwd: Cove Energy | AR26 | v2.1", "RE: Cove Energy | AR26 | v2.1", "FW: Cove Energy | AR26 | v2.1"),
            ("رد: إعادة توجيه: مراجعة النسخة العربية", "RE: مراجعة النسخة العربية", "FW: مراجعة النسخة العربية"), ("\u200Fردّ : الفصل المالي", "RE: الفصل المالي", "FW: الفصل المالي"),
            ("AW: WG: SV: RE[4]: Zahlen", "RE: Zahlen", "FW: Zahlen"), ("回复：转发：报告", "RE: 报告", "FW: 报告"), ("Report: 2026 re: costs", "RE: Report: 2026 re: costs", "FW: Report: 2026 re: costs"),
            ("Re-design: route 3", "RE: Re-design: route 3", "FW: Re-design: route 3"), ("ردود الفعل: ملخص", "RE: ردود الفعل: ملخص", "FW: ردود الفعل: ملخص"), ("", "RE: ", "FW: "),
            ("Line\r\nBcc: x@y.example", "RE: Line Bcc: x@y.example", "FW: Line Bcc: x@y.example")
        })
            suite.Check(Subjects.For(ComposeMode.Reply, subject) == reply && Subjects.For(ComposeMode.ReplyAll, subject) == reply && Subjects.For(ComposeMode.Forward, subject) == forward,
                "Subject " + (subject.Length == 0 ? "(blank)" : subject.ReplaceLineEndings("⏎")), Subjects.For(ComposeMode.Reply, subject));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        suite.Check(Subjects.For(ComposeMode.Reply, string.Concat(Enumerable.Repeat("Re: ", 50_000)) + "end") == "RE: end" && watch.Elapsed.TotalSeconds < 2, "50,000 stacked prefixes collapse quickly");

        // Threading
        var root = mailbox.Add(Message(Layla, [Mira]) with { InternetMessageId = "<new@cove.example>", References = [.. Enumerable.Range(0, 100).Select(i => $"<r{i}@cove.example>"), "bad id with spaces"] }, "");
        var threaded = await Plan(ComposeMode.Reply, root);
        suite.Check(threaded.InReplyTo == "<new@cove.example>" && threaded.References.Count == ReplyPlanner.MostReferences && threaded.References[0] == "<r0@cove.example>"
            && threaded.References[1] == "<r62@cove.example>" && threaded.References[^1] == "<new@cove.example>", "A long chain keeps its root and its latest links", string.Join(" ", threaded.References));
        var child = mailbox.Add(Message(Layla, [Mira]) with { InternetMessageId = "<c@cove.example>", InReplyTo = "<p@cove.example>" }, "");
        suite.Equal("<p@cove.example> <c@cove.example>", string.Join(" ", (await Plan(ComposeMode.Reply, child)).References), "Without References the parent starts the chain");
        var bare = mailbox.Add(Message(Layla, [Mira]) with { InternetMessageId = "c@cove.example", References = ["<p@cove.example>", "p@cove.example", "<c@cove.example>"] }, "");
        suite.Equal("<p@cove.example> c@cove.example", string.Join(" ", (await Plan(ComposeMode.Reply, bare)).References), "An id with and without brackets is one link in the chain");
        var orphan = await Plan(ComposeMode.Reply, mailbox.Add(Message(Layla, [Mira]) with { InternetMessageId = "" }, ""));
        suite.Check(orphan.InReplyTo == null && orphan.References.Count == 0, "A message without an id starts no false chain");
        var passed = await Plan(ComposeMode.Forward, child);
        suite.Check(passed.InReplyTo == null && passed.References[^1] == "<c@cove.example>" && Who(passed) == "|", "A forward has no recipients, belongs to the chain and is no reply");

        await BodiesAsync(suite, mailbox, drafts, Plan);
        await AgainAsync(suite, mailbox, drafts, Plan);

        // Refusals
        suite.Equal(MailError.Invalid, (await Fails(() => Plan(ComposeMode.Reply, null)))?.Error, "A reply needs a message");
        suite.Equal(MailError.Invalid, (await Fails(() => Plan(ComposeMode.Reply, plain with { Draft = true })))?.Error, "An unsent draft can't be answered");
        mailbox.Misdirect = mine.Key;
        suite.Equal(MailError.Conflict, (await Fails(() => Plan(ComposeMode.Reply, plain)))?.Error, "A body that belongs to another message is never quoted");
        mailbox.Misdirect = null;
        suite.Check((await drafts.AllAsync(default)).Count == 0, "Planning saves no draft by itself");
    }

    static string Who(Draft d) => Addresses(d.To) + "|" + Addresses(d.Cc);

    /// <summary>One proof, three answers: an approval, a correction and a colleague's confidential remark, all under one subject.</summary>
    async Task ScenarioAsync(Suite suite, FakeMailbox mailbox, FakeFormats formats, DraftStore drafts, Func<ComposeMode, MessageHeader?, Identity?, string?, Account?, Task<Draft>> plan)
    {
        const string file = "Cove AR26 route 03.pdf", subject = "RE: Cove Energy | AR26 | Design route 03";
        byte[] approved = [1, 1, 1], corrected = [2, 2, 2], annotated = [3, 3, 3];
        static AttachmentInfo Pdf(int size) => new("a1", file, "application/pdf", size);
        var approval = mailbox.Add(Message(Layla, [Mira], [Yusuf], subject), "<p>Approved for print.</p>", (Pdf(3), approved));
        var correction = mailbox.Add(Message(Yusuf, [Mira], [Layla], subject), "<p>Please correct page 12.</p>", (Pdf(3), corrected));
        var remark = mailbox.Add(Message(Omar, [Mira], [], subject) with { Sensitivity = Sensitivity.Confidential }, "<p>Between us: margin is thin.</p>", (Pdf(3), annotated));

        mailbox.Asked.Clear();
        var reply = await plan(ComposeMode.Reply, approval, null, null, null);
        suite.Equal("layla@cove.example|", Who(reply), "Scenario: the reply to the approval goes to its sender only");
        suite.Check(reply.Source == approval.Key && reply.InReplyTo == approval.InternetMessageId && mailbox.Asked is [var asked] && asked == "content " + approval.Key,
            "Scenario: only the selected message is ever opened", string.Join("; ", mailbox.Asked));
        suite.Check(reply.Html.Contains("Approved for print") && !reply.Html.Contains("page 12") && !reply.Html.Contains("Between us"), "Scenario: the quote holds the approval and neither of the others");
        suite.Equal(0, reply.Attachments.Count, "Scenario: a reply attaches no version of the proof");
        var everyone = await plan(ComposeMode.ReplyAll, approval, null, null, null);
        suite.Check(Who(everyone) == "layla@cove.example|yusuf@cove.example" && !Addresses(everyone.To.Concat(everyone.Cc)).Contains("omar"), "Scenario: Reply All never reaches the colleague who commented");
        var forward = await plan(ComposeMode.Forward, approval, null, null, null);
        suite.Check(forward.Attachments is [{ Name: file, Inline: false }] && (await drafts.ReadAsync(forward.Attachments[0], default)).SequenceEqual(approved),
            "Scenario: a forward carries exactly the approved version of three files with one name");
        var other = await plan(ComposeMode.Forward, correction, null, null, null);
        suite.Check((await drafts.ReadAsync(other.Attachments[0], default)).SequenceEqual(corrected) && (await drafts.ReadAsync(forward.Attachments[0], default)).SequenceEqual(approved),
            "Scenario: forwarding the correction as well doesn't mix the versions up");

        var rules = new SendRules(() => new("fake", "Fake", false, Capability.All), drafts, formats);
        var inside = await plan(ComposeMode.Reply, remark, null, null, null);
        suite.Check(inside.Sensitivity == Sensitivity.Confidential && rules.Check(inside, People.Account) is { Blockers.Count: 0, Warnings.Count: 0 }, "Scenario: answering the confidential remark internally raises nothing");
        var leak = rules.Check(inside with { Cc = [Layla] }, People.Account);
        suite.Check(leak.Blockers.Count == 0 && leak.Warnings is [var marked, var internalOnly] && marked.Contains("confidential") && internalOnly.Contains("only between people in your organisation") && internalOnly.Contains("Layla Haddad"),
            "Scenario: adding the client to it warns about both the marking and the internal history", string.Join(" / ", leak.Warnings));
    }

    /// <summary>The same message once more, as a new one.</summary>
    async Task AgainAsync(Suite suite, FakeMailbox mailbox, DraftStore drafts, Func<ComposeMode, MessageHeader?, Identity?, string?, Account?, Task<Draft>> plan)
    {
        const string body = "<p>Here are the figures.</p><img src=\"cid:chart%401\"><p>Mira</p>", subject = "RE: Cove Energy | Figures";
        byte[] chart = [5, 5], pdf = [4, 4]; int next = 0;
        MessageHeader Sent(string text = body) => mailbox.Add(Message(Alias, [Layla, new("Cove design team", "")], [Omar, Mira], subject) with { Outgoing = true, Bcc = [Tariq], InReplyTo = "<p@cove.example>", References = ["<p@cove.example>"], Importance = Importance.High, Sensitivity = Sensitivity.Confidential, InternetMessageId = $"<again{++next}@cove.example>" },
            text, (new("i1", "chart.png", "image/png", 2, true, "<CHART@1>"), chart), (new("f1", "الميزانية.xlsx", "application/vnd.ms-excel", 2), pdf), (new("l1", "Board pack", "", 0, false, null, AttachmentKind.CloudLink, "https://files.cove.example/pack"), []));
        var sent = Sent(); var again = await plan(ComposeMode.Resend, sent, null, null, null);
        suite.Check(Who(again) == "layla@cove.example|omar@studio.example,mira@studio.example" && Addresses(again.Bcc) == "tariq@meridian.example" && again.UnresolvedTo == "Cove design team", "Sent again, a message goes to the same people in the same roles, the hidden ones and myself included", Who(again) + "|" + Addresses(again.Bcc));
        suite.Equal(subject, again.Subject, "Its subject stays as it was, without a new mark in front");
        suite.Equal(body, again.Html, "Its text stays as it was, without a quote, a signature or a line above");
        suite.Check(again is { Source: null, InReplyTo: null, References.Count: 0, Mode: ComposeMode.Resend, SignatureId: null, State: DraftState.Editing } && again.Id != Guid.Empty, "It is a new message that nothing links to the first or to its conversation");
        suite.Check(again.From == Alias && again is { Importance: Importance.High, Sensitivity: Sensitivity.Confidential }, "It starts from the address the first was sent from and keeps its importance and marking");
        suite.Check(string.Join(",", again.Attachments.Select(a => $"{a.Name}:{a.Inline}")) == "chart.png:True,الميزانية.xlsx:False,Board pack:False" && again.Attachments[0].ContentId == "chart@1" && (await drafts.ReadAsync(again.Attachments[0], default)).SequenceEqual(chart) && (await drafts.ReadAsync(again.Attachments[1], default)).SequenceEqual(pdf), "Every file and picture comes along with the same bytes");
        mailbox.Lose(sent.Key, "f1"); suite.Equal(MailError.NotFound, (await Fails(() => plan(ComposeMode.Resend, sent, null, null, null)))?.Error, "A file that can't be loaded stops it, so no message goes out without its files");
        var received = mailbox.Add(Message(Layla, [Mira]), "<p>x</p>"); suite.Check((await Fails(() => plan(ComposeMode.Resend, received, null, null, null)))?.Message == "Only messages you sent can be sent again.", "Somebody else's message can't be sent again");
        suite.Check((await Fails(() => plan(ComposeMode.Resend, Sent() with { Kind = ItemKind.MeetingRequest }, null, null, null)))?.Message.Contains("Update the meeting") == true, "An invitation points to the meeting instead");
        suite.Check((await Fails(() => plan(ComposeMode.Resend, Sent() with { Draft = true }, null, null, null)))?.Message.Contains("can't be sent again") == true, "A draft hasn't been sent a first time");
    }

    async Task BodiesAsync(Suite suite, FakeMailbox mailbox, DraftStore drafts, Func<ComposeMode, MessageHeader?, Identity?, string?, Account?, Task<Draft>> plan)
    {
        byte[] logo = [7, 7], old = [6, 6], chart = [5, 5], pdf = [4, 4];
        var stored = await drafts.AttachBytesAsync("logo.png", "image/png", logo, true, "logo@studio", default);
        await drafts.SaveSignatureAsync(new("work\"1", "Work", "<p>Mira Saleh</p><img src=\"cid:logo@studio\">", [stored]), default);
        // The quoted message shows an older logo under the same content id as the signature.
        var rich = mailbox.Add(Message(Layla, [Mira]), "<p>See chart</p><img src=\"cid:chart%401\"><img src='cid:logo@studio'>",
            (new("i1", "chart.png", "image/png", 2, true, "<CHART@1>"), chart), (new("i2", "logo.png", "image/png", 2, true, "logo@studio"), old),
            (new("i3", "unused.png", "image/png", 2, true, "unused@1"), [1]), (new("f1", "الميزانية.xlsx", "application/vnd.ms-excel", 2), pdf),
            (new("l1", "Board pack", "", 0, false, null, AttachmentKind.CloudLink, "https://files.cove.example/pack"), []));

        var reply = await plan(ComposeMode.Reply, rich, null, "work\"1", null);
        int typing = reply.Html.IndexOf("<div><br></div>"), signature = reply.Html.IndexOf("<div class=\"correspo-signature\" data-signature=\"work&quot;1\">"), quote = reply.Html.IndexOf("<b>From:</b>");
        suite.Check(typing == 0 && signature == 30 && quote > signature && reply.Html[..quote].LastIndexOf("</div><div><br></div>") > signature && reply.SignatureId == "work\"1", "The order is typing space, an empty line, signature, an empty line, quote", reply.Html);
        suite.Equal("logo.png,chart.png,logo.png", string.Join(",", reply.Attachments.Select(a => a.Name)), "A reply carries the signature's image and only the pictures its quote shows");
        var shownNow = reply.Attachments[0];
        suite.Check(reply.Attachments.All(a => a.Inline) && shownNow.ContentId != "logo@studio" && reply.Html.Contains("cid:" + shownNow.ContentId) && reply.Html.Contains("cid:logo@studio")
            && (await drafts.ReadAsync(shownNow, default)).SequenceEqual(logo) && (await drafts.ReadAsync(reply.Attachments[2], default)).SequenceEqual(old),
            "An old signature in the quote can't swap its image with the new one");
        suite.Equal("chart@1", reply.Attachments[1].ContentId, "An encoded content id in another case is matched to its picture and takes the spelling in the text");

        var forward = await plan(ComposeMode.Forward, rich, null, null, null);
        suite.Equal("chart.png:True,logo.png:True,unused.png:False,الميزانية.xlsx:False,Board pack:False", string.Join(",", forward.Attachments.Select(a => a.Name + ":" + a.Inline)),
            "A forward carries everything, and a picture nobody would see becomes a file");
        suite.Check((await drafts.ReadAsync(forward.Attachments[3], default)).SequenceEqual(pdf) && forward.Attachments[4] is { Kind: AttachmentKind.CloudLink, Url: "https://files.cove.example/pack" },
            "Forwarded files keep their bytes and links stay links");

        mailbox.Lose(rich.Key, "i1");
        var partial = await plan(ComposeMode.Reply, rich, null, null, null);
        suite.Check(partial.Attachments.Count == 1 && partial.Problem != null, "A quoted picture that can't be loaded is mentioned and doesn't stop a reply");
        suite.Equal(MailError.NotFound, (await Fails(() => plan(ComposeMode.Forward, rich, null, null, null)))?.Error, "A file that can't be loaded stops a forward");

        var service = await plan(ComposeMode.Reply, rich, null, "work\"1", People.Account with { ServiceSignature = true });
        suite.Check(!service.Html.Contains("correspo-signature") && service.SignatureId == null, "No second signature when the service adds one");
        var fresh = await plan(ComposeMode.New, rich, null, "work\"1", null);
        suite.Check(fresh.Source == null && fresh.Subject == "" && !fresh.Html.Contains("From:") && fresh.Attachments.Count == 1 && fresh.From == Mira && fresh.To.Count == 0 && fresh.Mode == ComposeMode.New,
            "New mail has a signature and no quote, whatever was selected");

        string bare = (await plan(ComposeMode.Reply, mailbox.Add(Message(Yusuf, [Mira]), "<p>Shall we?</p>"), null, null, null)).Html;
        suite.Check(bare.StartsWith("<div><br></div><div><br></div><div ", StringComparison.Ordinal), "Without a signature an empty line still keeps the reply apart from the email under it", bare);
        async Task<bool> RightToLeft(string html) => (await plan(ComposeMode.Reply, mailbox.Add(Message(Yusuf, [Mira]), html), null, null, null)).Html.StartsWith("<div dir=\"rtl\"><br></div>");
        suite.Check(await RightToLeft("<p>السلام عليكم، نرفق لكم تقرير AR26 بعد المراجعة</p>"), "An Arabic message starts a right-to-left answer");
        suite.Check(!await RightToLeft("<p>Dear Mira, please review مراجعة before Thursday</p>"), "An English message with an Arabic word stays left to right");
        suite.Check(await RightToLeft("<html><body lang=AR dir=\"RTL\"><p>AR26 v3</p></body></html>"), "A document marked right-to-left is followed");
    }
}
