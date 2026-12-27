using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Correspo.Controlled;
using Correspo.Outgoing;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The practice service with a directory that can fall silent and a calendar whose answers can get lost after the work is done.</summary>
interface IWhole : IMailProvider, IDirectory, ICalendar;
class Lossy : DispatchProxy
{
    object inner = null!;
    public static bool Silent, LoseNext;
    public static IMailProvider Around(IMailProvider provider) { Silent = LoseNext = false; var p = Create<IWhole, Lossy>(); ((Lossy)(object)p).inner = provider; return p; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IDirectory.FindPeopleAsync) && Silent) return Task.FromException<IReadOnlyList<Person>>(new MailException(MailError.Offline, "The directory can't be reached."));
        var done = method.Invoke(inner, args);
        return method.Name == nameof(ICalendar.SaveEventAsync) && LoseNext ? Lost((Task<CalendarEvent>)done!) : done;
    }
    static async Task<CalendarEvent> Lost(Task<CalendarEvent> done) { LoseNext = false; await done; throw new MailException(MailError.Timeout, "The calendar did not answer in time."); }
}

/// <summary>What must never happen when mail is sent: a person the writer has not seen, a second copy, a hidden recipient that shows, a link that arrives as nothing.</summary>
sealed class SendSafetyChecks : IChecks
{
    public string Area => "Sending safely";
    public int Minimum => 21;
    public int Order => 15;
    const string Mats = "mats.lindgren@solaria.example";

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "sending-safely", prefs: p => p.Theme = "Light", wrap: Lossy.Around); var main = w.Main; await w.IndexedAsync(); var drafts = w.Desk.Work.Drafts;
        string Said(ComposeView v) => Writing.Words(v.Bars);
        async Task Refused(ComposeView v) { World.Click(v.SendButton); await World.UntilAsync(() => v.SendButton.IsEnabled && Said(v).Length > 0, "the reason it wasn't sent"); await World.SettleAsync(250); }
        async Task<ComposeView> Fresh(string subject) { var v = await main.WriteAsync(subject); v.To.Set([], ""); return v; }
        int Got(string who, string subject) => w.Received(who, subject).Count;

        // ---- Nobody unseen ----
        w.Desk.Work.Mailbox.RememberRecipients([new("Mats Lindgren", Mats)]);
        var v = await Fresh("A part of a name"); v.To.Input.Text = "lindgr"; await Refused(v);
        suite.Check(Got(Mats, "A part of a name") == 0 && v.To.People is [{ Address: Mats }] && Said(v).Contains(Mats, StringComparison.Ordinal) && Said(v).Contains("lindgr", StringComparison.Ordinal), "a part of a name that Send turns into a person is shown with the address, and nothing leaves yet", Said(v));
        World.Click(v.SendButton); await World.UntilAsync(() => Got(Mats, "A part of a name") == 1, "the second press", 20); suite.Check(true, "the next press sends it");
        v = await Fresh("A whole name"); v.To.Input.Text = "mats lindgren"; World.Click(v.SendButton); await World.UntilAsync(() => Got(Mats, "A whole name") == 1, "the whole name", 20); suite.Check(true, "a whole name that belongs to one person goes at once");
        v = await Fresh("Seen in time"); v.To.Input.Text = "lindgr"; await v.To.ResolveAsync(); await Task.Delay(2100); World.Click(v.SendButton); await World.UntilAsync(() => Got(Mats, "Seen in time") == 1, "the person seen in time", 20); suite.Check(true, "so does a person who has stood on the line for a while");
        Lossy.Silent = true; v = await Fresh("Nobody to ask"); v.To.Input.Text = "Mats Lindgren"; await Refused(v); Lossy.Silent = false;
        suite.Check(Got(Mats, "Nobody to ask") == 0 && Said(v).Contains(Mats, StringComparison.Ordinal), "with the directory silent, even a whole name is shown first, because others may have it too", Said(v)); await w.Desk.DiscardAsync(v.Id); await World.SettleAsync(200);

        // ---- Once ----
        w.Service.Faults.RejectNext("The mail service refused this message."); v = await Fresh("Try again early"); v.To.Add([new("Dana", Mail.Dana)]); var id = v.Id; World.Click(v.SendButton);
        await World.UntilAsync(() => w.State(id) == DraftState.Failed, "the refusal", 20); await World.UntilAsync(() => main.Drafts.All(d => d.Id != id) || main.Compose?.Id != id, "the draft to close"); foreach (var d in main.Drafts.Where(d => d.Id == id).ToList()) await main.CloseDraftAsync(d); await World.SettleAsync(200);
        _ = w.Desk.OpenDraftAsync(id); bool loading = main.Compose is { Ready: false }; await main.SendAgainAsync(id); await World.UntilAsync(() => Got(Mail.Dana, "Try again early") > 0, "the message", 20); await World.SettleAsync(900);
        suite.Check(loading && Got(Mail.Dana, "Try again early") == 1 && main.Drafts.All(d => d.Id != id) && await drafts.GetAsync(id, default) == null, "Try again while the draft is still opening sends it once, and leaves no copy open to be sent again", $"loading {loading}, {Got(Mail.Dana, "Try again early")} delivered, {main.Drafts.Count} open");
        v = await Fresh("Two versions"); v.To.Add([new("Dana", Mail.Dana)]); await v.SaveAsync(); id = v.Id; var stored = (await drafts.GetAsync(id, default))!; await drafts.SaveAsync(stored with { Html = "<p>The other version</p>" }, default); await v.Editor.TypeAsync("My version"); await Refused(v);
        suite.Check(Got(Mail.Dana, "Two versions") == 0 && v.Id != id && await drafts.GetAsync(id, default) != null && await drafts.GetAsync(v.Id, default) is { State: DraftState.Editing }, "a draft that was changed somewhere else is not sent beside the other version: both are kept, and the writer is told", Said(v));
        await w.Desk.DiscardAsync(v.Id); await w.Desk.DiscardAsync(id); await World.SettleAsync(200);

        // ---- Invitations ----
        var calendar = (ICalendar)w.Desk.Work.Provider; var noon = w.Clock.GetUtcNow().AddDays(9);
        CalendarEvent Plan(string title, string uid) => new() { Account = Mail.Sam, Id = "", Uid = uid, Title = title, Start = noon, End = noon.AddHours(1), Attendees = [new(new("Dana", Mail.Dana), false, ResponseStatus.NotResponded)] };
        var made = await calendar.SaveEventAsync(Plan("Asked once", "once@checks.example"), SeriesScope.WholeSeries, true, default); var again = await calendar.SaveEventAsync(Plan("Asked once", "once@checks.example"), SeriesScope.WholeSeries, true, default);
        suite.Check(made.Id == again.Id && Got(Mail.Dana, "Asked once") == 1, "a new event that is saved twice under one id is one event and one invitation", $"{Got(Mail.Dana, "Asked once")} invitations");
        await calendar.SaveEventAsync(Plan("Asked once", "once@checks.example") with { Location = "Room 4" }, SeriesScope.WholeSeries, true, default); suite.Check(w.Service.Inspect(Mail.Dana).Count(i => Encoding.UTF8.GetString(i.Mime).Contains("once@checks.example", StringComparison.Ordinal)) == 2, "one that was changed in between tells everyone the change");
        MeetingWindow m = null!; var had = w.Desk.Windows.ToList(); CalendarBook.For(w.Desk).New(main, noon.LocalDateTime, noon.LocalDateTime.AddHours(1)); await World.UntilAsync(() => (m = w.Desk.Windows.OfType<MeetingWindow>().Except(had).OfType<MeetingWindow>().FirstOrDefault()!) is { Ready: true }, "the event window");
        m.TitleBox.Text = "Lost answer"; m.Required.Add([new("Dana", Mail.Dana)]); Lossy.LoseNext = true; bool first = await m.SaveAsync(); string doubt = Writing.Words(m.Bars); bool second = await m.SaveAsync(); await World.SettleAsync(300);
        suite.Check(!first && second && Got(Mail.Dana, "Lost answer") == 1, "an invitation whose first answer was lost goes out once, also when Send is pressed again", $"{Got(Mail.Dana, "Lost answer")} invitations");
        suite.Check(doubt.Contains("isn't certain", StringComparison.Ordinal) && !doubt.Contains("Not saved", StringComparison.Ordinal), "and until then the window doesn't claim that nothing was sent", doubt);

        // ---- Where an answer goes ----
        const string Elsewhere = "accounts@solaria.example";
        async Task<ComposeView> Answer(string subject, string? replyTo)
        {
            var letter = Reading.Letter(Mail.Dana, subject); if (replyTo != null) letter.ReplyTo.Add(new MimeKit.MailboxAddress("Dana Whitfield", replyTo));
            await w.PostAsync(letter); await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(x => x.Header.Subject == subject), subject, 20); await main.OpenAsync(main.Row(h => h.Subject == subject, subject));
            var last = main.Compose; World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var made = await main.ComposerAsync(last); await World.SettleAsync(250); return made;
        }
        v = await Answer("Please pay here", Elsewhere); suite.Check(v.To.People is [{ Address: Elsewhere }] && Said(v).Contains(Elsewhere, StringComparison.Ordinal) && Said(v).Contains(Mail.Dana, StringComparison.Ordinal), "an answer that goes to another organisation than the email came from says so, with both addresses", Said(v)); await w.Desk.DiscardAsync(v.Id); await World.SettleAsync(200);
        v = await Answer("An ordinary letter", null); suite.Equal("", Said(v), "an ordinary answer says nothing"); await w.Desk.DiscardAsync(v.Id); await World.SettleAsync(200);
        suite.Equal("x@elsewhere.example|Dana @ Covers|Dana|'x@elsewhere.example'", string.Join("|", new[] { "ceo@oakquill.example", "Dana @ Covers", "Dana", "'x@elsewhere.example'" }.Select(n => new MailAddress(n, "x@elsewhere.example").Display)), "a name that is somebody else's address is never shown in place of the real one");

        // ---- Hidden recipients and links ----
        string kept = "From: a@oakquill.example\r\nTo: b@oakquill.example\r\nBCC: Hidden One <hidden.one@oakquill.example>,\r\n\thidden.two@oakquill.example\r\nSubject: Kept\r\nX-Note: bcc: is only a word here\r\n\r\nBcc: a word in the text\r\n";
        string bare = kept.Replace("BCC: Hidden One <hidden.one@oakquill.example>,\r\n\thidden.two@oakquill.example\r\n", "", StringComparison.Ordinal);
        string folder = suite.Folder("saved-mail"), withBcc = Path.Combine(folder, "Kept.eml"), without = Path.Combine(folder, "Plain.eml"), text = Path.Combine(folder, "Notes.txt"); File.WriteAllText(withBcc, kept); File.WriteAllText(without, bare); File.WriteAllText(text, kept);
        v = await Fresh("Saved emails"); v.To.Add([new("Dana", Mail.Dana)]); await v.AttachAsync([withBcc, without, text]); World.Click(v.SendButton); await World.UntilAsync(() => Got(Mail.Dana, "Saved emails") == 1, "the files", 20);
        var files = w.Received(Mail.Dana, "Saved emails").Single().Mime.Attachments.ToDictionary(a => a.ContentDisposition!.FileName!, a => Encoding.UTF8.GetString(a.Bytes()));
        suite.Equal(bare, files["Kept.eml"], "a saved email attached as a file leaves its hidden recipients at home, and is the same in every other byte");
        suite.Check(files["Plain.eml"] == bare && files["Notes.txt"] == kept, "a saved email without any, and a file that is no email, travel exactly as they are");
        v = await Fresh("A dead link"); v.To.Add([new("Dana", Mail.Dana)]); await v.SaveAsync(); stored = (await drafts.GetAsync(v.Id, default))!; var owner = w.Desk.Work.AccountOf(stored.Account)!;
        IReadOnlyList<string> With(string? url) => w.Desk.Work.Outbox.Check(stored with { Attachments = [new DraftAttachment("1", "Plan.docx", "application/octet-stream", 0, "", Kind: AttachmentKind.CloudLink, Url: url)] }, owner).Blockers;
        suite.Check(With("file:///C:/Plan.docx") is [var why] && why.Contains("Plan.docx", StringComparison.Ordinal) && With("plan") is [_] && With(null) is [_] && With("https://files.example/plan docx").Count == 0, "a shared file whose link leads nowhere stops the message instead of vanishing from it"); await w.Desk.DiscardAsync(v.Id);

        // ---- One program for one mailbox ----
        string profile = suite.Folder("one-program"); using (var one = new Launch(profile)) { using var two = new Launch(profile); suite.Check(one is { Primary: true, Elsewhere: false } && two is { Primary: false, Elsewhere: false }, "a second start in the same Windows session hands over to the first"); }
        using (new FileStream(Path.Combine(profile, "in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) { using var other = new Launch(profile); suite.Check(other is { Primary: true, Elsewhere: true }, "one that is open in another Windows session is noticed, so two never empty one Outbox"); }
        using (var after = new Launch(profile)) suite.Check(after is { Primary: true, Elsewhere: false }, "and once that one is closed, the next start works again");
        suite.Equal(0, World.Unhandled.Count, "nothing failed unseen");
    }
}
