using System.Text;
using MimeKit;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>Handing messages over, straight to the provider.</summary>
public sealed class GraphMailSendingChecks : IChecks
{
    public string Area => "Graph mail · sending";
    public int Minimum => 58;

    public const string Token = "0123456789abcdef0123456789abcdef", Other = "fedcba9876543210fedcba9876543210";
    public static Submission Message(string token = Token, MailAddress? from = null, Action<MimeMessage>? with = null, MailAddress[]? to = null, MailAddress[]? cc = null, MailAddress[]? bcc = null, string text = "Good morning")
    {
        var mime = Bytes(Letter("Proof", from ?? Mira, to ?? [Layla], text, m => { m.MessageId = token + "@cove.example"; foreach (var c in cc ?? [Omar]) m.Cc.Add(new MailboxAddress(c.Name, c.Address)); with?.Invoke(m); }));
        return new("m365", token, from ?? Mira, to ?? [Layla], cc ?? [Omar], bcc ?? [Hidden], mime, $"<{token}@cove.example>");
    }
    static Task<SubmitResult> Send(World world, Submission s) => world.Run(world.Provider.SubmitAsync(s, None));
    static Task<SubmissionState> Ask(World world, string token = Token) => world.Run(world.Provider.SubmissionAsync("m365", token, None));
    /// <summary>Nothing went out, and nothing is left where the user would see it.</summary>
    static bool Clean(World world) => world.Graph.Deliveries.Count == 0 && world.Graph.In("drafts").Length + world.Graph.In("deleteditems").Length + world.Graph.In("sentitems").Length == 0;

    public async Task RunAsync(Suite suite)
    {
        await PlainAsync(suite);
        await HiddenAsync(suite);
        await SendersAsync(suite);
        await RefusedAsync(suite);
        await LargeAsync(suite);
        await TwiceAsync(suite);
        await AskedAsync(suite);
        await StoppedAsync(suite);
    }

    static async Task PlainAsync(Suite suite)
    {
        await using var world = new World();
        var s = Message(with: m => { m.Headers.Add(HeaderId.DispositionNotificationTo, "mira@cove.example"); m.InReplyTo = "older@post.example"; });
        var result = await Send(world, s);
        var sent = world.Graph.Deliveries.Single();
        suite.Check(result.Outcome == SubmitOutcome.Accepted && sent.Token == Token, "A message is accepted and carries its token", result.Message);
        suite.Check(sent.To.SequenceEqual([Layla.Address]) && sent.Cc.SequenceEqual([Omar.Address]) && sent.Bcc.SequenceEqual([Hidden.Address]) && sent.From == Mira.Address, "To, Cc and Bcc each reach the people they name");
        suite.Check(result.SentItem == new MessageKey("m365", sent.Copy.Lasting) && sent.Copy.Folder == "sentitems", "The answer names the copy in Sent Items");
        suite.Check(sent.Receipt && (string)sent.Copy.Fields["internetMessageId"]! == s.InternetMessageId && sent.Copy.Extra["String 0x1042"] == "<older@post.example>", "The wish for a receipt, the message id and the thread survive");
        suite.Check(sent.Copy.Mime.SequenceEqual(s.Mime), "A message of ordinary size travels as it was written, byte for byte");
        suite.Check(world.Graph.In("drafts").Length == 0 && await Ask(world) == SubmissionState.Accepted, "Nothing stays in Drafts, and the token is known");
        await world.SyncAsync();
        suite.Check(world.View.Values.Single() is { Outgoing: true, FolderId: "sentitems" } h && h.Bcc.SequenceEqual([Hidden]), "The sender sees the copy with its hidden recipient");
        suite.Check(world.Graph.Offences.Count == 0, "Every request kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
        await Send(world, Message(Other, to: [], cc: [], bcc: [Hidden, Omar]));
        suite.Check(world.Graph.Deliveries[1].Everybody.SequenceEqual([Hidden.Address, Omar.Address]), "Hidden recipients alone are enough");
    }

    static async Task HiddenAsync(Suite suite)
    {
        await using var world = new World();
        var s = Message();
        var text = Encoding.ASCII.GetString(s.Mime);
        var dirty = "bcc: hidden@quiet.example,\r\n\tmore@quiet.example\r\n" + text.Replace("Subject:", "Resent-Bcc : hidden@quiet.example\r\nSubject:");
        var result = await Send(world, s with { Mime = Encoding.ASCII.GetBytes(dirty) });
        suite.Check(result.Outcome == SubmitOutcome.Accepted && world.Graph.BccInMime == 0 && Encoding.ASCII.GetString(world.Graph.Deliveries[0].Copy.Mime) == text, "A Bcc line in the MIME is taken out, with everything that belongs to it and nothing else");
        await Send(world, Message(Other, text: "x\r\nBcc: this is only text\r\n"));
        suite.Check(Encoding.ASCII.GetString(world.Graph.Deliveries[1].Copy.Mime).Contains("Bcc: this is only text"), "The same words in the text stay");
    }

    static async Task SendersAsync(Suite suite)
    {
        await using var world = new World();
        var shared = await Send(world, Message(from: Studio) with { SharedMailbox = "studio@cove.example" });
        suite.Check(shared.Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries[0].From == Studio.Address, "A shared address is used as the sender", shared.Message);
        async Task Refused(Submission s, string what)
        {
            var result = await Send(world, s);
            suite.Check(result is { Outcome: SubmitOutcome.Rejected, Message.Length: > 20 } && world.Graph.Deliveries.Count == 1 && world.Graph.In("drafts").Length == 0, $"Refused: {what}", result.ToString());
        }
        await Refused(Message(Other, from: Omar), "a sender that isn't mine");
        await Refused(Message(Other, from: Studio) with { SharedMailbox = "other@cove.example" }, "a shared mailbox that doesn't belong to the address");
        await Refused(Message(Other, from: Studio) with { From = Mira }, "a From line that names somebody else than the envelope");
        await Refused(Message(Other) with { Mime = Encoding.ASCII.GetBytes("Subject: No sender\r\n\r\nx") }, "a message without a From line");
        world.Graph.MaySendAs = a => a != Studio.Address;
        var denied = await Send(world, Message(Other, from: Studio) with { SharedMailbox = "studio@cove.example" });
        suite.Check(denied is { Outcome: SubmitOutcome.Rejected, Message: "You don't have permission to send from that address." } && world.Graph.Deliveries.Count == 1 && world.Graph.In("drafts").Length == 0, "Without the right to send for an address, that is the reason, and nothing is left", denied.ToString());
        suite.Equal(SubmissionState.NotFound, await Ask(world, Other), "A refused message is known not to have gone out");
    }

    static async Task RefusedAsync(Suite suite)
    {
        await using var world = new World();
        async Task Refused(Submission s, string what, string word)
        {
            var result = await Send(world, s);
            suite.Check(result.Outcome == SubmitOutcome.Rejected && result.Message!.Contains(word) && Clean(world), $"Refused: {what}", result.ToString());
        }
        await Refused(Message(to: [], cc: [], bcc: []), "a message to nobody", "recipient");
        await Refused(Message() with { Account = "other" }, "a message from another account", "account");
        await Refused(Message() with { Token = "a' or 'b" }, "a token that isn't one", "token");
        suite.Equal(0, world.Graph.Requests.Count, "None of these asked the service for anything");
        var later = await Send(world, Message("later1") with { DeferUntil = world.Clock.GetUtcNow().AddHours(2) });
        suite.Check(later is { Outcome: SubmitOutcome.Accepted, SentItem: null } && world.Graph.Deliveries.Count == 0, "A message for later is accepted and doesn't go out yet", later.ToString());
        suite.Check(await world.Run(world.Provider.CancelDeferredAsync("m365", "later1", None)) && Clean(world), "It can be withdrawn, and nothing of it is left");
        world.Graph.Omits = a => a == Hidden.Address;
        await Refused(Message(), "a message for which the service drops a recipient", "every recipient");
        world.Graph.Omits = _ => false;
        await Refused(Message(text: string.Concat(Enumerable.Repeat("All work and no play makes a long message.\r\n", 90_000))), "a text beyond any size the service takes", "larger than");
        foreach (var (status, code, word) in new[] { (400, "ErrorInvalidRecipients", "recipients"), (403, "ErrorAccessDenied", "administrator"), (400, "ErrorMessageSizeExceeded", "larger than your organisation") })
        {
            world.Graph.Trouble = a => a.Path.EndsWith("/send") ? new(Status: status, Code: code) : null;
            await Refused(Message(), $"by the service at the last step ({code})", word);
            world.Graph.Trouble = a => a.Is("POST", "me/messages") ? new(Status: status, Code: code) : null;
            await Refused(Message(), $"by the service at the first step ({code})", word);
        }
        world.Graph.Trouble = _ => null;
        suite.Check((await Send(world, Message() with { DeferUntil = world.Clock.GetUtcNow().AddMinutes(-1) })).Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries.Count == 1, "The same message goes out once nothing stands in its way, also when its time has passed");
    }

    static async Task LargeAsync(Suite suite)
    {
        await using var world = new World();
        byte[] Noise(int size, int seed) { var bytes = new byte[size]; new Random(seed).NextBytes(bytes); return bytes; }
        byte[] plan = Noise(7_500_000, 1), model = Noise(1_900_000, 2), photo = Noise(1_600_000, 3), logo = Noise(900, 4);
        var inner = Letter("The letter before", Omar, [Mira], with: m => m.Body = new BodyBuilder { TextBody = "Old", Attachments = { { "old.bin", Noise(700_000, 5) } } }.ToMessageBody());
        var s = Message(with: m =>
        {
            var body = new BodyBuilder { HtmlBody = "<p>See <img src=\"cid:photo@cove\"> and <img src=\"cid:logo@cove\"></p>" };
            body.LinkedResources.Add("photo.jpg", photo, new ContentType("image", "jpeg")).ContentId = "photo@cove";
            body.LinkedResources.Add("logo.png", logo, new ContentType("image", "png")).ContentId = "logo@cove";
            body.Attachments.Add("Plan مخطط é.pdf", plan, new ContentType("application", "pdf"));
            body.Attachments.Add("model.bin", model, new ContentType("application", "octet-stream"));
            body.Attachments.Add("small.txt", [65, 66], new ContentType("text", "plain"));
            body.Attachments.Add(new MessagePart { Message = inner });
            m.Body = body.ToMessageBody();
        });
        var result = await Send(world, s);
        var copy = world.Graph.Deliveries.Single().Copy;
        suite.Check(result.Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries[0].Everybody.Length == 3, "A message of twelve megabytes is sent once", result.Message);
        bool Has(string name, byte[] bytes, string type, bool inline = false, string? cid = null) => copy.Files.Count(f => (string)f["name"]! == name && Convert.FromBase64String((string)f["contentBytes"]!).AsSpan().SequenceEqual(bytes) && (string)f["contentType"]! == type && (bool)f["isInline"]! == inline && (string?)f["contentId"] == cid) == 1;
        suite.Check(Has("Plan مخطط é.pdf", plan, "application/pdf") && Has("model.bin", model, "application/octet-stream") && Has("small.txt", [65, 66], "text/plain"), "Files arrive once each with their name, type and every byte", string.Join(", ", copy.Files.Select(f => $"{f["name"]} {f["contentType"]} {f["size"]}")));
        suite.Check(Has("photo.jpg", photo, "image/jpeg", true, "photo@cove") && Has("logo.png", logo, "image/png", true, "logo@cove"), "Pictures in the text keep their place in it");
        suite.Check(copy.Mime.Length < 2_600_000 && world.Graph.All("PUT", "upload/.+").Length == 3 && world.Graph.All("PUT", "upload/.+").All(r => !r.Signed), "The heavy files travel beside the message, and the upload address never sees the sign-in");
        suite.Check(world.Graph.Offences.Count == 0 && world.Graph.BccInMime == 0, "Every request of the large message kept to the rules", string.Join("; ", world.Graph.Offences.Distinct()));
        var text = Encoding.UTF8.GetString(copy.Mime);
        suite.Check(text.Contains("cid:photo@cove") && text.Contains($"Message-Id: <{Token}@cove.example>", StringComparison.OrdinalIgnoreCase), "What stays of the message still names its pictures and itself");
        await world.SyncAsync();
        var raw = await world.Run(world.Provider.ContentAsync(world.Key(copy), None));
        var content = new Formats.MessageFormats().Read(world.Key(copy), raw);
        suite.Check(content.Attachments.Any(a => a.Name == "Plan مخطط é.pdf" && a.Size == plan.Length) && content.Html!.Contains("cid:photo@cove") && world.Seen(copy)!.AttachmentNames.Contains("model.bin"), "The copy opens with everything in it", string.Join(", ", content.Attachments.Select(a => a.Name)));

        int puts = 0;
        world.Graph.Trouble = a => a.Method == "PUT" && ++puts == 2 ? new(Status: 403) : null;
        await Send(world, Message("11112222333344445555666677778888", with: m => m.Body = new BodyBuilder { TextBody = "x", Attachments = { { "plan.bin", plan } } }.ToMessageBody()));
        world.Graph.Trouble = _ => null;
        suite.Check(world.Graph.Deliveries is [_, var third] && third.Copy.Files.Count == 1 && puts == 5, "An upload that is refused halfway is started again, and the file arrives once", puts.ToString());

        var forward = Message(Other, with: m => m.Body = new Multipart("mixed") { new TextPart("plain") { Text = "Look" }, new MessagePart { Message = Letter("Heavy letter", Omar, [Mira], with: x => x.Body = new BodyBuilder { TextBody = "Old", Attachments = { { "old.bin", Noise(3_600_000, 6) } } }.ToMessageBody()) } });
        await Send(world, forward);
        var file = world.Graph.Deliveries[2].Copy.Files.Single(f => (string)f["name"]! == "Heavy letter.eml");
        var opened = MimeMessage.Load(new MemoryStream(Convert.FromBase64String((string)file["contentBytes"]!)));
        suite.Check(opened.Subject == "Heavy letter" && opened.Attachments.Count() == 1, "An attached message that is too heavy travels as a file that opens again");
    }

    static async Task TwiceAsync(Suite suite)
    {
        await using var world = new World();
        await Send(world, Message());
        suite.Check(await Send(world, Message()) is { Outcome: SubmitOutcome.Accepted, SentItem: not null } && world.Graph.Deliveries.Count == 1, "The same token twice is one message");
        await world.RestartAsync();
        suite.Check(await Send(world, Message()) is { Outcome: SubmitOutcome.Accepted, SentItem: { } item } && item.Id == world.Graph.Deliveries[0].Copy.Lasting && world.Graph.Deliveries.Count == 1, "Also after a restart, when only the mailbox knows");
        foreach (var (what, folder) in new[] { ("filed elsewhere", "archive"), ("in Deleted Items", "deleteditems") })
        {
            world.Graph.Shift(world.Graph.Deliveries[0].Copy, folder);
            await world.RestartAsync();
            suite.Check((await Send(world, Message())).Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries.Count == 1, $"Also when the copy was {what} since");
        }
        var both = await world.Run(Task.WhenAll(Enumerable.Range(0, 5).Select(_ => world.Provider.SubmitAsync(Message(Other), None))));
        suite.Check(both.All(r => r.Outcome == SubmitOutcome.Accepted) && world.Graph.Deliveries.Count == 2, "Five hand-overs at the same moment are one message");
    }

    static async Task AskedAsync(Suite suite)
    {
        await using var world = new World();
        suite.Equal(SubmissionState.NotFound, await Ask(world, "not a token'"), "Something that can't be a token was never sent");
        // A token of an earlier session: the copy may still be on its way into the list.
        suite.Equal(SubmissionState.Pending, await Ask(world), "Nothing is promised about an earlier session right after the start");
        world.Clock.Advance(TimeSpan.FromMinutes(4));
        suite.Equal(SubmissionState.Pending, await Ask(world), "Nor a few minutes later");
        world.Clock.Advance(TimeSpan.FromMinutes(2));
        suite.Equal(SubmissionState.NotFound, await Ask(world), "Then it is certain that nothing came of it");
        suite.Check((await Send(world, Message())).Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries.Count == 1, "And the message can be handed over again");

        world.Graph.Trouble = _ => new(Loss.Unsent);
        await world.RestartAsync();
        suite.Check(await world.Fails(() => world.Provider.SubmissionAsync("m365", Token, None)) is { Error: MailError.Offline }, "Without a connection the question has no answer");
        suite.Equal(SubmitOutcome.Unknown, (await Send(world, Message())).Outcome, "And handing over without a connection isn't a refusal");
        world.Graph.Trouble = a => a.Is("GET", ".*messages") ? new(Status: 403) : null;
        suite.Equal(SubmitOutcome.Unknown, (await Send(world, Message())).Outcome, "While it can't be seen whether the message went out before, nothing is refused and nothing is sent");
        world.Graph.Trouble = _ => null;
        suite.Check((await Send(world, Message())).Outcome == SubmitOutcome.Accepted && world.Graph.Deliveries.Count == 1, "Once it can be seen, it is still one message");

        TaskCompletionSource hold = new();
        await using var slow = new World();
        SubmissionState? during = null;
        slow.Graph.Trouble = a => { if (a.Path.EndsWith("/send")) during = slow.Provider.SubmissionAsync("m365", Token, None).GetAwaiter().GetResult(); return null; };
        await Send(slow, Message());
        suite.Equal(SubmissionState.Pending, during!.Value, "A question while the message is being handed over is answered without waiting");
    }

    /// <summary>The caller gives up in the middle of any step. Afterwards the token still tells the truth.</summary>
    static async Task StoppedAsync(Suite suite)
    {
        List<string> wrong = [];
        for (int at = 1; at < 10; at++)
        {
            await using var world = new World(TimeSpan.FromSeconds(30));
            using var stop = new CancellationTokenSource();
            int seen = 0;
            world.Graph.Trouble = a => { if (!a.Inner && a.Path != "me/mailFolders/inbox" && ++seen == at) stop.Cancel(); return null; };
            bool stopped = false;
            try { await world.Run(world.Provider.SubmitAsync(Message(), stop.Token)); } catch (OperationCanceledException) { stopped = true; }
            world.Graph.Trouble = _ => null;
            var state = SubmissionState.Pending;
            for (int i = 0; i < 40 && state == SubmissionState.Pending; i++) { await world.Run(Task.Delay(TimeSpan.FromSeconds(20), world.Clock)); state = await Ask(world); }
            if (state != (world.Graph.Deliveries.Count == 1 ? SubmissionState.Accepted : SubmissionState.NotFound)) wrong.Add($"at {at}: {state} with {world.Graph.Deliveries.Count} sent");
            if (state == SubmissionState.NotFound && !Clean(world)) wrong.Add($"at {at}: something was left behind");
            if (state == SubmissionState.NotFound) await Send(world, Message());
            await world.Run(Task.Delay(TimeSpan.FromMinutes(10), world.Clock));
            if (world.Graph.Deliveries.Count != 1 || world.Graph.In("drafts").Length > 0) wrong.Add($"at {at}: in the end {world.Graph.Deliveries.Count} sent, {world.Graph.In("drafts").Length} drafts");
            if (!stopped) break;
        }
        suite.Check(wrong.Count == 0, "Given up at any step, the token tells what happened, and the next try makes it exactly one message", string.Join(" | ", wrong));
    }
}
