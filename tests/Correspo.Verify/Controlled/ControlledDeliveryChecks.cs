using System.Text;
using System.Text.RegularExpressions;
using Correspo.Controlled;
using MimeKit;
using static Correspo.Verify.ControlledLab;

namespace Correspo.Verify;

/// <summary>What recipients really receive, judged by the raw MIME in their stores.</summary>
sealed class ControlledDeliveryChecks : IChecks
{
    public string Area => "Controlled delivery";
    public int Minimum => 102;

    public async Task RunAsync(Suite s)
    {
        await Copies(s);
        await Domains(s);
        await Routing(s);
        await Identities(s);
        await Reports(s);
        await Deferral(s);
        await Trouble(s);
        await Pulse(s);
        await Crowd(s);
        Isolation(s);
    }

    static async Task Copies(Suite s)
    {
        await using var lab = await OpenAsync(s, "copies");
        var file = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        const string Name = "الفصل المالي – نسخة 3.pdf", Subject = "مراجعة | AR26 | Chapter 4";
        var mail = lab.Mail(Ann, Bob, Subject, "مرحبًا Bob, 12.5%", cc: Eve, bcc: Cat, shape: m =>
        {
            var part = new MimePart("application", "pdf") { ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(file)) };
            part.FileName = Name;
            m.Body = new Multipart("mixed") { m.Body!, part };
        });
        var sent = await lab.Sent(mail);
        StoredItem bob = lab.In(Bob).Single(), eve = lab.In(Eve).Single(), cat = lab.In(Cat).Single(), own = lab.In(Ann, FolderKind.Sent).Single();
        s.Check(bob.Mime.AsSpan().SequenceEqual(mail.Mime), "a recipient gets the submitted bytes unchanged");
        s.Check(eve.Mime.AsSpan().SequenceEqual(bob.Mime) && cat.Mime.AsSpan().SequenceEqual(bob.Mime), "every recipient gets the same bytes, the Bcc recipient too");
        s.Check(new[] { bob, eve, cat }.All(i => !Raw(i).Contains("bcc", StringComparison.OrdinalIgnoreCase) && !Raw(i).Contains("cat@", StringComparison.OrdinalIgnoreCase)), "no delivered copy mentions Bcc or the hidden recipient");
        s.Equal(Cat, string.Join(",", Open(own).Bcc.Mailboxes.Select(b => b.Address)), "the sender's own copy keeps Bcc");
        s.Equal(own.Key, sent, "the result names the Sent Items copy");
        s.Equal(Cat, string.Join(",", (await lab.Header(own)).Bcc.Select(b => b.Address)), "the sender's list row knows the Bcc recipient");
        s.Equal(0, (await lab.Header(bob)).Bcc.Count + (await lab.Header(cat)).Bcc.Count, "nobody else's list row has any Bcc");
        s.Equal($"{Bob} {Eve} {Cat}", $"{bob.Recipient} {eve.Recipient} {cat.Recipient}", "each copy records its own envelope recipient");
        s.Check(bob.Unread && !own.Unread, "delivered mail is unread and sent mail is read");
        var header = await lab.Header(bob);
        s.Equal(Subject, header.Subject, "an Arabic and English subject survives");
        s.Equal(Name, header.AttachmentNames.Single(), "an Arabic file name survives");
        s.Equal("مرحبًا Bob, 12.5%", header.Preview, "the preview is the readable text");
        var content = await lab.As(Bob).ContentAsync(bob.Key, default);
        s.Check((await lab.As(Bob).AttachmentAsync(bob.Key, content.Attachments.Single().Id, default)).AsSpan().SequenceEqual(file), "the attachment's bytes arrive intact");
        s.Equal(MailError.NotFound, await Error(() => lab.As(Bob).AttachmentAsync(bob.Key, "99", default)), "an attachment id from elsewhere is refused");

        await lab.Sent(lab.Mail(Ann, Bob, "Smuggled", shape: m => { m.Bcc.Add(new MailboxAddress("", Fay)); m.Headers.Add("Resent-Bcc", Fay); m.Headers.Add("X-Note", "kept"); }));
        var smuggled = Raw(lab.In(Bob)[^1]);
        s.Check(!smuggled.Contains("fay@", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(smuggled, "(?im)^(resent-)?bcc") && smuggled.Contains("X-Note: kept"), "a Bcc line left in the MIME is removed and other headers stay");
        s.Equal(0, lab.In(Fay).Count, "a Bcc line in the MIME doesn't deliver anything");

        await lab.Sent(lab.Mail(Ann, Bob, "Odd name") with { Bcc = [new("Fay\r\nX-Injected: yes", Fay)] });
        s.Check(!Open(lab.In(Ann, FolderKind.Sent)[^1]).Headers.Contains("X-Injected") && Open(lab.In(Ann, FolderKind.Sent)[^1]).Bcc.Mailboxes.Single().Address == Fay, "a line break in a name can't add a header");

        var twice = lab.Mail(Ann, Bob, "Once");
        var one = await lab.Send(twice);
        var two = await lab.Send(twice);
        s.Equal(one.SentItem, two.SentItem, "a repeated token returns the first result");
        s.Equal(1, lab.In(Bob).Count(i => Open(i).Subject == "Once"), "a repeated token delivers once");
        lab.Restart();
        s.Equal(one.SentItem, (await lab.Send(twice)).SentItem, "a token is remembered across a restart");
        s.Equal(1, lab.In(Bob).Count(i => Open(i).Subject == "Once"), "a repeat after a restart delivers nothing");
        s.Check(lab.In(Bob)[0].Mime.AsSpan().SequenceEqual(mail.Mime) && lab.In(Bob)[0].Key == bob.Key, "stored bytes and keys survive a restart");

        var plain = await lab.Header(lab.In(Bob).Single(i => Open(i).Subject == "Once"));
        await lab.Sent(lab.Mail(Bob, Ann, "Re: Once", shape: m => m.InReplyTo = plain.InternetMessageId));
        await lab.Sent(lab.Mail(Bob, Eve, "Fwd: Once", shape: m => m.References.Add(plain.InternetMessageId)));
        var answered = await lab.Header(lab.In(Bob).Single(i => Open(i).Subject == "Once"));
        s.Check(answered is { Replied: true, Forwarded: true } && plain is { Replied: false, Forwarded: false }, "answering and forwarding mark the original");
        s.Equal(answered.ConversationId, (await lab.Headers(Bob)).Single(h => h.Subject == "Re: Once").ConversationId, "a reply joins the conversation of its original");
        await lab.Sent(lab.Mail(Ann, Bob, "Once"));
        s.Equal(2, (await lab.Headers(Bob)).Where(h => h.Subject == "Once").Select(h => h.ConversationId).Distinct().Count(), "an unrelated message with the same subject stays apart");
    }

    static async Task Domains(Suite s)
    {
        await using var lab = await OpenAsync(s, "domains");
        var result = await lab.Send(lab.Mail(Ann, "someone@company.com", token: "real"));
        s.Check(result.Outcome == SubmitOutcome.Rejected && result.Message!.Contains("reserved") && !result.Message.Contains("company"), "a real domain is refused with a clear message that repeats no address");
        s.Equal(SubmitOutcome.Rejected, (await lab.Send(lab.Mail(Ann, Bob, bcc: "x@company.com"))).Outcome, "one real address in Bcc refuses the whole message");
        s.Equal(0, lab.Stored(), "nothing at all is stored for a refused message");
        s.Equal(SubmissionState.Rejected, await lab.As(Ann).SubmissionAsync(Ann, "real", default), "a refused token is reported as rejected");
        string[] bad = ["a@example.co", "a@example.com.evil.net", "a@notexample.com", "a@evil.com\r\n.example", "a@b@c.example", "a@.example", "a@x..example", "@x.example", "a@", "a@example", "a@evil.com?x.example", "a@пример.example", ""];
        s.Equal("", string.Join(" ", bad.Where(Reserved.Allows)), "look-alike and malformed addresses aren't reserved");
        string[] good = ["a@x.example", "A@X.EXAMPLE", "a@deep.x.test", "a@x.invalid", "a@example.com", "a@mail.example.org", "a@example.net", "أحمد@x.example"];
        s.Equal(good.Length, good.Count(Reserved.Allows), "every reserved form is accepted");
        s.Equal(SubmitOutcome.Accepted, (await lab.Send(lab.Mail(Ann, Bob, token: "real"))).Outcome, "a refused token can be used again once the message is corrected");
        s.Equal(SubmitOutcome.Rejected, (await lab.Send(lab.Mail(Ann, "") with { Mime = Encoding.ASCII.GetBytes("Subject: x\r\n\r\n") })).Outcome, "a message without recipients is refused");
        s.Equal(SubmitOutcome.Rejected, (await lab.Send(lab.Mail(Ann, Bob) with { Mime = [] })).Outcome, "an empty message is refused");
        await lab.Sent(lab.Mail(Ann, Bob) with { InternetMessageId = "x@y.example>\r\nX-Injected: yes", Mime = Encoding.ASCII.GetBytes($"From: {Ann}\r\nSubject: No id\r\n\r\nText") });
        s.Check(Open(lab.In(Bob)[^1]) is { Subject: "No id", MessageId.Length: > 20 } added && !added.Headers.Contains("X-Injected"), "a missing message id is filled in and can't smuggle headers");
        var huge = lab.Mail(Ann, Bob, body: new string('x', Delivery.MaximumSize));
        s.Check(await lab.Send(huge) is { Outcome: SubmitOutcome.Rejected } large && large.Message!.Contains("35 MB"), "a message over the size limit is refused and the limit is named");
        s.Equal(2, lab.In(Bob).Count, "refused messages never reach the recipient");
    }

    static async Task Routing(Suite s)
    {
        await using var lab = await OpenAsync(s, "routing");
        await lab.Sent(lab.Mail(Eve, "ann.n@north.example, all@north.example, " + Ann, cc: "inner@north.example"));
        s.Equal("1 1 1", $"{lab.In(Ann).Count} {lab.In(Bob).Count} {lab.In(Cat).Count}", "nested and circular groups reach each person once");
        s.Equal("ann.n@north.example", lab.In(Ann).Single().Recipient, "someone named directly keeps that envelope address");
        s.Equal(Bob, lab.In(Bob).Single().Recipient, "a group member's envelope address is their own");
        await lab.Sent(lab.Mail(Eve, "all@north.example", "Hidden from the group", bcc: "nobody@south.example"));
        s.Check(!Raw(lab.In(Bob)[^1]).Contains("nobody", StringComparison.OrdinalIgnoreCase), "a group copy reveals nothing about Bcc");

        await using var other = await OpenAsync(s, "unknown");
        await other.Sent(other.Mail(Ann, Bob + ", ghost@south.example", "Lost", cc: "ghost2@north.example"));
        var report = other.In(Ann).Single();
        var opened = Open(report);
        s.Equal("Undeliverable: Lost", opened.Subject, "an unknown address produces a non-delivery report");
        var status = opened.BodyParts.OfType<MessageDeliveryStatus>().Single();
        s.Equal("rfc822; ghost@south.example, rfc822; ghost2@north.example", string.Join(", ", status.StatusGroups.Skip(1).Select(g => g["Final-Recipient"])), "the report names each address that failed");
        s.Check(status.StatusGroups.Skip(1).All(g => g["Action"] == "failed" && g["Status"] == "5.1.1") && opened.Body is MultipartReport { ReportType: "delivery-status" }, "the report is a standard delivery status");
        s.Equal(ItemKind.DeliveryReport, (await other.Header(report)).Kind, "the list shows it as a delivery report");
        s.Equal(1, other.In(Bob).Count, "the reachable recipient still gets the message");
    }

    static async Task Identities(Suite s)
    {
        await using var lab = await OpenAsync(s, "identities");
        var account = (await lab.As(Ann).AccountsAsync(default)).Single();
        s.Equal("ann@north.example ann.n@north.example desk@north.example", string.Join(" ", account.Identities.Select(i => i.Address.Address)), "an account offers its address, aliases and shared mailboxes");
        s.Check(account.Identities[2] is { SharedMailbox: Desk, OnBehalf: false } && (await lab.As(Bob).AccountsAsync(default)).Single().Identities[1] is { SharedMailbox: Desk, OnBehalf: true }, "send-as and send-on-behalf rights are told apart");
        await lab.Sent(lab.Mail("ann.n@north.example", Eve, "From an alias", account: Ann));
        s.Equal("ann.n@north.example", Open(lab.In(Eve)[^1]).From.Mailboxes.Single().Address, "a message sent from an alias shows the alias");

        await lab.Sent(lab.Mail(Desk, Eve, "As the desk", account: Ann, shared: Desk, bcc: Fay, shape: m => m.Sender = new("", Ann)));
        var seen = Open(lab.In(Eve)[^1]);
        s.Check(seen.Sender == null && !Raw(lab.In(Eve)[^1]).Contains("ann@", StringComparison.OrdinalIgnoreCase), "send-as reveals nothing about the person behind it");
        s.Check(lab.In(Desk, FolderKind.Sent).Count == 1 && lab.In(Ann, FolderKind.Sent).Any(i => Open(i).Subject == "As the desk"), "a shared mailbox and its delegate both keep a sent copy");
        s.Check(!Raw(lab.In(Desk, FolderKind.Sent).Single()).Contains("fay@", StringComparison.OrdinalIgnoreCase), "the shared sent copy hides Bcc from the other delegates");

        await lab.Sent(lab.Mail(Desk, Eve, "For the desk", account: Bob, shared: Desk));
        var behalf = await lab.Header(lab.In(Eve)[^1]);
        s.Equal($"{Desk} {Bob}", $"{behalf.From.Address} {behalf.Sender?.Address}", "send-on-behalf names the delegate as Sender");
        int before = lab.Stored();
        s.Equal(SubmitOutcome.Rejected, (await lab.Send(lab.Mail(Desk, Eve, account: Cat))).Outcome, "sending from a mailbox without rights is refused");
        s.Equal(SubmitOutcome.Rejected, (await lab.Send(lab.Mail(Bob, Eve) with { Account = Ann, From = new("", Ann) })).Outcome, "a From line that differs from the envelope is refused");
        s.Equal(before, lab.Stored(), "refused identities store nothing");
        s.Equal(MailError.AccessDenied, await Error(() => lab.As(Ann).FoldersAsync(Bob, default)), "a session can't read a mailbox it isn't connected to");
        await using var pair = lab.Service.Connect(Ann, Desk);
        s.Check(await pair.AccountsAsync(default) is [{ Shared: false }, { Shared: true, Id: Desk }], "a shared mailbox can be opened as its own account");
    }

    static async Task Reports(Suite s)
    {
        await using var lab = await OpenAsync(s, "reports");
        await lab.Sent(lab.Mail(Ann, Bob, "Please confirm", cc: Eve, shape: m => { m.Headers.Add("Disposition-Notification-To", Ann); m.Headers.Add("Return-Receipt-To", Ann); }));
        var delivered = lab.In(Ann).Single();
        s.Equal("Delivered: Please confirm|rfc822; bob@north.example|rfc822; eve@south.example", string.Join('|', Open(delivered).BodyParts.OfType<MessageDeliveryStatus>().Single().StatusGroups.Skip(1).Select(g => g["Final-Recipient"]).Prepend(Open(delivered).Subject)), "a delivery receipt lists who was reached");
        var item = lab.In(Bob).Single().Key;
        async Task<bool> Pending(string who) => (await lab.Header(lab.In(who).Single(i => Open(i).Subject == "Please confirm"))).ReadReceiptRequested;
        s.Check(await Pending(Bob), "the reader's copy says that a read receipt was asked for");
        await lab.As(Bob).ApplyAsync(new MailChange.SetUnread([item], false), default);
        s.Check(lab.In(Ann).Count == 1 && await Pending(Bob), "reading alone tells the sender nothing, and the question stays open");
        await lab.As(Bob).ApplyAsync(new MailChange.AnswerReceipt([item], true), default);
        await lab.As(Bob).ApplyAsync(new MailChange.AnswerReceipt([item], true), default);
        await lab.As(Bob).ApplyAsync(new MailChange.SetUnread([item], true), default);
        await lab.As(Bob).ApplyAsync(new MailChange.SetUnread([item], false), default);
        var receipts = lab.In(Ann).Skip(1).ToList();
        s.Equal("Read: Please confirm", string.Join('|', receipts.Select(r => Open(r).Subject)), "a read receipt is sent once, when the reader agrees");
        s.Check(!await Pending(Bob), "and the question is settled");
        s.Check(Open(receipts[0]).BodyParts.OfType<MessageDispositionNotification>().Single().Fields["Disposition"]!.EndsWith("displayed") && (await lab.Header(receipts[0])).Kind == ItemKind.ReadReceipt, "a read receipt is a standard disposition notification");
        await lab.As(Eve).ApplyAsync(new MailChange.AnswerReceipt([lab.In(Eve).Single().Key], false), default);
        s.Check(!await Pending(Eve), "a reader can refuse");
        await lab.As(Eve).ApplyAsync(new MailChange.AnswerReceipt([lab.In(Eve).Single().Key], true), default);
        await lab.Sent(lab.Mail(Ann, Eve, "Never opened", shape: m => m.Headers.Add("Disposition-Notification-To", Ann)));
        await lab.As(Eve).ApplyAsync(new MailChange.Purge([.. lab.In(Eve).Select(i => i.Key)]), default);
        s.Equal(2, lab.In(Ann).Count, "a refusal is final, and deleting unread mail tells the sender nothing");
        await lab.Sent(lab.Mail(Ann, Bob, "Elsewhere", shape: m => m.Headers.Add("Disposition-Notification-To", Fay)));
        s.Check(!(await lab.Header(lab.In(Bob)[^1])).ReadReceiptRequested, "a request that names somebody else isn't passed on to the reader");
        await lab.As(Bob).ApplyAsync(new MailChange.AnswerReceipt([lab.In(Bob)[^1].Key], true), default);
        s.Equal(0, lab.In(Fay).Count, "a receipt never goes to somebody who isn't the sender");
    }

    static async Task Deferral(Suite s)
    {
        await using var lab = await OpenAsync(s, "deferral");
        var mail = lab.Mail(Ann, Bob, "Later", bcc: Cat, defer: Start.AddHours(2));
        var key = await lab.Sent(mail);
        s.Check(lab.In(Ann, FolderKind.Outbox).Single().Key == key && lab.In(Bob).Count == 0, "a deferred message waits in the Outbox");
        s.Equal(SubmissionState.Accepted, await lab.As(Ann).SubmissionAsync(Ann, mail.Token, default), "the service has accepted a deferred message");
        s.Equal(MailError.Invalid, (await lab.As(Ann).ApplyAsync(new MailChange.Purge([key]), default)).Single().Error, "a waiting message can't be deleted behind the send's back");
        await lab.Pass(TimeSpan.FromMinutes(119));
        s.Equal(0, lab.In(Bob).Count, "it isn't released a minute early");
        lab.Restart();
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Check(lab.In(Bob).Single() is var arrived && Open(arrived).Date == Start.AddHours(2) && !Raw(arrived).Contains("cat@"), "it leaves on time after a restart, dated when it left and without Bcc");
        s.Check(lab.In(Ann, FolderKind.Sent).Single() is var own && own.Key == key && Open(own).Bcc.Count == 1 && lab.In(Ann, FolderKind.Outbox).Count == 0, "the same item moves to Sent Items with its Bcc");
        s.Equal(1, lab.In(Cat).Count, "a deferred Bcc copy is delivered");
        s.Equal(false, await lab.As(Ann).CancelDeferredAsync(Ann, mail.Token, default), "a released message can't be cancelled");
        await lab.Pass(TimeSpan.FromHours(1));
        s.Equal(1, lab.In(Bob).Count, "processing again doesn't send it twice");

        var stopped = lab.Mail(Ann, Bob, "Never", defer: lab.Clock.GetUtcNow().AddHours(1));
        await lab.Sent(stopped);
        s.Equal(true, await lab.As(Ann).CancelDeferredAsync(Ann, stopped.Token, default), "a waiting message can be cancelled");
        await lab.Pass(TimeSpan.FromHours(2));
        s.Check(lab.In(Bob).Count == 1 && lab.In(Ann, FolderKind.Outbox).Count == 0 && await lab.As(Ann).SubmissionAsync(Ann, stopped.Token, default) == SubmissionState.NotFound, "a cancelled message is gone and never arrives");
    }

    static async Task Trouble(Suite s)
    {
        await using var lab = await OpenAsync(s, "trouble");
        lab.Faults.RejectNext("Not today.");
        var mail = lab.Mail(Ann, Bob);
        s.Equal("Not today.", (await lab.Send(mail)).Message, "a planned refusal carries its reason");
        lab.Faults.TimeOutNextBeforeAcceptance();
        s.Check((await lab.Send(mail)).Outcome == SubmitOutcome.Unknown && await lab.As(Ann).SubmissionAsync(Ann, mail.Token, default) == SubmissionState.NotFound && lab.Stored() == 0, "a timeout before acceptance leaves no trace");
        lab.Faults.LoseNextAcknowledgement();
        s.Check((await lab.Send(mail)).Outcome == SubmitOutcome.Unknown && await lab.As(Ann).SubmissionAsync(Ann, mail.Token, default) == SubmissionState.Accepted, "a lost acknowledgement is resolved by asking about the token");
        await lab.Send(mail);
        s.Equal(1, lab.In(Bob).Count, "retrying after a lost acknowledgement doesn't deliver twice");

        List<Connection> heard = [];
        List<string> nudges = [];
        lab.As(Ann).ConnectionChanged += heard.Add;
        lab.As(Ann).Changed += nudges.Add;
        lab.Faults.Offline = true;
        s.Equal(MailError.Offline, await Error(() => lab.Send(lab.Mail(Ann, Bob))), "sending offline fails clearly");
        await lab.Service.WriteAsync(w => { w.Stamp(Ann); return 0; }, null, default);
        s.Equal(0, nudges.Count, "nothing is announced while offline");
        lab.Faults.Offline = false;
        lab.Faults.SessionExpired = true;
        s.Equal(MailError.SignInRequired, await Error(() => lab.As(Ann).AccountsAsync(default)), "an expired session asks for a new sign-in");
        lab.Faults.Clear();
        s.Equal("Offline Online SignInRequired Online", string.Join(' ', heard), "each change of connection is announced once");
        s.Equal(2, nudges.Count, "coming back online tells the client to look for changes");
        lab.Faults.ReadOnly = true;
        s.Check(await Error(() => lab.Send(lab.Mail(Ann, Bob))) == MailError.ReadOnly && !lab.As(Ann).Info.Can(Capability.Send) && (await lab.Headers(Ann)).Count == 1, "read-only allows reading, refuses sending and says so");
        lab.Faults.Clear();
        lab.Faults.DenyMailbox(Bob);
        s.Check(await Error(() => lab.As(Bob).FoldersAsync(Bob, default)) == MailError.AccessDenied && (await lab.As(Ann).FoldersAsync(Ann, default)).Count == 7, "a denied mailbox is closed and the others stay open");
        lab.Faults.AllowMailbox(Bob);

        var slow = lab.In(Bob).Single().Key;
        lab.Faults.DelayContent(slow.Id, TimeSpan.FromMilliseconds(250));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await lab.As(Bob).ContentAsync(slow, default);
        s.Check(watch.ElapsedMilliseconds >= 230, "a content delay applies to the chosen message", watch.ElapsedMilliseconds + " ms");
        lab.Faults.DelayContent(slow.Id, TimeSpan.FromMinutes(5));
        using (var stop = new CancellationTokenSource(50))
        {
            bool cancelled = false;
            try { await lab.As(Bob).ContentAsync(slow, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            s.Check(cancelled, "a delayed request can be cancelled");
        }
        lab.Faults.Clear();
        lab.Faults.FailContent(slow.Id, MailError.Timeout);
        s.Equal(MailError.Timeout, await Error(() => lab.As(Bob).ContentAsync(slow, default)), "a content failure applies to the chosen message");
        lab.Faults.Clear();

        int before = lab.Stored();
        lab.Faults.SubmitDelay = TimeSpan.FromMinutes(5);
        using (var stop = new CancellationTokenSource(50))
        {
            var withdrawn = lab.Mail(Ann, Bob, "Withdrawn");
            bool cancelled = false;
            try { await lab.As(Ann).SubmitAsync(withdrawn, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            s.Check(cancelled && lab.Stored() == before && await lab.As(Ann).SubmissionAsync(Ann, withdrawn.Token, default) == SubmissionState.NotFound, "a submission cancelled on its way is never accepted");
        }
        lab.Faults.Clear();
        using (var stop = new CancellationTokenSource())
        {
            // Cancelled inside the unit of work, after everything was written and before it was kept.
            bool cancelled = false;
            try { await lab.Service.WriteAsync(w => { Delivery.Submit(w, lab.Mail(Ann, Bob, "Halfway")); stop.Cancel(); return 0; }, null, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            s.Check(cancelled && lab.Stored() == before, "a cancelled unit of work leaves nothing behind");
        }
    }

    /// <summary>In ordinary use, with the computer's own clock, nobody calls AdvanceAsync.</summary>
    static async Task Pulse(Suite s)
    {
        using var service = ControlledService.Open(s.Folder("controlled-pulse"), TimeProvider.System);
        await service.WriteAsync(w => { Mailboxes.Create(w, new(new("Ann", Ann)), "Ann"); Mailboxes.Create(w, new(new("Bob", Bob)), "Bob"); return 0; }, null, default);
        await using var ann = service.Connect(Ann);
        await using var bob = service.Connect(Bob);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bob.Changed += _ => told.TrySetResult();
        await ann.SubmitAsync(new(Ann, "pulse", new("Ann", Ann), [new("Bob", Bob)], [], [], Encoding.ASCII.GetBytes($"From: {Ann}\r\nTo: {Bob}\r\nSubject: Soon\r\nMessage-ID: <pulse@north.example>\r\n\r\nText"), "pulse@north.example", DateTimeOffset.UtcNow.AddSeconds(1)), default);
        bool waited = service.Inspect(Bob).Count == 0;
        await Task.WhenAny(told.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        s.Check(waited && told.Task.IsCompleted && service.Inspect(Bob).Count == 1, "with the real clock a deferred message leaves by itself and the recipient is told");
    }

    static async Task Crowd(Suite s)
    {
        await using var lab = await OpenAsync(s, "crowd");
        string[] people = [Ann, Bob, Cat, Eve, Fay];
        var mails = Enumerable.Range(0, 60).Select(i => lab.Mail(people[i % 5], people[(i + 1) % 5], "Crowd " + i)).ToArray();
        foreach (var person in people) lab.As(person);
        await Task.WhenAll(mails.Select(m => Task.Run(() => lab.Send(m))));
        s.Equal(60, people.SelectMany(p => lab.In(p)).Select(i => Open(i).Subject).Distinct().Count(), "sixty simultaneous messages all arrive");
        s.Equal(120, lab.Stored(), "sixty simultaneous messages leave exactly two copies each");
        var same = lab.Mail(Ann, Bob, "Same token");
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => lab.Send(same))));
        s.Check(results.Select(r => r.SentItem).Distinct().Count() == 1 && lab.In(Bob).Count(i => Open(i).Subject == "Same token") == 1, "twelve simultaneous attempts with one token deliver once");
        var racing = Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(async () => { try { await lab.Send(lab.Mail(Ann, Bob, "Race")); return true; } catch (ObjectDisposedException) { return false; } })));
        lab.Service.Dispose();
        await racing;
        s.Equal(MailError.NotFound.ToString(), await Closed(), "closing during use ends cleanly");
        async Task<string> Closed() { try { await lab.As(Ann).AccountsAsync(default); return "still open"; } catch (ObjectDisposedException) { return MailError.NotFound.ToString(); } }
    }

    static void Isolation(Suite s)
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "Build.ps1"))) root = Path.GetDirectoryName(root);
        var sources = Directory.GetFiles(Path.Combine(root!, "src", "Correspo.Controlled"), "*.cs", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]")).ToArray();
        var pattern = new Regex(@"System\s*\.\s*Net\b|\b(HttpClient|TcpClient|UdpClient|WebClient|WebRequest|SmtpClient|Dns|Socket)\b|DllImport|LibraryImport|Process\.Start");
        s.Check(sources.Length > 10 && sources.All(f => !pattern.IsMatch(File.ReadAllText(f))), "the source uses no networking, native calls or other programs", string.Join(", ", sources.Where(f => pattern.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName)));
        var references = typeof(ControlledService).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();
        s.Check(references.Length > 5 && !references.Any(r => r.StartsWith("System.Net", StringComparison.Ordinal) || r.Contains("MailKit")), "the compiled module references no networking assembly", string.Join(", ", references));
    }
}
