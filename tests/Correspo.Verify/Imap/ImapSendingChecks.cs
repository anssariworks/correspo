using System.Reflection;
using System.Text;
using Correspo.Imap;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>Handing messages over: to everybody or to nobody, once and never twice, and an honest answer when only the server could know.</summary>
sealed class ImapSendingChecks : IChecks
{
    public string Area => "Imap sending";
    public int Minimum => 90;

    static readonly (string Name, Traits Traits)[] Servers = [("ordinary", new()), ("bare", new() { UidPlus = false, CondStore = false, ESearch = false }), ("Gmail", new() { Gmail = true })];

    public async Task RunAsync(Suite s)
    {
        foreach (var (name, traits) in Servers) { await SendAsync(s, name, traits); await CutAsync(s, name, traits); await CrashAsync(s, name, traits); }
        await RefusedAsync(s);
        await DoubtAsync(s);
        await PatienceAsync(s);
        await CopiesAsync(s);
        await MarksAsync(s);
        await LockedAsync(s);
    }

    static async Task<string> SubmitAsync(ImapWorld w, Submission message, CancellationToken cancel = default)
    {
        try { var r = await w.Provider.SubmitAsync(message, cancel); return r.Outcome + (r.Message is { } why ? ": " + why : ""); }
        catch (MailException ex) { return ex.Error + ": " + ex.Message; }
        catch (OperationCanceledException) { return "Cancelled"; }
    }
    static Task<SubmissionState> StateAsync(ImapWorld w, string token) => w.Provider.SubmissionAsync("mira", token, default);
    static int Copies(ImapWorld w, string token) { lock (w.Server.Mail.Gate) return w.Server.Mail.Boxes.Where(b => b.Use is "\\Sent").SelectMany(b => b.Slots).Count(x => x.Letter.MessageId.StartsWith(token + "@", StringComparison.Ordinal)); }
    static Task CopiedAsync(Suite s, ImapWorld w, string token, string what) => s.Until(() => Copies(w, token) == 1, what);

    static async Task SendAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "send", traits);
        await w.SyncAsync();
        int before = w.Changes;
        var message = ImapWorld.Draft("t1", ["lena@cove.example"], bcc: ["quiet@reef.example"], cc: ["omar@reef.example"], body: ".One line with a dot\r\nGrüße\r\n.", extra: "Bcc: quiet@reef.example\r\n");
        s.Equal("Accepted", await SubmitAsync(w, message), $"{name}: accepted");
        var delivery = w.Server.Deliveries.Single();
        s.Check(delivery.From == "mira@cove.example" && delivery.To.Order().SequenceEqual(["lena@cove.example", "omar@reef.example", "quiet@reef.example"]), $"{name}: everybody is in the envelope", string.Join(',', delivery.To));
        s.Check(!delivery.Text.Contains("quiet", StringComparison.OrdinalIgnoreCase) && !delivery.Text.Contains("Bcc", StringComparison.OrdinalIgnoreCase), $"{name}: nothing in the data tells of the hidden one");
        s.Check(delivery.Text.Contains(".One line with a dot\r\nGrüße\r\n.", StringComparison.Ordinal) && delivery.Text.Contains("Message-ID: <t1@cove.example>", StringComparison.Ordinal), $"{name}: the text arrives as written, under the token");
        await CopiedAsync(s, w, "t1", $"{name}: one copy stands in Sent");
        await w.SyncAsync();
        var copy = w.Header("Sent t1");
        s.Check(copy.Outgoing && !copy.Unread && w.FolderOf("Sent t1") == w.Folder(FolderKind.Sent).Name, $"{name}: as sent and read");
        if (!traits.Gmail) s.Check(copy.Bcc is [{ Address: "quiet@reef.example" }], $"{name}: the own copy knows the hidden recipient");
        s.Equal(traits.Gmail ? 0 : 1, w.Server.Said("APPEND"), $"{name}: stored by the one whose task it is");
        s.Check(w.Changes > before, $"{name}: and announced");

        s.Equal("Accepted", await SubmitAsync(w, message), $"{name}: the same token again");
        await w.RestartAsync();
        s.Equal("Accepted", await SubmitAsync(w, message), $"{name}: and after a restart");
        s.Check(w.Server.Deliveries.Count == 1 && Copies(w, "t1") == 1 && await StateAsync(w, "t1") == SubmissionState.Accepted, $"{name}: is one message", w.Server.Deliveries.Count.ToString());
        var twins = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SubmitAsync(w, ImapWorld.Draft("t2", ["lena@cove.example"]))));
        s.Check(twins.All(t => t == "Accepted") && w.Server.Deliveries.Count == 2, $"{name}: five at once are one message", string.Join(',', twins));
        s.Equal("Accepted", await SubmitAsync(w, ImapWorld.Draft("t3", ["lena@cove.example"], from: ImapWorld.Alias)), $"{name}: from another address of the account");
        s.Check(w.Server.Deliveries[^1].From == "mira@reef.example" && w.Server.Deliveries[^1].Text.Contains("From: Mira at Reef <mira@reef.example>", StringComparison.Ordinal), $"{name}: which is used as given");
        s.Equal(SubmissionState.Accepted, await StateAsync(w, "t3"), $"{name}: and found");
    }

    /// <summary>The connection breaks at every step. Afterwards the message is handed over again the way the outbox does it, only when the service promises that it hasn't got it.</summary>
    static async Task CutAsync(Suite s, string name, Traits traits)
    {
        foreach (var (command, fault, past) in new[]
        {
            ("EHLO", Fault.CutBefore, false), ("AUTH ", Fault.CutBefore, false), ("AUTH ", Fault.CutAfter, false), ("MAIL FROM", Fault.CutBefore, false), ("RCPT TO", Fault.CutAfter, false), ("DATA", Fault.CutBefore, false), ("BODY", Fault.CutBefore, false), ("BODY", Fault.CutAfter, true),
            ("DOT", Fault.CutBefore, true), ("DOT", Fault.CutAfter, true), ("QUIT", Fault.CutBefore, true)
        })
        {
            await using var w = new ImapWorld(s, "cutting", traits);
            await w.SyncAsync();
            w.Server.Break(command, fault);
            // Only of a large message is something left behind when the server hangs up in the middle. A small one is gone from here in one piece.
            bool large = command == "BODY" && !past;
            var message = ImapWorld.Draft("t", ["lena@cove.example"], bcc: ["quiet@reef.example"], body: large ? new string('x', 6_000_000) : "Hello.");
            string first = await SubmitAsync(w, message), what = $"{name}, cut at {command.Trim()} {fault}";
            var state = first.StartsWith("Accepted", StringComparison.Ordinal) ? SubmissionState.Accepted : await StateAsync(w, "t");
            if (command == "QUIT") s.Check(first == "Accepted" && w.Server.Deliveries.Count == 1, $"{what}: accepted all the same", first);
            else if (!past)
            {
                s.Check(first.StartsWith("Offline", StringComparison.Ordinal) && state == SubmissionState.NotFound && w.Server.Deliveries.Count == 0, $"{what}: certainly not sent", $"{first} {state}");
                s.Check(await SubmitAsync(w, message) == "Accepted" && w.Server.Deliveries.Count == 1, $"{what}: and sent once at the next try");
            }
            else if (command == "DOT" && fault == Fault.CutAfter && traits.Gmail) s.Check(first == "Unknown" && state == SubmissionState.Accepted && w.Server.Deliveries.Count == 1, $"{what}: Gmail's own copy proves it", $"{first} {state}");
            else
            {
                s.Check(first == "Unknown" && state == SubmissionState.Pending, $"{what}: nobody can know", $"{first} {state}");
                string again = await SubmitAsync(w, message);
                await w.RestartAsync();
                s.Check(again == "Unknown" && await SubmitAsync(w, message) == "Unknown" && await StateAsync(w, "t") == SubmissionState.Pending && w.Server.Deliveries.Count == (command == "DOT" && fault == Fault.CutAfter ? 1 : 0), $"{what}: so it is never sent a second time, not even after a restart", again);
            }
        }
    }

    /// <summary>The PC stops at the worst moments. What was on the disk then is all the next start knows.</summary>
    static async Task CrashAsync(Suite s, string name, Traits traits)
    {
        foreach (var (moment, fault, expected) in new[] { ("DATA", Fault.CutBefore, SubmissionState.NotFound), ("BODY", Fault.CutBefore, SubmissionState.NotFound), ("DOT", Fault.CutBefore, SubmissionState.Pending), ("DOT", Fault.CutAfter, traits.Gmail ? SubmissionState.Accepted : SubmissionState.Pending) })
        {
            await using var w = new ImapWorld(s, "crash", traits);
            await w.SyncAsync();
            string saved = s.Folder("imap-crashed");
            w.Server.Break(moment, fault, then: () => Freeze(w.Directory, saved));
            var message = ImapWorld.Draft("t", ["lena@cove.example"], body: moment == "BODY" ? new string('x', 6_000_000) : "Hello.");
            await SubmitAsync(w, message);
            await w.Provider.DisposeAsync();
            await using var next = new ImapProvider(ImapWorld.Mira, w.Settings, w.Keys, saved, TimeProvider.System);
            var state = await next.SubmissionAsync("mira", "t", default);
            s.Equal(expected, state, $"{name}: stopped at {moment} {fault}");
            if (state == SubmissionState.NotFound) await next.SubmitAsync(message, default);
            int sent = w.Server.Deliveries.Count;
            s.Check(sent == (fault == Fault.CutBefore && moment == "DOT" ? 0 : 1), $"{name}: stopped at {moment} {fault}, never twice", sent.ToString());
        }
        if (traits.Gmail) return;
        foreach (var fault in new[] { Fault.CutBefore, Fault.CutAfter })
        {
            await using var w = new ImapWorld(s, "crash", traits);
            await w.SyncAsync();
            string saved = s.Folder("imap-crashed");
            w.Server.Break("APPEND", fault, then: () => Freeze(w.Directory, saved)); w.Server.Break("APPEND", Fault.CutBefore, times: 50);
            s.Equal("Accepted", await SubmitAsync(w, ImapWorld.Draft("t", ["lena@cove.example"])), $"{name}: a copy that can't be stored doesn't make the message unsent, {fault}");
            await w.Provider.DisposeAsync();
            w.Server.Mend();
            await using var next = new ImapProvider(ImapWorld.Mira, w.Settings, w.Keys, saved, TimeProvider.System);
            await CopiedAsync(s, w, "t", $"{name}: the next start stores the copy, {fault}");
            await s.Until(() => !Directory.EnumerateFiles(Path.Combine(saved, "sent")).Any(), $"{name}: and then forgets the file, {fault}");
            await Task.Delay(100);
            s.Check(Copies(w, "t") == 1 && w.Server.Deliveries.Count == 1, $"{name}: exactly one copy, {fault}", Copies(w, "t").ToString());
        }
    }
    static void Freeze(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var output = File.Create(target);
            input.CopyTo(output);
        }
    }

    static async Task RefusedAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "refused", new Traits { Utf8Mail = false, SizeLimit = 400_000 });
        await w.SyncAsync();
        w.Server.Refused.Add("nobody@reef.example");
        s.Equal("Rejected: The mail service doesn't accept the address nobody@reef.example. Check it. Nobody has received the message.", await SubmitAsync(w, ImapWorld.Draft("a", ["lena@cove.example", "nobody@reef.example"], bcc: ["quiet@reef.example"])), "one refused recipient");
        s.Check(w.Server.Deliveries.Count == 0 && w.Server.Said("DATA") == 0 && Copies(w, "a") == 0, "means that nobody gets it");
        s.Equal(SubmissionState.Rejected, await StateAsync(w, "a"), "and that is certain");
        w.Server.RefusedWith = "451 4.7.1 Greylisted, try again later";
        s.Equal("Rejected: The mail service doesn't accept the address nobody@reef.example right now. Try again later. Nobody has received the message.", await SubmitAsync(w, ImapWorld.Draft("b", ["nobody@reef.example"])), "a recipient refused for now");
        w.Server.Refused.Clear();
        s.Check(await SubmitAsync(w, ImapWorld.Draft("a", ["lena@cove.example", "nobody@reef.example"])) == "Accepted" && w.Server.Deliveries.Count == 1, "the same message goes out once the address is accepted");
        w.Server.Break("MAIL FROM", Fault.Refuse, answer: "550 5.7.60 not allowed to send as this");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("c", ["lena@cove.example"], from: ImapWorld.Alias))).StartsWith("Rejected: The mail service doesn't let this account send as mira@reef.example.", StringComparison.Ordinal), "a sender the service doesn't allow");
        w.Server.Break("DOT", Fault.Refuse, answer: "554 5.7.1 looks like spam, mira@cove.example");
        string spam = await SubmitAsync(w, ImapWorld.Draft("d", ["lena@cove.example"]));
        s.Check(spam.StartsWith("Rejected: The mail service refused this message", StringComparison.Ordinal) && !spam.Contains("mira", StringComparison.Ordinal) && await StateAsync(w, "d") == SubmissionState.Rejected, "refused at the final dot is refused for certain", spam);
        w.Server.Break("DOT", Fault.Refuse, answer: "452 4.2.2 too much today");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("e", ["lena@cove.example"]))).Contains("Try again later", StringComparison.Ordinal), "refused for now");

        w.Server.ClearLog();
        s.Equal("Rejected: This message is 0.6 MB, and the mail service takes at most 0.4 MB. Send large files as links.", await SubmitAsync(w, ImapWorld.Draft("f", ["lena@cove.example"], body: new string('x', 600_000))), "too large for the service");
        s.Equal("Rejected: The mail service can't deliver to addresses with letters outside the English alphabet.", await SubmitAsync(w, ImapWorld.Draft("g", ["jörg@reef.example"])), "an address the service can't write");
        s.Check(w.Server.Said("MAIL FROM") == 0, "both are found out before anything is sent");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("h", ["lena@cove.example"], from: new("Somebody", "else@reef.example")))).StartsWith("Rejected: This account can't send as else@reef.example.", StringComparison.Ordinal), "an address that isn't one's own");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("i", ["lena@cove.example"]) with { DeferUntil = DateTimeOffset.UtcNow.AddHours(1) })).StartsWith("Rejected: This mail service can't send a message later.", StringComparison.Ordinal), "a message for later");
        s.Check(!await w.Provider.CancelDeferredAsync("mira", "i", default) && !w.Provider.Info.Can(Capability.SendLater), "which the app doesn't offer here");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("j", ["lena@cove.example"]) with { SharedMailbox = "team@cove.example" })).StartsWith("Rejected", StringComparison.Ordinal), "a shared mailbox");
        s.Check((await SubmitAsync(w, ImapWorld.Draft("k", []))).StartsWith("Rejected", StringComparison.Ordinal), "nobody to send to");
        s.Check(w.Server.Deliveries.Count == 1 && !Directory.EnumerateFiles(Path.Combine(w.Directory, "sent")).Any(), "none of them left anything behind");

        await using var modern = new ImapWorld(s, "utf8", new Traits());
        s.Check(await SubmitAsync(modern, ImapWorld.Draft("u", ["jörg@reef.example"])) == "Accepted" && modern.Server.Deliveries[0].To is ["jörg@reef.example"] && modern.Server.Said("SMTPUTF8") == 1, "an international address where the service can");
    }

    /// <summary>The journal is lost, or can't be written.</summary>
    static async Task DoubtAsync(Suite s)
    {
        foreach (var (name, traits) in Servers.Where(x => x.Name != "bare"))
        {
            await using var w = new ImapWorld(s, "doubt", traits);
            await w.SyncAsync();
            var message = ImapWorld.Draft("t", ["lena@cove.example"]);
            await SubmitAsync(w, message); await CopiedAsync(s, w, "t", $"{name}: a first message with its copy");
            await w.RestartAsync(forget: true); await w.RestartAsync();
            s.Check(await SubmitAsync(w, message) == "Accepted" && w.Server.Deliveries.Count == 1, $"{name}: with the journal lost, the copy in Sent still prevents a second one");
            await w.RestartAsync(forget: true); await w.RestartAsync();
            s.Equal(SubmissionState.Pending, await StateAsync(w, "never seen"), $"{name}: a new journal promises nothing about a token it doesn't know");
            s.Equal("Unknown", await SubmitAsync(w, ImapWorld.Draft("never seen", ["lena@cove.example"])), $"{name}: and such a message isn't sent on the off chance");
            w.Server.Break("UID SEARCH", Fault.Refuse, times: 10, answer: "NO [NONEXISTENT] gone");
            s.Check((await SubmitAsync(w, ImapWorld.Draft("fresh", ["lena@cove.example"]))).StartsWith("Offline", StringComparison.Ordinal), $"{name}: not being able to look isn't a refusal");
            w.Server.Mend();
            s.Equal(SubmissionState.NotFound, await StateAsync(w, "fresh"), $"{name}: a message that only got as far as the search was never sent, and that is certain");
            s.Check(await SubmitAsync(w, ImapWorld.Draft("fresh", ["lena@cove.example"])) == "Accepted" && w.Server.Deliveries.Count == 2, $"{name}: then it goes out");
            w.Server.Break("UID SEARCH", Fault.Refuse, times: 10, answer: "NO [NONEXISTENT] gone"); await SubmitAsync(w, ImapWorld.Draft("closed", ["lena@cove.example"])); w.Server.Mend(); await w.RestartAsync();
            s.Check(await StateAsync(w, "closed") == SubmissionState.NotFound && await SubmitAsync(w, ImapWorld.Draft("closed", ["lena@cove.example"])) == "Accepted" && w.Server.Deliveries.Count == 3, $"{name}: also when Correspo was closed in between");
        }
        await using var full = new ImapWorld(s, "full", new Traits());
        await full.SyncAsync();
        // The disk fails while the message is on its way, just before the moment that has to be noted.
        full.Server.Break("BODY", Fault.Watch, then: () => ((Notes)typeof(ImapProvider).GetField("journal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(full.Provider)!).Dispose());
        string failed = await SubmitAsync(full, ImapWorld.Draft("t", ["lena@cove.example"], body: new string('y', 200_000)));
        await Task.Delay(100);
        s.Check(failed.StartsWith("Invalid", StringComparison.Ordinal) && full.Server.Deliveries.Count == 0, "a moment that can't be noted isn't passed", failed);
    }

    static async Task PatienceAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "patience", new Traits());
        await w.SyncAsync();
        w.Server.Pause = TimeSpan.FromMilliseconds(900);
        w.Server.Break("RCPT", Fault.Slow);
        using var early = new CancellationTokenSource(250);
        s.Equal("Cancelled", await SubmitAsync(w, ImapWorld.Draft("a", ["lena@cove.example"]), early.Token), "cancelled before the end");
        await s.Until(() => w.Server.Log.Any(l => l.StartsWith('S')), "the server heard of it");
        SubmissionState state;
        do { await Task.Delay(50); state = await StateAsync(w, "a"); } while (state == SubmissionState.Pending);
        await Task.Delay(1200);
        s.Check(state == SubmissionState.NotFound && w.Server.Deliveries.Count == 0, "it certainly didn't go out", state.ToString());

        w.Server.Break("DOT", Fault.Slow);
        using var late = new CancellationTokenSource(400);
        s.Equal("Cancelled", await SubmitAsync(w, ImapWorld.Draft("b", ["lena@cove.example"]), late.Token), "cancelled after the last byte");
        s.Equal(SubmissionState.Pending, await StateAsync(w, "b"), "is on its way");
        await ImapChecks.UntilAsync(async () => await StateAsync(w, "b") == SubmissionState.Accepted, "and the answer is still heard");
        w.Server.Break("DOT", Fault.Slow);
        using var closing = new CancellationTokenSource(400);
        await SubmitAsync(w, ImapWorld.Draft("c", ["lena@cove.example"]), closing.Token);
        await w.RestartAsync();
        s.Check(await StateAsync(w, "c") == SubmissionState.Accepted && w.Server.Deliveries.Count == 2, "closing the app waits a moment for it as well");

        w.Server.Pause = TimeSpan.FromSeconds(2);
        w.Server.Break("RCPT", Fault.Slow);
        using var first = new CancellationTokenSource(200);
        var one = SubmitAsync(w, ImapWorld.Draft("d", ["lena@cove.example"]), first.Token);
        await Task.Delay(50);
        var two = SubmitAsync(w, ImapWorld.Draft("d", ["lena@cove.example"]));
        s.Check(await one == "Cancelled" && await two == "Accepted" && w.Server.Deliveries.Count == 3, "one that gives up doesn't take the other along");
    }

    static async Task CopiesAsync(Suite s)
    {
        await using var gmail = new ImapWorld(s, "late", new Traits { Gmail = true, LateSentCopy = true });
        await gmail.SyncAsync();
        gmail.Server.Break("DOT", Fault.CutAfter);
        await SubmitAsync(gmail, ImapWorld.Draft("t", ["lena@cove.example"]));
        s.Equal(SubmissionState.Pending, await StateAsync(gmail, "t"), "Gmail: a copy that takes its time leaves the question open");
        gmail.Server.Mail.ReleaseSent();
        s.Equal(SubmissionState.Accepted, await StateAsync(gmail, "t"), "Gmail: and answers it when it appears");

        await using var self = new ImapWorld(s, "self", new Traits());
        await self.SyncAsync();
        self.Server.Break("DOT", Fault.CutAfter);
        var note = ImapWorld.Draft("t", ["mira@cove.example"]);
        await SubmitAsync(self, note);
        self.Server.Mail.Deliver("INBOX", self.Server.Deliveries[0].Data, ImapWorld.Day);
        s.Equal(SubmissionState.Accepted, await StateAsync(self, "t"), "a message to oneself that arrives is proof as well");
        await CopiedAsync(s, self, "t", "and its copy for Sent is stored then");

        await using var filing = new ImapWorld(s, "filing", new Traits());
        await filing.SyncAsync();
        var twice = ImapWorld.Draft("t", ["lena@cove.example"]);
        filing.Server.Break("DOT", Fault.Watch, then: () => filing.Server.Mail.Deliver("Sent", twice.Mime, ImapWorld.Day, "\\Seen"));
        await SubmitAsync(filing, twice);
        s.Check(Copies(filing, "t") == 1 && filing.Server.Said("APPEND") == 0, "a server that files sent mail by itself gets no second copy");
        await using var slow = new ImapWorld(s, "filing-late", new Traits(), files: true);
        await slow.SyncAsync(); var once = ImapWorld.Draft("t", ["lena@cove.example"]);
        slow.Server.Break("DOT", Fault.Watch, then: () => _ = Task.Delay(1500).ContinueWith(_ => slow.Server.Mail.Deliver("Sent", once.Mime, ImapWorld.Day, "\\Seen")));
        await SubmitAsync(slow, once); await Task.Delay(1500);
        s.Check(Copies(slow, "t") == 1 && slow.Server.Said("APPEND") == 0, "nor when a service that is known for it files it a moment later", $"{Copies(slow, "t")} copies");

        await using var none = new ImapWorld(s, "nosent", new Traits());
        lock (none.Server.Mail.Gate) none.Server.Mail.Boxes.RemoveAll(b => b.Use == "\\Sent");
        await none.SyncAsync();
        await SubmitAsync(none, ImapWorld.Draft("t", ["lena@cove.example"]));
        await s.Until(() => none.Server.Mail.Find("Sent") is { Slots.Count: 1 }, "without a folder for sent mail one is made");
    }

    static async Task MarksAsync(Suite s)
    {
        foreach (var (name, traits) in Servers.Where(x => x.Name != "bare"))
        {
            await using var w = new ImapWorld(s, "marks", traits);
            w.Post("INBOX", "Question", labels: "\\Inbox"); w.Post("Archive", "News", minute: 1); w.Post("INBOX", "Other", minute: 2, labels: "\\Inbox");
            await w.SyncAsync();
            await SubmitAsync(w, ImapWorld.Draft("r", ["lena@cove.example"], extra: "In-Reply-To: <question@cove.example>\r\nReferences: <older@cove.example> <question@cove.example>\r\n"));
            await s.Until(() => w.Letter("Question").Flags.Contains("\\Answered"), $"{name}: a reply marks the message it answers");
            await SubmitAsync(w, ImapWorld.Draft("f", ["lena@cove.example"], extra: "References: <question@cove.example> <news@cove.example>\r\n"));
            await s.Until(() => w.Letter("News").Flags.Contains("$Forwarded"), $"{name}: a forward marks the message it passes on");
            await w.SyncAsync();
            s.Check(w.Header("Question") is { Replied: true, Forwarded: false, Unread: true } && w.Header("News") is { Forwarded: true, Replied: false } && w.Header("Other") is { Replied: false, Forwarded: false }, $"{name}: and no other one");
        }
    }

    /// <summary>The outgoing server refuses the sign-in although reading works.</summary>
    static async Task LockedAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "locked", new Traits());
        await w.SyncAsync();
        w.Server.Break("AUTH PLAIN", Fault.Refuse, times: 100, answer: "535 5.7.8 not accepted");
        string locked = await SubmitAsync(w, ImapWorld.Draft("t", ["lena@cove.example"]));
        s.Check(locked.StartsWith("SignInRequired: The outgoing mail server", StringComparison.Ordinal) && w.Provider.Connection == Connection.SignInRequired, "the user hears which server refuses", locked);
        await w.SyncAsync();
        s.Equal(Connection.SignInRequired, w.Provider.Connection, "and that isn't forgotten while reading goes on");
        s.Equal(1, w.Server.Said("AUTH PLAIN"), "without trying again and again");
        w.Server.Mend(); w.Server.Password = "new one";
        w.Keys.Now = w.Keys.Now with { Secret = "new one" };
        await w.SyncAsync();
        await s.Until(() => w.Provider.Connection == Connection.Online, "a new sign-in opens it again");
        s.Check(await StateAsync(w, "t") == SubmissionState.NotFound && await SubmitAsync(w, ImapWorld.Draft("t", ["lena@cove.example"])) == "Accepted" && w.Server.Deliveries.Count == 1, "and the message goes out once");
    }
}
