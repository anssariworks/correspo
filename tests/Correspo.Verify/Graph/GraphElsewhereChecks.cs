using System.Net;
using System.Text.Json.Nodes;
using static Correspo.Verify.GraphOtherCalendarChecks;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>What is on screen here is changed in Outlook before it is saved here. Only what the person changed may reach the service, and nobody hears of anything else.</summary>
sealed class GraphElsewhereChecks : IChecks
{
    const string Dubai = "Asia/Dubai", Bob = "bob@cove.example", Kim = "kim@north.example", Tom = "tom@cove.example";
    static readonly DateTime Day = new(2026, 3, 10, 10, 0, 0);
    public string Area => "Microsoft, changed elsewhere";
    public int Minimum => 30;

    public async Task RunAsync(Suite s) { await Meetings(s); await Mixed(s); await Series(s); await Attached(s); await Others(s); }

    static string Told(OtherLab lab) { var all = string.Join(", ", lab.Graph.Mails.Order(StringComparer.Ordinal)); lab.Graph.Mails.Clear(); return all; }
    static Attendee Guest(string address) => new(new(address[..address.IndexOf('@')], address), false, ResponseStatus.None);
    static JsonObject Json(string address) => new() { ["emailAddress"] = new JsonObject { ["name"] = address[..address.IndexOf('@')], ["address"] = address }, ["type"] = "required", ["status"] = new JsonObject { ["response"] = "accepted", ["time"] = "2026-03-02T07:00:00Z" } };
    static string Guests(CalendarEvent e) => string.Join(", ", e.Attendees.Select(a => a.Address.Address).Order(StringComparer.Ordinal));
    static string Sent(OtherLab lab) => string.Join(' ', lab.Graph.Last("PATCH", "").Body!.Select(p => p.Key).Order(StringComparer.Ordinal));
    /// <summary>Saves what was made of an event, together with the event it was made from.</summary>
    static Task<CalendarEvent> Leave(OtherLab lab, CalendarEvent opened, CalendarEvent left, bool some = false, SeriesScope scope = SeriesScope.WholeSeries) => lab.Calendar.SaveEventAsync(left, scope, true, default, some, opened);
    static async Task<CalendarEvent> Now(OtherLab lab, CalendarEvent e) => (await lab.Calendar.EventByUidAsync("ann", e.Uid, null, default))!;
    static void Outlook(OtherLab lab, string id, Action<JsonObject> change) { change(lab.Graph.Events[id]); lab.Graph.Events[id]["changeKey"] = "o" + Guid.NewGuid().ToString("N"); }

    static async Task Meetings(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob), true); Told(lab);
        Outlook(lab, e.Id, o => { o["attendees"]!.AsArray().Add(Json(Tom)); o["location"] = new JsonObject { ["displayName"] = "Room 9" }; });
        var saved = await Leave(lab, e, e with { Title = "Second review" });
        s.Equal(("subject", $"update {Bob}, update {Tom}"), (Sent(lab), Told(lab)), "a new title is the only thing that is sent, and whoever was invited elsewhere stays invited"); s.Equal(("Second review", "Room 9", $"{Bob}, {Tom}"), (saved.Title, saved.Location, Guests(saved)), "the room and the person from elsewhere are still there");

        e = saved; Outlook(lab, e.Id, o => o["attendees"]!.AsArray().Add(Json("eve@north.example"))); saved = await Leave(lab, e, e with { Attendees = [.. e.Attendees, Guest(Kim)] }, true);
        s.Equal(($"invite {Kim}", $"{Bob}, eve@north.example, {Kim}, {Tom}"), (Told(lab), Guests(saved)), "a person added here joins the one who was added elsewhere, and only they hear of it");
        e = saved; Outlook(lab, e.Id, o => o["attendees"] = new JsonArray([.. o["attendees"]!.AsArray().Where(a => a!["emailAddress"]!["address"]!.GetValue<string>() != Tom).Select(a => a!.DeepClone())])); saved = await Leave(lab, e, e with { Location = "Room 2" });
        s.Equal(($"{Bob}, eve@north.example, {Kim}", false), (Guests(saved), Told(lab).Contains(Tom)), "somebody taken out elsewhere isn't invited again");
        s.Check(lab.Graph.Events[e.Id]["attendees"]!.AsArray().First(a => a!["emailAddress"]!["address"]!.GetValue<string>() == "eve@north.example")!["status"]!["response"]!.GetValue<string>() == "accepted", "and an answer that came in meanwhile is kept");

        // The same thing on both sides, each to something else.
        e = await Now(lab, saved); Outlook(lab, e.Id, o => { o["start"]!["dateTime"] = "2026-03-10T14:00:00"; o["end"]!["dateTime"] = "2026-03-10T14:45:00"; }); int patches = lab.Graph.Count("PATCH", ""); var left = e with { Start = e.Start.AddHours(1), End = e.End.AddHours(1), Title = "Third review" }; EventClash? clash = null;
        try { await Leave(lab, e, left); } catch (EventClash ex) { clash = ex; }
        s.Check(clash is { Parts: EventPart.Time } && clash.Now.Start.Hour == 14 && clash.Mine.Start.Hour == 11, "a time that was changed here and elsewhere is not written over", $"{clash?.Parts} {clash?.Now.Start} {clash?.Mine.Start}"); s.Equal((0, ""), (lab.Graph.Count("PATCH", "") - patches, Told(lab)), "and nothing has been sent then");
        saved = await Leave(lab, clash!.Now, clash.Theirs); s.Equal(("Third review", 14), (saved.Title, saved.Start.Hour), "keeping the other one still saves the rest"); Told(lab);
        e = await Now(lab, saved); saved = await Leave(lab, clash.Now, clash.Mine); s.Equal(11, saved.Start.Hour, "using mine replaces it");
        e = await Now(lab, saved); Told(lab); Outlook(lab, e.Id, o => o["subject"] = "Same words"); patches = lab.Graph.Count("PATCH", ""); await Leave(lab, e, e with { Title = "Same words" }); s.Equal((0, ""), (lab.Graph.Count("PATCH", "") - patches, Told(lab)), "the same change on both sides is no clash and needs no update");
    }

    static async Task Mixed(Suite s)
    {
        // People and own settings in one go, and the second request fails.
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob), true); Told(lab); int patches = lab.Graph.Count("PATCH", ""); var left = e with { Attendees = [.. e.Attendees, Guest(Kim)], ReminderMinutes = 5, Private = true };
        lab.Graph.Refuse = a => a.Method == "PATCH" && a.Body!.ContainsKey("sensitivity") ? HttpStatusCode.ServiceUnavailable : null; MailException? trouble = null; try { await Leave(lab, e, left, true); } catch (MailException ex) { trouble = ex; }
        s.Check(trouble is { Begun: true } && trouble.Message.StartsWith("The people were told. Your own settings on the meeting, such as the reminder, could not be saved."), "when only the own settings fail, that is what is said", trouble?.Message); s.Equal($"invite {Kim}", Told(lab), "and the person added was invited");
        lab.Graph.Refuse = _ => null; var saved = await Leave(lab, e, left, true); s.Equal(("", 5, true), (Told(lab), saved.ReminderMinutes ?? 0, saved.Private), "saved again, only the settings go, and nobody is told twice"); s.Equal("isReminderOn reminderMinutesBeforeStart sensitivity", Sent(lab), "in a request with nothing else in it");
        e = await Now(lab, saved); Outlook(lab, e.Id, o => { o["subject"] = "Renamed"; o["categories"] = new JsonArray("Proofs"); }); saved = await Leave(lab, e, e with { Categories = [.. e.Categories, "Print"], ShowAs = BusyStatus.Free });
        s.Equal(("Renamed", "Print, Proofs", ""), (saved.Title, string.Join(", ", saved.Categories.Order()), Told(lab)), "a category and “show as” leave a new title and another category from elsewhere alone, and tell nobody");
    }

    static async Task Series(Suite s)
    {
        var lab = new OtherLab(); var series = await Save(lab, Plan("Weekly", Day, 30, Dubai, "FREQ=WEEKLY;BYDAY=TU;COUNT=6", Bob), true); var all = (await View(lab, Day.Date, 60)).Where(x => x.Uid == series.Uid).ToList();
        s.Equal(new SeriesApart(0, 0), await lab.Calendar.ApartAsync(series, default), "a series as it was planned has no dates apart");
        await Leave(lab, all[1], all[1] with { Start = all[1].Start.AddHours(2), End = all[1].End.AddHours(2) }, scope: SeriesScope.ThisOccurrence); await lab.Calendar.CancelEventAsync("ann", all[3].Id, all[3].Occurrence, SeriesScope.ThisOccurrence, true, null, default); await lab.Calendar.CancelEventAsync("ann", all[4].Id, all[4].Occurrence, SeriesScope.ThisOccurrence, true, null, default);
        s.Equal(new SeriesApart(1, 2), await lab.Calendar.ApartAsync(series, default), "dates that were moved and cancelled are counted"); s.Equal(new SeriesApart(1, 2), await lab.Calendar.ApartAsync(all[2], default), "also when the series is seen through one of its dates");

        // The series, changed through a date that stands apart from it. Its own time isn't that of the series, and nobody changed anything elsewhere.
        var other = await Save(lab, Plan("Daily", Day, 30, Dubai, "FREQ=DAILY;COUNT=5", Bob), true); var second = (await View(lab, Day.Date, 9)).Where(x => x.Uid == other.Uid).ElementAt(1); await Leave(lab, second, second with { Title = "Moved once", Start = second.Start.AddHours(3), End = second.End.AddHours(4) }, scope: SeriesScope.ThisOccurrence); second = (await View(lab, Day.Date, 9)).Single(x => x.Uid == other.Uid && x.IsException);
        string through = ""; try { await Leave(lab, second, second with { Location = "Room 5" }); await Leave(lab, second with { Location = "Room 5" }, second with { Location = "Room 5", Start = second.Start.AddMinutes(30), End = second.End.AddMinutes(30) }); } catch (EventClash asked) { through = asked.Parts.ToString(); }
        var daily = await Now(lab, other); s.Equal(("", "Daily", "Room 5", "10:30", "11:00"), (through, daily.Title, daily.Location, daily.Start.ToString("HH:mm"), daily.End.ToString("HH:mm")), "half an hour later, said on a date that was moved by itself, moves the series by half an hour from its own time, without a question");

        // One date, changed on both sides in different ways. Then the whole series, seen through one of its dates.
        all = (await View(lab, Day.Date, 60)).Where(x => x.Uid == series.Uid).ToList(); var date = all[2]; await Save(lab, date with { Location = "Room 9" }, true, SeriesScope.ThisOccurrence); Told(lab);
        await Leave(lab, date, date with { Title = "Only today" }, scope: SeriesScope.ThisOccurrence); var one = (await lab.Calendar.EventByUidAsync("ann", series.Uid, date.Occurrence, default))!; s.Equal(("Only today", "Room 9", $"update {Bob}"), (one.Title, one.Location, Told(lab)), "one date keeps what was changed in it elsewhere");
        Outlook(lab, series.Id, o => o["location"] = new JsonObject { ["displayName"] = "Room 4" }); var seen = all[0]; await Leave(lab, seen, seen with { Start = seen.Start.AddMinutes(30), End = seen.End.AddMinutes(30) }); var whole = await Now(lab, series); s.Equal(("Room 4", "10:30", "FREQ=WEEKLY;BYDAY=TU;COUNT=6"), (whole.Location, whole.Start.ToString("HH:mm"), whole.RecurrenceRule), "a new time for the series keeps the room it got elsewhere");
        Outlook(lab, series.Id, o => { o["start"]!["dateTime"] = "2026-03-10T16:00:00"; o["end"]!["dateTime"] = "2026-03-10T16:30:00"; }); EventClash? clash = null; try { await Leave(lab, whole, whole with { Start = whole.Start.AddHours(-1), End = whole.End.AddHours(-1) }); } catch (EventClash ex) { clash = ex; }
        s.Check(clash is { Parts: EventPart.Time } && clash.Now.Start.Hour == 16, "a series that was moved elsewhere isn't moved again without a question", clash?.Now.Start.ToString());
    }

    static async Task Attached(Suite s)
    {
        static EventFile New(string name, int size) => new("", name, "application/octet-stream", size) { Open = () => new MemoryStream(new byte[size]) };
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob) with { Files = [New("Plan.pdf", 500), New("Old.pdf", 500)] }, true); async Task<List<EventFile>> Files() => [.. await lab.Calendar.EventFilesAsync(e, default)]; string Names() => string.Join(", ", lab.Graph.Files[e.Id].Select(f => f["name"]!.GetValue<string>()).Order());
        e = await Now(lab, e) with { Files = await Files() }; await Save(lab, e with { Files = [.. e.Files!, New("Theirs.pdf", 500)] }, true); Told(lab);
        await Leave(lab, e, e with { Title = "With files" }); s.Equal("Old.pdf, Plan.pdf, Theirs.pdf", Names(), "a new title leaves a file that was attached elsewhere"); Told(lab);
        await Leave(lab, e with { Title = "With files" }, e with { Title = "With files", Files = [e.Files!.First(f => f.Name == "Plan.pdf"), New("Mine.pdf", 500)] }); s.Equal(("Mine.pdf, Plan.pdf, Theirs.pdf", $"update {Bob}"), (Names(), Told(lab)), "a file added and one taken out here change nothing else in the list");
    }

    static async Task Others(Suite s)
    {
        var lab = new OtherLab(); var kim = await lab.People.SaveContactAsync("ann", new(new("Kim Dijk", Kim), "Editor", Phone: "+31 1"), default); var kept = lab.Graph.Contacts[kim.Id!]; kept["companyName"] = "North"; kept["emailAddresses"]![0]!["address"] = "kim@new.example";
        var saved = await lab.People.SaveContactAsync("ann", kim with { Phone = "+31 2" }, default, kim); s.Equal(("mobilePhone", "kim@new.example", "North", "+31 2"), (Sent(lab), saved.Address.Address, saved.Company, saved.Phone), "a contact keeps the address and company it got elsewhere");
        kept["mobilePhone"] = "+31 3"; string asked = ""; try { await lab.People.SaveContactAsync("ann", saved with { Phone = "+31 4" }, default, saved); } catch (ChangeClash<Person> clash) { asked = string.Join("; ", clash.Both); } s.Equal("(Phone, “+31 3”, “+31 4”)", asked, "the same number changed twice is asked about, with both"); s.Equal("+31 3", kept["mobilePhone"]!.GetValue<string>(), "and nothing is written");

        var rule = await lab.Rules.SaveRuleAsync("ann", new("", "Proofs", true, 1, new(SubjectContains: "proof"), null, new(MarkRead: true)), default); var there = lab.Graph.Rules[rule.Id]; there["conditions"] = new JsonObject { ["subjectContains"] = new JsonArray("cover") }; there["actions"] = new JsonObject { ["markImportance"] = "high" };
        var off = await lab.Rules.SaveRuleAsync("ann", rule with { Enabled = false, Order = 2 }, default, rule); s.Equal(("isEnabled sequence", "cover", Importance.High), (Sent(lab), off.When.SubjectContains?.Single(), off.Then.SetImportance), "a rule that is switched off and moved keeps what was changed in Outlook");
        there["sequence"] = 7; string shifted = ""; try { off = await lab.Rules.SaveRuleAsync("ann", off with { Order = 3 }, default, off); } catch (ChangeClash<MailRule>) { shifted = "asked"; } s.Equal(("", 3), (shifted, there["sequence"]!.GetValue<int>()), "a place that the service moved along in the meantime is no reason to ask: the rule goes where it was put");
        there["actions"] = new JsonObject { ["markAsRead"] = true }; string part = ""; try { await lab.Rules.SaveRuleAsync("ann", off with { Then = new(Category: "Print") }, default, off); } catch (ChangeClash<MailRule> clash) { part = string.Join(", ", clash.Both.Select(b => b.Name)); } s.Equal("What the rule does", part, "the same part of a rule changed on both sides is asked about");

        // The period is over, and Outlook leaves it standing there.
        lab.Graph.Replies = new() { ["status"] = "scheduled", ["externalAudience"] = "all", ["internalReplyMessage"] = "<p>Away</p>", ["externalReplyMessage"] = "<p>Back soon</p>", ["scheduledStartDateTime"] = Time("2026-02-20T08:00:00.0000000", "UTC"), ["scheduledEndDateTime"] = Time("2026-02-27T08:00:00.0000000", "UTC") };
        var ended = (await lab.Replies.AutomaticRepliesAsync("ann", default)).At(lab.Clock.Now); s.Equal((AutoReplyMode.Off, null, null), (ended.Mode, ended.Start, ended.End), "a schedule that has run out is off"); lab.Graph.Replies["externalReplyMessage"] = "<p>From Outlook</p>";
        await lab.Replies.SetAutomaticRepliesAsync("ann", ended with { InternalHtml = "<p>Away until May</p>" }, default, ended); var now = lab.Graph.Replies; s.Equal(("disabled", "<p>Away until May</p>", "<p>From Outlook</p>"), (now["status"]!.GetValue<string>(), now["internalReplyMessage"]!.GetValue<string>(), now["externalReplyMessage"]!.GetValue<string>()), "a word corrected afterwards starts nothing, and leaves the other text as it is now");
        ended = (await lab.Replies.AutomaticRepliesAsync("ann", default)).At(lab.Clock.Now); now["status"] = "alwaysEnabled"; await lab.Replies.SetAutomaticRepliesAsync("ann", ended with { InternalHtml = "<p>Away until June</p>" }, default, ended); s.Equal("alwaysEnabled", lab.Graph.Replies["status"]!.GetValue<string>(), "replies switched on elsewhere stay on when a text is corrected here");
    }
}
