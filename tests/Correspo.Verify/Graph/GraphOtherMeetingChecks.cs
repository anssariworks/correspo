using System.Text.Json.Nodes;
using static Correspo.Verify.GraphOtherCalendarChecks;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>Everything that reaches other people: judged by the list of messages the stand-in would have sent.</summary>
sealed class GraphOtherMeetingChecks : IChecks
{
    const string Dubai = "Asia/Dubai", Bob = "bob@cove.example", Eve = "eve@north.example";
    static readonly DateTime Day = new(2026, 3, 10, 14, 0, 0);
    public string Area => "Microsoft meetings";
    public int Minimum => 76;

    public async Task RunAsync(Suite s)
    {
        await Inviting(s);
        await LostInvitations(s);
        await Changing(s);
        await Together(s);
        await Cancelling(s);
        await Answering(s);
        await LostAnswers(s);
        await Free(s);
    }

    static string Told(OtherLab lab) { var all = string.Join(", ", lab.Graph.Mails); lab.Graph.Mails.Clear(); return all; }
    static void Heal(OtherLab lab) => lab.Graph.Trouble = _ => Mishap.None;
    static Func<FakeGraphOther.Asked, Mishap> On(string method, Mishap what) => a => a.Method == method ? what : Mishap.None;

    static async Task Inviting(Suite s)
    {
        var lab = new OtherLab(); var plan = Plan("Review", Day, 45, Dubai, null, Bob, Eve, "ann@cove.example");
        plan = plan with { Attendees = [plan.Attendees[0], plan.Attendees[1] with { Optional = true }, plan.Attendees[2], new(new("Room 3", "room3@cove.example"), false, ResponseStatus.None, true), plan.Attendees[0]] };
        s.Equal("NotSupported: Microsoft 365 invites everyone in a meeting as soon as it is saved. Send the invitations, or save it without people.", await Refusal(() => Save(lab, plan)), "a meeting that shouldn't be sent is refused instead of sent in silence");
        s.Equal(0, lab.Graph.Count("POST", ""), "and nothing of it reaches the service");
        var saved = await Save(lab, plan, true);
        s.Equal($"invite {Bob}, invite {Eve}, invite room3@cove.example", Told(lab), "each person is invited once, and the organiser isn't");
        s.Equal("required optional resource", string.Join(' ', lab.Graph.Last("POST", "me/events").Body!["attendees"]!.AsArray().Select(a => a!["type"])), "required, optional and rooms are told apart");
        s.Equal((ResponseStatus.Organizer, "ann@cove.example", 3), (saved.MyResponse, saved.Organizer.Address, saved.Attendees.Count), "the user is the organiser of what they made");
        s.Equal("AccessDenied: You can only organise meetings from your own calendar.", await Refusal(() => Save(lab, Plan("Theirs", Day, 30, Dubai) with { Organizer = new("Bob", Bob) })), "a meeting can't be made in somebody else's name");
        await Save(lab, plan, true);
        s.Equal(("", 1), (Told(lab), lab.Graph.Events.Count), "saving the same new meeting again invites nobody and makes nothing");
        // The Uid Correspo made up leads to the event as well as Microsoft's own.
        s.Equal((saved.Id, saved.Id), ((await lab.Calendar.EventByUidAsync("ann", plan.Uid, null, default))?.Id, (await lab.Calendar.EventByUidAsync("ann", saved.Uid, null, default))?.Id), "the meeting is found by either Uid");
        s.Equal(null, await lab.Calendar.EventByUidAsync("ann", "o'neil@north.example", null, default), "an unknown Uid with a quotation mark finds nothing and breaks nothing");
    }

    static async Task LostInvitations(Suite s)
    {
        var lab = new OtherLab(); var plan = Plan("Lost", Day, 30, Dubai, null, Bob);
        lab.Graph.Trouble = On("POST", Mishap.After);
        var saved = await Save(lab, plan, true);
        s.Equal(($"invite {Bob}", 1, 1), (Told(lab), lab.Graph.Count("POST", ""), lab.Graph.Events.Count), "an invitation whose answer was lost is found and not sent again");
        s.Equal("Lost", saved.Title, "and the meeting comes back as saved");

        lab = new(); lab.Graph.Trouble = a => a.Method == "POST" && lab.Graph.Count("POST", "") == 1 ? Mishap.Gone : Mishap.None;
        await Save(lab, plan, true);
        s.Equal(($"invite {Bob}", 2), (Told(lab), lab.Graph.Count("POST", "")), "an invitation that never arrived is sent once more");
        s.Equal(1, lab.Graph.Requests.Where(r => r.Method == "POST").Select(r => r.Body!["transactionId"]!.GetValue<string>()).Distinct().Count(), "both attempts carry the same ticket, so the service can turn away the second");

        // It did arrive, but the search doesn't see it yet. Only the ticket can keep the second attempt from inviting again.
        lab = new(); lab.Graph.Behind = true; lab.Graph.Trouble = a => a.Method == "POST" && lab.Graph.Count("POST", "") == 1 ? Mishap.After : Mishap.None;
        await Save(lab, plan, true);
        s.Equal(($"invite {Bob}", 2, 1), (Told(lab), lab.Graph.Count("POST", ""), lab.Graph.Events.Count), "an invitation the search can't see yet isn't sent twice, thanks to its ticket");

        lab = new(); bool late = true; lab.Graph.Trouble = a => a.Method == "POST" && lab.Graph.Count("POST", "") == 1 ? Mishap.After : Mishap.None;
        lab.Graph.Refuse = a => a.Method == "GET" && late && a.Query.Contains("CorrespoUid") && lab.Graph.Count("POST", "") == 1 ? System.Net.HttpStatusCode.NotFound : null;
        await Refusal(() => Save(lab, plan, true)); late = false;
        await Save(lab, plan, true);
        s.Equal(($"invite {Bob}", 1), (Told(lab), lab.Graph.Events.Count), "a second attempt after an unclear search invites nobody twice");

        lab = new(); lab.Graph.Trouble = a => a.Method == "POST" ? Mishap.After : lab.Graph.Count("POST", "") > 0 ? Mishap.Before : Mishap.None;
        s.Check((await Refusal(() => Save(lab, plan, true))).StartsWith("Offline"), "when nobody can say what happened, that is reported");
        s.Equal(1, lab.Graph.Count("POST", ""), "and nothing is repeated blindly");
        Heal(lab); lab.Graph.Behind = true;
        await Save(lab, plan, true); lab.Graph.Behind = false;
        s.Equal(($"invite {Bob}", 1), (Told(lab), lab.Graph.Events.Count), "pressing Send again then invites nobody twice, even before a search can find the meeting");
        await Save(lab, plan with { Title = "Lost and changed" }, true);
        s.Equal(($"update {Bob}", "Lost and changed", 1), (Told(lab), lab.Graph.Events.Values.Single()["subject"]!.GetValue<string>(), lab.Graph.Events.Count), "pressing it again after a change updates the meeting that is there");

        lab = new(); lab.Graph.Trouble = On("POST", Mishap.Before);
        s.Check((await Refusal(() => Save(lab, plan, true))).StartsWith("Offline"), "without a connection nothing is sent");
        Heal(lab); await Save(lab, plan, true);
        s.Equal($"invite {Bob}", Told(lab), "and later it is sent once");
        var both = new OtherLab(); both.Graph.Slow = TimeSpan.FromMilliseconds(20);
        await Task.WhenAll(Save(both, plan, true), Save(both, plan, true));
        s.Equal(($"invite {Bob}", 1), (Told(both), both.Graph.Count("POST", "")), "two saves at the same moment make one meeting");
    }

    static async Task Changing(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob, Eve), true); Told(lab);
        s.Check((await Refusal(() => Save(lab, e with { Title = "New" }))).StartsWith("NotSupported: Microsoft 365 always tells the people in a meeting about a change."), "a change nobody should hear of is refused");
        s.Equal(0, lab.Graph.Count("PATCH", ""), "and isn't sent");
        await Save(lab, e with { BodyHtml = "<p><br></p>" }, true);
        s.Equal(("", 0), (Told(lab), lab.Graph.Count("PATCH", "")), "the empty paragraph an editor leaves isn't a change that everyone hears of");
        e = await Save(lab, e with { Title = "New" }, true);
        s.Equal($"update {Bob}, update {Eve}", Told(lab), "a new title goes to everyone");
        await Save(lab, e with { ShowAs = BusyStatus.OutOfOffice, ReminderMinutes = null, Private = true });
        s.Equal(("", "isReminderOn sensitivity showAs"), (Told(lab), string.Join(' ', lab.Graph.Last("PATCH", "").Body!.Select(p => p.Key).Order(StringComparer.Ordinal))), "the user's own settings are saved without a word to the others");
        e = (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!;
        await Save(lab, e with { Attendees = [.. e.Attendees, new(new("Kim", "kim@north.example"), false, ResponseStatus.None)] }, true, some: true);
        s.Equal("invite kim@north.example", Told(lab), "one more person is invited without telling the others");
        e = (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!;
        await Save(lab, e with { Attendees = [.. e.Attendees.Where(a => !a.Address.Same(Eve))] }, true, some: true);
        s.Equal($"cancel {Eve}", Told(lab), "somebody taken out hears of it alone");
        e = (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!; string Lines(string told) => string.Join(", ", told.Split(", ").Order(StringComparer.Ordinal));
        await Save(lab, e with { Attendees = [.. e.Attendees, new(new("Lou", "lou@north.example"), false, ResponseStatus.None)] }, true);
        s.Equal($"invite lou@north.example, update {Bob}, update kim@north.example", Lines(Told(lab)), "everyone hears of a new person when the organiser wants that");
        e = (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!; await Save(lab, e with { Attendees = [.. e.Attendees.Where(a => !a.Address.Same("lou@north.example"))] }, true, some: true); s.Equal("cancel lou@north.example", Told(lab), "and the new person can be taken out again alone");
        e = (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!;

        lab.Graph.Trouble = On("PATCH", Mishap.After);
        var moved = await Save(lab, e with { Start = e.Start.AddHours(1), End = e.End.AddHours(1), BodyHtml = "<p>Later</p>" }, true); Heal(lab);
        s.Equal(($"update {Bob}, update kim@north.example", e.Start.AddHours(1)), (Told(lab), moved.Start), "an update whose answer was lost is recognised as done");
        lab.Graph.Trouble = On("PATCH", Mishap.Gone); var next = moved with { Title = "Once" };
        s.Check((await Refusal(() => Save(lab, next, true))).StartsWith("Offline"), "an update that never arrived is reported"); Heal(lab);
        await Save(lab, next, true); await Save(lab, next, true);
        s.Equal($"update {Bob}, update kim@north.example", Told(lab), "and goes out once when it is sent again and again");

        var series = await Save(lab, Plan("Weekly", Day, 30, Dubai, "FREQ=WEEKLY;BYDAY=TU;COUNT=4", Bob), true); Told(lab);
        var second = (await View(lab, Day.Date, 20)).Where(x => x.Uid == series.Uid).ElementAt(1);
        await Save(lab, second with { Location = "Room 9" }, true, SeriesScope.ThisOccurrence);
        s.Equal(($"update {Bob}", "Room 9", ""), (Told(lab), (await lab.Calendar.EventByUidAsync("ann", series.Uid, second.Occurrence, default))!.Location, (await lab.Calendar.EventByUidAsync("ann", series.Uid, null, default))!.Location), "one occurrence of a meeting changes alone");
    }

    /// <summary>People and one's own settings changed in one go, when only those who came or went are to hear of it. Microsoft keeps quiet towards the others only for a request with nothing but the people in it.</summary>
    static async Task Together(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob, Eve), true); Told(lab); int sent = lab.Graph.Count("PATCH", "");
        var saved = await Save(lab, e with { Attendees = [.. e.Attendees, new(new("Kim", "kim@north.example"), false, ResponseStatus.None)], ReminderMinutes = 5, ShowAs = BusyStatus.Free }, true, some: true);
        s.Equal("invite kim@north.example", Told(lab), "with a new reminder in the same go, still only the new person hears of it");
        s.Equal((2, 3, 5, BusyStatus.Free), (lab.Graph.Count("PATCH", "") - sent, saved.Attendees.Count, saved.ReminderMinutes ?? 0, saved.ShowAs), "the people go in a request of their own, and the settings after them");
    }

    static async Task Cancelling(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob), true); Told(lab);
        s.Check((await Refusal(() => lab.Calendar.CancelEventAsync("ann", e.Id, null, SeriesScope.WholeSeries, false, null, default))).StartsWith("NotSupported: Microsoft 365 always tells the people in a meeting when it is cancelled."), "cancelling in silence is refused");
        s.Equal(("", 1), (Told(lab), lab.Graph.Events.Count), "and leaves the meeting there");
        lab.Graph.Trouble = On("POST", Mishap.After);
        await lab.Calendar.CancelEventAsync("ann", e.Id, null, SeriesScope.WholeSeries, true, "Sorry", default); Heal(lab);
        s.Equal(($"cancel {Bob}, comment: Sorry", 0), (Told(lab), lab.Graph.Events.Count), "a cancellation carries its comment and counts as done although the answer was lost");
        e = await Save(lab, Plan("Unclear", Day, 45, Dubai, null, Bob), true); Told(lab); int posts = lab.Graph.Count("POST", "/cancel");
        lab.Graph.Trouble = a => a.Method == "POST" ? Mishap.Gone : lab.Graph.Count("POST", "/cancel") > posts ? Mishap.Before : Mishap.None;
        s.Check((await Refusal(() => lab.Calendar.CancelEventAsync("ann", e.Id, null, SeriesScope.WholeSeries, true, null, default))).StartsWith("Offline"), "a cancellation nobody can look into isn't called done"); Heal(lab);
        e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob), true); Told(lab);
        lab.Graph.Trouble = On("POST", Mishap.Gone);
        s.Check((await Refusal(() => lab.Calendar.CancelEventAsync("ann", e.Id, null, SeriesScope.WholeSeries, true, null, default))).StartsWith("Offline"), "a cancellation that never arrived is reported"); Heal(lab);
        var series = await Save(lab, Plan("Weekly", Day, 30, Dubai, "FREQ=WEEKLY;BYDAY=TU;COUNT=4", Bob), true); Told(lab);
        var second = (await View(lab, Day.Date, 30)).Where(x => x.Uid == series.Uid).ElementAt(1);
        await lab.Calendar.CancelEventAsync("ann", second.Id, second.Occurrence, SeriesScope.ThisOccurrence, true, null, default);
        s.Equal(($"cancel {Bob}", 3), (Told(lab), (await View(lab, Day.Date, 30)).Count(x => x.Uid == series.Uid)), "one occurrence of a meeting is cancelled alone");
    }

    /// <summary>A meeting Bob organised, as it lies in Ann's calendar.</summary>
    static string FromBob(OtherLab lab, string uid, JsonObject? recurrence = null) => lab.Graph.Put(new()
    {
        ["iCalUId"] = uid, ["subject"] = "Bob's", ["isOrganizer"] = false, ["organizer"] = new JsonObject { ["emailAddress"] = new JsonObject { ["name"] = "Bob", ["address"] = Bob } }, ["showAs"] = "tentative", ["recurrence"] = recurrence,
        ["start"] = Time("2026-03-10T14:00:00", "Arabian Standard Time"), ["end"] = Time("2026-03-10T15:00:00", "Arabian Standard Time"), ["isReminderOn"] = true, ["reminderMinutesBeforeStart"] = 15,
        ["singleValueExtendedProperties"] = new JsonArray(new JsonObject { ["id"] = "Integer {00062002-0000-0000-C000-000000000046} Id 0x8201", ["value"] = "3" }),
        ["attendees"] = new JsonArray(new[] { Self, Eve }.Select(a => (JsonNode)new JsonObject { ["type"] = "required", ["status"] = new JsonObject { ["response"] = "none" }, ["emailAddress"] = new JsonObject { ["address"] = a, ["name"] = a } }).ToArray())
    });
    static Task<CalendarEvent> Respond(OtherLab lab, string uid, ResponseStatus r, string? comment = null, bool send = true, (DateTimeOffset, DateTimeOffset)? proposed = null, DateTimeOffset? occurrence = null) =>
        lab.Calendar.RespondAsync("ann", uid, occurrence, r, comment, send, proposed, default);

    static async Task Answering(Suite s)
    {
        var lab = new OtherLab(); var uid = FakeGraphOther.Uid(900); var id = FromBob(lab, uid);
        var e = (await lab.Calendar.EventByUidAsync("ann", uid, null, default))!;
        s.Equal((ResponseStatus.NotResponded, Bob, 2, 3), (e.MyResponse, e.Organizer.Address, e.Attendees.Count, e.Sequence), "an invitation shows its organiser, its people, how often it was sent and that it waits for an answer");
        var accepted = await Respond(lab, uid, ResponseStatus.Accepted, "See you there");
        s.Equal(("accept: See you there", ResponseStatus.Accepted, BusyStatus.OutOfOffice), (Told(lab), accepted.MyResponse, accepted.ShowAs), "accepting tells the organiser, and the time is shown as they wished");
        await Respond(lab, uid, ResponseStatus.Tentative, "Not said", false);
        s.Equal(("", false), (Told(lab), lab.Graph.Last("POST", "tentativelyAccept").Body!.ContainsKey("comment")), "an answer without a message tells nobody, and leaves no comment on the way");
        var time = new DateTimeOffset(2026, 3, 11, 9, 0, 0, TimeSpan.Zero);
        await Respond(lab, uid, ResponseStatus.Tentative, null, true, (time, time.AddHours(1)));
        s.Equal("tentativelyAccept: 2026-03-11T13:00:00 Arabian Standard Time", Told(lab), "a proposed time is given in the meeting's own zone");
        s.Check((await Refusal(() => Respond(lab, uid, ResponseStatus.Accepted, null, true, (time, time.AddHours(1))))).StartsWith("NotSupported: Microsoft 365 sends a proposed time only with"), "accepting and proposing at once is refused, because the proposal would be lost");
        s.Check((await Refusal(() => Respond(lab, uid, ResponseStatus.Tentative, null, false, (time, time.AddHours(1))))).StartsWith("Invalid: A proposed time has to be sent"), "a proposal without a message is refused");
        lab.Graph.Events[id]["allowNewTimeProposals"] = false;
        s.Check((await Refusal(() => Respond(lab, uid, ResponseStatus.Tentative, null, true, (time, time.AddHours(1))))).StartsWith("NotSupported: The organiser of this meeting doesn't take proposals"), "an organiser who takes no proposals gets none");
        s.Equal("AccessDenied: Only the organiser can change this meeting. You can propose a new time instead.", await Refusal(() => Save(lab, e with { Title = "Mine" }, true)), "an attendee can't change the meeting");
        var own = await Save(lab, (await lab.Calendar.EventByUidAsync("ann", uid, null, default))! with { ReminderMinutes = 5, ShowAs = BusyStatus.Free });
        s.Equal((5, BusyStatus.Free, ""), (own.ReminderMinutes, own.ShowAs, Told(lab)), "but can change their own reminder and how the time is shown");
        var declined = await Respond(lab, uid, ResponseStatus.Declined, "Away");
        s.Equal(("decline: Away", ResponseStatus.Declined, BusyStatus.Free, 0), (Told(lab), declined.MyResponse, declined.ShowAs, (await View(lab, Day.Date, 1)).Count), "a declined meeting leaves the calendar and is told");
        s.Equal("NotFound: That event is no longer in the calendar.", await Refusal(() => Respond(lab, uid, ResponseStatus.Accepted)), "after that there is nothing left to answer");
        lab.Graph.Events[FromBob(lab, FakeGraphOther.Uid(905))]["responseStatus"]!["response"] = "declined";
        s.Equal(0, (await View(lab, Day.Date, 1)).Count, "a declined meeting that Outlook keeps isn't shown");

        var mine = await Save(lab, Plan("Mine", Day.AddDays(9), 30, Dubai, null, Bob), true); Told(lab);
        s.Equal("Invalid: You're the organiser of this meeting.", await Refusal(() => Respond(lab, mine.Uid, ResponseStatus.Accepted)), "nobody answers their own invitation");
        lab.Graph.Events[FromBob(lab, FakeGraphOther.Uid(901))]["isCancelled"] = true;
        s.Equal("Invalid: This meeting was cancelled.", await Refusal(() => Respond(lab, FakeGraphOther.Uid(901), ResponseStatus.Accepted)), "a cancelled meeting takes no answers");
        var off = (await lab.Calendar.EventByUidAsync("ann", FakeGraphOther.Uid(901), null, default))!;
        await lab.Calendar.CancelEventAsync("ann", off.Id, null, SeriesScope.WholeSeries, true, null, default);
        var quiet = FromBob(lab, FakeGraphOther.Uid(902)); await lab.Calendar.CancelEventAsync("ann", quiet, null, SeriesScope.WholeSeries, false, null, default);
        s.Equal("", Told(lab), "removing a cancelled meeting, or deleting without telling, tells nobody");
        var loud = FromBob(lab, FakeGraphOther.Uid(903)); await lab.Calendar.CancelEventAsync("ann", loud, null, SeriesScope.WholeSeries, true, "No time", default);
        s.Equal(("decline: No time", false), (Told(lab), lab.Graph.Events.ContainsKey(loud)), "declining and deleting tells the organiser");

        var weekly = FakeGraphOther.Uid(904); FromBob(lab, weekly, new() { ["pattern"] = new JsonObject { ["type"] = "weekly", ["interval"] = 1, ["daysOfWeek"] = new JsonArray("tuesday") }, ["range"] = new JsonObject { ["type"] = "noEnd", ["startDate"] = "2026-03-10" } });
        var third = new DateTimeOffset(2026, 3, 24, 14, 0, 0, TimeSpan.FromHours(4));
        await Respond(lab, weekly, ResponseStatus.Accepted, occurrence: third);
        s.Equal("NotResponded NotResponded Accepted NotResponded", string.Join(' ', (await View(lab, Day.Date, 24)).Where(x => x.Uid == weekly).Select(x => x.MyResponse)), "one occurrence of a series is answered alone");
        // Invited to one date of somebody's series only: Exchange writes that date into the Uid, and the invitation doesn't.
        FromBob(lab, "040000008200E00074C5B7101A82E00807EA030A00000777ABCDEF");
        s.Equal("Bob's", (await lab.Calendar.EventByUidAsync("ann", FakeGraphOther.Uid(0x777), new DateTimeOffset(2026, 3, 10, 14, 0, 0, TimeSpan.FromHours(4)), default))?.Title, "an invitation to a single date of a series finds its event");
    }

    static async Task LostAnswers(Suite s)
    {
        var uid = FakeGraphOther.Uid(910);
        foreach (var (response, mail) in new[] { (ResponseStatus.Accepted, "accept: Yes"), (ResponseStatus.Declined, "decline: Yes") })
        {
            var lab = new OtherLab(); FromBob(lab, uid); lab.Graph.Trouble = On("POST", Mishap.After);
            var done = await Respond(lab, uid, response, "Yes");
            s.Equal((mail, response), (Told(lab), done.MyResponse), $"a lost answer to “{response}” is found in the calendar");

            lab = new(); FromBob(lab, uid); lab.Graph.Trouble = a => a.Method == "POST" ? Mishap.After : lab.Graph.Count("POST", "") > 0 ? Mishap.Before : Mishap.None;
            s.Check((await Refusal(() => Respond(lab, uid, response, "Yes"))).StartsWith("Offline"), $"when it can't be found out, that is reported: {response}"); Heal(lab);
            done = await Respond(lab, uid, response, "Yes");
            s.Equal((mail, response, 1), (Told(lab), done.MyResponse, lab.Graph.Count("POST", "")), $"answering again then tells the organiser nothing twice: {response}");

            lab = new(); FromBob(lab, uid); lab.Graph.Trouble = On("POST", Mishap.Gone);
            s.Check((await Refusal(() => Respond(lab, uid, response, "Yes"))).StartsWith("Offline"), $"an answer that never arrived is reported: {response}"); Heal(lab); await Respond(lab, uid, response, "Yes");
            s.Equal(mail, Told(lab), $"an answer that never arrived is given once: {response}");
        }
        var twice = new OtherLab(); FromBob(twice, uid); await Respond(twice, uid, ResponseStatus.Accepted, "Yes"); await Respond(twice, uid, ResponseStatus.Accepted, "Yes, and I bring cake");
        s.Equal("accept: Yes, accept: Yes, and I bring cake", Told(twice), "the same answer given again on purpose is sent again");
        twice.Graph.Trouble = On("POST", Mishap.Gone);
        s.Check((await Refusal(() => Respond(twice, uid, ResponseStatus.Accepted, "And tea"))).StartsWith("Offline"), "an older answer of the same kind isn't taken for the new one"); Heal(twice);
        await Respond(twice, uid, ResponseStatus.Accepted, "And tea");
        s.Equal("accept: And tea", Told(twice), "so the new one still goes out");
    }

    static async Task Free(Suite s)
    {
        var lab = new OtherLab(); var from = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromHours(4));
        static JsonObject Slot(string start, string end, string status) => new() { ["start"] = Time(start, "UTC"), ["end"] = Time(end, "UTC"), ["status"] = status };
        lab.Graph.Schedules[Bob] = new() { ["scheduleId"] = "Bob@cove.example", ["scheduleItems"] = new JsonArray(Slot("2026-03-02T06:00:00.0000000", "2026-03-02T07:00:00.0000000", "busy"), Slot("2026-03-02T08:00:00", "2026-03-02T09:00:00", "free"), Slot("2026-03-03T06:00:00", "2026-03-03T07:00:00", "oof"), Slot("2026-04-10T00:00:00", "2026-04-20T00:00:00", "tentative")) };
        lab.Graph.Schedules["idle@cove.example"] = new() { ["scheduleId"] = "idle@cove.example", ["scheduleItems"] = new JsonArray() };
        lab.Graph.Trouble = a => lab.Graph.Requests.Count == 1 ? Mishap.After : Mishap.None;
        var found = await lab.Calendar.AvailabilityAsync("ann", [Bob, "idle@cove.example", Eve, "not an address"], from, from.AddDays(7), default);
        s.Equal(2, lab.Graph.Count("POST", "getSchedule"), "a question about free time is simply asked again when the answer is lost");
        s.Equal("Busy 06:00, OutOfOffice 06:00", string.Join(", ", found[Bob].Select(b => $"{b.Status} {b.Start.UtcDateTime:HH:mm}")), "busy times come with their kind, and free ones aren't among them");
        s.Check(found["idle@cove.example"].Count == 0 && !found.ContainsKey(Eve) && found.Count == 2, "somebody whose calendar can't be seen is left out and not called free");
        s.Equal("2026-02-28T20:00:00.0000000 UTC", $"{lab.Graph.Last("POST", "getSchedule").Body!["startTime"]!["dateTime"]} {lab.Graph.Last("POST", "getSchedule").Body!["startTime"]!["timeZone"]}", "the time asked for is the same moment");
        JsonObject about = Slot("2026-03-04T06:00:00", "2026-03-04T07:00:00", "busy"), secret = Slot("2026-03-05T06:00:00", "2026-03-05T07:00:00", "busy"); (about["subject"], about["location"], about["isPrivate"]) = (" Press proof ", "Room 4", false); (secret["subject"], secret["location"], secret["isPrivate"]) = ("Doctor", "Clinic", true);
        lab.Graph.Schedules["open@cove.example"] = new() { ["scheduleId"] = "open@cove.example", ["scheduleItems"] = new JsonArray(about, secret) };
        s.Equal("Press proof|Room 4, |", string.Join(", ", (await lab.Calendar.AvailabilityAsync("ann", ["open@cove.example"], from, from.AddDays(7), default))["open@cove.example"].Select(b => $"{b.Title}|{b.Place}")), "what somebody shares about their time comes along, and what is private does not");
        int before = lab.Graph.Count("POST", "getSchedule");
        found = await lab.Calendar.AvailabilityAsync("ann", [Bob, .. Enumerable.Range(0, 24).Select(i => $"p{i}@cove.example")], from, from.AddDays(60), default);
        s.Equal(4, lab.Graph.Count("POST", "getSchedule") - before, "many people and many days are asked about in parts");
        s.Equal(1, found[Bob].Count(b => b.Status == BusyStatus.Tentative), "and what lies across two parts is there once");
    }
}
