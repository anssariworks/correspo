using System.Net;
using System.Text.Json.Nodes;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>Times, days, patterns and single occurrences between Correspo and Microsoft's calendar. Nobody is invited here.</summary>
sealed class GraphOtherCalendarChecks : IChecks
{
    const string Dubai = "Asia/Dubai", London = "Europe/London";
    public string Area => "Microsoft calendar";
    public int Minimum => 144;

    public async Task RunAsync(Suite s)
    {
        await Clocks(s);
        await Days(s);
        await Patterns(s);
        await Refused(s);
        await Occurrences(s);
        await Series(s);
        await Details(s);
    }

    internal static CalendarEvent Plan(string title, DateTime wall, int minutes, string zone, string? rule = null, params string[] with)
    {
        var start = new DateTimeOffset(wall, TimeZoneInfo.FindSystemTimeZoneById(zone).GetUtcOffset(wall));
        return new()
        {
            Account = "ann", Id = "", Uid = $"{Guid.NewGuid():N}@cove.example", Title = title, Start = start, End = start.AddMinutes(minutes), TimeZone = zone, RecurrenceRule = rule,
            Attendees = [.. with.Select(a => new Attendee(new(a[..a.IndexOf('@')], a), false, ResponseStatus.NotResponded))]
        };
    }
    internal static Task<CalendarEvent> Save(OtherLab lab, CalendarEvent e, bool notify = false, SeriesScope scope = SeriesScope.WholeSeries, bool some = false) => lab.Calendar.SaveEventAsync(e, scope, notify, default, some);
    internal static Task<IReadOnlyList<CalendarEvent>> View(OtherLab lab, DateTime from, int days) => lab.Calendar.EventsAsync("ann", new(from, TimeSpan.Zero), new DateTimeOffset(from, TimeSpan.Zero).AddDays(days), default);
    static string Keys(JsonObject? body) => string.Join(' ', body!.Select(p => p.Key).Order(StringComparer.Ordinal));

    static async Task Clocks(Suite s)
    {
        var lab = new OtherLab();
        // The clocks in London go forward on 29 March 2026.
        var saved = await Save(lab, Plan("Weekly", new(2026, 3, 17, 10, 0, 0), 45, London, "FREQ=WEEKLY;BYDAY=TU;COUNT=4"));
        var sent = lab.Graph.Last("POST", "me/events").Body!;
        s.Equal("2026-03-17T10:00:00.0000000 GMT Standard Time", $"{sent["start"]!["dateTime"]} {sent["start"]!["timeZone"]}", "a time is sent as its own clock shows it, with the Windows name of the zone");
        s.Equal("2026-03-17 numbered 4 GMT Standard Time", $"{sent["recurrence"]!["range"]!["startDate"]} {sent["recurrence"]!["range"]!["type"]} {sent["recurrence"]!["range"]!["numberOfOccurrences"]} {sent["recurrence"]!["range"]!["recurrenceTimeZone"]}", "a series begins on the date of its first event, in its own zone");
        var all = await View(lab, new(2026, 3, 1), 60);
        s.Equal("17/03 10:00 +0, 24/03 10:00 +0, 31/03 10:00 +1, 07/04 10:00 +1", string.Join(", ", all.Select(e => $"{e.Start:dd'/'MM HH:mm} +{e.Start.Offset.Hours}")), "a weekly 10:00 stays 10:00 when the clocks change");
        s.Check(all.All(e => e.End - e.Start == TimeSpan.FromMinutes(45) && e.TimeZone == London), "each occurrence keeps its length and names its zone the IANA way");
        s.Check(all.All(e => e.Uid == saved.Uid && e.RecurrenceRule == "FREQ=WEEKLY;BYDAY=TU;COUNT=4" && e.Occurrence == e.Start && !e.IsException), "every occurrence names its series, its pattern and its own place in it");
        s.Equal(4, all.Select(e => e.Id).Distinct().Count(), "every occurrence has its own id");
        s.Check(lab.Graph.Last("GET", "calendarView").Query.Contains("startDateTime=2026-03-01T00:00:00Z&endDateTime=2026-04-30T00:00:00Z"), "the window is asked for in UTC");
        int masters = lab.Graph.Count("GET", "me/events/");
        await View(lab, new(2026, 3, 1), 60);
        s.Equal(masters, lab.Graph.Count("GET", "me/events/"), "the pattern of a series is asked for once and not with every drawing");

        // 01:30 comes twice in London on 25 October 2026. This is the first one, an hour before the other.
        var twice = Plan("Night", new(2026, 10, 25, 1, 30, 0), 60, London) with { Start = new(2026, 10, 25, 1, 30, 0, TimeSpan.FromHours(1)), End = new(2026, 10, 25, 1, 30, 0, TimeSpan.Zero) };
        var night = await Save(lab, twice);
        s.Equal((twice.Start, twice.End), (night.Start, night.End), "a time that comes twice when the clocks go back is the one that was meant");
        int changes = lab.Graph.Count("PATCH", "");
        await Save(lab, night);
        s.Equal(changes, lab.Graph.Count("PATCH", ""), "saving that event again changes nothing");

        lab.Graph.Put(new() { ["subject"] = "Old", ["start"] = Time("2026-05-04T08:00:00", "UTC"), ["end"] = Time("2026-05-04T09:00:00", "UTC"), ["originalStartTimeZone"] = "tzone://Microsoft/Custom", ["responseStatus"] = null });
        var old = (await View(lab, new(2026, 5, 4), 1)).Single();
        s.Equal("2026-05-04 12:00 Asia/Dubai", $"{old.Start:yyyy-MM-dd HH:mm} {old.TimeZone}", "a zone Outlook made up itself leaves the moment right and shows it on this PC's clock");
        s.Equal(1, (await View(lab, new(2026, 5, 4), 1)).Count, "a second look brings the same");
        lab.Graph.Put(new() { ["iCalUId"] = "planner-7@north.example", ["subject"] = "Imported", ["start"] = Time("2026-05-11T08:00:00", "UTC"), ["end"] = Time("2026-05-11T09:00:00", "UTC"), ["recurrence"] = new JsonObject { ["pattern"] = new JsonObject { ["type"] = "daily", ["interval"] = 1 }, ["range"] = new JsonObject { ["type"] = "numbered", ["numberOfOccurrences"] = 2, ["startDate"] = "2026-05-11" } } });
        s.Check((await View(lab, new(2026, 5, 11), 3)).All(e => e.Uid == "planner-7@north.example"), "occurrences name their series also when its Uid comes from another program");
        s.Equal(0, (await lab.Calendar.EventsAsync("ann", lab.Clock.Now, lab.Clock.Now, default)).Count, "an empty window brings nothing");

        var pages = new OtherLab(); pages.Graph.PageSize = 2;
        for (int i = 0; i < 5; i++) await Save(pages, Plan("Day " + i, new(2026, 3, 5 + i, 9, 0, 0), 30, Dubai));
        s.Equal("Day 0 Day 1 Day 2 Day 3 Day 4", string.Join(' ', (await View(pages, new(2026, 3, 1), 31)).Select(e => e.Title)), "a long list arrives whole, page by page and in order");
    }
    internal static JsonObject Time(string wall, string zone) => new() { ["dateTime"] = wall, ["timeZone"] = zone };

    static async Task Days(Suite s)
    {
        foreach (bool moved in new[] { false, true })
            foreach (var home in new[] { Dubai, "America/New_York", "Pacific/Auckland" })
            {
                var lab = new OtherLab(home); lab.Graph.MoveAllDay = moved; var way = $"{home}{(moved ? ", given as moments" : "")}";
                var fair = Plan("Fair", new(2026, 6, 3), 0, "Asia/Tokyo") with { AllDay = true }; fair = fair with { End = fair.Start.AddDays(2) };
                var saved = await Save(lab, fair);
                var sent = lab.Graph.Last("POST", "me/events").Body!;
                s.Equal("2026-06-03T00:00:00.0000000 2026-06-05T00:00:00.0000000 Tokyo Standard Time", $"{sent["start"]!["dateTime"]} {sent["end"]!["dateTime"]} {sent["end"]!["timeZone"]}", "whole days are sent from midnight to midnight: " + way);
                var seen = (await View(lab, new(2026, 6, 1), 7)).Single();
                s.Equal("True 2026-06-03 2026-06-05", $"{seen.AllDay} {seen.Start:yyyy-MM-dd} {seen.End:yyyy-MM-dd}", "whole days stay on their dates: " + way);
                await Save(lab, seen);
                s.Equal(0, lab.Graph.Count("PATCH", ""), "whole days saved unchanged are left alone: " + way);
            }
        var world = new OtherLab();
        var birthday = Plan("Birthday", new(2026, 6, 3), 1440, Dubai, "FREQ=YEARLY;BYMONTH=6;BYMONTHDAY=3") with { AllDay = true, ShowAs = BusyStatus.Free, ReminderMinutes = null };
        var made = await Save(world, birthday);
        s.Equal("false free", $"{world.Graph.Last("POST", "me/events").Body!["isReminderOn"]} {world.Graph.Last("POST", "me/events").Body!["showAs"]}", "no reminder and free time are said so");
        var next = await world.Calendar.EventByUidAsync("ann", made.Uid, new DateTimeOffset(2027, 6, 3, 0, 0, 0, TimeSpan.FromHours(-5)), default);
        s.Equal("2027-06-03", $"{next?.Occurrence:yyyy-MM-dd}", "one of the days is found by its date, whatever zone the question comes from");
        var gap = await Save(world, Plan("Beirut", new(2026, 3, 29), 1440, "Asia/Beirut") with { AllDay = true });
        s.Equal("2026-03-29 01:00 +03:00", gap.Start.ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture), "a day whose midnight is skipped by the clocks is still that day, from its first hour");
        // Two programs with different clock change rules can be an hour apart about where midnight is.
        world.Graph.MoveAllDay = true;
        world.Graph.Put(new() { ["subject"] = "Early", ["isAllDay"] = true, ["start"] = Time("2026-08-04T19:00:00", "UTC"), ["end"] = Time("2026-08-05T19:00:00", "UTC"), ["originalStartTimeZone"] = "Arabian Standard Time" });
        s.Equal("2026-08-05 2026-08-06", (await View(world, new(2026, 8, 4), 3)).Where(e => e.Title == "Early").Select(e => $"{e.Start:yyyy-MM-dd} {e.End:yyyy-MM-dd}").Single(), "a day that begins an hour early stays on its date");
    }

    static async Task Patterns(Suite s)
    {
        (string Rule, DateTime First, string Dates)[] both =
        [
            ("FREQ=DAILY", new(2026, 3, 3), "03/03 04/03 05/03"), ("FREQ=DAILY;INTERVAL=3;COUNT=5", new(2026, 3, 3), "03/03 06/03 09/03"), ("FREQ=WEEKLY;BYDAY=MO,WE,FR", new(2026, 3, 4), "04/03 06/03 09/03"),
            ("FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,TH;WKST=SU", new(2026, 3, 5), "05/03 15/03 19/03"), ("FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,TH", new(2026, 3, 5), "05/03 08/03 19/03"), ("FREQ=MONTHLY;BYMONTHDAY=15", new(2026, 3, 15), "15/03 15/04 15/05"),
            ("FREQ=MONTHLY;BYDAY=2TU", new(2026, 3, 10), "10/03 14/04 12/05"), ("FREQ=MONTHLY;BYDAY=-1FR", new(2026, 3, 27), "27/03 24/04 29/05"), ("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", new(2026, 3, 31), "31/03 30/04 29/05"),
            ("FREQ=MONTHLY;BYMONTHDAY=28,29,30,31;BYSETPOS=-1", new(2026, 1, 31), "31/01 28/02 31/03"), ("FREQ=MONTHLY;BYMONTHDAY=28,29,30;BYSETPOS=-1", new(2026, 1, 30), "30/01 28/02 30/03"), ("FREQ=YEARLY;BYMONTH=4;BYMONTHDAY=15", new(2026, 4, 15), "15/04 15/04 15/04"),
            ("FREQ=YEARLY;INTERVAL=2;BYMONTH=11;BYDAY=4TH", new(2026, 11, 26), "26/11 23/11 28/11"), ("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=28,29;BYSETPOS=-1", new(2026, 2, 28), "28/02 28/02 29/02"), ("FREQ=WEEKLY;BYDAY=TU;UNTIL=20260324T195959Z", new(2026, 3, 10), "10/03 17/03 24/03")
        ];
        foreach (var (rule, first, dates) in both)
        {
            var lab = new OtherLab();
            var saved = await Save(lab, Plan("Again", first.AddHours(10), 30, Dubai, rule));
            s.Equal(rule, (await lab.Calendar.EventByUidAsync("ann", saved.Uid, null, default))!.RecurrenceRule, "a pattern comes back as it was written: " + rule);
            s.Equal(dates, string.Join(' ', (await View(lab, first.AddDays(-1), 1900)).Take(3).Select(e => e.Start.ToString("dd'/'MM"))), "and falls on the same dates there: " + rule);
        }
        (string Written, DateTime First, string Read)[] equal =
        [
            ("BYDAY=TU;BYSETPOS=2;FREQ=MONTHLY", new(2026, 3, 10), "FREQ=MONTHLY;BYDAY=2TU"), ("FREQ=MONTHLY;BYMONTHDAY=-1", new(2026, 3, 31), "FREQ=MONTHLY;BYMONTHDAY=28,29,30,31;BYSETPOS=-1"), ("FREQ=WEEKLY", new(2026, 3, 11), "FREQ=WEEKLY;BYDAY=WE"),
            ("FREQ=YEARLY", new(2026, 7, 9), "FREQ=YEARLY;BYMONTH=7;BYMONTHDAY=9"), ("FREQ=DAILY;INTERVAL=1;WKST=SU", new(2026, 3, 11), "FREQ=DAILY")
        ];
        foreach (var (written, first, read) in equal)
        {
            var lab = new OtherLab(); var e = await Save(lab, Plan("Again", first.AddHours(10), 30, Dubai, written));
            s.Equal(read, e.RecurrenceRule, "a rule written differently means the same: " + written);
            await Save(lab, e with { RecurrenceRule = written });
            s.Equal(0, lab.Graph.Count("PATCH", ""), "and saving it again changes nothing: " + written);
        }
        // 10:00 in Dubai is 06:00 UTC.
        foreach (var (until, last) in new[] { ("20260331T060000Z", "2026-03-31"), ("20260331T055959Z", "2026-03-30"), ("20260331", "2026-03-31"), ("20260331T093000", "2026-03-30") })
        {
            var lab = new OtherLab(); await Save(lab, Plan("Until", new(2026, 3, 11, 10, 0, 0), 30, Dubai, "FREQ=DAILY;UNTIL=" + until));
            s.Equal(last, lab.Graph.Last("POST", "me/events").Body!["recurrence"]!["range"]!["endDate"]!.GetValue<string>(), "the last date is the last one an event can start on: " + until);
        }
    }

    static async Task Refused(Suite s)
    {
        var lab = new OtherLab(); var first = new DateTime(2026, 1, 31, 10, 0, 0);
        foreach (var rule in new[] { "FREQ=HOURLY", "FREQ=MONTHLY;BYDAY=5SA", "FREQ=MONTHLY;BYMONTHDAY=31", "FREQ=MONTHLY", "FREQ=MONTHLY;BYDAY=SA", "FREQ=MONTHLY;BYDAY=1SA,3SA", "FREQ=YEARLY;BYDAY=5SA", "FREQ=WEEKLY;BYDAY=SA;BYHOUR=9",
            "FREQ=YEARLY;BYMONTH=1,7;BYMONTHDAY=31", "FREQ=DAILY;BYDAY=SA,SU", "FREQ=MONTHLY;BYMONTHDAY=1,15", "FREQ=MONTHLY;BYMONTHDAY=30,31;BYSETPOS=-1", "FREQ=MONTHLY;BYMONTH=1;BYMONTHDAY=20" })
            s.Check((await Refusal(() => Save(lab, Plan("No", first, 30, Dubai, rule)))).StartsWith("NotSupported: Microsoft 365 can't"), "a pattern Microsoft doesn't have is refused: " + rule);
        s.Equal("NotSupported: Microsoft 365 can't leave out the years without a 29 February. Choose another day.", await Refusal(() => Save(lab, Plan("No", new(2028, 2, 29, 9, 0, 0), 30, Dubai, "FREQ=YEARLY"))), "29 February is refused with a sentence of its own");
        foreach (var rule in new[] { "FREQ=DAILY;COUNT=3;UNTIL=20260301", "FREQ=DAILY;UNTIL=20260101", "FREQ=WEEKLY;BYDAY=MO", "FREQ=DAILY;COUNT=0", "FREQ=DAILY;FREQ=WEEKLY", "nonsense" })
            s.Check((await Refusal(() => Save(lab, Plan("No", first, 30, Dubai, rule)))).StartsWith("Invalid: "), "a rule that makes no sense is refused: " + rule);
        s.Equal("Invalid: The end is before the start.", await Refusal(() => Save(lab, Plan("No", first, -30, Dubai))), "an end before the start is refused");
        s.Equal("Invalid: That time zone isn't known.", await Refusal(() => Save(lab, Plan("No", first, 30, Dubai) with { TimeZone = "Mars/Base" })), "an unknown zone is refused");
        s.Equal(0, lab.Graph.Count("POST", ""), "nothing refused was sent");
        s.Check((await Refusal(() => lab.Calendar.EventsAsync("someone", lab.Clock.Now, lab.Clock.Now.AddDays(1), default))).StartsWith("NotFound"), "a question about another account isn't answered from this one");
    }

    static async Task Occurrences(Suite s)
    {
        var lab = new OtherLab();
        var series = await Save(lab, Plan("Stand-up", new(2026, 3, 3, 9, 0, 0), 15, Dubai, "FREQ=DAILY;COUNT=10"));
        var third = (await View(lab, new(2026, 3, 1), 30))[2]; var original = third.Start;
        var moved = await Save(lab, third with { Start = original.AddHours(3), End = original.AddHours(4) }, scope: SeriesScope.ThisOccurrence);
        var patch = lab.Graph.Last("PATCH", "me/events/");
        s.Equal("end isAllDay start", Keys(patch.Body), "moving one occurrence sends its times and nothing else");
        s.Check(patch.Path.EndsWith("#20260305") && moved is { IsException: true, RecurrenceRule: "FREQ=DAILY;COUNT=10" } && moved.Occurrence == original && moved.Uid == series.Uid, "a moved occurrence is an exception that remembers its old place");
        var all = await View(lab, new(2026, 3, 1), 30);
        s.Equal("09:00 09:00 12:00 09:00 09:00 09:00 09:00 09:00 09:00 09:00", string.Join(' ', all.Select(e => e.Start.ToString("HH:mm"))), "the other occurrences stay where they were");
        s.Equal(1, all.Count(e => e.IsException), "only the changed one counts as an exception");
        await Save(lab, moved with { Start = original.AddDays(100), End = original.AddDays(100).AddHours(1) }, scope: SeriesScope.ThisOccurrence);
        s.Equal(original.AddDays(100), (await lab.Calendar.EventByUidAsync("ann", series.Uid, original, default))?.Start, "an occurrence is found by its old place, however far it was moved");
        await lab.Calendar.CancelEventAsync("ann", all[4].Id, all[4].Occurrence, SeriesScope.ThisOccurrence, false, null, default);
        s.Equal(8, (await View(lab, new(2026, 3, 1), 30)).Count, "deleting one occurrence leaves the others");
        s.Equal(null, await lab.Calendar.EventByUidAsync("ann", series.Uid, all[4].Occurrence, default), "a deleted occurrence isn't found again");
        s.Check((await Refusal(() => Save(lab, all[4], scope: SeriesScope.ThisOccurrence))).StartsWith("NotFound"), "a deleted occurrence can't be saved back into the series");
        // The id of the series and the place of the occurrence name it just as well.
        await lab.Calendar.CancelEventAsync("ann", series.Id, all[5].Occurrence, SeriesScope.ThisOccurrence, false, null, default);
        s.Equal(7, (await View(lab, new(2026, 3, 1), 30)).Count, "an occurrence can be named by its series and its time");
        await lab.Calendar.CancelEventAsync("ann", all[0].Id, null, SeriesScope.WholeSeries, false, null, default);
        s.Equal(0, (await View(lab, new(2026, 3, 1), 200)).Count, "the whole series goes, also when an occurrence was in hand");
        s.Equal("NotFound: That event is no longer in the calendar.", await Refusal(() => lab.Calendar.CancelEventAsync("ann", series.Id, null, SeriesScope.WholeSeries, false, null, default)), "deleting it once more says that it is gone");
    }

    static async Task Series(Suite s)
    {
        var lab = new OtherLab();
        var series = await Save(lab, Plan("Review", new(2026, 3, 17, 10, 0, 0), 60, London, "FREQ=WEEKLY;BYDAY=TU"));
        var fourth = (await View(lab, new(2026, 3, 1), 60))[3];
        await Save(lab, fourth with { Title = "Design review" });
        var patch = lab.Graph.Last("PATCH", "me/events/");
        s.Equal($"subject {series.Id}", $"{Keys(patch.Body)} {patch.Path["me/events/".Length..]}", "a change to the whole series goes to the series, and is only what changed");
        // The fourth one is in summer time. Half an hour later there is half an hour later everywhere.
        await Save(lab, fourth with { Title = "Design review", Start = fourth.Start.AddMinutes(30), End = fourth.End.AddMinutes(30) });
        var after = await View(lab, new(2026, 3, 1), 60);
        s.Equal("17/03 10:30, 24/03 10:30, 31/03 10:30, 07/04 10:30", string.Join(", ", after.Take(4).Select(e => e.Start.ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture))), "moving the series by one of its occurrences moves all of them on the wall clock");
        // From winter time into summer time: a week later is a week later on the wall clock, though an hour less has passed.
        var second = after[1];
        await Save(lab, second with { Start = after[2].Start, End = after[2].End });
        s.Equal("24/03 10:30, 31/03 10:30", string.Join(", ", (await View(lab, new(2026, 3, 1), 60)).Take(2).Select(e => e.Start.ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture))), "a series moved across a clock change keeps its time of day");
        second = (await View(lab, new(2026, 3, 1), 60))[0];
        await Save(lab, second with { Start = second.Start.AddDays(-7), End = second.End.AddDays(-7) });
        var whole = (await lab.Calendar.EventByUidAsync("ann", series.Uid, null, default))!;
        s.Equal((null, "FREQ=WEEKLY;BYDAY=TU", "Design review"), (whole.Occurrence, whole.RecurrenceRule, whole.Title), "asked for without a time, the series itself answers");
        await View(lab, new(2026, 3, 1), 60); // The calendar behind the window has drawn the old pattern.
        await Save(lab, whole with { RecurrenceRule = "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU" });
        s.Equal("recurrence", Keys(lab.Graph.Last("PATCH", "me/events/").Body), "a new pattern is sent alone");
        s.Equal("17/03 31/03 14/04", string.Join(' ', (await View(lab, new(2026, 3, 1), 60)).Take(3).Select(e => e.Start.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture))), "the new pattern is drawn at once");
        s.Check((await View(lab, new(2026, 3, 1), 60)).All(e => e.RecurrenceRule == "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU"), "and every occurrence names it");
        lab.Graph.Events[series.Id]["recurrence"]!["pattern"]!["interval"] = 3;
        s.Equal("FREQ=WEEKLY;INTERVAL=3;BYDAY=TU", (await lab.Calendar.EventByUidAsync("ann", series.Uid, whole.Start, default))!.RecurrenceRule, "an occurrence about to be changed has the pattern of this moment, also after a change in Outlook");
        var once = await Save(lab, (await lab.Calendar.EventByUidAsync("ann", series.Uid, null, default))! with { RecurrenceRule = null });
        s.Equal((null, 1), (once.RecurrenceRule, (await View(lab, new(2026, 3, 1), 90)).Count), "a series can become a single event");
        var again = await Save(lab, once with { RecurrenceRule = "FREQ=DAILY;COUNT=2" });
        s.Equal(2, (await View(lab, new(2026, 3, 1), 90)).Count, "a single event can become a series");

        lab.Graph.Events[again.Id]["recurrence"]!["pattern"]!["type"] = "lunar";
        var foreign = (await lab.Calendar.EventByUidAsync("ann", again.Uid, null, default))!;
        s.Check(foreign.RecurrenceRule != null, "a pattern that is new to Correspo still counts as repeating");
        await Save(lab, foreign with { Title = "Moon" });
        s.Equal("lunar", lab.Graph.Events[again.Id]["recurrence"]!["pattern"]!["type"]!.GetValue<string>(), "a new title leaves such a pattern alone");
        s.Check((await Refusal(() => Save(lab, foreign with { Title = "Moon", Start = foreign.Start.AddHours(1), End = foreign.End.AddHours(1) }))).StartsWith("NotSupported"), "a new time for it is refused, because the pattern would have to be written again");
    }

    static async Task Details(Suite s)
    {
        var lab = new OtherLab(); const string Text = "<p dir=\"rtl\">جدول الأعمال</p><p>Second <b>line</b></p>";
        var e = await Save(lab, Plan("مراجعة", new(2026, 3, 9, 14, 0, 0), 30, Dubai) with { Location = "Room 3", BodyHtml = Text, Private = true, ShowAs = BusyStatus.WorkingElsewhere, ReminderMinutes = 60 });
        s.Equal(("مراجعة", "Room 3", true, BusyStatus.WorkingElsewhere, 60, ResponseStatus.None), (e.Title, e.Location, e.Private, e.ShowAs, e.ReminderMinutes, e.MyResponse), "title, place, privacy, time shown and reminder come back");
        s.Check(e.BodyHtml.Contains(Text) && e.BodyHtml.StartsWith("<html>"), "the description comes back in the service's own wrapping");
        await Save(lab, e); await Save(lab, e with { BodyHtml = Text });
        s.Equal(0, lab.Graph.Count("PATCH", ""), "neither its wrapping nor the original text counts as a change");
        await Save(lab, e with { BodyHtml = Text.Replace("<b>line</b>", "line") });
        s.Equal("body singleValueExtendedProperties", Keys(lab.Graph.Last("PATCH", "").Body), "a change of looks alone is still saved");
        await Save(lab, e with { BodyHtml = "" });
        s.Equal("", (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!.BodyHtml, "an emptied description is empty");
        lab.Graph.Events[e.Id]["sensitivity"] = "confidential";
        await Save(lab, (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))! with { Title = "Other" });
        s.Equal("confidential", lab.Graph.Events[e.Id]["sensitivity"]!.GetValue<string>(), "confidential isn't weakened to private by another change");

        var call = await Save(lab, Plan("Call", new(2026, 3, 10, 14, 0, 0), 30, Dubai) with { OnlineMeetingUrl = "https://meet.cove.example/join/77", BodyHtml = "<p>Agenda</p>" });
        s.Equal("true teamsForBusiness", $"{lab.Graph.Last("POST", "me/events").Body!["isOnlineMeeting"]} {lab.Graph.Last("POST", "me/events").Body!["onlineMeetingProvider"]}", "a link on a new event asks for a Teams meeting");
        s.Equal("https://teams.example/join/1", call.OnlineMeetingUrl, "the address is the one Microsoft gives");
        int changes = lab.Graph.Count("PATCH", "");
        await Save(lab, call); await Save(lab, call with { Id = "", Uid = SavedUid(lab, call), OnlineMeetingUrl = "https://meet.cove.example/join/77", BodyHtml = "<p>Agenda</p>" });
        s.Equal((changes, 3), (lab.Graph.Count("PATCH", ""), lab.Graph.Count("POST", "me/events") + 1), "the joining details below the description don't count as a change");
        s.Check((await Refusal(() => Save(lab, call with { OnlineMeetingUrl = null }))).StartsWith("NotSupported: Microsoft 365 can't turn a Teams meeting back"), "a Teams meeting can't be turned back, and that is said");
        s.Check((await Refusal(() => Save(lab, call with { BodyHtml = "<p>New agenda</p>" }))).StartsWith("Invalid: The description has to keep the Teams joining details"), "a description that would lose the joining details is refused");
        await Save(lab, call with { BodyHtml = call.BodyHtml.Replace("Agenda", "New agenda") });
        s.Check((await lab.Calendar.EventByUidAsync("ann", call.Uid, null, default))!.BodyHtml.Contains("New agenda"), "with them it is saved");

        var gone = (await View(lab, new(2026, 3, 9), 1)).Single();
        await lab.Calendar.CancelEventAsync("ann", gone.Id, null, SeriesScope.WholeSeries, false, null, default);
        var back = await Save(lab, gone with { Occurrence = null });
        s.Equal(("Other", 1), (back.Title, (await View(lab, new(2026, 3, 9), 1)).Count), "undoing a deletion puts the event back once");
        s.Equal(back.Id, (await Save(lab, gone with { Occurrence = null })).Id, "undoing it twice still leaves one");
        lab.Graph.Refuse = a => a.Path == "me/calendarView" ? HttpStatusCode.Forbidden : null;
        s.Check((await Refusal(() => View(lab, new(2026, 3, 1), 9))).StartsWith("AccessDenied: Your organisation hasn't allowed"), "a calendar the organisation keeps closed says so");
    }
    internal static string SavedUid(OtherLab lab, CalendarEvent e) => lab.Graph.Events[e.Id]["singleValueExtendedProperties"]!.AsArray().First(p => p!["id"]!.GetValue<string>().EndsWith("CorrespoUid"))!["value"]!.GetValue<string>();
}
