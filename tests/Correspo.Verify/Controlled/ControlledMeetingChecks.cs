using Correspo.Controlled;
using MimeKit;
using static Correspo.Verify.ControlledLab;

namespace Correspo.Verify;

/// <summary>Files on meetings, their options, who answered and when, and passing invitations on, between fictional accounts.</summary>
sealed class ControlledMeetingChecks : IChecks
{
    const string Dubai = "Asia/Dubai";
    static readonly DateTimeOffset Start = new(2026, 6, 3, 14, 0, 0, TimeSpan.FromHours(4));
    public string Area => "Controlled meetings";
    public int Minimum => 34;

    public async Task RunAsync(Suite s)
    {
        await Files(s);
        await Options(s);
        await Tracking(s);
        await Forwarding(s);
    }

    static CalendarEvent Plan(string title, string? rule, params string[] with) => new()
    {
        Account = Ann, Id = "", Uid = "", Title = title, Start = Start, End = Start.AddMinutes(45), TimeZone = Dubai, RecurrenceRule = rule,
        Attendees = [.. with.Select(a => new Attendee(new(a[..a.IndexOf('@')], a), false, ResponseStatus.NotResponded))]
    };
    static EventFile New(string name, params byte[] content) => new("", name, "application/octet-stream", content.Length) { Open = () => new MemoryStream(content) };
    static Task<CalendarEvent> Save(ControlledLab lab, CalendarEvent e, SeriesScope scope = SeriesScope.WholeSeries) => lab.Calendar(Ann).SaveEventAsync(e, scope, e.Attendees.Count > 0, default);
    static async Task<CalendarEvent> Of(ControlledLab lab, string who, CalendarEvent e, DateTimeOffset? occurrence = null) => (await lab.Calendar(who).EventByUidAsync(who, e.Uid, occurrence, default))!;
    static async Task<string> Names(ControlledLab lab, string who, CalendarEvent e) => string.Join(", ", (await lab.Calendar(who).EventFilesAsync(await Of(lab, who, e), default)).Select(f => f.Name));
    static string People(CalendarEvent e) => string.Join(", ", e.Attendees.Select(a => a.Address.Address));
    static string Part(StoredItem item) => Open(item).BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar")).Text.ReplaceLineEndings("\n").Replace("\n ", "");

    static async Task Files(Suite s)
    {
        await using var lab = await OpenAsync(s, "meeting-files");
        var saved = await Save(lab, Plan("Review", null, Bob, Eve) with { Files = [New("Plan.pdf", 1, 2, 3), New("مخطط.txt", 9)] });
        s.Equal((true, "Plan.pdf, مخطط.txt"), (saved.HasFiles, await Names(lab, Ann, saved)), "the organiser's event keeps its files");
        s.Equal("Plan.pdf, مخطط.txt", string.Join(", ", (await lab.Header(lab.In(Eve).Single())).AttachmentNames), "the invitation carries them, and the calendar part isn't one of them");
        s.Equal((true, "Plan.pdf, مخطط.txt"), ((await Of(lab, Eve, saved)).HasFiles, await Names(lab, Eve, saved)), "and they are on the attendee's event");
        var theirs = await Of(lab, Eve, saved); var plan = (await lab.Calendar(Eve).EventFilesAsync(theirs, default))[0];
        s.Check((await lab.Calendar(Eve).EventFileAsync(theirs, plan, default)).SequenceEqual(new byte[] { 1, 2, 3 }), "with their content");
        saved = await Save(lab, saved with { Files = [saved.Files![1], New("Notes.txt", 7)] });
        s.Equal(("مخطط.txt, Notes.txt", "مخطط.txt, Notes.txt"), (await Names(lab, Ann, saved), await Names(lab, Eve, saved)), "a file added and one taken away reach everyone");
        s.Equal(MailError.NotFound, (await Error(() => lab.Calendar(Eve).EventFileAsync(theirs, plan, default))), "the one taken away can't be opened any more");
        saved = await Save(lab, saved with { Files = null, Title = "Review 2" }); s.Equal("مخطط.txt, Notes.txt", await Names(lab, Eve, saved), "a change that says nothing about files keeps them");
        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default); s.Equal("مخطط.txt, Notes.txt", await Names(lab, Eve, saved), "answering keeps them too");
        s.Equal(MailError.Rejected, (await Error(() => Save(lab, Plan("Heavy", null, Bob) with { Files = [New("Film.mp4", new byte[36 << 20])] }))), "an invitation too large to send is refused");
        s.Equal(1, (await lab.Calendar(Ann).EventsAsync(Ann, Start.AddDays(-1), Start.AddDays(1), default)).Count, "and leaves nothing in the calendar");

        var weekly = await Save(lab, Plan("Weekly", "FREQ=WEEKLY;COUNT=4", Bob) with { Files = [New("Agenda.txt", 5)] }); var second = await Of(lab, Ann, weekly, Start.AddDays(7));
        await Save(lab, second with { Files = [.. second.Files!, New("Only today.txt", 6)] }, SeriesScope.ThisOccurrence);
        async Task<string> On(string who, int week) => string.Join(", ", (await lab.Calendar(who).EventFilesAsync(await Of(lab, who, weekly, Start.AddDays(7 * week)), default)).Select(f => f.Name));
        s.Equal(("Agenda.txt, Only today.txt", "Agenda.txt"), (await On(Ann, 1), await On(Ann, 2)), "one date of a series can have a file of its own");
        s.Equal(("Agenda.txt, Only today.txt", "Agenda.txt"), (await On(Bob, 1), await On(Bob, 2)), "for the attendees as well");
        var agenda = await Of(lab, Ann, weekly, Start.AddDays(14)); s.Check((await lab.Calendar(Ann).EventFileAsync(agenda, agenda.Files![0], default)).SequenceEqual(new byte[] { 5 }), "and the series keeps the content of its own");
    }

    static async Task Options(Suite s)
    {
        await using var lab = await OpenAsync(s, "meeting-options");
        var saved = await Save(lab, Plan("Quiet", null, Bob, Eve) with { HideAttendees = true, RequestResponses = false, AllowProposals = false, Categories = ["Blue"] }); var hers = await Of(lab, Eve, saved);
        s.Equal((Eve, $"{Bob}, {Eve}"), (People(hers), People(await Of(lab, Ann, saved))), "with a hidden list each attendee sees only themselves, and the organiser sees everyone");
        var mail = lab.In(Eve).Single(); s.Check(!Part(mail).Contains(Bob) && !Open(mail).ToString().Contains(Bob), "the invitation doesn't name the others anywhere");
        s.Equal((false, false, 0), (hers.RequestResponses, hers.AllowProposals, hers.Categories.Count), "the attendee's calendar knows that no answer is needed and no other time wanted, and the category stays with the organiser");
        s.Check(Part(mail).Contains("RSVP=FALSE") || !Part(mail).Contains("RSVP=TRUE"), "the invitation asks for no answer");
        s.Equal(MailError.NotSupported, (await Error(() => lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Tentative, null, true, (Start.AddDays(1), Start.AddDays(1).AddHours(1)), default))), "another time can't be proposed where that is off");
        hers = await lab.Calendar(Eve).SaveEventAsync(hers with { Categories = ["Red"], Private = true, ReminderMinutes = 5, ShowAs = BusyStatus.Free }, SeriesScope.WholeSeries, false, default);
        saved = await Save(lab, (await Of(lab, Ann, saved)) with { Title = "Quiet, changed" }); hers = await Of(lab, Eve, saved);
        s.Equal(("Quiet, changed", "Red", true, 5), (hers.Title, string.Join(' ', hers.Categories), hers.Private, hers.ReminderMinutes), "an attendee's own category, reminder and privacy outlive an update"); s.Equal(Eve, People(hers), "and an update doesn't show the list either");
        await Save(lab, saved with { HideAttendees = false }); s.Equal($"{Bob}, {Eve}", People(await Of(lab, Eve, saved)), "until the organiser shows it");
    }

    static async Task Tracking(Suite s)
    {
        await using var lab = await OpenAsync(s, "meeting-tracking");
        var saved = await Save(lab, Plan("Review", null, Bob, Eve)); var other = new TimeSlot(Start.AddDays(1), Start.AddDays(1).AddHours(1));
        Attendee Who(CalendarEvent e, string who) => e.Attendees.Single(a => a.Address.Same(who));
        await lab.Calendar(Bob).RespondAsync(Bob, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default); await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Tentative, null, true, (other.Start, other.End), default);
        var e = await Of(lab, Ann, saved);
        s.Check(Who(e, Bob) is { Status: ResponseStatus.Accepted, Answered: not null, Proposed: null }, "the organiser sees that somebody accepted, and when");
        s.Check(Who(e, Eve) is { Status: ResponseStatus.Tentative, Answered: not null } eve && eve.Proposed == other, "and who proposed which other time");
        s.Check(Who(await Of(lab, Bob, saved), Eve) is { Proposed: null, Answered: null }, "the others don't");
        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default); s.Equal(null, Who(await Of(lab, Ann, saved), Eve).Proposed, "a later answer without a time takes the proposal back");
        await Save(lab, (await Of(lab, Ann, saved)) with { Start = other.Start, End = other.End }); e = await Of(lab, Ann, saved);
        s.Check(e.Attendees.All(a => a is { Status: ResponseStatus.NotResponded, Answered: null, Proposed: null }), "a new time asks everyone again");
    }

    static async Task Forwarding(Suite s)
    {
        await using var lab = await OpenAsync(s, "meeting-forward");
        var saved = await Save(lab, Plan("Review", "FREQ=WEEKLY;COUNT=3", Bob) with { Files = [New("Plan.pdf", 4, 5)] }); int before = lab.In(Ann).Count;
        await lab.Calendar(Bob).ForwardEventAsync(await Of(lab, Bob, saved), SeriesScope.WholeSeries, [new("Eve", Eve)], "Please join us", default);
        var mail = lab.In(Eve).Single(); var header = await lab.Header(mail);
        s.Equal((Bob, "FW: Review", ItemKind.MeetingRequest), (header.From.Address, header.Subject, header.Kind), "a forwarded invitation comes from the person who forwarded it");
        s.Check(Open(mail).TextBody!.Contains("Please join us"), "with their words");
        var hers = await Of(lab, Eve, saved); s.Equal((Ann, ResponseStatus.NotResponded, 3), (hers.Organizer.Address, hers.MyResponse, (await lab.Calendar(Eve).EventsAsync(Eve, Start.AddDays(-1), Start.AddDays(30), default)).Count), "the whole series is in the new person's calendar, with its real organiser");
        s.Equal("Plan.pdf", await Names(lab, Eve, saved), "and with its files");
        s.Equal($"{Bob}, {Eve}", People(await Of(lab, Ann, saved)), "the organiser has the new person on the list");
        s.Check(lab.In(Ann).Count == before + 1 && Open(lab.In(Ann)[^1]).HtmlBody!.Contains(Eve), "and is told who was invited");
        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default);
        s.Equal(ResponseStatus.Accepted, (await Of(lab, Ann, saved)).Attendees.Single(a => a.Address.Same(Eve)).Status, "the new person's answer reaches the organiser");
        s.Equal(MailError.Invalid, (await Error(() => lab.Calendar(Bob).ForwardEventAsync(saved with { Account = Bob }, SeriesScope.WholeSeries, [new("Eve", Eve)], null, default))), "somebody who is invited already isn't invited again");
    }
}
