using Correspo.Outgoing;
using Correspo.Verify.DraftFakes;
using Correspo.Verify.ImapFakes;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Drafts that lie on this PC and in the mailbox. The same stories are played on every kind of mailbox, each a stand-in.</summary>
public sealed class OnlineDraftChecks : IChecks
{
    public string Area => "Drafts in the mailbox";
    public int Minimum => 300;

    public Task RunAsync(Suite s) => Task.WhenAll(
        StoriesAsync(s, "practice", () => PracticeFar.OpenAsync(s)), StoriesAsync(s, "Microsoft 365", () => Task.FromResult<Far>(new GraphFar())),
        StoriesAsync(s, "ordinary server", () => Task.FromResult<Far>(new ImapFar(s, "ordinary", new Traits()))), StoriesAsync(s, "bare server", () => Task.FromResult<Far>(new ImapFar(s, "bare", new Traits { CondStore = false, Move = false, ESearch = false, ListStatus = false, Idle = false }))),
        StoriesAsync(s, "Gmail", () => Task.FromResult<Far>(new ImapFar(s, "gmail", new Traits { Gmail = true }))), SlowAsync(s), PlainServerAsync(s), SignedAsync(s), HeavyAsync(s));

    /// <summary>Each story has a mailbox and a PC of its own, so several can be told at once.</summary>
    static readonly SemaphoreSlim places = new(10);
    static Task StoriesAsync(Suite s, string name, Func<Task<Far>> make)
    {
        return Task.WhenAll(stories.Select(async t => { await places.WaitAsync(); try { await Task.Run(() => TellAsync(t.What, t.Story)); } finally { places.Release(); } }));
        async Task TellAsync(string what, Func<Suite, string, Far, Near, Task> story)
        {
            await using var far = await make(); var near = new Near(far, s.Folder("near"));
            try { await near.StartAsync(); await story(s, name, far, near); }
            catch (Exception ex) when (ex is TimeoutException or MailException or InvalidOperationException) { s.Check(false, $"{name}: the story of {what} came to its end", $"{ex.Message} — there: {string.Join(" / ", far.Drafts().Select(d => d.ToString()))} — here: {near.Listed()} — asked last: {near.Asked()}"); }
            finally { await near.StopAsync(); }
        }
    }
    static readonly (string What, Func<Suite, string, Far, Near, Task> Story)[] stories = [("life", LifeAsync), ("elsewhere", ElsewhereAsync), ("both", BothAsync), ("parting", PartingAsync), ("sending", SendingAsync), ("adopting", AdoptingAsync), ("trouble", TroubleAsync), ("switch", SwitchAsync), ("enclosed", EnclosedAsync)];

    static MimeMessage Letter(string subject, string html, MailAddress from, MailAddress to, string? bcc = null, string? file = null)
    {
        var m = new MimeMessage { Subject = subject, MessageId = Guid.NewGuid().ToString("N") + "@phone.example", Date = new(2026, 3, 18, 8, 0, 0, TimeSpan.Zero) };
        m.From.Add(new MailboxAddress(from.Name, from.Address)); m.To.Add(new MailboxAddress(to.Name, to.Address)); if (bcc != null) m.Bcc.Add(new MailboxAddress("Quiet", bcc));
        var body = new BodyBuilder { HtmlBody = html }; if (file != null) body.Attachments.Add(file, "three words here"u8.ToArray()); m.Body = body.ToMessageBody(); return m;
    }

    /// <summary>Written here, changed here.</summary>
    static async Task LifeAsync(Suite s, string name, Far far, Near near)
    {
        await near.RestAsync();
        var file = await near.Drafts.AttachBytesAsync("Plan.pdf", "application/pdf", "one two"u8.ToArray(), false, null, default);
        var d = await near.WriteAsync("Harbour", "The first words", d => d with { Bcc = [new("Quiet", "quiet@north.example")], Attachments = [file] });
        near.Clock.Advance(TimeSpan.FromSeconds(8)); await Task.Delay(60);
        s.Equal(0, far.Drafts().Length, $"{name}: a draft isn't taken to the mailbox while it is being written");
        await near.UntilAsync(() => far.Drafts().Length == 1 && !near.Online.Busy, "the first copy"); var there = far.Drafts()[0];
        s.Check(there is { Subject: "Harbour", Text: "The first words", Bcc: "quiet@north.example", Files: "Plan.pdf", Unread: false }, $"{name}: a rested draft lies in the mailbox with its words, its file and its hidden recipient", there.ToString());
        await near.RestAsync();
        s.Equal("Harbour", near.Listed(), $"{name}: the list shows it once, as the draft of this PC");
        int puts = near.Line.Count("PutDraftAsync"), asked = near.Line.Count("DraftAsync"); await near.RestAsync(); await near.RestAsync();
        s.Check(near.Line.Count("PutDraftAsync") == puts && near.Line.Count("DraftAsync") == asked && puts == 1, $"{name}: a draft that rests asks nothing of the mailbox", $"{near.Line.Count("PutDraftAsync")} puts, {near.Line.Count("DraftAsync")} looks after {asked}");

        await near.ChangeAsync(d.Id, d => d with { Html = "<div>Other words ضيف</div>", Subject = "Harbour two" });
        await near.UntilAsync(() => far.Drafts() is [{ Subject: "Harbour two", Text: "Other words ضيف" }], "the changed words"); await near.RestAsync();
        there = far.Drafts().Single();
        s.Check(there is { Files: "Plan.pdf", Bcc: "quiet@north.example" } && near.Listed() == "Harbour two", $"{name}: changed words take the place of the old ones, and the file stays", there + " · " + near.Listed());

        var second = await near.Drafts.AttachBytesAsync("Section.txt", "text/plain", "three"u8.ToArray(), false, null, default);
        await near.ChangeAsync(d.Id, d => d with { Attachments = [.. d.Attachments, second] });
        await near.UntilAsync(() => far.Drafts() is [{ Files: "Plan.pdf,Section.txt" }], "the second file"); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Harbour two", $"{name}: a new file comes with it, and there is still one draft", $"{far.Drafts().Length} there, {near.Listed()}");
        await near.ChangeAsync(d.Id, d => d with { Attachments = [] });
        await near.UntilAsync(() => far.Drafts() is [{ Files: "" }], "no file"); await near.UntilAsync(() => near.Settled(d.Id), "the end of it"); await near.RestAsync(); s.Check(true, $"{name}: a file that is taken out leaves the mailbox too");
        s.Check(near.Draft(d.Id) is { State: DraftState.Editing } && near.News.Count == 0 && far.In(FolderKind.Deleted) == 0, $"{name}: none of this is told or leaves anything behind", $"{near.News.Count} news, {far.In(FolderKind.Deleted)} in Deleted Items");

        // Closed and opened again, everything is as it was.
        await near.StopAsync(); await near.StartAsync(); await near.RestAsync(); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Harbour two" && near.Line.Count("PutDraftAsync") == 0, $"{name}: after a new start nothing is put there again", $"{far.Drafts().Length} there, {near.Listed()}, {near.Line.Count("PutDraftAsync")} puts");
        await near.ChangeAsync(d.Id, d => d with { Subject = "Harbour three" }); near.Online.Closed(d.Id); await far.RunAsync(near.Online.FlushAsync(TimeSpan.FromSeconds(10)));
        s.Check(far.Drafts() is [{ Subject: "Harbour three" }], $"{name}: closing Correspo takes the last words there at once", string.Join(" / ", far.Drafts().Select(x => x.Subject)));
    }

    /// <summary>Changed on another device.</summary>
    static async Task ElsewhereAsync(Suite s, string name, Far far, Near near)
    {
        var file = await near.Drafts.AttachBytesAsync("Plan.pdf", "application/pdf", "one two"u8.ToArray(), false, null, default);
        var d = await near.WriteAsync("Minutes", "Written here", d => d with { Bcc = [new("Quiet", "quiet@north.example")], Attachments = [file], ReadReceipt = true });
        await near.UntilAsync(() => far.Drafts().Length == 1, "the copy"); await near.RestAsync();
        await far.EditAsync("Minutes", "Minutes, finished", "Written on the phone"); await near.RestAsync();
        await near.UntilAsync(() => near.Words(d.Id) == "Written on the phone", "the words from the phone"); var here = near.Draft(d.Id)!;
        s.Check(here.Subject == "Minutes, finished" && here.Bcc is [{ Address: "quiet@north.example" }] && here.To is [{ } to] && to.Address == far.Friend.Address && here.Attachments is [{ Name: "Plan.pdf", Size: 7 }] && here.ReadReceipt, $"{name}: what another device wrote is taken over, with people and files", $"{here.Subject}, bcc {here.Bcc.Count}, files {string.Join(',', here.Attachments.Select(a => a.Name + a.Size))}");
        await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Minutes, finished" && near.News.Count == 0, $"{name}: and it is still one draft in both places", $"{far.Drafts().Length} there, {near.Listed()}");
        s.Equal("Written on the phone", far.Drafts()[0].Text, $"{name}: nothing is written back when only the other side changed");

        lock (near.Open) near.Open.Add(d.Id);
        await far.EditAsync("Minutes, finished", "Minutes, last", "Written on the phone again"); await near.RestAsync(); await near.RestAsync();
        s.Equal("Written on the phone", near.Words(d.Id), $"{name}: a draft doesn't change under the hands of whoever has it open");
        lock (near.Open) near.Open.Remove(d.Id); near.Online.Closed(d.Id);
        await near.UntilAsync(() => near.Words(d.Id) == "Written on the phone again", "the words after closing"); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Minutes, last", $"{name}: once it is closed the other words are taken over", $"{far.Drafts().Length} there, {near.Listed()}");
        // Going on here after that.
        await near.ChangeAsync(d.Id, d => d with { Html = "<div>And here once more</div>" });
        await near.UntilAsync(() => far.Drafts() is [{ Text: "And here once more" }], "the words from here"); await near.RestAsync();
        s.Check(far.Drafts() is [{ Files: "Plan.pdf", Bcc: "quiet@north.example" }] && near.Listed() == "Minutes, last", $"{name}: and writing goes on here", $"{far.Drafts().Length} there, {near.Listed()}");
    }

    /// <summary>Changed in both places before either heard of the other.</summary>
    static async Task BothAsync(Suite s, string name, Far far, Near near)
    {
        var d = await near.WriteAsync("Offer", "The common start"); await near.UntilAsync(() => far.Drafts().Length == 1, "the copy"); await near.RestAsync();
        lock (near.Open) near.Open.Add(d.Id);
        await far.EditAsync("Offer", "Offer there", "Words from there"); await near.ChangeAsync(d.Id, d => d with { Subject = "Offer here", Html = "<div>Words from here</div>" });
        int binned = far.In(FolderKind.Deleted); await near.UntilAsync(() => far.Drafts() is [{ Text: "Words from here" }] && far.In(FolderKind.Deleted) == binned + 1, "one draft and the other version in Deleted Items"); await near.RestAsync(); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && far.In(FolderKind.Deleted) == binned + 1, $"{name}: changed in both places, the version from here is the draft and the other one is in Deleted Items", $"{string.Join(" / ", far.Drafts().Select(x => x.Text))}, {far.In(FolderKind.Deleted) - binned} more there");
        s.Equal("Offer here", near.Listed(), $"{name}: and the list shows one");
        s.Check(near.News is [{ Turn: DraftTurn.Both } told] && told.Draft == d.Id, $"{name}: the writer is told once", near.News.Count + " times"); s.Equal("Words from here", near.Words(d.Id), $"{name}: the one that was open keeps its words");
        await near.ChangeAsync(d.Id, d => d with { Html = "<div>Later words from here</div>" }); await near.UntilAsync(() => far.Drafts().Any(x => x.Text == "Later words from here"), "the later words"); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && far.In(FolderKind.Deleted) == binned + 1 && near.News.Count == 1, $"{name}: from then on it is an ordinary draft again", string.Join(" / ", far.Drafts().Select(x => x.Text)));
    }

    /// <summary>Thrown away, here and there.</summary>
    static async Task PartingAsync(Suite s, string name, Far far, Near near)
    {
        var d = await near.WriteAsync("Note", "Not needed"); await near.UntilAsync(() => far.Drafts().Length == 1, "the copy"); await near.RestAsync();
        await near.Drafts.DiscardAsync(d.Id, default); near.Clock.Advance(TimeSpan.FromSeconds(6)); await Task.Delay(40);
        s.Equal(1, far.Drafts().Length, $"{name}: a discarded draft stays there while it can still be undone");
        await near.Drafts.RestoreAsync(d.Id, default); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Note" && far.In(FolderKind.Deleted) == 0, $"{name}: undone, nothing has happened", $"{far.Drafts().Length} there, {near.Listed()}, {far.In(FolderKind.Deleted)} deleted");
        await near.Drafts.DiscardAsync(d.Id, default); await near.UntilAsync(() => far.Drafts().Length == 0, "the copy to go"); await near.RestAsync();
        s.Check(near.Listed() == "" && far.In(FolderKind.Deleted) == 1, $"{name}: a discarded draft goes to Deleted Items, as in Outlook", $"{near.Listed()}, {far.In(FolderKind.Deleted)} deleted");
        s.Check(await near.Drafts.RestoreAsync(d.Id, default) != null, $"{name}: it can be brought back even then"); await near.UntilAsync(() => far.Drafts().Length == 1, "the copy after bringing it back"); await near.RestAsync();
        s.Equal("Note", near.Listed(), $"{name}: and it is one draft again");

        await far.DropAsync("Note", false); await near.RestAsync(); await near.UntilAsync(() => near.Draft(d.Id) == null, "the draft to follow"); await near.RestAsync();
        s.Check(near.Listed() == "" && near.News.Count == 0 && far.Drafts().Length == 0, $"{name}: one that another device moved to Deleted Items leaves the drafts here", $"{near.Listed()}, {near.News.Count} news");

        var e = await near.WriteAsync("Second", "Kept words"); await near.UntilAsync(() => far.Drafts().Length == 1, "the second copy"); await near.RestAsync();
        await far.DropAsync("Second", true); await near.RestAsync(); await near.UntilAsync(() => near.News.Count == 1, "word of it"); await near.RestAsync();
        s.Check(near.Draft(e.Id) == null && near.News[0] is { Turn: DraftTurn.Vanished, Subject: "Second" } && far.Drafts().Length == 0, $"{name}: one that vanished for good is told, because the last copy is here", near.News[0].ToString());
        s.Check(await near.Drafts.RestoreAsync(e.Id, default) != null, $"{name}: and it can be kept"); await near.UntilAsync(() => far.Drafts() is [{ Text: "Kept words" }], "the kept draft"); await near.RestAsync();
        s.Equal("Second", near.Listed(), $"{name}: kept, it lies in both places again");

        // Thrown away there while Correspo was closed.
        await near.StopAsync(); await far.DropAsync("Second", false); await near.StartAsync(); await near.RestAsync(); await near.UntilAsync(() => near.Draft(e.Id) == null, "what happened in the meantime");
        s.Equal("", near.Listed(), $"{name}: what happened while Correspo was closed is noticed after the start");

        var f = await near.WriteAsync("Third", "Discarded here, changed there"); await near.UntilAsync(() => far.Drafts().Length == 1, "the third copy"); await near.RestAsync();
        int lying = far.In(FolderKind.Deleted), told = near.News.Count; await far.EditAsync("Third", "Third", "New words there"); await near.Drafts.DiscardAsync(f.Id, default); await near.RestAsync(); await near.RestAsync();
        s.Check(far.Drafts().Length == 0 && near.Listed() == "" && far.In(FolderKind.Deleted) == lying + 1 && near.News.Skip(told).ToArray() is [{ Turn: DraftTurn.Parted }], $"{name}: discarded here, words from elsewhere lie in Deleted Items, and that is said", $"{far.Drafts().Length} there, {near.Listed()}, {far.In(FolderKind.Deleted) - lying} more in Deleted Items, {near.News.Count - told} news");
    }

    static async Task SendingAsync(Suite s, string name, Far far, Near near)
    {
        var d = await near.WriteAsync("Ready", "Off it goes"); await near.UntilAsync(() => far.Drafts().Length == 1, "the copy"); await near.RestAsync(); int before = far.In(FolderKind.Sent);
        await far.RunAsync(near.Outbox.QueueAsync(d.Id, TimeSpan.Zero, default)); await near.UntilAsync(() => near.Outbox.Pending.Count == 0 && far.In(FolderKind.Sent) == before + 1 && far.Drafts().Length == 0, "one sent and none left"); await near.RestAsync();
        s.Check(far.In(FolderKind.Deleted) == 0 && near.Listed() == "" && near.News.Count == 0, $"{name}: once it is sent its copy is gone without a trace", $"{far.In(FolderKind.Deleted)} deleted, {near.Listed()}, {near.News.Count} news");

        // Changed in the last moment, so the copy still has the older words.
        var e = await near.WriteAsync("Quick", "First"); await near.UntilAsync(() => far.Drafts().Length == 1, "the second copy"); await near.ChangeAsync(e.Id, d => d with { Html = "<div>Last</div>" });
        await far.RunAsync(near.Outbox.QueueAsync(e.Id, TimeSpan.Zero, default)); await near.UntilAsync(() => near.Outbox.Pending.Count == 0 && far.In(FolderKind.Sent) == before + 2 && far.Drafts().Length == 0, "the second sent"); await near.RestAsync();
        s.Equal(0, far.Drafts().Length, $"{name}: sent before the last words reached the mailbox, it leaves nothing there either");

        // Taken back within the hold, it is a draft in both places as before.
        var f = await near.WriteAsync("Wait", "Not yet"); await near.UntilAsync(() => far.Drafts().Length == 1, "the third copy"); await far.RunAsync(near.Outbox.QueueAsync(f.Id, TimeSpan.FromHours(3), default)); await near.RestAsync();
        s.Equal(1, far.Drafts().Length, $"{name}: a message that waits to be sent keeps its copy"); await far.RunAsync(near.Outbox.CancelAsync(f.Id, default)); await near.RestAsync();
        s.Check(far.Drafts().Length == 1 && near.Listed() == "Wait" && near.Draft(f.Id) is { State: DraftState.Editing }, $"{name}: taken back it is one draft again", $"{far.Drafts().Length} there, {near.Listed()}");
    }

    /// <summary>Begun on another device, finished here.</summary>
    static async Task AdoptingAsync(Suite s, string name, Far far, Near near)
    {
        await far.BeginAsync(Letter("From the phone", "<html><body><p>Guten Tag, مرحبا</p><p>second line</p></body></html>", far.Account.Address, far.Friend, "quiet@north.example", "Photo.txt"));
        await near.RestAsync(); await near.UntilAsync(() => near.Foreign("From the phone") != null, "the foreign draft"); var before = far.Drafts().Single();
        s.Equal("*From the phone", near.Listed(), $"{name}: a draft from another device is in the list");
        near.Clock.Advance(TimeSpan.FromMinutes(5)); await near.RestAsync(); s.Check((await near.Drafts.AllAsync(default)).Count == 0, $"{name}: it stays where it is until somebody writes on it");
        var header = near.Foreign("From the phone")!; Draft? first = null, again = null;
        await far.RunAsync(Task.WhenAll(Task.Run(async () => first = await near.Online.ContinueAsync(header, default)), Task.Run(async () => again = await near.Online.ContinueAsync(header, default))));
        s.Check(first != null && first.Id == again!.Id && (await near.Drafts.AllAsync(default)).Count == 1, $"{name}: opened twice at once, it is still one draft here");
        s.Check(first is { Subject: "From the phone", Bcc: [{ Address: "quiet@north.example" }], Attachments: [{ Name: "Photo.txt", Size: 16 }] } && first.To is [{ } to] && to.Address == far.Friend.Address && near.Words(first.Id) == "Guten Tag, مرحبا second line", $"{name}: with its people, its file and its words", $"{first?.Bcc.Count} bcc, {string.Join(',', first?.Attachments.Select(a => a.Name + " " + a.Size) ?? [])}, {near.Words(first!.Id)}");
        s.Check(await near.Online.LinkedAsync(first.Id), $"{name}: this PC knows that it was begun elsewhere, so only looking at it never throws it away"); near.Online.Closed(first.Id); await near.RestAsync(); await near.RestAsync();
        s.Check(near.Listed() == "From the phone" && far.Drafts() is [var now] && now == before && near.Line.Count("PutDraftAsync") == 0, $"{name}: only looked at, it hasn't changed there", $"{near.Listed()}, {near.Line.Count("PutDraftAsync")} puts, {string.Join(" / ", far.Drafts().Select(x => x.ToString()))}");
        await near.ChangeAsync(first.Id, d => d with { Html = "<div>Finished here</div>" }); await near.UntilAsync(() => far.Drafts() is [{ Text: "Finished here" }], "the words from here"); await near.RestAsync();
        s.Check(far.Drafts() is [{ Bcc: "quiet@north.example", Files: "Photo.txt" }] && near.Listed() == "From the phone", $"{name}: finished here, it is the same single draft there", $"{far.Drafts().Length} there, {near.Listed()}");
        await near.StopAsync(); await near.StartAsync(); await near.RestAsync(); s.Equal("From the phone", near.Listed(), $"{name}: and stays one after a new start");
        // Gone before it could be opened.
        await far.BeginAsync(Letter("Short-lived", "<p>x</p>", far.Account.Address, far.Friend)); await near.RestAsync(); await near.UntilAsync(() => near.Foreign("Short-lived") != null, "the short-lived draft"); var gone = near.Foreign("Short-lived")!; await far.DropAsync("Short-lived", true);
        MailError? error = null; await far.RunAsync(Task.Run(async () => { try { await near.Online.ContinueAsync(gone, default); } catch (MailException ex) { error = ex.Error; } })); s.Equal((MailError?)MailError.NotFound, error, $"{name}: one that is gone says so and makes no draft");
    }

    /// <summary>Broken lines, refusals and a crash at the worst moment.</summary>
    static async Task TroubleAsync(Suite s, string name, Far far, Near near)
    {
        near.Line.State = Connection.Offline; var d = await near.WriteAsync("Offline", "Written on the train"); await near.RestAsync();
        s.Check(far.Drafts().Length == 0 && near.Line.Count("PutDraftAsync") == 0 && near.Online.Refusal(d.Id) == null, $"{name}: without a connection it waits and nothing is tried"); near.Line.State = null;
        await near.UntilAsync(() => far.Drafts().Length == 1, "the copy after the line came back"); await near.RestAsync(); s.Equal("Offline", near.Listed(), $"{name}: afterwards it goes there by itself");

        // The draft arrived, and the answer didn't.
        int broken = 0; near.Line.After = what => { if (what == "PutDraftAsync" && broken++ == 0) throw new MailException(MailError.Timeout, "The line broke."); };
        var e = await near.WriteAsync("Twice?", "Only once"); await near.UntilAsync(() => near.Settled(e.Id), "the second look"); await near.RestAsync();
        s.Check(broken == 1 && far.Drafts().Count(x => x.Subject == "Twice?") == 1 && near.Listed() == "Offline | Twice?", $"{name}: an answer that got lost doesn't make two drafts", $"{far.Drafts().Length} there, {near.Listed()}");
        broken = 0; await near.ChangeAsync(e.Id, d => d with { Html = "<div>New words</div>" }); await near.UntilAsync(() => broken >= 1 && !near.Online.Busy, "the broken change"); near.Clock.Advance(TimeSpan.FromMinutes(2)); await near.RestAsync(); await near.RestAsync();
        s.Check(far.Drafts().Count(x => x.Subject == "Twice?") == 1 && far.Drafts().Single(x => x.Subject == "Twice?").Text == "New words" && near.News.Count == 0 && near.Listed() == "Offline | Twice?", $"{name}: nor does one that got lost on a change", $"{string.Join(" / ", far.Drafts().Select(x => x.Id + " " + x.Text))}, {near.Listed()}, {near.News.Count} news, {near.Asked()}");

        // The new version arrived and the old one couldn't be taken away. Before the line was back, somebody wrote in the old one.
        near.Line.After = _ => { }; var h = await near.WriteAsync("Old plan", "First words"); await near.UntilAsync(() => near.Settled(h.Id), "the first version"); await near.RestAsync(); int binned = far.In(FolderKind.Deleted), held = 0;
        near.Line.Before = what => { if (what == "ApplyAsync") { held++; throw new MailException(MailError.Offline, "The line broke."); } }; var extra = await near.Drafts.AttachBytesAsync("Extra.txt", "text/plain", "extra"u8.ToArray(), false, null, default);
        await near.ChangeAsync(h.Id, d => d with { Subject = "New plan", Attachments = [extra] }); await near.UntilAsync(() => held > 0 && !near.Online.Busy, "the old version that stays"); bool both = far.Drafts().Count(x => x.Subject is "Old plan" or "New plan") == 2;
        await far.EditAsync("Old plan", "Old plan", "Written on the phone"); near.Line.Before = _ => { }; near.Clock.Advance(TimeSpan.FromMinutes(2)); await near.UntilAsync(() => near.Settled(h.Id), "the clean-up"); await near.RestAsync();
        s.Check(both && far.Drafts().Count(x => x.Subject == "New plan") == 1 && far.Drafts().Count(x => x.Subject == "Old plan") + far.In(FolderKind.Deleted) - binned == 1, $"{name}: an old version that was written in before it could go isn't lost", $"{both}, {string.Join(" / ", far.Drafts().Select(x => x.Subject))}, {far.In(FolderKind.Deleted) - binned} more in Deleted Items, {near.Asked()}");
        await near.Drafts.DiscardAsync(h.Id, default); await near.RestAsync(); if (far.Drafts().Any(x => x.Subject == "Old plan")) await far.DropAsync("Old plan", true); await near.RestAsync();

        // Correspo ended between the mailbox taking it and the note about it.
        near.Line.After = what => { if (what == "PutDraftAsync") throw new MailException(MailError.Timeout, "The power went."); }; var f = await near.WriteAsync("Crash", "Safe"); await near.UntilAsync(() => far.Drafts().Any(x => x.Subject == "Crash"), "the copy before the crash");
        await near.StopAsync(); await near.StartAsync(); await near.UntilAsync(() => near.Settled(f.Id), "the look after the crash"); await near.RestAsync();
        string listed = near.Listed(); s.Check(far.Drafts().Count(x => x.Subject == "Crash") == 1 && listed == "Crash | Offline | Twice?", $"{name}: a crash in between leaves one draft", listed == "Crash | Offline | Twice?" ? listed : $"{string.Join(" / ", far.Drafts().Select(x => x.Subject + " " + x.Id))}, {listed}, listed as {near.Foreign("Crash")?.Key.Id}, noted as {string.Join(" / ", (await near.Drafts.OnlineAsync(default)).Select(k => k.Id))}, {near.Asked()}, a second later {await LaterAsync()}");
        async Task<string> LaterAsync() { await Task.Delay(1000); return near.Listed(); }

        // Refused, it stays here and isn't offered over and over.
        near.Line.Before = what => { if (what == "PutDraftAsync") throw new MailException(MailError.TooLarge, "It is too large."); }; int puts = near.Line.Count("PutDraftAsync"); var g = await near.WriteAsync("Heavy", "Words"); await near.RestAsync(); near.Clock.Advance(TimeSpan.FromHours(3)); await near.RestAsync();
        s.Check(near.Line.Count("PutDraftAsync") == puts + 1 && near.Online.Refusal(g.Id) == "It is too large." && near.Draft(g.Id) != null && near.Listed().Contains("Heavy"), $"{name}: a refused draft stays on this PC and says why", $"{near.Line.Count("PutDraftAsync") - puts} tries, {near.Online.Refusal(g.Id)}");
        near.Line.Before = _ => { }; await near.ChangeAsync(g.Id, d => d with { Html = "<div>Fewer</div>" }); await near.UntilAsync(() => far.Drafts().Any(x => x.Subject == "Heavy"), "the lighter draft"); await near.RestAsync(); s.Check(near.Online.Refusal(g.Id) == null, $"{name}: changed, it is taken");

        // An account that leaves this PC takes nothing with it.
        int all = far.Drafts().Length; await near.Drafts.ForgetAsync(near.Account, default); await near.RestAsync(); near.Clock.Advance(TimeSpan.FromMinutes(5)); await near.RestAsync(); s.Equal(all, far.Drafts().Length, $"{name}: removing the account here leaves its drafts in the mailbox");
    }

    /// <summary>A saved email with hidden recipients, in a zip file. It leaves without them, so the file there is another one than the file here, and the draft is still the same.</summary>
    static async Task EnclosedAsync(Suite s, string name, Far far, Near near)
    {
        await near.RestAsync(); byte[] zip; using (var made = new MemoryStream())
        {
            using (var all = new System.IO.Compression.ZipArchive(made, System.IO.Compression.ZipArchiveMode.Create, true)) { using var entry = all.CreateEntry("Old letter.eml").Open(); entry.Write("From: ann@north.example\r\nTo: ben@south.example\r\nBcc: secret@hidden.example\r\nSubject: Old\r\n\r\nHello.\r\n"u8); }
            zip = made.ToArray();
        }
        var file = await near.Drafts.AttachBytesAsync("Letters.zip", "application/zip", zip, false, null, default); int broken = 0; near.Line.After = what => { if (what == "PutDraftAsync" && broken++ == 0) throw new MailException(MailError.Timeout, "The line broke."); };
        var d = await near.WriteAsync("Letters", "All of them", d => d with { Attachments = [file] }); await near.UntilAsync(() => near.Settled(d.Id), "the look after the lost answer"); await near.RestAsync();
        s.Check(broken == 1 && far.Drafts() is [{ Files: "Letters.zip" }] && near.Listed() == "Letters" && near.News.Count == 0, $"{name}: a draft whose file lost hidden recipients on the way is known again after a lost answer", $"{broken}, {string.Join(" / ", far.Drafts().Select(x => x.ToString()))}, {near.Listed()}, {near.News.Count} news");
        await near.StopAsync(); await near.StartAsync(); await near.RestAsync(); await near.RestAsync(); s.Check(near.Line.Count("PutDraftAsync") == 0 && near.News.Count == 0 && far.Drafts().Length == 1, $"{name}: and isn't taken for changed elsewhere after a new start", $"{near.Line.Count("PutDraftAsync")} puts, {near.News.Count} news");
        await near.ChangeAsync(d.Id, d => d with { Html = "<div>Fewer</div>" }); await near.UntilAsync(() => far.Drafts() is [{ Text: "Fewer" }] && near.Settled(d.Id), "the changed words"); await near.RestAsync();
        s.Check(far.Drafts() is [{ Files: "Letters.zip" }] && near.News.Count == 0 && far.In(FolderKind.Deleted) == 0 && (await near.Drafts.ReadAsync(near.Draft(d.Id)!.Attachments[0], default)).SequenceEqual(zip), $"{name}: nor when its words change, and the file on this PC is untouched", $"{near.News.Count} news, {far.In(FolderKind.Deleted)} in Deleted Items");
    }

    static async Task SwitchAsync(Suite s, string name, Far far, Near near)
    {
        near.Wanted = false; var d = await near.WriteAsync("Private", "Stays here"); await near.RestAsync(); near.Clock.Advance(TimeSpan.FromMinutes(5)); await near.RestAsync();
        s.Check(far.Drafts().Length == 0 && near.Listed() == "Private", $"{name}: switched off, a new draft stays on this PC");
        near.Wanted = true; await near.Online.ReviewAsync(); await near.UntilAsync(() => far.Drafts().Length == 1, "the draft after switching on"); await near.RestAsync(); s.Equal("Private", near.Listed(), $"{name}: switched on, it goes there");
        near.Wanted = false; await near.ChangeAsync(d.Id, d => d with { Html = "<div>Goes on</div>" }); await near.UntilAsync(() => far.Drafts() is [{ Text: "Goes on" }], "a linked draft with the switch off"); s.Check(true, $"{name}: one that is there already stays the same in both places");
        near.Wanted = true; var e = await near.WriteAsync("RE: Something", "", d => d with { Html = "<div><br></div>" }); lock (near.Open) near.Open.Add(e.Id); near.Clock.Advance(TimeSpan.FromMinutes(3)); await near.RestAsync();
        s.Equal(1, far.Drafts().Length, $"{name}: an answer that was only opened isn't a draft yet");
        var f = await near.WriteAsync("", "", d => d with { To = [] }); await near.RestAsync(); s.Equal(1, far.Drafts().Length, $"{name}: nor is an empty message");
    }

    /// <summary>Microsoft shows a new draft only after a while.</summary>
    static async Task SlowAsync(Suite s)
    {
        await using var far = new GraphFar(TimeSpan.FromSeconds(40)); await using var near = await new Near(far, s.Folder("slow")).StartAsync();
        try
        {
            await near.WriteAsync("Late", "Shows up later"); await near.UntilAsync(() => far.Drafts().Length == 1 && !near.Online.Busy, "the late copy"); for (int i = 0; i < 4; i++) { near.Clock.Advance(TimeSpan.FromMinutes(6)); await near.RestAsync(); }
            s.Check(far.Drafts().Length == 1 && near.Listed() == "Late" && near.News.Count == 0, "slow service: a draft that shows up late is still one draft", $"{string.Join(" / ", far.Drafts().Select(x => x.ToString()))}, {near.Listed()}, {near.News.Count} news, {near.Asked()}, {near.Foreign("Late")?.Key}, {string.Join(" / ", (await near.Drafts.CopiesAsync(default)).Select(c => c.ToString()))}");
        }
        catch (TimeoutException ex) { s.Check(false, "slow service: the story came to its end", ex.Message); }
    }

    /// <summary>The signature has to be known as one, or it can't be taken out when somebody writes from another address.</summary>
    static async Task SignedAsync(Suite s)
    {
        await using var far = await PracticeFar.OpenAsync(s); await using var near = await new Near(far, s.Folder("signed")).StartAsync();
        const string sign = "<div class=\"correspo-signature\" data-signature=\"mine\"><p>Ann North</p></div>";
        try
        {
            var d = await near.WriteAsync("Signed", "Words", d => d with { Html = "<div>Words</div>" + sign, SignatureId = "mine" }); await near.UntilAsync(() => near.Settled(d.Id), "the copy"); await near.RestAsync();
            async Task<Draft> AfterAsync(string html, string words) { await far.WriteAsync("Signed", html); await near.RestAsync(); await near.UntilAsync(() => near.Words(d.Id) == words, "the words from elsewhere"); return near.Draft(d.Id)!; }
            var kept = await AfterAsync("<div>Other</div>" + sign, "Other Ann North"); s.Check(kept is { SignatureId: "mine", Problem: null } && kept.Html.Contains("data-signature=\"mine\""), "signature: it comes back as one", kept.Html);
            var named = await AfterAsync("<div>Third</div>" + sign.Replace(" data-signature=\"mine\"", ""), "Third Ann North"); s.Check(named is { SignatureId: "mine", Problem: null } && named.Html.Contains("data-signature=\"mine\""), "signature: also when another program dropped its name", named.Html);
            var lost = await AfterAsync("<p>Fourth</p><p>Ann North</p>", "Fourth Ann North"); s.Check(lost.SignatureId == null && lost.Problem?.Contains("signature") == true, "signature: when it can't be told from the text any more, the draft says so", lost.Problem);
        }
        catch (TimeoutException ex) { s.Check(false, "signature: the story came to its end", ex.Message + " " + near.Asked()); }
    }

    /// <summary>An ordinary server stores a draft whole every time, so one with large files goes there rarely while somebody writes in it.</summary>
    static async Task HeavyAsync(Suite s)
    {
        await using var far = new ImapFar(s, "heavy", new Traits()); await using var near = await new Near(far, s.Folder("heavy")).StartAsync();
        try
        {
            var d = await near.WriteAsync("Heavy", "Words"); lock (near.Open) near.Open.Add(d.Id); var file = await near.Drafts.AttachBytesAsync("Plan.bin", "application/octet-stream", new byte[3_000_000], false, null, default);
            d = await near.ChangeAsync(d.Id, x => x with { Attachments = [file] }); await near.UntilAsync(() => near.Settled(d.Id), "the first copy"); int before = far.Server.Said("APPEND");
            for (int i = 0; i < 6; i++) { await near.ChangeAsync(d.Id, x => x with { Html = $"<div>Words {i}</div>" }); await near.RestAsync(); }
            s.Check(before > 0 && far.Server.Said("APPEND") == before, "large files: they aren't uploaded at every pause", $"{far.Server.Said("APPEND") - before} times"); near.Clock.Advance(TimeSpan.FromMinutes(11)); await near.RestAsync();
            s.Check(far.Server.Said("APPEND") == before + 1 && far.Drafts().Length == 1, "large files: but every ten minutes", $"{far.Server.Said("APPEND") - before} times");
            await near.ChangeAsync(d.Id, x => x with { Html = "<div>The end</div>" }); lock (near.Open) near.Open.Clear(); near.Online.Closed(d.Id); await near.UntilAsync(() => far.Server.Said("APPEND") == before + 2 && near.Settled(d.Id), "the last words"); await near.RestAsync();
            s.Check(far.Drafts() is [{ } last] && last.ToString().Contains("The end", StringComparison.Ordinal), "large files: and at once when the draft is closed", string.Join(" / ", far.Drafts().Select(x => x.ToString())));
        }
        catch (TimeoutException ex) { s.Check(false, "large files: the story came to its end", ex.Message + " " + near.Asked()); }
    }

    /// <summary>A server on which an old version can't be taken away safely gets no drafts at all.</summary>
    static async Task PlainServerAsync(Suite s)
    {
        await using var far = new ImapFar(s, "plain", new Traits { UidPlus = false }); await using var near = await new Near(far, s.Folder("plain")).StartAsync();
        try
        {
            var d = await near.WriteAsync("Here only", "Words"); await near.UntilAsync(() => near.Online.Refusal(d.Id) != null, "the refusal"); await near.RestAsync();
            s.Check(far.Drafts().Length == 0 && near.Listed() == "Here only" && far.Server.Said("APPEND") == 0, "old server: drafts stay on this PC, and that is said", near.Online.Refusal(d.Id));
        }
        catch (TimeoutException ex) { s.Check(false, "old server: the story came to its end", ex.Message); }
    }
}
