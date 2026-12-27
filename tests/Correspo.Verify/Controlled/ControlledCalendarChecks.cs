using System.Text;
using Correspo.Controlled;
using MimeKit;
using static Correspo.Verify.ControlledLab;
using Ics = Ical.Net.Calendar;

namespace Correspo.Verify;

/// <summary>Meetings between fictional accounts, judged by both calendars and by the text/calendar MIME that travelled between them.</summary>
sealed class ControlledCalendarChecks : IChecks
{
    const string Dubai = "Asia/Dubai", London = "Europe/London";
    static readonly TimeSpan Gulf = TimeSpan.FromHours(4);
    public string Area => "Controlled calendar";
    public int Minimum => 69;

    public async Task RunAsync(Suite s)
    {
        await Meeting(s);
        await Occurrences(s);
        await Zones(s);
        await Rights(s);
        await Details(s);
    }

    static CalendarEvent Plan(string account, string title, DateTimeOffset start, int minutes, string zone, string? rule = null, params string[] with) => new()
    {
        Account = account, Id = "", Uid = "", Title = title, Start = start, End = start.AddMinutes(minutes), TimeZone = zone, RecurrenceRule = rule,
        Attendees = [.. with.Select(a => new Attendee(new(a[..a.IndexOf('@')], a), false, ResponseStatus.NotResponded))]
    };
    static string Method(StoredItem item) => Part(item).ContentType.Parameters["method"] ?? "";
    static TextPart Part(StoredItem item) => Open(item).BodyParts.OfType<TextPart>().Single(p => p.ContentType.IsMimeType("text", "calendar"));
    static Ics Read(StoredItem item) => Ics.Load(Part(item).Text)!;
    static Task<IReadOnlyList<CalendarEvent>> Week(ControlledLab lab, string account, DateTimeOffset from, int days = 7) => lab.Calendar(account).EventsAsync(account, from, from.AddDays(days), default);
    static string Status(CalendarEvent e, string who) => e.Attendees.Single(a => a.Address.Same(who)).Status.ToString();

    static async Task Meeting(Suite s)
    {
        await using var lab = await OpenAsync(s, "meeting");
        var start = new DateTimeOffset(2026, 6, 3, 14, 0, 0, Gulf);
        const string Title = "مراجعة التصميم; Design, route 03", Body = "<p>جدول الأعمال: الصور، الألوان</p><p>Line \"two\"; with, marks\\</p>";
        var saved = await lab.Calendar(Ann).SaveEventAsync(Plan(Ann, Title, start, 45, Dubai, null, Bob, Eve) with { Location = "Room 3, second floor", BodyHtml = Body, OnlineMeetingUrl = "https://meet.north.example/join/77" }, SeriesScope.WholeSeries, true, default);
        var invitation = lab.In(Eve).Single();
        s.Equal("REQUEST MeetingRequest", $"{Method(invitation)} {(await lab.Header(invitation)).Kind}", "an invitation arrives as a real meeting request");
        var sent = Read(invitation).Events.Single();
        s.Equal($"{saved.Uid} 0 mailto:{Ann} {Dubai}", $"{sent.Uid} {sent.Sequence} {sent.Organizer!.Value} {sent.Start!.TzId}", "the invitation names the event, its organiser and its time zone");
        s.Check(invitation.Mime.All(b => b < 128) && Open(invitation).BodyParts.OfType<TextPart>().All(p => p.ContentTransferEncoding is ContentEncoding.Base64 or ContentEncoding.QuotedPrintable or ContentEncoding.SevenBit), "an invitation can pass through any mail server");
        s.Check(Part(invitation).Text.Contains("BEGIN:VTIMEZONE") && Part(invitation).ContentType.Charset == "utf-8", "the invitation carries its time zone definition");
        s.Check(Open(invitation).TextBody!.Contains("Join the meeting: https://meet.north.example/join/77"), "the join link is there as plain text");
        s.Equal(0, (await lab.Header(invitation)).AttachmentNames.Count, "the calendar part isn't shown as an attachment");
        var copy = (await Week(lab, Eve, start.AddHours(-1))).Single();
        s.Equal((Title, "Room 3, second floor", Body, "https://meet.north.example/join/77"), (copy.Title, copy.Location, copy.BodyHtml, copy.OnlineMeetingUrl), "Arabic text and punctuation reach the attendee's calendar unchanged");
        s.Equal("NotResponded Tentative", $"{copy.MyResponse} {copy.ShowAs}", "an unanswered invitation shows as tentative");
        s.Check(copy.Start == start && copy.End == start.AddMinutes(45) && copy.TimeZone == Dubai, "the attendee's copy has the right times");
        s.Equal(saved, (await Week(lab, Ann, start)).Single() with { Attendees = saved.Attendees, Categories = saved.Categories }, "the organiser's calendar holds what was saved");

        var answer = await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Accepted, "See you there", true, null, default);
        var reply = lab.In(Ann)[^1];
        s.Equal("REPLY MeetingResponse Accepted: " + Title, $"{Method(reply)} {(await lab.Header(reply)).Kind} {Open(reply).Subject}", "accepting sends a real response");
        s.Check(Read(reply).Events.Single().Attendees.Single() is { ParticipationStatus: "ACCEPTED" } only && only.Value!.ToString() == "mailto:" + Eve && Open(reply).TextBody!.Contains("See you there"), "the response carries one answer and the comment");
        s.Equal("Busy Accepted", $"{answer.ShowAs} {answer.MyResponse}", "an accepted meeting shows as busy");
        var tracked = (await Week(lab, Ann, start)).Single();
        s.Equal("NotResponded Accepted", $"{Status(tracked, Bob)} {Status(tracked, Eve)}", "the organiser sees who has answered");

        await lab.Calendar(Ann).SaveEventAsync(tracked with { Title = "New title" }, SeriesScope.WholeSeries, true, default);
        copy = (await Week(lab, Eve, start)).Single();
        s.Equal("New title Accepted 1", $"{copy.Title} {copy.MyResponse} {copy.Sequence}", "a changed title keeps the answers and raises the sequence");
        tracked = (await Week(lab, Ann, start)).Single();
        var later = await lab.Calendar(Ann).SaveEventAsync(tracked with { Start = start.AddHours(2), End = start.AddHours(3) }, SeriesScope.WholeSeries, true, default);
        copy = (await Week(lab, Eve, start)).Single();
        s.Equal("NotResponded Tentative 2 NotResponded", $"{copy.MyResponse} {copy.ShowAs} {copy.Sequence} {Status(later, Eve)}", "a new time asks everybody again");

        var proposed = (start.AddDays(1), start.AddDays(1).AddMinutes(60));
        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Tentative, null, true, proposed, default);
        var counter = lab.In(Ann)[^1];
        s.Check(Method(counter) == "COUNTER" && Open(counter).Subject == "New Time Proposed: New title" && Read(counter).Events.Single().Start!.AsUtc == proposed.Item1.UtcDateTime, "a proposed time travels as a counter-proposal");
        tracked = (await Week(lab, Ann, start)).Single();
        s.Check(tracked.Start == start.AddHours(2) && Status(tracked, Eve) == "Tentative", "a proposal doesn't move the meeting by itself");
        await lab.Calendar(Ann).SaveEventAsync(tracked with { Start = proposed.Item1, End = proposed.Item2 }, SeriesScope.WholeSeries, true, default);
        s.Equal(proposed.Item1, (await Week(lab, Eve, start)).Single().Start, "the organiser can accept the proposal by moving the meeting");

        await lab.Calendar(Bob).RespondAsync(Bob, saved.Uid, null, ResponseStatus.Declined, null, true, null, default);
        tracked = (await Week(lab, Ann, start)).Single();
        s.Check((await Week(lab, Bob, start)).Count == 0 && Status(tracked, Bob) == "Declined", "a declined meeting leaves the attendee's calendar and the organiser is told");
        int bob = lab.In(Bob).Count, fay = lab.In(Fay).Count;
        await lab.Calendar(Ann).SaveEventAsync(tracked with { Attendees = [.. tracked.Attendees.Where(a => !a.Address.Same(Bob)), new(new("Fay", Fay), true, ResponseStatus.NotResponded)] }, SeriesScope.WholeSeries, true, default);
        s.Equal("CANCEL REQUEST", $"{Method(lab.In(Bob)[bob])} {Method(lab.In(Fay)[fay])}", "someone taken off gets a cancellation, someone added gets an invitation");
        s.Equal(Fay, Open(lab.In(Fay)[^1]).Cc.Mailboxes.Single().Address, "optional people are on Cc");

        lab.Restart();
        await lab.Calendar(Ann).CancelEventAsync(Ann, saved.Id, null, SeriesScope.WholeSeries, true, "Not needed any more", default);
        var cancelled = lab.In(Eve)[^1];
        s.Equal("CANCEL MeetingCancelled Cancelled: New title CANCELLED", $"{Method(cancelled)} {(await lab.Header(cancelled)).Kind} {Open(cancelled).Subject} {Read(cancelled).Events.Single().Status}", "cancelling sends a real cancellation, after a restart too");
        copy = (await Week(lab, Eve, start)).Single();
        s.Check((await Week(lab, Ann, start)).Count == 0 && copy is { Cancelled: true, ShowAs: BusyStatus.Free }, "the organiser's event is gone and the attendee's is marked as cancelled");
        await lab.Calendar(Eve).CancelEventAsync(Eve, copy.Id, null, SeriesScope.WholeSeries, true, null, default);
        s.Check((await Week(lab, Eve, start)).Count == 0 && Method(lab.In(Ann)[^1]) != "CANCEL", "an attendee can remove a cancelled meeting quietly");
    }

    static async Task Occurrences(Suite s)
    {
        await using var lab = await OpenAsync(s, "series");
        var first = new DateTimeOffset(2026, 6, 2, 10, 0, 0, Gulf);
        var saved = await lab.Calendar(Ann).SaveEventAsync(Plan(Ann, "Weekly", first, 30, Dubai, "FREQ=WEEKLY;BYDAY=TU;COUNT=5", Eve), SeriesScope.WholeSeries, true, default);
        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default);
        var month = await Week(lab, Eve, first, 60);
        s.Equal("2 9 16 23 30", string.Join(' ', month.Select(e => e.Start.Day)), "a series appears in full in the attendee's calendar");
        s.Check(month.All(e => e.Uid == saved.Uid && e.Occurrence == e.Start && !e.IsException && e.MyResponse == ResponseStatus.Accepted), "each occurrence knows its original start and carries the answer");

        var second = (await Week(lab, Ann, first.AddDays(7), 1)).Single();
        await lab.Calendar(Ann).SaveEventAsync(second with { Start = second.Start.AddHours(3), End = second.End.AddHours(3), Location = "Elsewhere" }, SeriesScope.ThisOccurrence, true, default);
        var change = Read(lab.In(Eve)[^1]).Events.Single();
        s.Equal($"{first.AddDays(7).UtcDateTime:s} {first.AddDays(7).AddHours(3).UtcDateTime:s} 1 ", $"{change.RecurrenceIdentifier!.StartTime.AsUtc:s} {change.Start!.AsUtc:s} {change.Sequence} {change.RecurrenceRule}", "changing one occurrence sends its original time, its new time and a higher sequence");
        month = await Week(lab, Eve, first, 60);
        s.Equal("2T10 9T13 16T10 23T10 30T10", string.Join(' ', month.Select(e => $"{e.Start.Day}T{e.Start.Hour}")), "only that occurrence moves in the attendee's calendar");
        s.Check(month[1] is { IsException: true, Location: "Elsewhere", MyResponse: ResponseStatus.NotResponded } && month[2] is { IsException: false, MyResponse: ResponseStatus.Accepted }, "the moved occurrence asks again and the others stay accepted");

        await lab.Calendar(Eve).RespondAsync(Eve, saved.Uid, first.AddDays(14), ResponseStatus.Declined, null, true, null, default);
        var mine = await Week(lab, Ann, first, 60);
        s.Equal("Accepted Declined Accepted", $"{Status(mine[0], Eve)} {Status(mine[2], Eve)} {Status(mine[3], Eve)}", "declining one occurrence affects that one only");
        s.Equal("2 9 23 30", string.Join(' ', (await Week(lab, Eve, first, 60)).Select(e => e.Start.Day)), "the declined occurrence leaves the attendee's calendar");

        await lab.Calendar(Ann).CancelEventAsync(Ann, saved.Id, first.AddDays(21), SeriesScope.ThisOccurrence, true, null, default);
        var stop = Read(lab.In(Eve)[^1]);
        s.Equal($"CANCEL {first.AddDays(21).UtcDateTime:s}", $"{stop.Method} {stop.Events.Single().RecurrenceIdentifier!.StartTime.AsUtc:s}", "cancelling one occurrence names it");
        s.Equal("2 9 16 30", string.Join(' ', (await Week(lab, Ann, first, 60)).Select(e => e.Start.Day)), "the cancelled occurrence leaves the organiser's calendar");
        s.Equal("False False True False", string.Join(' ', (await Week(lab, Eve, first, 60)).Select(e => e.Cancelled)), "the attendee sees that one occurrence as cancelled");

        var last = (await Week(lab, Ann, first.AddDays(28), 1)).Single();
        await lab.Calendar(Ann).SaveEventAsync(last with { Title = "Weekly, renamed" }, SeriesScope.WholeSeries, true, default);
        var update = Read(lab.In(Eve)[^1]);
        s.Equal("2 1", $"{update.Events.Count} {update.Events.Single(e => e.RecurrenceRule != null).ExceptionDates.GetAllDates().Count()}", "a series update carries its exceptions and its cancelled dates");
        month = await Week(lab, Eve, first, 60);
        s.Equal("Weekly, renamed@2T10 Weekly@9T13 Weekly, renamed@23T10 Weekly, renamed@30T10", string.Join(' ', month.Select(e => $"{e.Title}@{e.Start.Day}T{e.Start.Hour}")), "a new title reaches the series and leaves the exception alone");

        last = (await Week(lab, Ann, first.AddDays(28), 1)).Single();
        await lab.Calendar(Ann).SaveEventAsync(last with { Start = last.Start.AddDays(1).AddHours(-1), End = last.End.AddDays(1), RecurrenceRule = "FREQ=WEEKLY;BYDAY=WE;COUNT=5" }, SeriesScope.WholeSeries, true, default);
        month = await Week(lab, Eve, first, 60);
        s.Equal("3T9 10T9 17T9 24T9 1T9", string.Join(' ', month.Select(e => $"{e.Start.Day}T{e.Start.Hour}")), "moving the series from a later occurrence moves all of it and drops old exceptions");
        s.Check(month.All(e => e.End - e.Start == TimeSpan.FromMinutes(90) && e.MyResponse == ResponseStatus.NotResponded), "the moved series has its new length and asks again");
    }

    static async Task Zones(Suite s)
    {
        await using var lab = await OpenAsync(s, "zones");
        // The clocks in London go forward on 29 March 2026. Dubai never changes.
        var london = TimeZoneInfo.FindSystemTimeZoneById(London);
        var gulf = new DateTimeOffset(2026, 3, 24, 14, 0, 0, Gulf);
        await lab.Calendar(Ann).SaveEventAsync(Plan(Ann, "From Dubai", gulf, 60, Dubai, "FREQ=WEEKLY", Eve), SeriesScope.WholeSeries, true, default);
        var seen = await Week(lab, Eve, gulf, 14);
        s.Equal("24T14 31T14", string.Join(' ', seen.Select(e => $"{e.Start.Day}T{e.Start.Hour}")), "a Dubai meeting keeps its Dubai time");
        s.Equal("10 11", string.Join(' ', seen.Select(e => TimeZoneInfo.ConvertTime(e.Start, london).Hour)), "for the London attendee it moves by an hour when the clocks change");

        var british = new DateTimeOffset(2026, 3, 25, 10, 0, 0, TimeSpan.Zero);
        var saved = await lab.Calendar(Eve).SaveEventAsync(Plan(Eve, "From London", british, 60, London, "FREQ=WEEKLY", Ann), SeriesScope.WholeSeries, true, default);
        var spring = (await Week(lab, Ann, british, 13)).Where(e => e.Title == "From London").ToList();
        s.Equal("10+00:00 10+01:00", string.Join(' ', spring.Select(e => e.Start.ToString("HHzzz"))), "a London meeting stays at ten in London across the change");
        s.Equal("14 13", string.Join(' ', spring.Select(e => e.Start.ToOffset(Gulf).Hour)), "for the Dubai attendee it moves the other way");
        var moved = await lab.Calendar(Eve).SaveEventAsync(spring[1] with { Account = Eve, Id = saved.Id, Start = spring[1].Start.AddMinutes(30), End = spring[1].End.AddMinutes(30), MyResponse = ResponseStatus.Organizer }, SeriesScope.WholeSeries, true, default);
        s.Equal(british.AddMinutes(30), moved.Start, "editing a summer occurrence moves the winter start by the same wall-clock amount");
        var skipped = await lab.Calendar(Eve).SaveEventAsync(Plan(Eve, "At half past one", new(2026, 3, 28, 1, 30, 0, TimeSpan.Zero), 15, London, "FREQ=DAILY;COUNT=3"), SeriesScope.WholeSeries, false, default);
        s.Equal(3, (await Week(lab, Eve, new(2026, 3, 28, 0, 0, 0, TimeSpan.Zero), 4)).Count(e => e.Uid == skipped.Uid), "an occurrence at a time the clock skips isn't lost");

        var midnight = new DateTimeOffset(2026, 7, 10, 0, 0, 0, TimeSpan.FromHours(1));
        await lab.Calendar(Eve).SaveEventAsync(Plan(Eve, "Away day", midnight, 2880, London, null, Ann) with { AllDay = true }, SeriesScope.WholeSeries, true, default);
        var day = (await lab.Calendar(Ann).EventsAsync(Ann, midnight, midnight.AddDays(3), default)).Single(e => e.Title == "Away day");
        s.Check(day.AllDay && day.Start == midnight && day.End == midnight.AddDays(2) && Part(lab.In(Ann)[^1]).Text.Contains("DTSTART;VALUE=DATE:20260710"), "an all-day event travels as dates and keeps its days");
    }

    static async Task Rights(Suite s)
    {
        await using var lab = await OpenAsync(s, "rights");
        var start = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.Zero);
        var saved = await lab.Calendar(Ann).SaveEventAsync(Plan(Ann, "Secret", start, 60, "UTC", null, Bob, Eve) with { Private = true }, SeriesScope.WholeSeries, true, default);
        var original = lab.In(Bob).Single();
        await lab.Calendar(Ann).SaveEventAsync(saved with { Start = start.AddHours(1), End = start.AddHours(2) }, SeriesScope.WholeSeries, true, default);

        // The same calendar text sent again, or sent by the wrong person.
        async Task Send(string from, string to, string text, string method) => await lab.Sent(lab.Mail(from, to, method, shape: m =>
        {
            var part = new TextPart("calendar") { Text = text };
            part.ContentType.Parameters.Add("method", method);
            m.Body = part;
        }));
        await Send(Ann, Bob, Part(original).Text, "REQUEST");
        s.Equal(start.AddHours(1), (await Week(lab, Bob, start)).Single().Start, "an old invitation arriving late doesn't undo a newer one");
        var forged = Part(original).Text.Replace("METHOD:REQUEST", "METHOD:CANCEL").Replace("SEQUENCE:0", "SEQUENCE:9");
        await Send(Fay, Bob, forged, "CANCEL");
        s.Equal(false, (await Week(lab, Bob, start)).Single().Cancelled, "only the organiser can cancel a meeting");
        await Send(Fay, Ann, Part(original).Text.Replace("METHOD:REQUEST", "METHOD:REPLY").Replace("NEEDS-ACTION", "ACCEPTED").Replace("SEQUENCE:0", "SEQUENCE:9"), "REPLY");
        s.Equal("NotResponded NotResponded", $"{Status((await Week(lab, Ann, start)).Single(), Bob)} {Status((await Week(lab, Ann, start)).Single(), Eve)}", "nobody can answer for somebody else");
        await Send(Eve, Bob, "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nDTSTART:garbage\r\n", "REQUEST");
        s.Equal(1, (await Week(lab, Bob, start, 3000)).Count, "broken calendar text is delivered as mail and changes no calendar");
        foreach (var (pattern, i) in new[] { "FREQ=SECONDLY", "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30", "FREQ=DAILY;INTERVAL=0" }.Select((p, i) => (p, i)))
            await Send(Eve, Bob, $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:odd-{i}\r\nDTSTART:20260604T090000Z\r\nDTEND:20260604T100000Z\r\nRRULE:{pattern}\r\nORGANIZER:mailto:{Eve}\r\nATTENDEE:mailto:{Bob}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", "REQUEST");
        await lab.Service.AdvanceAsync();
        s.Equal("Secret", string.Join(' ', (await Week(lab, Bob, start, 3)).Select(e => e.Title)), "an invitation with an impossible pattern can't make the calendar unreadable");

        var bobs = (await Week(lab, Bob, start)).Single();
        s.Equal(MailError.AccessDenied, await Error(() => lab.Calendar(Bob).SaveEventAsync(bobs with { Title = "Mine now" }, SeriesScope.WholeSeries, true, default)), "an attendee can't change the meeting");
        await lab.Calendar(Bob).SaveEventAsync(bobs with { ReminderMinutes = null, ShowAs = BusyStatus.Free }, SeriesScope.WholeSeries, false, default);
        s.Check((await Week(lab, Bob, start)).Single() is { ReminderMinutes: null, ShowAs: BusyStatus.Free }, "an attendee can change how it looks in their own calendar");
        s.Equal(MailError.Invalid, await Error(() => lab.Calendar(Ann).RespondAsync(Ann, saved.Uid, null, ResponseStatus.Accepted, null, true, null, default)), "an organiser can't answer their own meeting");
        s.Equal(MailError.AccessDenied, await Error(() => lab.Calendar(Ann).SaveEventAsync(Plan(Ann, "x", start, 5, "UTC") with { Organizer = new("", Bob) }, SeriesScope.WholeSeries, false, default)), "nobody can organise in somebody else's name");

        var free = await lab.Calendar(Bob).AvailabilityAsync(Bob, [Ann, Cat, Eve, "ghost@north.example"], start, start.AddDays(1), default);
        s.Equal($"{Ann} {Cat}", string.Join(' ', free.Keys.Order(StringComparer.Ordinal)), "availability covers colleagues and leaves out outsiders");
        s.Check(free[Ann] is [{ Status: BusyStatus.Busy } slot] && slot.Start == start.AddHours(1) && slot.End == start.AddHours(2) && free[Cat].Count == 0, "availability gives times and nothing else, for private meetings too");
    }

    static async Task Details(Suite s)
    {
        await using var lab = await OpenAsync(s, "details");
        var calendar = lab.Calendar(Ann);
        var start = new DateTimeOffset(2026, 6, 4, 9, 0, 0, TimeSpan.Zero);
        async Task<string> Refused(CalendarEvent e) => (await Error(() => calendar.SaveEventAsync(e, SeriesScope.WholeSeries, true, default)))?.ToString() ?? "accepted";
        s.Equal("Invalid Invalid Invalid Invalid Invalid Rejected", string.Join(' ', await Refused(Plan(Ann, "", start, -5, "UTC")), await Refused(Plan(Ann, "", start, 5, "Mars/Base")), await Refused(Plan(Ann, "", start, 5, "UTC", "FREQ=NONSENSE")),
            await Refused(Plan(Ann, "", start, 5, "UTC", "FREQ=SECONDLY")), await Refused(Plan(Ann, "", start, 5, "UTC", "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30")), await Refused(Plan(Ann, "", start, 5, "UTC", null, "x@company.com"))), "events that can't work are refused");
        s.Equal(0, lab.Stored() + (await Week(lab, Ann, start, 400)).Count, "a refused event leaves nothing behind");

        var windows = await calendar.SaveEventAsync(Plan(Ann, "Windows name", start.AddDays(-30), 30, "Arabian Standard Time", "FREQ=WEEKLY;COUNT=2", "a%b@south.example", "أحمد@south.example"), SeriesScope.WholeSeries, true, default);
        var posted = Read(lab.In(Ann, FolderKind.Sent)[^1]).Events.Single();
        s.Equal("Asia/Dubai Asia/Dubai", $"{windows.TimeZone} {posted.Start!.TzId}", "a Windows time zone name is turned into the standard one");
        s.Equal("a%b@south.example أحمد@south.example", string.Join(' ', posted.Attendees.Select(a => Uri.UnescapeDataString(a.Value!.OriginalString)[7..])), "unusual addresses survive in an invitation");
        await lab.As(Ann).ApplyAsync(new MailChange.Purge([.. lab.Service.Inspect(Ann).Select(i => i.Key)]), default);

        var quiet = await calendar.SaveEventAsync(Plan(Ann, "Quiet", start, 60, "UTC", null, Bob), SeriesScope.WholeSeries, false, default);
        s.Equal(0, lab.Stored(), "saving without notifying sends nothing");
        s.Equal("0 1 0", $"{(await calendar.EventsAsync(Ann, start.AddHours(1), start.AddHours(2), default)).Count} {(await calendar.EventsAsync(Ann, start.AddMinutes(59), start.AddHours(2), default)).Count} {(await calendar.EventsAsync(Ann, start.AddHours(-1), start, default)).Count}", "a window includes only events that overlap it");
        s.Equal(quiet.Id, (await calendar.EventByUidAsync(Ann, quiet.Uid, null, default))?.Id, "an event is found by its uid");

        await calendar.SaveEventAsync(Plan(Ann, "For ever", start, 15, "UTC", "FREQ=DAILY"), SeriesScope.WholeSeries, false, default);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s.Equal(7, (await Week(lab, Ann, start.AddYears(10))).Count, "an endless series can be read ten years on");
        s.Metric("A week, ten years into a daily series", watch.ElapsedMilliseconds + " ms");
        s.Equal(null, await calendar.EventByUidAsync(Ann, (await Week(lab, Ann, start.AddDays(2), 1)).Single().Uid, start.AddMinutes(1), default), "a time that isn't in the series isn't an occurrence");

        await calendar.SaveEventAsync(Plan(Ann, "Group", start.AddDays(20), 30, "UTC", null, "all@north.example"), SeriesScope.WholeSeries, true, default);
        var invited = (await Week(lab, Cat, start.AddDays(20), 1)).Single();
        await lab.Calendar(Cat).RespondAsync(Cat, invited.Uid, null, ResponseStatus.Accepted, null, true, null, default);
        s.Equal("all@north.example:NotResponded cat@north.example:Accepted", string.Join(' ', (await calendar.EventByUidAsync(Ann, invited.Uid, null, default))!.Attendees.Select(a => $"{a.Address.Address}:{a.Status}")), "a group member's answer is recorded under their own name");
        s.Equal("REPLY", string.Join(' ', lab.In(Ann).Select(Method)), "an organiser in the invited group gets the answers and no invitation");

        int nudged = 0;
        lab.As(Ann).Changed += _ => nudged++;
        lab.Clock.Set(start.AddMinutes(-16));
        await lab.Service.AdvanceAsync();
        int before = nudged;
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Equal("0 1", $"{before} {nudged}", "a meeting reminder is announced fifteen minutes before");
    }
}
