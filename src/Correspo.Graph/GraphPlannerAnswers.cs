using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Cancelling, answering invitations, and when others are free.</summary>
internal sealed partial class GraphPlanner
{
    /// <summary>How many people and how many days Microsoft looks at in one question.</summary>
    const int PeopleAtOnce = 20, DaysAtOnce = 42;
    /// <summary>Answers nobody knows the fate of, with the event as it was before.</summary>
    readonly Dictionary<(string Uid, DateTimeOffset? Occurrence, ResponseStatus Response), (CalendarEvent Event, string Stamp)> uncertain = [];

    public Task CancelEventAsync(string asked, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment, CancellationToken cancel) => ChangeAsync(asked, async () =>
    {
        var found = await OneAsync(id, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        bool one = scope == SeriesScope.ThisOccurrence && occurrence != null && Text(found, "type") is not ("singleInstance" or "");
        var target = await TargetAsync(found, one ? occurrence : null, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        Forget(target);
        var e = Read(target); var path = "me/events/" + Id(e.Id);
        bool told = notify && !e.Cancelled && (!Mine(e) || e.Attendees.Count > 0);
        if (!told && Mine(e) && e.Attendees.Count > 0 && !e.Cancelled) throw new MailException(MailError.NotSupported, "Microsoft 365 always tells the people in a meeting when it is cancelled. Send the cancellation, or keep the meeting.");
        try
        {
            if (!told) await client.DeleteAsync(path, cancel).ConfigureAwait(false);
            else if (Mine(e)) await client.PostAsync(path + "/cancel", new JsonObject { ["comment"] = comment ?? "" }, cancel).ConfigureAwait(false);
            else await client.PostAsync(path + "/decline", new JsonObject { ["comment"] = comment ?? "", ["sendResponse"] = true }, cancel).ConfigureAwait(false);
        }
        catch (GraphException ex) when (ex.Lost)
        {
            var (known, there) = await Ask(() => OneAsync(e.Id, cancel)).ConfigureAwait(false);
            if (!known || there is { } still && Read(still) is { Cancelled: false, MyResponse: not ResponseStatus.Declined }) throw;
        }
        return true;
    }, cancel);

    public Task<CalendarEvent> RespondAsync(string asked, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment, bool sendResponse, (DateTimeOffset Start, DateTimeOffset End)? proposed, CancellationToken cancel) => ChangeAsync(asked, async () =>
    {
        if (response is not (ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined)) throw new MailException(MailError.Invalid, "Choose accept, tentative or decline.");
        if (proposed is { } p && (!sendResponse || p.End < p.Start)) throw new MailException(MailError.Invalid, sendResponse ? "The proposed end is before the start." : "A proposed time has to be sent to the organiser.");
        if (proposed != null && response == ResponseStatus.Accepted) throw new MailException(MailError.NotSupported, "Microsoft 365 sends a proposed time only with Tentative or Decline.");
        var key = (uid, occurrence, response);
        var found = await ByUidAsync(uid, occurrence, cancel).ConfigureAwait(false);
        if (uncertain.TryGetValue(key, out var before) && Arrived(found, response, before.Stamp)) { uncertain.Remove(key); return Answered(before.Event, response); }
        if (found is not { } raw) throw new MailException(MailError.NotFound, Missing);
        var e = await ReadAsync(raw, cancel).ConfigureAwait(false);
        if (Mine(e)) throw new MailException(MailError.Invalid, "You're the organiser of this meeting.");
        if (e.Cancelled) throw new MailException(MailError.Invalid, "This meeting was cancelled.");
        if (proposed != null && Part(raw, "allowNewTimeProposals") is { ValueKind: JsonValueKind.False }) throw new MailException(MailError.NotSupported, "The organiser of this meeting doesn't take proposals for another time.");

        var answer = new JsonObject { ["sendResponse"] = sendResponse };
        if (sendResponse && !string.IsNullOrWhiteSpace(comment)) answer["comment"] = comment;
        if (proposed is { } time)
        {
            var zone = EventTimes.Zone(e.TimeZone)!;
            answer["proposedNewTime"] = new JsonObject { ["start"] = EventTimes.Json(time.Start, zone, false, false), ["end"] = EventTimes.Json(time.End, zone, false, false) };
        }
        var action = response switch { ResponseStatus.Accepted => "accept", ResponseStatus.Tentative => "tentativelyAccept", _ => "decline" };
        try { await client.PostAsync($"me/events/{Id(e.Id)}/{action}", answer, cancel).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Lost)
        {
            var (known, there) = await Ask(() => ByUidAsync(uid, occurrence, cancel)).ConfigureAwait(false);
            if (!known || !Arrived(there, response, Stamp(raw)))
            {
                // The next attempt looks again before it says anything to the organiser.
                if (uncertain.Count >= 100) uncertain.Clear();
                uncertain[key] = (e, Stamp(raw));
                throw;
            }
        }
        uncertain.Remove(key);
        // How an accepted time is shown is the organiser's wish, which only the calendar knows. A declined meeting has left it.
        if (response == ResponseStatus.Declined) return Answered(e, response);
        var (_, now) = await Ask(() => OneAsync(e.Id, cancel)).ConfigureAwait(false);
        return now is { } n && Read(n) is var shown && shown.MyResponse == response ? e with { MyResponse = response, ShowAs = shown.ShowAs, Attendees = shown.Attendees } : Answered(e, response);
    }, cancel);

    /// <summary>The recorded answer and when it was given. It changes with every answer, also with the same one again.</summary>
    static string Stamp(JsonElement e) => Part(e, "responseStatus") is { } s ? Text(s, "response") + " " + Text(s, "time") : "";
    static bool Arrived(JsonElement? now, ResponseStatus response, string before) => now is { } e
        ? Stamp(e) != before && Text(Part(e, "responseStatus") ?? default, "response") == (response switch { ResponseStatus.Accepted => "accepted", ResponseStatus.Tentative => "tentativelyAccepted", _ => "declined" })
        : response == ResponseStatus.Declined;
    CalendarEvent Answered(CalendarEvent e, ResponseStatus response) => e with
    {
        MyResponse = response, ShowAs = response switch { ResponseStatus.Accepted => e.ShowAs == BusyStatus.Tentative ? BusyStatus.Busy : e.ShowAs, ResponseStatus.Tentative => BusyStatus.Tentative, _ => BusyStatus.Free },
        Attendees = [.. e.Attendees.Select(a => account.IsSelf(a.Address.Address) ? a with { Status = response } : a)]
    };

    /// <summary>Whoever's calendar can't be seen is left out, so nobody is taken for free by mistake.</summary>
    public Task<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>> AvailabilityAsync(string asked, IReadOnlyList<string> addresses, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => Told<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>>(async () =>
    {
        Meant(account.Id, asked);
        var slots = new Dictionary<string, List<BusySlot>>(StringComparer.OrdinalIgnoreCase); var unseen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var start = from; start < to; start = start.AddDays(DaysAtOnce))
            foreach (var people in addresses.Where(a => a.Contains('@')).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(PeopleAtOnce))
            {
                var end = start.AddDays(DaysAtOnce) < to ? start.AddDays(DaysAtOnce) : to;
                var question = new JsonObject
                {
                    ["schedules"] = new JsonArray([.. people.Select(a => (JsonNode)a!)]), ["availabilityViewInterval"] = 60,
                    ["startTime"] = EventTimes.Json(start, TimeZoneInfo.Utc, false, false), ["endTime"] = EventTimes.Json(end, TimeZoneInfo.Utc, false, false)
                };
                Task<JsonElement> Put() => client.PostAsync("me/calendar/getSchedule", question, cancel, Utc);
                JsonElement answer;
                try { answer = await Put().ConfigureAwait(false); }
                catch (GraphException ex) when (ex.Lost) { answer = await Put().ConfigureAwait(false); } // It only asks, so asking twice does no harm.
                foreach (var person in List(answer, "value"))
                {
                    var address = Text(person, "scheduleId");
                    if (Part(person, "error") != null || Part(person, "scheduleItems") == null) { unseen.Add(address); continue; }
                    if (!slots.TryGetValue(address, out var list)) slots[address] = list = [];
                    foreach (var item in List(person, "scheduleItems"))
                        if (Text(item, "status") is var status && status != "free" && Part(item, "start") is { } a && Part(item, "end") is { } b && EventTimes.Moment(a) is { } begins && EventTimes.Moment(b) is { } ends)
                            list.Add(new(begins, ends, status switch { "tentative" => BusyStatus.Tentative, "oof" => BusyStatus.OutOfOffice, "workingElsewhere" => BusyStatus.WorkingElsewhere, _ => BusyStatus.Busy }, Yes(item, "isPrivate") ? "" : Text(item, "subject").Trim(), Yes(item, "isPrivate") ? "" : Text(item, "location").Trim()));
                }
            }
        // An event across two questions comes back in both.
        return slots.Where(s => !unseen.Contains(s.Key)).ToDictionary(s => s.Key, IReadOnlyList<BusySlot> (s) => [.. s.Value.Distinct().OrderBy(x => x.Start)], StringComparer.OrdinalIgnoreCase);
    });
}
