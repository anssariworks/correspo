using System.Text;
using Correspo.Outgoing;
using Correspo.Verify.OutgoingFakes;
using static Correspo.Verify.OutgoingFakes.People;

namespace Correspo.Verify;

public sealed class OutboxChecks : IChecks
{
    public string Area => "Outbox";
    public int Minimum => 89;

    /// <summary>One machine: its folders, clock and mail service. The outbox and store can be stopped and started on it.</summary>
    sealed class World : IDisposable
    {
        readonly string folder;
        public ManualClock Clock { get; } = new(Start);
        public FakeProvider Provider { get; private set; } = new(People.Account);
        public DraftStore Drafts { get; private set; }
        public Outbox Outbox { get; private set; }
        public List<SendProgress> Heard { get; } = [];

        public World(Suite suite, string name) : this(suite.Folder(name)) { }
        World(string folder)
        {
            this.folder = folder;
            (Drafts, Outbox) = Open();
        }
        (DraftStore, Outbox) Open()
        {
            var drafts = new DraftStore(Path.Combine(folder, "drafts"), Clock);
            var outbox = new Outbox(Provider, drafts, new FakeFormats(), Path.Combine(folder, "outbox"), Clock);
            outbox.Progress += p => { lock (Heard) Heard.Add(p); };
            return (drafts, outbox);
        }
        public async Task RestartAsync()
        {
            Dispose();
            (Drafts, Outbox) = Open();
            await Outbox.StartAsync(default);
        }
        /// <summary>The same machine as a power cut at this instant would leave it, with the same service still running.</summary>
        public async Task<World> CrashAsync(Suite suite)
        {
            var image = Snapshot(folder, suite.Folder("crashed"));
            Dispose();
            var after = new World(image) { };
            after.Outbox.Dispose();
            after.Drafts.Dispose();
            after.Provider = Provider;
            (after.Drafts, after.Outbox) = after.Open();
            await after.Outbox.StartAsync(default);
            return after;
        }
        public async Task<Draft> SaveAsync(Func<Draft, Draft>? change = null)
        {
            var draft = new Draft { Id = Guid.NewGuid(), Account = "studio", From = Mira, To = [Layla], Subject = "Proof", Html = "<p>Hello</p>" };
            return await Drafts.SaveAsync(change?.Invoke(draft) ?? draft, default);
        }
        public async Task<Draft> SendAsync(Func<Draft, Draft>? change = null, double hold = 0)
        {
            var draft = await SaveAsync(change);
            await Outbox.QueueAsync(draft.Id, TimeSpan.FromSeconds(hold), default);
            return draft;
        }
        public SendProgress? Last(Guid id) { lock (Heard) return Heard.LastOrDefault(p => p.Draft == id); }
        public Task Reaches(Suite suite, Guid id, DraftState state) => suite.Until(() => Last(id)?.State == state, state.ToString());
        /// <summary>Lets time pass in steps until something happens. Fails loudly when it never does.</summary>
        public Task Passes(Suite suite, Func<bool> done, string what, double step = 1) => suite.Until(() => { if (done()) return true; Clock.Advance(TimeSpan.FromSeconds(step)); return done(); }, what);
        public async Task<DraftState?> Stored(Guid id) => (await Drafts.GetAsync(id, default))?.State;
        public void Dispose() { Outbox.Dispose(); Drafts.Dispose(); }
    }

    public async Task RunAsync(Suite suite)
    {
        await RulesAsync(suite);
        await DeliveryAsync(suite);
        await HoldingAsync(suite);
        await FaultsAsync(suite);
        await CrashesAsync(suite);
        await SchedulingAsync(suite);
        await HereAsync(suite);
        await RacesAsync(suite);
    }

    static async Task RulesAsync(Suite suite)
    {
        using var world = new World(suite, "rules");
        var good = await world.SaveAsync();
        SendCheck Check(Draft d, Account? account = null) => world.Outbox.Check(d, account ?? People.Account);
        bool Blocks(Draft d, string word) => Check(d).Blockers is [var only] && only.Contains(word);
        suite.Check(Check(good) is { Blockers.Count: 0, Warnings.Count: 0 }, "An ordinary message passes without remarks");
        suite.Check(Blocks(good with { To = [] }, "at least one recipient"), "No recipients blocks");
        suite.Check(Check(good with { To = [], Bcc = [Layla] }).Blockers.Count == 0, "A hidden recipient alone is enough");
        suite.Check(Blocks(good with { UnresolvedTo = "lay" }, "To box") && Blocks(good with { UnresolvedCc = "قسم" }, "Cc box") && Blocks(good with { UnresolvedBcc = "x" }, "Bcc box"), "Unresolved text in any box blocks");
        var bad = new[] { "layla", "layla@", "@cove.example", "a b@cove.example", "a@b@cove.example", "a@cove", "a..b@cove.example", "a@cove..example", "a@-cove.example", "layla@cove.example\r\nBcc: x@y.example", "la\u200Byla@cove.example", "", "a@cove.example." };
        suite.Check(bad.All(a => !SendRules.IsAddress(a)), "Malformed addresses are recognised", string.Join(" ", bad.Where(SendRules.IsAddress)));
        var valid = new[] { "layla@cove.example", "o'neil+ar26@mail.cove.example", "ليلى@شركة.example", "a_b-c@x-y.example" };
        suite.Check(valid.All(SendRules.IsAddress), "Ordinary and international addresses are accepted", string.Join(" ", valid.Where(a => !SendRules.IsAddress(a))));
        suite.Check(Blocks(good with { Cc = [new("Broken", "broken@")] }, "isn't a valid email address"), "An invalid address in Cc blocks");
        var file = await world.Drafts.AttachBytesAsync("proof.pdf", "", [1, 2], false, null, default);
        suite.Check(Check(good with { Attachments = [file] }).Blockers.Count == 0 && Blocks(good with { Attachments = [file with { Sha256 = new string('a', 64) }] }, "missing"), "A missing stored file blocks");
        suite.Check(Check(good with { Attachments = [file with { Size = 60L << 20 }, file with { Size = 60L << 20 }] }).Blockers.Any(b => b.Contains("too large")), "A message over the size limit blocks");
        suite.Check(Check(good with { Attachments = [file with { Size = 30L << 20 }] }) is { Warnings: [var big] } && big.Contains("41 MB"), "A message larger than many services accept warns with its size");
        suite.Check(Blocks(good with { From = Tariq }, "From address"), "An address that isn't mine can't be the sender");
        world.Provider.Info = new("live", "Outlook", true, Capability.Read);
        using (var live = new Outbox(world.Provider, world.Drafts, new FakeFormats(), suite.Folder("live"), world.Clock))
        {
            suite.Check(live.Check(good, People.Account).Blockers is [var reason] && reason.Contains("reading only"), "A live read-only mailbox blocks with its reason");
            suite.Check((await Fails(() => live.QueueAsync(good.Id, TimeSpan.Zero, default)))?.Error == MailError.ReadOnly && world.Provider.Submitted.Length == 0 && await world.Stored(good.Id) == DraftState.Editing,
                "A live read-only mailbox queues and submits nothing");
        }

        const string signature = "<div class=\"correspo-signature\" data-signature=\"1\"><div style=\"border:none;border-top:solid #E1E1E1 1.0pt\">Any attachment is confidential</div></div>";
        const string quote = "<div style=\"border:none;border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> Layla &lt;layla@cove.example&gt;<br><b>To:</b> Mira &lt;mira@studio.example&gt;<br><b>Subject:</b> x</p></div><p>The file is attached</p>";
        bool Mentions(string html, params DraftAttachment[] files) => Check(good with { Html = html, Attachments = files }).Warnings.Any(w => w.Contains("nothing is attached"));
        suite.Check(Check(good with { Subject = " " }).Warnings is ["This message has no subject."], "A blank subject warns");
        suite.Check(Mentions("<p>Please see the attached proof</p>" + signature + quote), "A promised attachment warns in English");
        suite.Check(new[] { "تجدون التقرير في المرفق", "أُرفق لكم النسخة النهائية", "المرفقات للمراجعة", "نرفق لكم الملف", "تجدون طيه التقرير" }.All(t => Mentions("<p dir=\"rtl\">" + t + "</p>")), "A promised attachment warns in Arabic");
        suite.Check(!Mentions("<p>Thank you</p>" + signature + quote), "Words in the signature or the quoted history don't count");
        suite.Check(Mentions("<p>Hi</p>" + signature + "<p>I attach the proof</p>" + quote), "Words between the signature and the quote do count");
        suite.Check(!Mentions("<p>Attached</p>", file) && Mentions("<p>Attached</p>", file with { Inline = true }) && !Mentions("<p>نراكم في مرافق الشركة</p>"), "A real file satisfies it, an inline picture doesn't, and similar words don't trigger it");
        suite.Check(Check(good with { Sensitivity = Sensitivity.Confidential, Cc = [Omar] }).Warnings is [var c] && c.Contains("confidential") && c.Contains("Layla"), "A confidential message to colleagues and outsiders warns");
        suite.Check(Check(good with { Sensitivity = Sensitivity.Confidential }).Warnings.Count == 0 && Check(good with { Sensitivity = Sensitivity.Confidential, To = [Omar] }).Warnings.Count == 0, "A confidential message to one side only doesn't");
        var internalQuote = quote.Replace("layla@cove.example", "omar@studio.example");
        suite.Check(Check(good with { Html = "<p>Hi</p>" + internalQuote }).Warnings is [var i] && i.Contains("only between people in your organisation"), "An internal thread going outside warns");
        suite.Check(Check(good with { Html = "<p>Hi</p>" + quote }).Warnings.Count == 0 && Check(good with { To = [Omar], Html = "<p>Hi</p>" + internalQuote }).Warnings.Count == 0, "A thread the outside already knows, or one that stays inside, doesn't");
    }

    static async Task DeliveryAsync(Suite suite)
    {
        using var world = new World(suite, "delivery");
        var source = Path.Combine(suite.Folder("source"), "تقرير AR26.pdf");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var file = await world.Drafts.AttachFileAsync(source, default);
        await File.WriteAllBytesAsync(source, [6, 6, 6]);
        var link = new DraftAttachment("c", "Board & pack", "", 0, "", Kind: AttachmentKind.CloudLink, Url: "https://files.studio.example/a?b=1&c=2");
        var draft = await world.SendAsync(d => d with
        {
            From = Desk, SharedMailbox = "reports-desk", To = [Layla, Yusuf], Cc = [Omar, Layla with { Address = "LAYLA@cove.example" }], Bcc = [Tariq, Omar], Subject = "RE: مراجعة", InReplyTo = "<a@x.example>", References = ["<r@x.example>", "<a@x.example>"],
            Html = "<p>Hello</p><blockquote type=\"cite\">old</blockquote>", Attachments = [file, link]
        });
        await world.Reaches(suite, draft.Id, DraftState.Sent);
        var sent = world.Provider.Delivered.Single();
        var mime = Encoding.UTF8.GetString(sent.Mime);
        suite.Equal("layla@cove.example,yusuf@cove.example|omar@studio.example|tariq@meridian.example", $"{Addresses(sent.To)}|{Addresses(sent.Cc)}|{Addresses(sent.Bcc)}", "The envelope has each person once, in the first role");
        suite.Check(!mime.Contains("tariq", StringComparison.OrdinalIgnoreCase) && !mime.Contains("\nBcc:", StringComparison.OrdinalIgnoreCase), "The hidden recipient is not in the message itself");
        suite.Check(mime.Contains($"File: تقرير AR26.pdf {Sha([1, 2, 3])} \n"), "The attached bytes are those captured, without the local path", mime);
        suite.Check(mime.Contains("CloudLink: Board & pack https://files.studio.example/a?b=1&c=2 \n"), "A shared file reaches the encoder as a link", mime);
        suite.Check(sent.From == Desk && sent.SharedMailbox == "reports-desk" && sent.InternetMessageId == $"<{sent.Token}@studio.example>" && mime.Contains("In-Reply-To: <a@x.example>\nReferences: <r@x.example> <a@x.example>\n"), "Sender, store, id and threading are passed on");
        suite.Check(mime.Contains("Date: 2026-03-02T12:00:00+04:00\n"), "The date is written in the user's time zone", mime);
        suite.Check(await world.Drafts.GetAsync(draft.Id, default) == null && world.Outbox.Pending.Count == 0, "After acceptance the draft and the queue entry are gone");
        SendProgress[] heard;
        lock (world.Heard) heard = [.. world.Heard];
        suite.Equal("Queued,Sending,Sent", string.Join(",", heard.Select(p => p.State)), "Progress arrives in order");
        suite.Check(heard[^1].Message == "Accepted for delivery to 4 recipients" && !heard.Any(p => p.Message.Contains('@') || p.Message.Contains("delivered", StringComparison.OrdinalIgnoreCase)), "Progress counts recipients, names nobody and claims no delivery", heard[^1].Message);
        suite.Equal(MailError.NotFound, (await Fails(() => world.Outbox.QueueAsync(draft.Id, TimeSpan.Zero, default)))?.Error, "A sent draft can't be queued again");
        var behalf = People.Account with { Identities = [new(Mira, true), new(Desk, OnBehalf: true)] };
        world.Provider.List = () => [behalf];
        var delegated = await world.SendAsync(d => d with { From = Desk });
        await world.Reaches(suite, delegated.Id, DraftState.Sent);
        suite.Check(Encoding.UTF8.GetString(world.Provider.Delivered[^1].Mime).Contains($"Sender: {Mira}\n"), "Sending on behalf names the real sender");
        suite.Equal(MailError.Invalid, (await Fails(async () => await world.SendAsync(d => d with { To = [] })))?.Error, "Queueing refuses what the check blocks");
        bool refused = false;
        try { await world.Outbox.QueueAsync(Guid.NewGuid(), TimeSpan.FromSeconds(-1), default); } catch (ArgumentOutOfRangeException) { refused = true; }
        suite.Check(refused, "A negative hold is refused");
    }

    static async Task HoldingAsync(Suite suite)
    {
        using var world = new World(suite, "hold");
        var draft = await world.SendAsync(hold: 10);
        suite.Check(world.Outbox.Pending is [{ State: DraftState.Queued, CanCancel: true, Due: { } due }] && due == Start.AddSeconds(10) && await world.Stored(draft.Id) == DraftState.Queued, "A held message is queued, cancellable and shows when it goes");
        world.Clock.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(60);
        suite.Equal(0, world.Provider.Submitted.Length, "Nothing is submitted before the hold ends");
        suite.Check(await world.Outbox.CancelAsync(draft.Id, default), "It can be cancelled at the last moment");
        world.Clock.Advance(TimeSpan.FromHours(1));
        await Task.Delay(60);
        var back = (await world.Drafts.GetAsync(draft.Id, default))!;
        suite.Check(world.Provider.Submitted.Length == 0 && back is { State: DraftState.Editing, Token: null } && back.Html == draft.Html && world.Outbox.Pending.Count == 0, "A cancelled message never goes and its draft is intact");
        await world.Outbox.QueueAsync(draft.Id, TimeSpan.FromSeconds(5), default);
        var first = await world.Drafts.GetAsync(draft.Id, default);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => world.Outbox.QueueAsync(draft.Id, TimeSpan.Zero, default)));
        suite.Equal(first!.Token, (await world.Drafts.GetAsync(draft.Id, default))!.Token, "Pressing Send repeatedly keeps one entry and one token");
        await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "the hold to end");
        suite.Equal(1, world.Provider.Delivered.Length, "It is submitted once when the hold ends");
        suite.Check(!await world.Outbox.CancelAsync(draft.Id, default), "Cancelling after submission says no");

        var edited = await world.SendAsync(hold: 10);
        var open = (await world.Drafts.GetAsync(edited.Id, default))!;
        await world.Drafts.SaveAsync(open with { Html = "<p>Not ready</p>" }, default);
        await world.Passes(suite, () => world.Last(edited.Id)?.State == DraftState.Failed, "the changed draft to be held back");
        suite.Check(world.Provider.Submitted.Length == 1 && (await world.Drafts.GetAsync(edited.Id, default))!.Html == "<p>Not ready</p>", "A draft that changed after Send is held back with the changes kept");
    }

    static async Task FaultsAsync(Suite suite)
    {
        // Rejection
        using (var world = new World(suite, "reject"))
        {
            world.Provider.Script.Enqueue((s, _) => world.Provider.Reject(s, "The recipient's mailbox is full."));
            var draft = await world.SendAsync();
            await world.Reaches(suite, draft.Id, DraftState.Failed);
            var kept = (await world.Drafts.GetAsync(draft.Id, default))!;
            suite.Check(kept is { State: DraftState.Failed, Problem: "The recipient's mailbox is full." } && kept.Html == draft.Html && world.Provider.Delivered.Length == 0, "Reject: the draft stays intact and says why");
            await world.RestartAsync();
            world.Clock.Advance(TimeSpan.FromHours(1));
            await Task.Delay(60);
            suite.Check(world.Outbox.Pending is [{ State: DraftState.Failed, Message: "The recipient's mailbox is full." }] && world.Provider.Submitted.Length == 1, "Reject: still shown after a restart and not retried by itself");
            await world.Outbox.RetryAsync(draft.Id, default);
            await world.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Check(world.Provider.Delivered.Length == 1 && world.Provider.Submitted.Select(s => s.Token).Distinct().Count() == 2, "Reject: a deliberate retry is a new submission and goes once");
            world.Provider.Script.Enqueue((_, _) => throw new MailException(MailError.TooLarge, "Too large for this service."));
            var second = await world.SendAsync();
            await world.Reaches(suite, second.Id, DraftState.Failed);
            suite.Check(await world.Outbox.CancelAsync(second.Id, default) && await world.Stored(second.Id) == DraftState.Editing && world.Provider.Asked.Length == 0, "Reject: a refusal by exception fails too, and the draft returns to editing");
            world.Provider.Script.Enqueue((s, _) => world.Provider.Reject(s, "No."));
            world.Provider.Script.Enqueue((s, _) => world.Provider.Reject(s, "No."));
            var reopened = await world.SendAsync();
            var dropped = await world.SendAsync();
            await suite.Until(() => world.Outbox.Pending.Count(p => p.State == DraftState.Failed) == 2, "both rejections");
            await world.Drafts.SaveAsync((await world.Drafts.GetAsync(reopened.Id, default))! with { State = DraftState.Editing, Html = "<p>Fixed</p>" }, default);
            await world.Drafts.DiscardAsync(dropped.Id, default);
            await suite.Until(() => world.Outbox.Pending.Count == 0, "the queue to clear");
            suite.Check(world.Last(reopened.Id)?.State == DraftState.Editing && await world.Stored(reopened.Id) == DraftState.Editing && await world.Stored(dropped.Id) == null, "Reject: editing or discarding the draft takes it out of the queue");
            var broken = await world.SendAsync(d => d with { Subject = "unencodable" });
            await world.Reaches(suite, broken.Id, DraftState.Failed);
            suite.Equal(5, world.Provider.Submitted.Length, "Reject: a message that can't be prepared fails before the service sees it");
        }

        // Offline
        using (var world = new World(suite, "offline"))
        {
            world.Provider.Connection = Connection.Offline;
            var draft = await world.SendAsync();
            await suite.Until(() => world.Last(draft.Id)?.Message == "Waiting for a connection", "the offline notice");
            world.Clock.Advance(TimeSpan.FromMinutes(30));
            await Task.Delay(60);
            suite.Check(world.Provider.Submitted.Length == 0 && world.Outbox.Pending is [{ State: DraftState.Queued, CanCancel: true }], "Offline: the message waits and can be cancelled");
            await world.RestartAsync();
            world.Provider.Connection = Connection.Online;
            await world.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Equal(1, world.Provider.Delivered.Length, "Offline: it goes once as soon as the connection returns, without waiting for a timer");
            int failures = 0;
            world.Provider.List = () => ++failures <= 3 ? throw new MailException(MailError.Offline, "x") : [People.Account];
            var before = world.Clock.GetUtcNow();
            var flaky = await world.SendAsync();
            await world.Passes(suite, () => world.Last(flaky.Id)?.State == DraftState.Sent, "the flaky service");
            var took = (world.Clock.GetUtcNow() - before).TotalSeconds;
            suite.Check(took is >= 35 and < 60 && world.Provider.Delivered.Length == 2, "Offline: failures before submission back off for 5, 10 and 20 seconds", took + " s");
        }
        suite.Check(Outbox.Delay(1).TotalSeconds == 5 && Outbox.Delay(50).TotalSeconds == 300, "Offline: the back-off is capped at five minutes");

        // Timeout before acceptance
        using (var world = new World(suite, "timeout"))
        {
            world.Provider.Script.Enqueue(async (_, cancel) => { await Task.Delay(Timeout.Infinite, cancel); throw new InvalidOperationException(); });
            var draft = await world.SendAsync();
            await suite.Until(() => world.Provider.Submitted.Length == 1, "the first submission");
            world.Clock.Advance(Outbox.SubmitLimit + TimeSpan.FromSeconds(1));
            await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "the resubmission");
            var both = world.Provider.Submitted;
            suite.Check(both.Length == 2 && both[0].Token == both[1].Token && both[0].Mime.SequenceEqual(both[1].Mime) && world.Provider.Delivered.Length == 1 && world.Provider.Asked.Length >= 1,
                "Timeout before acceptance: asked first, then the same message goes again under the same token");
        }

        // Lost acknowledgement after acceptance
        using (var world = new World(suite, "lost"))
        {
            world.Provider.Script.Enqueue((s, _) => { world.Provider.Deliver(s); return Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)); });
            world.Provider.Script.Enqueue((s, _) => { world.Provider.Deliver(s); throw new IOException("connection reset"); });
            var draft = await world.SendAsync();
            await world.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Check(world.Provider is { Submitted.Length: 1, Delivered.Length: 1, Asked.Length: 1 } && await world.Stored(draft.Id) == null, "Lost acknowledgement: found by its token and not sent twice");
            var other = await world.SendAsync();
            await world.Reaches(suite, other.Id, DraftState.Sent);
            suite.Check(world.Provider is { Submitted.Length: 2, Delivered.Length: 2 }, "Lost acknowledgement: a dropped connection is treated the same way");
        }

        // The service can't be asked for a while
        using (var world = new World(suite, "unsure"))
        {
            int asks = 0;
            world.Provider.Script.Enqueue((s, _) => { world.Provider.Deliver(s); return Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)); });
            world.Provider.Lookup = _ => ++asks <= 3 ? throw new MailException(MailError.Timeout, "x") : null;
            var draft = await world.SendAsync();
            await suite.Until(() => asks == 1, "the first question");
            suite.Check(world.Last(draft.Id) is { State: DraftState.Checking, CanCancel: false } && world.Provider.Submitted.Length == 1, "Unsure: nothing is repeated while the answer is open");
            await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "an answer");
            suite.Check(asks == 4 && world.Provider.Delivered.Length == 1, "Unsure: it keeps asking until it knows");
        }

        // A provider that ignores its time limit and accepts late
        using (var world = new World(suite, "late"))
        {
            var answer = new TaskCompletionSource<SubmitResult>();
            world.Provider.Script.Enqueue((_, _) => answer.Task);
            var draft = await world.SendAsync();
            await suite.Until(() => world.Provider.Submitted.Length == 1, "the hand-over");
            await world.Passes(suite, () => world.Provider.Asked.Length >= 3, "several questions", 60);
            suite.Equal(1, world.Provider.Submitted.Length, "Late: \"not found\" isn't trusted while the first attempt is still running");
            world.Provider.Deliver(world.Provider.Submitted[0]);
            answer.SetResult(new(SubmitOutcome.Accepted));
            await world.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Check(world.Provider is { Submitted.Length: 1, Delivered.Length: 1 }, "Late: an answer after the time limit still counts");
        }

        // A service whose lists lag behind can't say yet that it doesn't have the message
        using (var world = new World(suite, "lagging"))
        {
            world.Provider.Script.Enqueue((s, _) => { world.Provider.Deliver(s); return Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)); });
            int asked = 0; world.Provider.Lookup = _ => ++asked < 4 ? SubmissionState.Pending : null;
            var draft = await world.SendAsync(); await suite.Until(() => world.Provider.Asked.Length >= 1, "the first question");
            suite.Check(!await world.Outbox.CancelAsync(draft.Id, default) && await world.Stored(draft.Id) != DraftState.Editing, "Lagging: a message nobody can speak for yet isn't given back as a draft");
            await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "the answer", 60);
            suite.Check(world.Provider is { Submitted.Length: 1, Delivered.Length: 1 } && asked >= 4, "Lagging: \"not known yet\" is asked again and never answered with a second copy", $"{world.Provider.Submitted.Length} handed over, asked {asked} times");
        }

        // A service that keeps losing messages must not be hammered
        using (var world = new World(suite, "hammer"))
        {
            for (int i = 0; i < 4; i++) world.Provider.Script.Enqueue((_, _) => Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)));
            var draft = await world.SendAsync();
            await Task.Delay(150);
            suite.Equal(2, world.Provider.Submitted.Length, "Repeated loss: only the first repeat is immediate");
            await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "acceptance");
            suite.Check(world.Provider.Delivered.Length == 1 && world.Provider.Submitted.Select(s => s.Token).Distinct().Count() == 1, "Repeated loss: one delivery under one token in the end");
        }
    }

    static async Task CrashesAsync(Suite suite)
    {
        // During the hold
        var held = new World(suite, "crash-held");
        var draft = await held.SendAsync(hold: 30);
        using (var after = await held.CrashAsync(suite))
        {
            suite.Check(after.Outbox.Pending is [{ State: DraftState.Queued, CanCancel: true }] && after.Provider.Submitted.Length == 0, "Crash while held: still queued and cancellable");
            await after.Passes(suite, () => after.Last(draft.Id)?.State == DraftState.Sent, "the hold to end");
            suite.Equal(1, after.Provider.Delivered.Length, "Crash while held: goes once afterwards");
        }

        // After the hand-over started, before the service had it
        var before = new World(suite, "crash-before");
        before.Provider.Script.Enqueue((_, _) => new TaskCompletionSource<SubmitResult>().Task);
        draft = await before.SendAsync();
        await suite.Until(() => before.Provider.Submitted.Length == 1, "the hand-over");
        using (var after = await before.CrashAsync(suite))
        {
            await after.Reaches(suite, draft.Id, DraftState.Sent);
            var tries = after.Provider.Submitted;
            suite.Check(tries.Length == 2 && tries[0].Token == tries[1].Token && after.Provider.Delivered.Length == 1 && after.Provider.Asked[0] == tries[0].Token, "Crash before acceptance: asked, then sent once under the same token");
        }

        // After the service had it, before the outbox knew
        var accepted = new World(suite, "crash-after");
        accepted.Provider.Script.Enqueue((s, _) => { accepted.Provider.Deliver(s); return new TaskCompletionSource<SubmitResult>().Task; });
        draft = await accepted.SendAsync();
        await suite.Until(() => accepted.Provider.Delivered.Length == 1, "acceptance");
        using (var after = await accepted.CrashAsync(suite))
        {
            await after.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Check(after.Provider is { Submitted.Length: 1, Delivered.Length: 1 } && await after.Stored(draft.Id) == null, "Crash after acceptance: recognised as sent, never repeated");
        }

        // While checking
        var checking = new World(suite, "crash-checking");
        checking.Provider.Script.Enqueue((s, _) => { checking.Provider.Deliver(s); return Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)); });
        checking.Provider.Lookup = _ => throw new MailException(MailError.Offline, "x");
        draft = await checking.SendAsync();
        await suite.Until(() => checking.Provider.Asked.Length == 1, "the question");
        checking.Provider.Lookup = null;
        using (var after = await checking.CrashAsync(suite))
        {
            await after.Reaches(suite, draft.Id, DraftState.Sent);
            suite.Check(after.Provider is { Submitted.Length: 1, Delivered.Length: 1 }, "Crash while checking: continues to ask and doesn't repeat");
        }

        // After acceptance was recorded, before the draft was removed
        var folder = suite.Folder("crash-finish");
        var provider = new FakeProvider(People.Account);
        var clock = new ManualClock(Start);
        var finished = new Draft { Id = Guid.NewGuid(), Account = "studio", From = Mira, To = [Layla], Subject = "x" };
        string token = Guid.NewGuid().ToString("N");
        Guid refused = Guid.NewGuid(), waiting = Guid.NewGuid();
        using (var store = new DraftStore(Path.Combine(folder, "d"), clock))
        {
            finished = await store.SaveAsync(finished, default);
            using var journal = new Journal(Path.Combine(folder, "o"));
            var (entry, _) = await journal.AddAsync(new(finished.Id, "studio", token, Outbox.Fingerprint(finished), Stage.Sending, Start, Start, null, 1, null, 0), default);
            await journal.MoveAsync(entry, Stage.Sent);
            suite.Check(await journal.MoveAsync(entry, Stage.Checking) == null, "The journal refuses a step from an outdated position");
            // Failure and schedule recorded, but the power went before the draft heard of it.
            foreach (var (stage, id) in new[] { (Stage.Failed, refused), (Stage.Scheduled, waiting) })
            {
                var d = await store.SaveAsync(new Draft { Id = id, Account = "studio", From = Mira, To = [Layla], State = DraftState.Sending, Token = "k" }, default);
                await journal.AddAsync(new(id, "studio", "k", Outbox.Fingerprint(d), stage, Start, Start, Start.AddDays(1), 1, stage == Stage.Failed ? "Mailbox full" : null, 0), default);
            }
        }
        using (var store = new DraftStore(Path.Combine(folder, "d"), clock))
        using (var outbox = new Outbox(provider, store, new FakeFormats(), Path.Combine(folder, "o"), clock))
        {
            await outbox.StartAsync(default);
            await suite.Until(() => outbox.Pending.All(p => p.Draft != finished.Id), "tidying up");
            suite.Check(await store.GetAsync(refused, default) is { State: DraftState.Failed, Problem: "Mailbox full" } && await store.GetAsync(waiting, default) is { State: DraftState.Queued }
                && outbox.Pending.Count == 2, "Crash before the draft heard the outcome: failed and scheduled drafts are put right, not stuck as sending");
            suite.Check(await store.GetAsync(finished.Id, default) == null && provider.Submitted.Length == 0, "Crash after the result was recorded: the draft is cleared without another word to the service");
            var stranded = await store.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "studio", From = Mira, To = [Layla], State = DraftState.Queued, Token = "t" }, default);
            var lost = await store.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "studio", From = Mira, To = [Layla], State = DraftState.Sending, Token = token }, default);
            provider.Lookup = t => t == token ? SubmissionState.Accepted : null;
            await outbox.StartAsync(default);
            suite.Check((await store.GetAsync(stranded.Id, default))!.State == DraftState.Editing, "Crash during a cancellation: the draft returns to editing");
            await suite.Until(() => store.GetAsync(lost.Id, default).Result == null, "the lookup");
            suite.Check(provider.Submitted.Length == 0, "A draft that was being sent when the queue file was lost is looked up, not resent");
        }

        // A real process, really killed
        var machine = suite.Folder("killed");
        var lines = await OutgoingCrashChild.RunAndKillAsync("send", machine, suite.Folder("scratch"), l => l.StartsWith("ACCEPTED"), TimeSpan.Zero);
        using (var store = new DraftStore(Path.Combine(machine, "drafts"), TimeProvider.System))
        {
            var service = new FakeProvider(People.Account);
            string known = await File.ReadAllTextAsync(Path.Combine(machine, "accepted.txt"));
            service.Lookup = t => t == known ? SubmissionState.Accepted : SubmissionState.NotFound;
            using var outbox = new Outbox(service, store, new FakeFormats(), Path.Combine(machine, "outbox"), TimeProvider.System);
            int there = (await store.AllAsync(default)).Count;
            await outbox.StartAsync(default);
            await suite.Until(() => outbox.Pending.Count == 0, "recovery");
            suite.Check(there == 1 && service.Submitted.Length == 0 && service.Asked.SequenceEqual([known]) && (await store.AllAsync(default)).Count == 0, "A process killed after acceptance recovers without a duplicate", string.Join(" ", lines));
        }
    }

    static async Task SchedulingAsync(Suite suite)
    {
        using var world = new World(suite, "scheduled");
        var time = new DateTimeOffset(2026, 3, 3, 9, 0, 0, TimeSpan.FromHours(4));
        var draft = await world.SendAsync(d => d with { DeferUntil = time });
        await suite.Until(() => world.Last(draft.Id)?.Message == "Scheduled", "the schedule");
        suite.Check(world.Provider.Submitted.Single().DeferUntil == time && world.Last(draft.Id) is { State: DraftState.Queued, CanCancel: true, Due: { } due } && due == time, "A chosen time goes to the service and stays visible");
        await world.RestartAsync();
        suite.Check(world.Outbox.Pending is [{ Message: "Scheduled" }] && await world.Outbox.CancelAsync(draft.Id, default) && world.Provider.Withdrawn.Length == 1 && await world.Stored(draft.Id) == DraftState.Editing, "It can be withdrawn after a restart and returns to editing");

        var second = await world.SendAsync(d => d with { DeferUntil = time });
        await suite.Until(() => world.Last(second.Id)?.Message == "Scheduled", "the schedule");
        world.Provider.Withdraw = () => throw new MailException(MailError.Offline, "x");
        suite.Check((await Fails(() => world.Outbox.CancelAsync(second.Id, default)))?.Error == MailError.Offline && world.Outbox.Pending.Count == 1, "A withdrawal the service didn't confirm isn't claimed");
        world.Provider.Withdraw = () => false;
        suite.Check(!await world.Outbox.CancelAsync(second.Id, default), "A message the service already released can't be withdrawn");
        await world.Passes(suite, () => world.Last(second.Id)?.State == DraftState.Sent, "the chosen time", 3600);
        suite.Check(world.Clock.GetUtcNow() >= time && await world.Stored(second.Id) == null && world.Provider.Submitted.Length == 2, "At its time it counts as sent and the draft goes");

        world.Provider.Withdraw = null;
        var third = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(5) });
        await suite.Until(() => world.Last(third.Id)?.Message == "Scheduled", "the schedule");
        await world.Provider.CancelDeferredAsync("studio", world.Provider.Submitted[^1].Token, default);
        await world.Passes(suite, () => world.Last(third.Id)?.State == DraftState.Failed, "the chosen time", 3600);
        suite.Check(await world.Stored(third.Id) == DraftState.Failed, "A message withdrawn at the service is reported and kept, not counted as sent");
        int looks = 0; var slow = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(5) });
        await suite.Until(() => world.Last(slow.Id)?.Message == "Scheduled", "the schedule"); world.Provider.Lookup = _ => ++looks < 3 ? SubmissionState.Pending : null;
        await world.Passes(suite, () => world.Last(slow.Id)?.State is DraftState.Sent or DraftState.Failed, "the chosen time", 3600);
        suite.Check(world.Last(slow.Id)?.State == DraftState.Sent && looks >= 3, "A scheduled message on its way to Sent isn't called lost while the service can't say yet"); world.Provider.Lookup = null;
        var past = await world.SendAsync(d => d with { DeferUntil = Start.AddDays(-1) });
        await world.Reaches(suite, past.Id, DraftState.Sent);
        suite.Check(world.Provider.Submitted[^1].DeferUntil == null, "A time that has passed means now");
    }

    /// <summary>A service that can't hold a message gets it at its time, from Correspo.</summary>
    static async Task HereAsync(Suite suite)
    {
        using var world = new World(suite, "here"); world.Provider.Info = new("plain", "Plain mail", true, Capability.All & ~Capability.SendLater);
        var time = Start.AddHours(20); suite.Check(world.Outbox.HoldsHere("studio"), "a service that can't wait leaves the waiting to Correspo");
        var draft = await world.SendAsync(d => d with { DeferUntil = time }, 5);
        await suite.Until(() => world.Last(draft.Id) is { Scheduled: true }, "the schedule");
        suite.Check(world.Last(draft.Id) is { Here: true, CanCancel: true, Due: { } due, State: DraftState.Queued } && due == time && world.Provider.Submitted.Length == 0, "the message stays here with its time, and nothing was handed over");
        world.Clock.Advance(TimeSpan.FromHours(19)); await world.RestartAsync(); suite.Check(world.Outbox.Pending is [{ Scheduled: true, Here: true }] && world.Provider.Submitted.Length == 0, "after a restart it still waits");
        await world.Passes(suite, () => world.Last(draft.Id)?.State == DraftState.Sent, "its time", 60);
        suite.Check(world.Provider.Submitted is [{ DeferUntil: null }] && world.Clock.GetUtcNow() >= time, "at its time it goes out at once, and not before");

        var back = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(2) }); await suite.Until(() => world.Last(back.Id) is { Scheduled: true }, "the schedule");
        suite.Check(await world.Outbox.CancelAsync(back.Id, default) && await world.Stored(back.Id) == DraftState.Editing, "taken back, it is a draft again"); world.Clock.Advance(TimeSpan.FromHours(3)); await Task.Delay(60); suite.Equal(1, world.Provider.Submitted.Length, "and never goes out");

        var soon = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(2) }); await suite.Until(() => world.Last(soon.Id) is { Scheduled: true }, "the schedule");
        world.Outbox.Dispose(); world.Clock.Advance(TimeSpan.FromHours(8)); await world.RestartAsync(); await world.Reaches(suite, soon.Id, DraftState.Sent); suite.Equal(2, world.Provider.Submitted.Length, "missed by some hours, it goes out as soon as Correspo is open");
        var late = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(2) }); await suite.Until(() => world.Last(late.Id) is { Scheduled: true }, "the schedule");
        world.Outbox.Dispose(); world.Clock.Advance(TimeSpan.FromDays(3)); await world.RestartAsync(); await world.Reaches(suite, late.Id, DraftState.Failed);
        suite.Check(world.Provider.Submitted.Length == 2 && world.Last(late.Id)!.Message.Contains("Correspo wasn't open then"), "missed by days, it asks first", world.Last(late.Id)!.Message);
        await world.Outbox.RetryAsync(late.Id, default); await world.Reaches(suite, late.Id, DraftState.Sent); suite.Equal(3, world.Provider.Submitted.Length, "and goes out when its writer says so");

        world.Provider.Info = new("fake", "Fake service", false, Capability.All); suite.Check(!world.Outbox.HoldsHere("studio"), "a service that can wait does the waiting"); world.Outbox.KeepHere = _ => true;
        var own = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddHours(1) }); await suite.Until(() => world.Last(own.Id) is { Scheduled: true }, "the schedule"); suite.Check(world.Last(own.Id) is { Here: true } && world.Provider.Submitted.Length == 3, "unless the user wants Correspo to do it");
        await world.Passes(suite, () => world.Last(own.Id)?.State == DraftState.Sent, "its time", 60);
    }

    static async Task RacesAsync(Suite suite)
    {
        using var world = new World(suite, "races");
        // Cancellation against submission, over and over with shifting timing. In every other round the message is held, and its time comes while it is being cancelled:
        // the start of the two decides who is likely to win, so both ends are seen on a fast PC and on a slow one.
        int cancelled = 0, sent = 0, wrong = 0;
        for (int i = 0; i < 80; i++)
        {
            var draft = await world.SaveAsync();
            int earlier = world.Provider.Delivered.Length;
            bool held = i % 2 == 1; var hold = TimeSpan.FromSeconds(30); await world.Outbox.QueueAsync(draft.Id, held ? hold : TimeSpan.Zero, default);
            if (!held && i % 8 > 0) await Task.Delay(TimeSpan.FromMilliseconds(i % 8 * 2));
            var due = held && i % 4 == 3 ? Task.Run(() => world.Clock.Advance(hold)) : Task.CompletedTask;
            var cancel = world.Outbox.CancelAsync(draft.Id, default);
            // On a busy PC the message was always faster. So the cancelling gets a growing lead, up to one that is enough everywhere.
            if (held && i % 4 == 1) { if (i % 32 == 29) await Task.WhenAny(cancel, Task.Delay(2000)); else await Task.Delay(i % 32 / 4 * 2); world.Clock.Advance(hold); }
            await due;
            if (await cancel)
            {
                cancelled++;
                await Task.Delay(5);
                if (world.Provider.Delivered.Length != earlier || await world.Stored(draft.Id) != DraftState.Editing || world.Last(draft.Id)?.State != DraftState.Editing) wrong++;
            }
            else
            {
                sent++;
                await world.Reaches(suite, draft.Id, DraftState.Sent);
                if (world.Provider.Delivered.Length != earlier + 1 || await world.Stored(draft.Id) != null) wrong++;
            }
        }
        suite.Check(wrong == 0 && cancelled > 0 && sent > 0, "Cancel racing submission: either cancelled and never sent, or sent exactly once", $"{cancelled} cancelled, {sent} sent, {wrong} wrong"); suite.Metric("cancelled and sent in the race", $"{cancelled} and {sent}");

        // Queueing against cancelling
        int apart = 0;
        for (int i = 0; i < 40; i++)
        {
            var draft = await world.SaveAsync();
            await Task.WhenAll(world.Outbox.QueueAsync(draft.Id, TimeSpan.FromHours(1), default), Task.Run(() => world.Outbox.CancelAsync(draft.Id, default)));
            var state = await world.Stored(draft.Id);
            if (world.Outbox.Pending.Any(p => p.Draft == draft.Id) != (state == DraftState.Queued)) apart++;
            if (!await world.Outbox.CancelAsync(draft.Id, default)) apart++;
        }
        suite.Equal(0, apart, "Queueing and cancelling at the same instant leaves the queue and the draft in agreement");

        // Withdrawing against the scheduled moment
        int back = 0, gone = 0;
        wrong = 0;
        for (int i = 0; i < 40; i++)
        {
            var draft = await world.SendAsync(d => d with { DeferUntil = world.Clock.GetUtcNow().AddMinutes(1) });
            await suite.Until(() => world.Last(draft.Id)?.Message == "Scheduled", "the schedule");
            var token = world.Provider.Submitted[^1].Token;
            int lead = i % 8 - 4; // Sometimes the clock gets a head start, sometimes the user does.
            var time = Task.Run(async () => { if (lead < 0) await Task.Delay(-lead); world.Clock.Advance(TimeSpan.FromMinutes(2)); });
            if (lead > 0) await Task.Delay(lead);
            bool withdrawn = await world.Outbox.CancelAsync(draft.Id, default);
            await time;
            if (withdrawn) back++; else { gone++; await world.Reaches(suite, draft.Id, DraftState.Sent); }
            if (world.Provider.Delivered.Any(s => s.Token == token) == withdrawn || await world.Stored(draft.Id) != (withdrawn ? DraftState.Editing : null)) wrong++;
        }
        suite.Check(wrong == 0 && back > 0 && gone > 0, "Withdrawing at the scheduled moment never loses the message", $"{back} withdrawn, {gone} sent, {wrong} wrong");
        suite.Metric("withdrawals racing the scheduled moment", $"{back} withdrawn, {gone} sent");

        // Many at once, some losing their acknowledgement.
        for (int i = 0; i < 30; i++)
        {
            int kind = i % 3;
            world.Provider.Script.Enqueue((s, _) =>
            {
                if (kind != 1) world.Provider.Deliver(s);
                return Task.FromResult(new SubmitResult(kind == 0 ? SubmitOutcome.Accepted : SubmitOutcome.Unknown));
            });
        }
        int start = world.Provider.Delivered.Length;
        var many = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => world.SendAsync(d => d with { Subject = "n" + i })));
        await world.Passes(suite, () => world.Outbox.Pending.Count == 0, "all forty");
        var subjects = world.Provider.Delivered.Skip(start).Select(s => Encoding.UTF8.GetString(s.Mime).Split('\n').First(l => l.StartsWith("Subject: "))).ToArray();
        suite.Check(subjects.Length == 40 && subjects.Distinct().Count() == 40 && (await world.Drafts.AllAsync(default)).All(d => d.State == DraftState.Editing), "Forty messages at once, a third of them lost and a third unacknowledged, arrive exactly once each", subjects.Length.ToString());

        // Text typed while the message is on its way
        var gate = new TaskCompletionSource<SubmitResult>();
        world.Provider.Script.Enqueue((s, _) => { world.Provider.Deliver(s); return gate.Task; });
        var typing = await world.SendAsync();
        await suite.Until(() => world.Drafts.GetAsync(typing.Id, default).Result?.State == DraftState.Sending, "sending");
        suite.Equal(MailError.Conflict, (await Fails(() => world.Drafts.DiscardAsync(typing.Id, default)))?.Error, "A draft can't be discarded while it is being sent");
        suite.Check(!await world.Outbox.CancelAsync(typing.Id, default), "A message being handed over can't be cancelled");
        var live = (await world.Drafts.GetAsync(typing.Id, default))!;
        await world.Drafts.SaveAsync(live with { Html = "<p>More text</p>" }, default);
        gate.SetResult(new(SubmitOutcome.Accepted));
        await world.Reaches(suite, typing.Id, DraftState.Sent);
        suite.Check((await world.Drafts.GetAsync(typing.Id, default)) is { State: DraftState.Editing, Html: "<p>More text</p>", Token: null }, "Text typed while the message went out is kept as a draft");

        // Closing
        world.Provider.Script.Enqueue((_, _) => new TaskCompletionSource<SubmitResult>().Task);
        await world.SendAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        world.Outbox.Dispose();
        suite.Check(watch.Elapsed.TotalSeconds < 1 && world.Provider.Listeners == 0, "Closing doesn't wait for a hanging service and lets go of it", watch.ElapsedMilliseconds + " ms");
    }
}
