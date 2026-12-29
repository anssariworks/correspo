using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// The calendar in Microsoft 365. Microsoft tells everyone in a meeting about every change to it and can't be asked not to, so a change is sent only when it differs from what is there, and never when nobody was to be told.
/// </summary>
internal sealed partial class GraphPlanner(GraphClient client, Account account, TimeProvider clock) : ICalendar
{
    public string? Meetings => "Microsoft Teams";
    const string Utc = "outlook.timezone=\"UTC\"", Missing = "That event is no longer in the calendar.";
    static readonly TimeSpan SeriesKept = TimeSpan.FromHours(1);
    /// <summary>One change at a time. Two saves of the same new event would each find nothing there yet.</summary>
    readonly SemaphoreSlim changing = new(1);
    readonly Dictionary<string, (SeriesFacts Facts, DateTimeOffset Until)> series = [];

    async Task<T> ChangeAsync<T>(string asked, Func<Task<T>> change, CancellationToken cancel)
    {
        Meant(account.Id, asked);
        await changing.WaitAsync(cancel).ConfigureAwait(false);
        try { return await Told(change).ConfigureAwait(false); }
        finally { changing.Release(); }
    }

    // Reading

    public Task<IReadOnlyList<CalendarEvent>> EventsAsync(string asked, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => Told<IReadOnlyList<CalendarEvent>>(async () =>
    {
        Meant(account.Id, asked);
        if (to <= from) return [];
        Dictionary<string, JsonElement> found = [];
        await foreach (var page in client.PagesAsync($"me/calendarView?startDateTime={EventTimes.Address(from)}&endDateTime={EventTimes.Address(to)}&$top=100&$select={EventMap.Fields}", cancel, Utc).ConfigureAwait(false))
            foreach (var e in List(page, "value")) found[Text(e, "id")] = e;
        var masters = await Task.WhenAll(found.Values.Select(e => Text(e, "seriesMasterId")).Where(id => id.Length > 0).Distinct().Select(async id => (Id: id, Facts: await SeriesAsync(id, cancel).ConfigureAwait(false)))).ConfigureAwait(false);
        var facts = masters.ToDictionary(m => m.Id, m => m.Facts);
        return [.. found.Values.Select(e => EventMap.Read(account, e, facts.GetValueOrDefault(Text(e, "seriesMasterId")), clock.LocalTimeZone)).Where(e => e.MyResponse != ResponseStatus.Declined)
            .OrderBy(e => e.Start).ThenBy(e => e.Title, StringComparer.CurrentCulture)];
    });

    /// <summary>The view names a series for each occurrence and leaves its pattern out. Kept for a while, because a calendar is drawn again and again.</summary>
    async Task<SeriesFacts?> SeriesAsync(string id, CancellationToken cancel)
    {
        var now = clock.GetUtcNow();
        lock (series) if (series.TryGetValue(id, out var kept) && now < kept.Until) return kept.Facts;
        var master = await Find(() => client.GetAsync($"me/events/{Id(id)}?$select=id,iCalUId,isAllDay,originalStartTimeZone,recurrence", cancel, Utc)).ConfigureAwait(false);
        return master is { } m ? Facts(m) : null;
    }
    SeriesFacts Facts(JsonElement master)
    {
        var facts = new SeriesFacts(Text(master, "id"), Text(master, "iCalUId"), EventMap.Rule(master, clock.LocalTimeZone));
        lock (series) { if (series.Count >= 500) series.Clear(); series[facts.Id] = (facts, clock.GetUtcNow() + SeriesKept); }
        return facts;
    }

    void Forget(JsonElement e) { lock (series) { series.Remove(Text(e, "id")); series.Remove(Text(e, "seriesMasterId")); } }

    /// <summary>One event with everything about it, straight from the service.</summary>
    Task<JsonElement?> OneAsync(string id, CancellationToken cancel) => Find(() => client.GetAsync($"me/events/{Id(id)}?$select={EventMap.Fields}&$expand=singleValueExtendedProperties($filter="
        + Uri.EscapeDataString($"id eq '{EventMap.OurBody}' or id eq '{EventMap.Sequence}'") + ")", cancel, Utc));
    async Task<JsonElement?> FirstAsync(string filter, CancellationToken cancel)
    {
        var page = await client.GetAsync($"me/events?$filter={filter}&$top=1&$select=id", cancel, Utc).ConfigureAwait(false);
        return List(page, "value").Select(e => Text(e, "id")).FirstOrDefault() is { } id ? await OneAsync(id, cancel).ConfigureAwait(false) : null;
    }
    Task<JsonElement?> OursAsync(string uid, CancellationToken cancel) =>
        FirstAsync($"singleValueExtendedProperties/Any(ep:{Uri.EscapeDataString($" ep/id eq '{EventMap.OurUid}' and ep/value eq ")}{Quoted(uid)})", cancel);

    /// <summary>A new event is asked for by the Uid it was given here, and any other by the one Exchange gave it.</summary>
    async Task<JsonElement?> ByUidAsync(string uid, DateTimeOffset? occurrence, CancellationToken cancel)
    {
        if (uid.Length == 0) return null;
        Task<JsonElement?> Exact(string wanted) => FirstAsync("iCalUId%20eq%20" + Quoted(wanted), cancel);
        var found = await Exact(uid).ConfigureAwait(false) ?? await OursAsync(uid, cancel).ConfigureAwait(false);
        if (occurrence is not { } original) return found;
        if (found is not { } e) return EventMap.UidOn(uid, original) is { } dated ? await Exact(dated).ConfigureAwait(false) : null;
        if (Text(e, "type") == "seriesMaster") return await InstanceAsync(Text(e, "id"), original, cancel).ConfigureAwait(false);
        return Read(e).Start == original ? e : null;
    }

    /// <summary>The occurrence that was planned for this time, wherever it has been moved since.</summary>
    async Task<JsonElement?> InstanceAsync(string master, DateTimeOffset original, CancellationToken cancel)
    {
        foreach (int days in new[] { 2, 400 })
            await foreach (var page in client.PagesAsync($"me/events/{Id(master)}/instances?startDateTime={EventTimes.Address(original.AddDays(-days))}&endDateTime={EventTimes.Address(original.AddDays(days))}&$top=100"
                + "&$select=id,type,originalStart,originalStartTimeZone,isAllDay", cancel, Utc).ConfigureAwait(false))
                foreach (var e in List(page, "value"))
                    if (IsAt(e, original)) return await OneAsync(Text(e, "id"), cancel).ConfigureAwait(false);
        return null;
    }
    /// <summary>Whole days are compared by date, because an invitation gives them no time zone.</summary>
    bool IsAt(JsonElement e, DateTimeOffset original) => EventTimes.Original(e) is { } at
        && (Yes(e, "isAllDay") ? EventTimes.Midnight(at, EventMap.ZoneOf(e, clock.LocalTimeZone)).Date == original.Date : at == original);

    CalendarEvent Read(JsonElement e, SeriesFacts? facts = null) => EventMap.Read(account, e, facts, clock.LocalTimeZone);
    async Task<CalendarEvent> ReadAsync(JsonElement e, CancellationToken cancel) => Read(e, Text(e, "seriesMasterId") is { Length: > 0 } master ? await SeriesAsync(master, cancel).ConfigureAwait(false) : null);

    public Task<CalendarEvent?> EventByUidAsync(string asked, string uid, DateTimeOffset? occurrence, CancellationToken cancel) => Told<CalendarEvent?>(async () =>
    {
        Meant(account.Id, asked);
        if (await ByUidAsync(uid, occurrence, cancel).ConfigureAwait(false) is not { } e) return null;
        // This is asked before an event is opened to be changed. A pattern from an hour ago could then be written over a newer one.
        Forget(e);
        return await ReadAsync(e, cancel).ConfigureAwait(false);
    });

    // Saving

    static bool Mine(CalendarEvent e) => e.MyResponse is ResponseStatus.Organizer or ResponseStatus.None;
    /// <summary>The organiser isn't a guest of their own meeting.</summary>
    CalendarEvent Hosted(CalendarEvent e) => e with { Attendees = [.. e.Attendees.Where(a => a.Address.Address.Length > 0 && !account.IsSelf(a.Address.Address)).DistinctBy(a => a.Address.Address, StringComparer.OrdinalIgnoreCase)] };

    public Task<CalendarEvent> SaveEventAsync(CalendarEvent value, SeriesScope scope, bool notify, CancellationToken cancel, bool onlyChanged = false, CalendarEvent? opened = null) => ChangeAsync(value.Account, async () =>
    {
        if (value.End < value.Start) throw new MailException(MailError.Invalid, "The end is before the start.");
        var zone = EventTimes.Zone(value.TimeZone) ?? throw new MailException(MailError.Invalid, "That time zone isn't known.");
        if (value.Files?.FirstOrDefault(f => f.Size > LargestFile) is { } heavy) throw new MailException(MailError.TooLarge, $"“{heavy.Name}” is too large. A file on an event can have up to {LargestFile >> 20} MB.");
        if (value.Uid.Length == 0) value = value with { Uid = $"{Guid.NewGuid():N}@{(account.Address.Domain is { Length: > 0 } home ? home : "correspo.invalid")}" };

        JsonElement? found = value.Id.Length > 0 ? await OneAsync(value.Id, cancel).ConfigureAwait(false) : null;
        found ??= await ByUidAsync(value.Uid, null, cancel).ConfigureAwait(false);
        if (found is not { } e) return await CreateAsync(value, zone, notify, cancel).ConfigureAwait(false);

        bool repeats = Text(e, "type") is not ("singleInstance" or ""), one = repeats && scope == SeriesScope.ThisOccurrence && value.Occurrence != null;
        var target = await TargetAsync(e, one ? value.Occurrence : null, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        var now = await ReadAsync(target, cancel).ConfigureAwait(false);
        if (!one && value.Occurrence is { } seen && now.RecurrenceRule != null)
        {
            // The caller edited what it saw, one occurrence. Carry the difference over to the first one, on the wall clock.
            CalendarEvent First(CalendarEvent e)
            {
                var own = EventTimes.Zone(e.TimeZone) ?? zone; var start = EventTimes.At(now.Start.Date + (e.Start.Date - seen.In(EventTimes.Zone(now.TimeZone)!).Date) + e.Start.TimeOfDay, own);
                return e with { Start = start, End = e.AllDay ? EventTimes.At(start.Date + (e.End.Date - e.Start.Date), own) : (start + (e.End - e.Start)).In(own) };
            }
            if (opened is { IsException: true }) (opened, value) = (now with { Files = opened.Files }, EventChanges.Across(opened, value, now, wall => EventTimes.At(wall, zone)) with { Files = value.Files });
            else { value = First(value); if (opened != null) opened = First(opened); }
        }
        if (opened != null)
        {
            if (EventChanges.Clash(opened, value, now) is not EventPart.None and var clash) throw new EventClash(clash, opened, value, now);
            // The files are compared where they are, because an event doesn't bring their list along.
            value = EventChanges.Onto(opened, value, now) with { Files = value.Files }; zone = EventTimes.Zone(value.TimeZone) ?? zone;
        }
        return await UpdateAsync(target, now, value, zone, one, notify, cancel, onlyChanged, opened == null ? null : opened.Files ?? []).ConfigureAwait(false);
    }, cancel);

    /// <summary>The occurrence planned for that time, or everything when there is none given. The answer may be the one already in hand.</summary>
    async Task<JsonElement?> TargetAsync(JsonElement e, DateTimeOffset? occurrence, CancellationToken cancel)
    {
        var master = Text(e, "seriesMasterId");
        if (occurrence is { } original) return master.Length > 0 && IsAt(e, original) ? e : await InstanceAsync(master.Length > 0 ? master : Text(e, "id"), original, cancel).ConfigureAwait(false);
        return master.Length > 0 ? await OneAsync(master, cancel).ConfigureAwait(false) : e;
    }

    /// <summary>Meetings whose files changed before their people could be told, with the state they were in then.</summary>
    readonly Dictionary<string, string> untold = [];
    async Task<CalendarEvent> UpdateAsync(JsonElement target, CalendarEvent now, CalendarEvent next, TimeZoneInfo zone, bool one, bool notify, CancellationToken cancel, bool onlyChanged = false, IReadOnlyList<EventFile>? opened = null)
    {
        bool mine = Mine(now);
        if (mine) (now, next) = (Hosted(now), Hosted(next));
        bool people = now.Attendees.Count + next.Attendees.Count > 0;
        if (mine && onlyChanged && now.Attendees.Count > 0 && EventChanges.Between(now, next) is var parts && (parts & EventChanges.Own) != 0 && (parts & ~EventChanges.Own) != 0)
        {
            // The list of people reaches only those who came or went as long as it travels alone. The user's own settings follow in a request that tells nobody.
            await UpdateAsync(target, now, EventChanges.WithOwn(next, now), zone, one, notify, cancel, true, opened).ConfigureAwait(false);
            try
            {
                var after = await OneAsync(now.Id, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing); var stands = await ReadAsync(after, cancel).ConfigureAwait(false);
                return await UpdateAsync(after, stands, EventChanges.WithOwn(stands, next), zone, one, notify, cancel).ConfigureAwait(false);
            }
            catch (MailException ex) { throw Aside(ex.Error, ex.Message, ex); }
            catch (GraphException ex) { throw Aside(ex.Told().Error, ex.Told().Message, ex); }
            static MailException Aside(MailError error, string why, Exception ex) => new(error, "The people were told. Your own settings on the meeting, such as the reminder, could not be saved. " + why, ex) { Begun = true };
        }
        var changes = EventMap.Changes(target, now, next, zone, one, !mine || people && !notify);
        var (add, remove, stay) = mine ? await PlanAsync(now.Id, now.HasFiles || next.Files?.Any(f => f.Id.Length == 0) == true, next.Files, opened, cancel).ConfigureAwait(false) : ([], [], now.HasFiles); bool files = add.Count + remove.Count > 0, owed = untold.TryGetValue(now.Id, out var stood) && stood == Text(target, "changeKey");
        if (EventMap.Shared(changes) || files || owed && people)
        {
            if (!mine) throw new MailException(MailError.AccessDenied, "Only the organiser can change this meeting. You can propose a new time instead.");
            if (people && !notify) throw new MailException(MailError.NotSupported, "Microsoft 365 always tells the people in a meeting about a change. Send the update, or leave the meeting as it is.");
            if (now.OnlineMeetingUrl is { } link && next.OnlineMeetingUrl == null) throw Fixed();
            if (now.OnlineMeetingUrl is { } join && changes.ContainsKey("body") && Holds(now.BodyHtml, join) && !Holds(next.BodyHtml, join))
                throw new MailException(MailError.Invalid, "The description has to keep the Teams joining details, because without them nobody could join.");
        }
        else if (mine && now.OnlineMeetingUrl != null && next.OnlineMeetingUrl == null) throw Fixed();
        CalendarEvent Carrying(CalendarEvent e) => next.Files == null || !mine ? e : e with { HasFiles = stay };
        if (changes.Count == 0 && !files && !owed) return Carrying(now);
        Forget(target); bool invites = now.Attendees.Count == 0 && next.Attendees.Count > 0;
        MailException Halfway(MailError error, string why, Exception ex) => new(error, (invites ? "The event is in your calendar, but nobody has been invited yet. " : people ? "Nobody has been told of the change yet. " : "The event is in your calendar, but not complete. ") + why, ex) { Begun = true };
        if (files)
        {
            try { await CarryAsync(now.Id, add, remove, cancel).ConfigureAwait(false); }
            catch (MailException ex) { throw Halfway(ex.Error, ex.Message, ex); }
            catch (GraphException ex) { throw Halfway(ex.Told().Error, ex.Told().Message, ex); }
            // From here until the change is accepted, the people are owed word of the files. Only the state of the event says whether a lost request brought it to them.
            if (people && await OneAsync(now.Id, cancel).ConfigureAwait(false) is { } standing) { if (untold.Count >= 100) untold.Clear(); untold[now.Id] = stood = Text(standing, "changeKey"); }
        }
        // A new list of people alone reaches only those who were added or taken off, and was seen to go out without the files. With the description beside it everyone is told, and the files go along.
        // It is the description that is there, with the joining details Microsoft wrote into it.
        if (people && (files || owed || changes.ContainsKey("attendees") && !(onlyChanged && now.Attendees.Count > 0)) && !changes.ContainsKey("body") && Part(target, "body") is { } body) changes["body"] = JsonNode.Parse(body.GetRawText());
        if (changes.Count == 0) { Settled(now.Id); return Carrying(now); }
        try
        {
            var answer = await client.PatchAsync($"me/events/{Id(now.Id)}", changes, cancel, Utc).ConfigureAwait(false);
            Settled(now.Id); return Carrying(await ReadAsync(answer, cancel).ConfigureAwait(false));
        }
        catch (GraphException ex) when (!ex.Lost && (files || invites && next.Files?.Count > 0)) { throw Halfway(ex.Told().Error, ex.Told().Message, ex); }
        catch (GraphException ex) when (ex.Lost)
        {
            // Not repeated: if it did arrive, everyone would be told twice. Saving again later sends only what is still missing.
            var (asked, there) = await Ask(() => OneAsync(now.Id, cancel)).ConfigureAwait(false);
            if (!asked || there is not { } e) throw;
            var stands = await ReadAsync(e, cancel).ConfigureAwait(false);
            if (mine) stands = Hosted(stands);
            if (EventMap.Changes(e, stands, next, zone, one, false).Count > 0 || untold.ContainsKey(now.Id) && stood == Text(e, "changeKey")) throw;
            Settled(now.Id); return Carrying(stands);
        }
        static MailException Fixed() => new(MailError.NotSupported, "Microsoft 365 can't turn a Teams meeting back into an ordinary one. Make a new event instead.");
        static bool Holds(string html, string url) => html.Contains(url, StringComparison.OrdinalIgnoreCase) || html.Contains(System.Net.WebUtility.HtmlEncode(url), StringComparison.OrdinalIgnoreCase);
    }

    public Task<SeriesApart> ApartAsync(CalendarEvent series, CancellationToken cancel) => Told(async () =>
    {
        Meant(account.Id, series.Account);
        // Both lists come only for the series itself, not for one of its dates, and only when they are asked for by name.
        string id = series.Occurrence == null || await OneAsync(series.Id, cancel).ConfigureAwait(false) is not { } date || Text(date, "seriesMasterId") is not { Length: > 0 } master ? series.Id : master;
        var e = await Find(() => client.GetAsync($"me/events/{Id(id)}?$select=id,cancelledOccurrences,exceptionOccurrences&$expand=exceptionOccurrences($select=id)", cancel, Utc)).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        return new SeriesApart(List(e, "exceptionOccurrences").Count(), List(e, "cancelledOccurrences").Count());
    });

    async Task<CalendarEvent> CreateAsync(CalendarEvent value, TimeZoneInfo zone, bool notify, CancellationToken cancel)
    {
        if (value.Occurrence != null || value.Id.Length > 0 && value.Organizer.Address.Length > 0 && !account.IsSelf(value.Organizer.Address)) throw new MailException(MailError.NotFound, Missing);
        if (value.Organizer.Address.Length > 0 && !account.IsSelf(value.Organizer.Address)) throw new MailException(MailError.AccessDenied, "You can only organise meetings from your own calendar.");
        value = Hosted(value);
        if (value.Attendees.Count > 0 && !notify) throw new MailException(MailError.NotSupported, "Microsoft 365 invites everyone in a meeting as soon as it is saved. Send the invitations, or save it without people.");
        // With files it is made for the user alone, and its people come last. Saved again after a stop halfway, it is found and goes on from there.
        bool files = value.Files is { Count: > 0 }; var made = EventMap.New(files ? value with { Attendees = [] } : value, zone);
        async Task<CalendarEvent> Complete(JsonElement e)
        {
            if (!files) return await ReadAsync(e, cancel).ConfigureAwait(false);
            // Read once more, because only a question of its own brings what Correspo noted on the event, and that tells the description apart from what Microsoft added to it.
            e = await OneAsync(Text(e, "id"), cancel).ConfigureAwait(false) ?? e;
            return await UpdateAsync(e, await ReadAsync(e, cancel).ConfigureAwait(false), value, zone, false, notify, cancel).ConfigureAwait(false);
        }
        for (int attempt = 1; ; attempt++)
        {
            JsonElement raw;
            try { raw = await client.PostAsync("me/events", made, cancel, Utc).ConfigureAwait(false); }
            catch (GraphException ex) when (ex.Lost || ex.Error == MailError.Conflict)
            {
                var (asked, there) = await Ask(() => OursAsync(value.Uid, cancel)).ConfigureAwait(false);
                if (there is { } e) return await Complete(e).ConfigureAwait(false);
                // The ticket inside makes a second attempt safe even if the first is still on its way.
                if (!asked || !ex.Lost || attempt == 2) throw;
                continue;
            }
            return await Complete(raw).ConfigureAwait(false);
        }
    }
}
