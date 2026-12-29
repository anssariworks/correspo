using System.Text.RegularExpressions;
using System.Windows.Controls;
using Correspo.Controlled;
using Correspo.Shell;
using Correspo.Verify.DraftFakes;
using Correspo.Verify.ImapFakes;
using MimeKit;

namespace Correspo.Verify;

/// <summary>
/// What the owner of Correspo does with drafts in a day, and what they expect to find afterwards. Their words: "drafts are duplicating, saving multiple versions, and staying as drafts even after the mail is
/// sent", and "even opening a draft saves it too". Nothing here asks how Correspo does it. Only what lies in the mailbox, in the list and on the phone counts.
/// Each story is told on several kinds of mailbox, one of which touches every draft again by itself, as a real one may, and once more with Correspo closed and started again in the middle.
/// </summary>
public sealed class DraftStoryChecks : IChecks
{
    public string Area => "Drafts, the owner's day";
    public int Minimum => 600;
    public TimeSpan Limit => TimeSpan.FromMinutes(9);

    static readonly SemaphoreSlim places = new(6);
    static readonly (string What, bool Phone, bool File, Func<Day, Task> Tell)[] stories =
    [
        ("written on twenty times, then sent", false, false, d => WrittenAsync(d, false)), ("written on twenty times with a file, then sent", false, true, d => WrittenAsync(d, true)), ("discarded", false, false, DiscardedAsync),
        ("sent on the phone while words here are unsent", true, false, SentThereAsync), ("finished and sent on the phone", true, false, FinishedThereAsync), ("changed in two places", false, false, TwoPlacesAsync),
        ("only opened", false, false, OnlyOpenedAsync), ("scheduled", false, false, ScheduledAsync), ("sent within seconds", false, false, AtOnceAsync), ("a link and a file put right on the phone", false, false, PutRightAsync),
        ("sent on the phone in the very moment it goes here", false, false, SameMomentAsync)
    ];

    public Task RunAsync(Suite s)
    {
        Task<Far> M(bool restless = false, double slow = 0, bool anew = false, bool late = false) { var far = new GraphFar(restless: restless, slow: slow > 0 ? TimeSpan.FromSeconds(slow) : null, anew: anew); far.Graph.LateFiles = late; return Task.FromResult<Far>(far); }
        Task<Far> I(string name, Traits traits, bool anew = false) => Task.FromResult<Far>(new ImapFar(s, "day-" + name, traits, anew));
        (string Name, bool Ends, Func<(string What, bool Phone, bool File, Func<Day, Task> Tell), bool> Which, Func<Task<Far>> Make)[] mailboxes =
        [
            ("Microsoft 365", false, _ => true, () => M()), ("Microsoft 365, restless", true, _ => true, () => M(true)), ("Microsoft 365, restless and slow", false, _ => true, () => M(true, 4)),
            ("Microsoft 365, files noticed late", false, t => t.File, () => M(true, late: true)), ("Microsoft 365, a new item when the phone sends", false, t => t.Phone, () => M(true, anew: true)),
            ("ordinary server", true, _ => true, () => I("ordinary", new())), ("bare server", false, _ => true, () => I("bare", new() { CondStore = false, Move = false, ESearch = false, ListStatus = false, Idle = false }, true)),
            ("Gmail", false, _ => true, () => I("gmail", new() { Gmail = true })), ("practice", true, _ => true, () => PracticeFar.OpenAsync(s))
        ];
        return Task.WhenAll(from m in mailboxes from t in stories where m.Which(t) && (t.Tell != PutRightAsync || m.Name is "Microsoft 365" or "Microsoft 365, restless") && (t.Tell != SameMomentAsync || m.Name == "Microsoft 365") from ends in m.Ends ? new[] { false, true } : [false] select Task.Run(async () =>
        {
            await places.WaitAsync();
            try { await TellAsync(s, $"{m.Name}{(ends ? ", closed and started again in the middle" : "")}: {t.What}", ends, m.Make, t.Tell); } finally { places.Release(); }
        }));
    }

    static async Task TellAsync(Suite s, string name, bool ends, Func<Task<Far>> make, Func<Day, Task> tell)
    {
        await using var far = await make(); var near = new Near(far, s.Folder("day")); var day = new Day(s, name, far, near, ends);
        try { await near.StartAsync(); await tell(day); }
        catch (Exception ex) { s.Check(false, $"{name}: the story comes to its end", ex.GetType().Name + ": " + ex.Message + " — " + day.Now()); }
        finally { s.Check(far.Lost().Length == 0, $"{name}: nothing was taken out of Sent Items", string.Join(", ", far.Lost())); await near.StopAsync(); }
    }

    // ---- The stories ----

    /// <summary>I write, answer the phone, write on, twenty times. Then I send. How many drafts are left?</summary>
    static async Task WrittenAsync(Day day, bool file)
    {
        const string subject = "Offer for the harbour"; string text = "Sentence 0."; int most = 0; var (far, near) = (day.Far, day.Near);
        var d = await day.BeginsAsync(subject, text);
        for (int i = 1; i <= 20; i++)
        {
            await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(15)); if (i % 3 == 0) await near.RestAsync(); most = Math.Max(most, far.Drafts().Length);
            if (i == 10) await day.MiddleAsync(d.Id);
            text += $" Sentence {i}."; string html = $"<div>{text}</div>"; DraftAttachment? plan = file && i == 5 ? await near.Drafts.AttachBytesAsync("Plan.pdf", "application/pdf", "one two three"u8.ToArray(), false, null, default) : null;
            await near.ChangeAsync(d.Id, x => x with { Html = html, Attachments = plan == null ? x.Attachments : [.. x.Attachments, plan] });
        }
        await day.CalmAsync(); most = Math.Max(most, far.Drafts().Length); string files = file ? "Plan.pdf" : "";
        day.Check(most == 1 && far.Drafts().Length == 1, "written on twenty times with a rest each time, it is one draft", $"up to {most} drafts");
        day.Check(far.Drafts().Any(x => x.Text == text && x.Files == files), "the mailbox has the last words" + (file ? " and the file" : ""));
        day.Check(day.Times(subject) == 1, "the list shows it once");
        day.Check(near.News.Count == 0, "nobody is told of another device, because there was none");
        day.Check(far.Lying(FolderKind.Deleted).Length == 0, "and no older versions of it lie in Deleted Items");

        day.Closes(d.Id); await day.SendAsync(d.Id); await day.CalmAsync();
        day.Check(far.Drafts().Length == 0, "sent, none is left in Drafts");
        day.Check(far.Sent() is [var one] && one.Text == text && one.Files == files, "and exactly one is in Sent, with the last words" + (file ? " and the file" : ""));
        await day.AgainAsync(); await day.CalmAsync(); day.Check(far.Drafts().Length == 0 && near.Listed() == "" && far.Sent().Length == 1, "after a new start none has come back");
    }

    /// <summary>I throw a draft away. It is gone, and stays gone.</summary>
    static async Task DiscardedAsync(Day day)
    {
        const string subject = "Not needed after all"; var (far, near) = (day.Far, day.Near); var d = await day.BeginsAsync(subject, "First words.");
        await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(15)); await near.ChangeAsync(d.Id, x => x with { Html = "<div>First words, and the last ones.</div>" }); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(15));
        day.Closes(d.Id); await near.Drafts.DiscardAsync(d.Id, default); await day.MiddleAsync(null); await day.CalmAsync(); await day.CalmAsync();
        day.Check(far.Drafts().Length == 0 && near.Listed() == "", "discarded, none is left in Drafts and none comes back");
        day.Check(far.Lying(FolderKind.Deleted).Any(x => x.Text == "First words, and the last ones."), "it can be found in Deleted Items, with its last words");
        day.Check(await near.Drafts.RestoreAsync(d.Id, default) != null, "it can be brought back"); await day.CalmAsync(); day.Check(far.Drafts() is [{ Text: "First words, and the last ones." }] && day.Times(subject) == 1, "and then it is one draft again");

        // In the very moment in which its copy is on the way to the mailbox.
        var e = await near.WriteAsync("Second thoughts", "Quick words."); near.Clock.Advance(TimeSpan.FromSeconds(10.5)); await near.Drafts.DiscardAsync(e.Id, default); await day.CalmAsync(); await day.CalmAsync();
        day.Check(far.Drafts().All(x => x.Subject != "Second thoughts") && day.Times("Second thoughts") == 0, "discarded while its copy is on the way, it doesn't stay in the mailbox either");
    }

    /// <summary>I send from the phone what is still open on the PC with a sentence more.</summary>
    static async Task SentThereAsync(Day day)
    {
        const string subject = "Offer to the board", thought = "A thought that only stands here."; var (far, near) = (day.Far, day.Near); var d = await day.BeginsAsync(subject, "First words.");
        await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        await far.SendAsync(subject); var went = far.Sent().Single(); await near.ChangeAsync(d.Id, x => x with { Html = $"<div>First words. {thought}</div>" });
        await day.MiddleAsync(d.Id); await day.CalmAsync();
        day.Check(far.Sent() is [var one] && one == went, "the email the phone sent stays in Sent Items as it went out");
        day.Check(await day.HasAsync(thought), "the words that were only here stay a draft here");
        day.Check(near.News.Count == 1, "the person is told, once", near.News.Count + " times");
        day.Check(day.Times(subject) == 1 && far.Drafts().Length <= 1, "and there is one draft of it, not several");

        // Writing goes on, and in the end it isn't needed.
        await near.ChangeAsync(d.Id, x => x with { Html = $"<div>First words. {thought} And more.</div>" }); await day.CalmAsync();
        day.Check(far.Sent() is [var still] && still == went && near.News.Count == 1 && far.Drafts().Length <= 1 && await day.HasAsync("And more."), "writing on here changes nothing about the sent one, and nobody is told again", near.News.Count + " times");
        day.Closes(d.Id); foreach (var left in await near.Drafts.AllAsync(default)) await near.Drafts.DiscardAsync(left.Id, default); await day.CalmAsync(); await day.CalmAsync();
        day.Check(far.Sent() is [var last] && last == went && far.Drafts().Length == 0, "discarded here afterwards, the sent one is still there and no draft is");
    }

    /// <summary>Begun at the desk, finished and sent on the phone.</summary>
    static async Task FinishedThereAsync(Day day)
    {
        const string subject = "On my way"; var (far, near) = (day.Far, day.Near); var d = await near.WriteAsync(subject, "Begun at the desk."); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        await far.EditAsync(subject, subject, "Finished on the phone."); await far.SendAsync(subject); await day.MiddleAsync(null); await day.CalmAsync(); try { await near.UntilAsync(() => near.Draft(d.Id) == null, "the draft to go"); } catch (TimeoutException) { } await day.CalmAsync();
        day.Check(near.Listed() == "" && far.Drafts().Length == 0 && near.Draft(d.Id) == null, "sent on the phone, it is no draft any more, here or there");
        day.Check(far.Sent() is [{ Text: "Finished on the phone." }], "and it went out once, as it was finished");
    }

    /// <summary>I wrote in it on the PC, and somebody at the same time on the phone.</summary>
    static async Task TwoPlacesAsync(Day day)
    {
        const string subject = "Minutes of Monday", here = "Words from the desk.", there = "Words from the phone."; var (far, near) = (day.Far, day.Near); var d = await day.BeginsAsync(subject, "The common start.");
        await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        await far.EditAsync(subject, subject, there); await near.ChangeAsync(d.Id, x => x with { Html = $"<div>{here}</div>" }); await day.MiddleAsync(d.Id); await day.CalmAsync();
        bool Kept() => far.Drafts() is [{ Text: here }] && far.Lying(FolderKind.Deleted).Count(x => x.Text == there) == 1;
        day.Check(near.Words(d.Id) == here && far.Drafts().Any(x => x.Text == here) && far.Drafts().Concat(far.Lying(FolderKind.Deleted)).Any(x => x.Text == there), "both sets of words survive");
        day.Check(far.Drafts() is [{ Text: here }] && day.Times(subject) == 1, "the version from here stays the draft, and is the only one");
        day.Check(far.Lying(FolderKind.Deleted).Count(x => x.Text == there) == 1, "the other version lies in Deleted Items");
        day.Check(near.News.Count == 1, "the person is told, once", near.News.Count + " times");
        for (int i = 1; i <= 3; i++) { await near.ChangeAsync(d.Id, x => x with { Html = $"<div>{here} And {i} more.</div>" }); await day.CalmAsync(); } await near.ChangeAsync(d.Id, x => x with { Html = $"<div>{here}</div>" }); await day.CalmAsync();
        day.Check(Kept() && near.News.Count == 1 && day.Times(subject) == 1, "writing on, it stays one draft, and nobody is told again", near.News.Count + " times");
    }

    /// <summary>I only look at a draft from my phone.</summary>
    static async Task OnlyOpenedAsync(Day day)
    {
        const string older = "From the train", newer = "From the taxi"; var (far, near) = (day.Far, day.Near);
        await far.BeginAsync(Letter(older, "<html><body><p>Older words.</p></body></html>", far, 8)); await far.BeginAsync(Letter(newer, "<html><body><p>Newer words.</p></body></html>", far, 20));
        await near.RestAsync(); await near.UntilAsync(() => near.Foreign(older) != null && near.Foreign(newer) != null, "the drafts from the phone"); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        // Both clocks show the same time, as they nearly do in life.
        if (far.Clock.GetUtcNow() - near.Clock.GetUtcNow() is { Ticks: > 0, TotalHours: < 5 } behind) near.Clock.Advance(behind); await near.RestAsync();
        var before = day.Rows(); var there = far.Drafts().Single(x => x.Subject == older); int puts = 0, changes = 0; void Count() { puts += near.Line.Count("PutDraftAsync"); changes += near.Line.Count("ApplyAsync"); }
        Draft? seen = null; var header = near.Foreign(older)!; await far.RunAsync(Task.Run(async () => seen = await near.Online.ContinueAsync(header, default))); day.Check(seen is { Subject: older } && near.Formats.PlainText(seen.Html).Contains("Older words."), "opened, it shows its words");
        if (seen != null) day.Opens(seen.Id); await near.RestAsync(); var open = day.Rows(); day.Check(open.SequenceEqual(before), "while it is open it keeps its time and its place in the list", $"{string.Join(" | ", before)} became {string.Join(" | ", open)}");
        Count(); await day.MiddleAsync(null); if (seen != null) day.Closes(seen.Id); await day.CalmAsync(); Count(); var after = day.Rows();
        day.Check(after.SequenceEqual(before), "closed without a word written, it has the time and the place it had", $"{string.Join(" | ", before)} became {string.Join(" | ", after)}");
        day.Check(puts == 0 && changes == 0, "nothing was saved in the mailbox", $"{puts} puts, {changes} changes"); day.Check(far.Drafts().Length == 2 && far.Drafts().Single(x => x.Subject == older) == there, "where it is what it was");
    }

    /// <summary>An email that is to go out tomorrow. The phone must not be able to send it as well, and taken back it is a draft like any other.</summary>
    static async Task ScheduledAsync(Day day)
    {
        const string subject = "Good morning"; var (far, near) = (day.Far, day.Near); var d = await near.WriteAsync(subject, "Words for tomorrow."); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        await near.ChangeAsync(d.Id, x => x with { DeferUntil = far.Clock.GetUtcNow().AddHours(20) }); await far.RunAsync(near.Outbox.QueueAsync(d.Id, TimeSpan.Zero, default)); await day.MiddleAsync(null); await day.CalmAsync();
        day.Check(far.Drafts().All(x => x.Waiting), "while it waits for its time, no draft lies in the mailbox that the phone could send a second time"); day.Check(far.Sent().Length == 0, "and it hasn't gone yet");
        bool back = false; await far.RunAsync(Task.Run(async () => back = await near.Outbox.CancelAsync(d.Id, default))); await day.CalmAsync();
        day.Check(back && far.Drafts() is [{ Text: "Words for tomorrow.", Waiting: false }] && day.Times(subject) == 1 && near.Draft(d.Id) is { State: DraftState.Editing }, "taken back, it is one draft again, here and there");

        await near.ChangeAsync(d.Id, x => x with { DeferUntil = far.Clock.GetUtcNow() + far.Later }); await far.RunAsync(near.Outbox.QueueAsync(d.Id, TimeSpan.Zero, default)); await near.RestAsync();
        await near.UntilAsync(() => far.Drafts().All(x => x.Waiting), "no draft there that the phone could send a second time");
        await far.PassAsync(far.Later); await near.UntilAsync(() => near.Outbox.Pending.Count == 0, "the time it was to go out"); await day.CalmAsync();
        day.Check(far.Sent().Length == 1, "when its time comes, it goes out once", far.Sent().Length + " times"); day.Check(far.Drafts().Length == 0 && near.Listed() == "", "and leaves no draft behind");
    }

    /// <summary>
    /// The phone sends a draft in the very moment in which this PC takes its copy away. A draft keeps its id when it is sent, so whichever of the requests that moment falls on, what was sent has to stay in Sent Items.
    /// </summary>
    static async Task SameMomentAsync(Day day)
    {
        var (far, near) = ((GraphFar)day.Far, day.Near); List<string> wrong = []; int hit = 0;
        foreach (string way in new[] { "discarded", "scheduled" })
            for (int at = 1; at <= 7; at++)
            {
                string subject = $"{way} {at}"; var d = await near.WriteAsync(subject, "Words."); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
                var item = far.Graph.In("drafts").Single(i => i.Subject == subject); int seen = 0; bool went = false;
                far.Graph.Meanwhile = a => { if (a.Path.Contains(item.Lasting) && ++seen == at && item is { Draft: true, Folder: "drafts" }) { went = true; far.SendAsync(subject).GetAwaiter().GetResult(); } };
                if (way == "discarded") await near.Drafts.DiscardAsync(d.Id, default);
                else { await near.ChangeAsync(d.Id, x => x with { DeferUntil = far.Clock.GetUtcNow().AddHours(20) }); await far.RunAsync(near.Outbox.QueueAsync(d.Id, TimeSpan.Zero, default)); }
                await day.CalmAsync(); await day.CalmAsync(); far.Graph.Meanwhile = null; if (went) hit++;
                int sent = far.Sent().Count(x => x.Subject == subject), lying = far.Drafts().Count(x => x.Subject == subject && !x.Waiting), binned = far.Lying(FolderKind.Deleted).Count(x => x.Subject == subject);
                if (sent != (went ? 1 : 0)) wrong.Add($"{subject}: sent {sent} times"); if (went && binned > 0) wrong.Add($"{subject}: {binned} in Deleted Items");
                if (way == "scheduled" && went && near.Draft(d.Id)?.State != DraftState.Failed && near.News.All(n => n.Draft != d.Id)) wrong.Add($"{subject}: nobody is told");
                if (way == "discarded" && !went && (lying > 0 || binned != 1)) wrong.Add($"{subject}: {lying} in Drafts, {binned} in Deleted Items");
                if (near.Draft(d.Id) != null) { await far.RunAsync(Task.Run(() => near.Outbox.CancelAsync(d.Id, default))); await near.Drafts.DiscardAsync(d.Id, default); await day.CalmAsync(); }
            }
        day.Check(wrong.Count == 0, "whichever moment it falls on, what the phone sent stays in Sent Items and somebody hears of it", string.Join(" · ", wrong)); day.Check(hit >= 4, "and the moment did fall on it", hit + " times");
    }

    /// <summary>A short answer, written and sent before anything came to rest.</summary>
    static async Task AtOnceAsync(Day day)
    {
        var (far, near) = (day.Far, day.Near); var d = await near.WriteAsync("Yes", "Yes, please."); near.Clock.Advance(TimeSpan.FromSeconds(10.5)); await day.SendAsync(d.Id); await day.MiddleAsync(null); await day.CalmAsync(); await day.CalmAsync();
        day.Check(far.Drafts().Length == 0 && near.Listed() == "", "sent while its first copy is on the way, no draft is left"); day.Check(far.Sent() is [{ Text: "Yes, please." }], "and it went out once");
        var e = await near.WriteAsync("No", "No."); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(15)); await near.ChangeAsync(e.Id, x => x with { Html = "<div>No, thank you.</div>" }); near.Clock.Advance(TimeSpan.FromSeconds(10.5)); await day.SendAsync(e.Id); await day.CalmAsync(); await day.CalmAsync();
        day.Check(far.Drafts().Length == 0 && near.Listed() == "", "sent while its last words are on the way, no draft is left"); day.Check(far.Sent().Length == 2 && far.Sent().Any(x => x.Text == "No, thank you."), "and it went out once with the last words");
    }

    /// <summary>On the phone I put right what nobody sees at first sight: where a link leads, and the file, which has the same name in its newer version. The PC must not send the old ones.</summary>
    static async Task PutRightAsync(Day day)
    {
        const string subject = "The plan"; byte[] older = [.. "the plan of last week"u8], newer = [.. "the plan of today!!!!"u8]; var (far, near) = ((GraphFar)day.Far, day.Near); static string Html(string at) => $"<div>Here is <a href=\"https://{at}.example/plan\">the plan</a>.</div>";
        var plan = await near.Drafts.AttachBytesAsync("Plan.pdf", "application/pdf", older, false, null, default); var d = await near.WriteAsync(subject, "", x => x with { Html = Html("older"), Attachments = [plan] }); await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(50)); await near.RestAsync();
        GraphMail.Item There(string folder = "drafts") => far.Graph.In(folder).Single(i => i.Subject == subject);
        far.Graph.Rewrite(There(), subject, $"<html><body>{Html("newer")}</body></html>"); far.Graph.Swap(There(), "Plan.pdf", newer); await day.CalmAsync(); await day.MiddleAsync(null); await day.CalmAsync(); var mine = near.Draft(d.Id)!;
        day.Check(mine.Html.Contains("https://newer.example/plan"), "a link that was put right on the phone leads there here too"); day.Check(mine.Attachments is [var one] && (await near.Drafts.ReadAsync(one, default)).SequenceEqual(newer), "a newer file of the same name from the phone is here too");
        await near.ChangeAsync(d.Id, x => x with { Html = x.Html + "<div>Kind regards</div>" }); await day.CalmAsync(); await day.SendAsync(d.Id); await day.CalmAsync(); var sent = There("sentitems");
        day.Check(far.Graph.Bytes(sent, "Plan.pdf").SequenceEqual(newer), "sent from here, the newer file goes out"); day.Check(MimeMessage.Load(new MemoryStream(sent.Mime)).HtmlBody!.Contains("https://newer.example/plan"), "and the link that was put right");
    }

    static MimeMessage Letter(string subject, string html, Far far, int minute)
    {
        var m = new MimeMessage { Subject = subject, MessageId = Guid.NewGuid().ToString("N") + "@phone.example", Date = new(2026, 3, 18, 8, minute, 0, TimeSpan.Zero), Body = new TextPart("html") { Text = html } };
        m.From.Add(new MailboxAddress(far.Account.Address.Name, far.Account.Address.Address)); m.To.Add(new MailboxAddress(far.Friend.Name, far.Friend.Address)); return m;
    }

    /// <summary>One story while it is told.</summary>
    sealed class Day(Suite s, string name, Far far, Near near, bool ends)
    {
        public Far Far => far;
        public Near Near => near;
        public void Check(bool ok, string id, string? detail = null) => s.Check(ok, $"{name}: {id}", ok ? null : (detail == null ? "" : detail + " — ") + Now());
        /// <summary>Everything there is to see at this moment.</summary>
        public string Now()
        {
            static string All(Seen[] list) => $"{list.Length}{(list.Length > 0 ? " (" + string.Join(" / ", list.Take(6).Select(x => $"{x.Subject}: {(x.Text.Length > 60 ? "…" + x.Text[^60..] : x.Text)}{(x.Files.Length > 0 ? " + " + x.Files : "")}{(x.Waiting ? ", waiting" : "")}")) + ")" : "")}";
            return $"in Drafts {All(far.Drafts())}, in Sent {All(far.Sent())}, in Deleted Items {All(far.Lying(FolderKind.Deleted))}, listed «{near.Listed()}», told {near.News.Count}, asked last {near.Asked()}";
        }
        /// <summary>A new draft in a window, with the first words in it. One that was only opened isn't put into the mailbox, and rightly so.</summary>
        public async Task<Draft> BeginsAsync(string subject, string words)
        {
            var d = await near.WriteAsync(subject, ""); Opens(d.Id); return await near.ChangeAsync(d.Id, x => x with { Html = $"<div>{words}</div>" });
        }
        /// <summary>Somebody has it open in a window, or closes that.</summary>
        public void Opens(Guid id) { lock (near.Open) near.Open.Add(id); }
        public void Closes(Guid id) { lock (near.Open) near.Open.Remove(id); near.Online.Closed(id); }
        /// <summary>A quarter of an hour in which nobody writes.</summary>
        public async Task CalmAsync()
        {
            await PassAsync();
            // Practice and the ordinary servers run on real time, so what they have to say arrives a moment after this story has jumped ahead.
            if (far is GraphFar) return; await Task.Delay(500); await near.RestAsync();
        }
        async Task PassAsync() { await near.RestAsync(); await far.PassAsync(TimeSpan.FromSeconds(90)); await near.RestAsync(); near.Clock.Advance(TimeSpan.FromMinutes(6)); await far.PassAsync(TimeSpan.FromMinutes(10)); await near.RestAsync(); }
        /// <summary>Correspo is closed as a person closes it, and started again. What was open is opened again.</summary>
        public async Task AgainAsync(Guid? open = null)
        {
            Guid[] all; lock (near.Open) { all = [.. near.Open]; near.Open.Clear(); } foreach (var id in all) near.Online.Closed(id);
            await far.RunAsync(near.Online.FlushAsync(TimeSpan.FromSeconds(10))); await near.StopAsync(); await near.StartAsync(); if (open is { } again) Opens(again);
        }
        public Task MiddleAsync(Guid? open) => ends ? AgainAsync(open) : Task.CompletedTask;
        public async Task SendAsync(Guid id) { await far.RunAsync(near.Outbox.QueueAsync(id, TimeSpan.Zero, default)); await near.UntilAsync(() => near.Outbox.Pending.Count == 0, "the email to go out"); }
        /// <summary>What the list of drafts shows, from the top.</summary>
        (string Subject, DateTimeOffset At)[] Listed() => [.. near.Box.ListAsync(new ListScope(ScopeKind.Drafts, near.Account), BoxFilter.All, default).GetAwaiter().GetResult().Rows.Select(r => (r.Header.Subject, r.Header.Date))];
        public string[] Rows() => [.. Listed().Select(r => $"{r.Subject} {r.At.UtcDateTime:HH:mm}")];
        public int Times(string subject) => Listed().Count(r => r.Subject == subject);
        /// <summary>Whether a draft on this PC that can be written on has these words.</summary>
        public async Task<bool> HasAsync(string words) => (await near.Drafts.AllAsync(default)).Any(x => x.State == DraftState.Editing && Regex.Replace(near.Formats.PlainText(x.Html), @"\s+", " ").Contains(words));
    }
}

/// <summary>The part of the owner's day that only shows in the window: being asked before the same email goes out twice, and a list that doesn't move because somebody looked.</summary>
sealed class DraftStoryWindow : IChecks
{
    public string Area => "Drafts, the owner's day, in the window";
    public int Minimum => 10;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "owners-day", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); var main = w.Main; var work = w.Desk.Work; (work.Online.Quiet, work.Online.Soon) = (TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(100)); work.Online.Wanted = () => true;
        string me = work.Primary!.Id; await using var phone = w.Service.Connect(me); var folder = (IDraftFolder)phone; List<string> asked = [];
        StoredItem[] There(string subject, FolderKind kind = FolderKind.Drafts) => [.. w.Service.Inspect(me).Where(i => i.Folder.Kind == kind && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == subject)];
        // The phone sends what lies in the mailbox at this moment.
        async Task PhoneSendsAsync(string subject)
        {
            var one = There(subject).Single(); var m = MimeMessage.Load(new MemoryStream(one.Mime)); MailAddress[] to = [.. m.To.Mailboxes.Select(p => new MailAddress(p.Name ?? "", p.Address))]; m.Bcc.Clear();
            var said = await phone.SubmitAsync(new(me, Guid.NewGuid().ToString("N"), new("", me), to, [], [], GraphMail.World.Bytes(m), m.MessageId ?? ""), default); if (said.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The phone couldn't send: " + said.Message);
            await phone.ApplyAsync(new MailChange.Purge([one.Key]), default);
        }
        async Task<string> PressSendAsync(ComposeView v)
        {
            asked.Clear(); Dialog.Answer = (title, options) => { asked.Add($"{title} [{string.Join(" / ", options)}]"); return Array.FindIndex(options, o => o == "Cancel" || o.StartsWith("Don't", StringComparison.Ordinal)); };
            try { World.Click(v.SendButton); await World.SettleAsync(3000); return string.Join("; ", asked) + (main.Drafts.Any(d => d.Id == v.Id) ? " " + Writing.Words(v.Bars) : ""); } finally { Dialog.Answer = null; }
        }

        try
        {
            foreach (var (subject, heard) in new[] { ("Sent from the taxi", true), ("Sent a second ago", false) })
            {
                var v = await main.WriteAsync(subject); await World.UntilAsync(() => There(subject).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(800);
                await PhoneSendsAsync(subject); if (heard) { await work.Mailbox.SyncAsync(default); await World.SettleAsync(900); }
                string when = heard ? "sent on the phone a while ago and still open here" : "sent on the phone a moment ago, before Correspo could hear of it"; string said = await PressSendAsync(v); int got = w.Received(Mail.Dana, subject).Count;
                s.Check(got == 1, $"{when}: Send pressed here doesn't send it a second time before the person has answered", $"Dana got it {got} times");
                s.Check(said.Trim().Length > 0, $"{when}: the person is asked first", $"asked «{said}»"); s.Check(There(subject, FolderKind.Sent).Length == 1, $"{when}: Sent Items has it once", There(subject, FolderKind.Sent).Length + " times");
                foreach (var d in main.Drafts.ToList()) await w.Desk.DiscardAsync(d.Id); await World.SettleAsync(500);
            }

            // Only looked at, by choosing it in the list and closing it again.
            foreach (string subject in new[] { "Older from the phone", "Newer from the phone" })
            {
                var m = new MimeMessage { Subject = subject, MessageId = Guid.NewGuid().ToString("N") + "@phone.example", Date = w.Clock.GetUtcNow() - TimeSpan.FromMinutes(subject[0] == 'O' ? 90 : 30), Body = new TextPart("html") { Text = $"<p>Words of {subject}</p>" } };
                m.From.Add(new MailboxAddress("Me", me)); m.To.Add(new MailboxAddress("Dana", Mail.Dana)); await folder.PutDraftAsync(new(me, Guid.NewGuid().ToString("N"), new("Me", me), [], [], [], GraphMail.World.Bytes(m), ""), null, default);
            }
            await work.Mailbox.SyncAsync(default); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.EndsWith("from the phone")) == 2, "the drafts from the phone"); await World.SettleAsync(400);
            string[] Rows() => [.. main.Rows.Where(r => r.Header.Subject.EndsWith("from the phone")).Select(r => $"{r.Header.Subject} {r.Header.Date.UtcDateTime:HH:mm:ss}")]; var before = Rows();
            main.List.UnselectAll(); main.List.SelectedItem = main.Row(h => h.Subject == "Older from the phone", "the older draft"); var look = await main.ComposerAsync(); await World.SettleAsync(700); var open = Rows();
            s.Check(look.SubjectBox.Text == "Older from the phone", "chosen in the list, the draft from the phone opens"); s.Check(open.SequenceEqual(before), "a draft that is only opened keeps its time and its place in the list", $"{string.Join(" | ", before)} became {string.Join(" | ", open)}");
            foreach (var d in main.Drafts.ToList()) await main.CloseDraftAsync(d); await World.SettleAsync(1200); await work.Mailbox.SyncAsync(default); await World.SettleAsync(400); var after = Rows();
            s.Check(after.SequenceEqual(before), "and closed again, it is where it was", $"{string.Join(" | ", before)} became {string.Join(" | ", after)}");
        }
        catch (Exception ex) { s.Check(false, "the day in the window comes to its end", ex.ToString()); }
        s.Equal(0, World.Unhandled.Count, "no unhandled errors in the owner's day");
    }
}
