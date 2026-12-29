namespace Correspo;

/// <summary>What a person can change in an event. The time is one thing with its days, its zone and its pattern, because none of them means anything without the others.</summary>
[Flags]
public enum EventPart { None = 0, Title = 1, Location = 2, Description = 4, Time = 8, People = 16, Online = 32, Files = 64, Responses = 128, Proposals = 256, HiddenPeople = 512, Reminder = 1024, ShowAs = 2048, Private = 4096, Categories = 8192 }

/// <summary>Who hears of a change.</summary>
public enum EventNews { Nobody, OnlyThoseChanged, Everyone }

/// <summary>
/// The one rule for changing an event: what a person changed is the difference between the event as it was opened and the event as it was left, and only that is put onto the event as it is now.
/// Whatever was changed elsewhere in the meantime stays. Every service that stores events goes by it, and every window that asks who will be told.
/// </summary>
public static class EventChanges
{
    /// <summary>One's own settings on an event. Nobody else sees them, and nobody is told.</summary>
    public const EventPart Own = EventPart.Reminder | EventPart.ShowAs | EventPart.Private | EventPart.Categories;

    static (DateTimeOffset, DateTimeOffset, bool, string, string?) Time(CalendarEvent e) => (e.Start, e.End, e.AllDay, e.TimeZone, e.RecurrenceRule);
    static bool Same(CalendarEvent a, CalendarEvent b, EventPart part) => part switch
    {
        EventPart.Title => a.Title.Trim() == b.Title.Trim(), EventPart.Location => a.Location.Trim() == b.Location.Trim(), EventPart.Description => a.BodyHtml == b.BodyHtml, EventPart.Time => Time(a) == Time(b),
        EventPart.People => a.Attendees.Count == b.Attendees.Count && a.Attendees.All(x => Of(b, x) is { } y && Kind(x) == Kind(y)), EventPart.Online => a.OnlineMeetingUrl == b.OnlineMeetingUrl,
        // A list that isn't given was not looked at.
        EventPart.Files => b.Files == null || a.Files != null && a.Files.Select(f => f.Id).ToHashSet().SetEquals(b.Files.Select(f => f.Id)) && b.Files.All(f => f.Id.Length > 0),
        EventPart.Responses => a.RequestResponses == b.RequestResponses, EventPart.Proposals => a.AllowProposals == b.AllowProposals, EventPart.HiddenPeople => a.HideAttendees == b.HideAttendees,
        EventPart.Reminder => a.ReminderMinutes == b.ReminderMinutes, EventPart.ShowAs => a.ShowAs == b.ShowAs, EventPart.Private => a.Private == b.Private,
        _ => a.Categories.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b.Categories)
    };
    static readonly EventPart[] all = [.. Enum.GetValues<EventPart>().Where(p => p != EventPart.None)];
    static (bool, bool) Kind(Attendee a) => (a.Optional, a.Resource);
    static Attendee? Of(CalendarEvent e, Attendee who) => e.Attendees.FirstOrDefault(a => a.Address.Same(who.Address.Address));

    /// <summary>What is different in the second.</summary>
    public static EventPart Between(CalendarEvent opened, CalendarEvent left) => all.Where(p => !Same(opened, left, p)).Aggregate(EventPart.None, (sum, p) => sum | p);

    /// <summary>What was changed here and elsewhere too, each to something else. People, categories and files are never among them: what came and what went on either side fits together.</summary>
    public static EventPart Clash(CalendarEvent opened, CalendarEvent left, CalendarEvent now) =>
        all.Where(p => p is not (EventPart.People or EventPart.Categories or EventPart.Files) && !Same(opened, left, p) && !Same(opened, now, p) && !Same(left, now, p)).Aggregate(EventPart.None, (sum, p) => sum | p);

    /// <summary>The event as it is now, with what was changed here and nothing else of what was seen here.</summary>
    /// <param name="without">Changes that are given up.</param>
    public static CalendarEvent Onto(CalendarEvent opened, CalendarEvent left, CalendarEvent now, EventPart without = EventPart.None)
    {
        var changed = Between(opened, left) & ~without; bool Is(EventPart p) => (changed & p) != 0;
        if (Is(EventPart.Time)) now = now with { Start = left.Start, End = left.End, AllDay = left.AllDay, TimeZone = left.TimeZone, RecurrenceRule = left.RecurrenceRule };
        return now with
        {
            Title = Is(EventPart.Title) ? left.Title : now.Title, Location = Is(EventPart.Location) ? left.Location : now.Location, BodyHtml = Is(EventPart.Description) ? left.BodyHtml : now.BodyHtml,
            OnlineMeetingUrl = Is(EventPart.Online) ? left.OnlineMeetingUrl : now.OnlineMeetingUrl, Attendees = Is(EventPart.People) ? People(opened, left, now) : now.Attendees,
            RequestResponses = Is(EventPart.Responses) ? left.RequestResponses : now.RequestResponses, AllowProposals = Is(EventPart.Proposals) ? left.AllowProposals : now.AllowProposals, HideAttendees = Is(EventPart.HiddenPeople) ? left.HideAttendees : now.HideAttendees,
            ReminderMinutes = Is(EventPart.Reminder) ? left.ReminderMinutes : now.ReminderMinutes, ShowAs = Is(EventPart.ShowAs) ? left.ShowAs : now.ShowAs, Private = Is(EventPart.Private) ? left.Private : now.Private,
            Categories = Is(EventPart.Categories) ? Names(opened.Categories, left.Categories, now.Categories) : now.Categories,
            Files = !Is(EventPart.Files) ? null : now.Files is not { } there || opened.Files is not { } seen ? left.Files : [.. there.Where(f => seen.All(o => o.Id != f.Id) || left.Files!.Any(l => l.Id == f.Id)), .. left.Files!.Where(l => l.Id.Length == 0)]
        };
    }
    /// <summary>The event with one's own settings as they are in the other.</summary>
    public static CalendarEvent WithOwn(CalendarEvent e, CalendarEvent from) => e with { ReminderMinutes = from.ReminderMinutes, ShowAs = from.ShowAs, Private = from.Private, Categories = from.Categories };
    static IReadOnlyList<Attendee> People(CalendarEvent opened, CalendarEvent left, CalendarEvent now) =>
    [
        // Whoever is there now stays, with their answer, unless they were taken off here. Whether they have to come is what was said last.
        .. now.Attendees.Where(a => Of(opened, a) == null || Of(left, a) != null).Select(a => Of(left, a) is { } wanted && (Of(opened, a) is not { } was || Kind(was) != Kind(wanted)) ? a with { Optional = wanted.Optional, Resource = wanted.Resource } : a),
        .. left.Attendees.Where(a => Of(opened, a) == null && Of(now, a) == null)
    ];
    /// <summary>What was changed in one date for the whole series, when that date stands apart from it. Its own time and title aren't those of the series, so only the difference goes over: half an hour later is half an hour later for all.</summary>
    /// <param name="at">The moment a wall clock in the zone of the event shows this.</param>
    public static CalendarEvent Across(CalendarEvent opened, CalendarEvent left, CalendarEvent now, Func<DateTime, DateTimeOffset> at)
    {
        var next = Onto(opened, left, now); if (Same(opened, left, EventPart.Time)) return next;
        var start = now.Start.DateTime + (left.Start.DateTime - opened.Start.DateTime); var length = left.End - left.Start;
        return next with { Start = at(start), End = at(start + (length == opened.End - opened.Start ? now.End - now.Start : length)) };
    }
    /// <summary>A list of names with what was put in here and without what was taken out here.</summary>
    public static IReadOnlyList<string> Names(IReadOnlyList<string> opened, IReadOnlyList<string> left, IReadOnlyList<string> now)
    {
        bool In(IReadOnlyList<string> list, string name) => list.Contains(name, StringComparer.OrdinalIgnoreCase);
        return [.. now.Where(n => In(left, n) || !In(opened, n)), .. left.Where(n => !In(opened, n) && !In(now, n))];
    }

    /// <summary>Who came, who went, and who is asked in another way, such as optional instead of required.</summary>
    public static (int Added, int Removed, int Other) Moves(CalendarEvent opened, CalendarEvent left) =>
        (left.Attendees.Count(a => Of(opened, a) == null), opened.Attendees.Count(a => Of(left, a) == null), left.Attendees.Count(a => Of(opened, a) is { } was && Kind(was) != Kind(a)));

    /// <summary>
    /// Who has to hear of this. Who came and who went can stay between the organiser and those people, as long as nothing else is different. One's own settings are nobody's business, also when they change in the same go.
    /// </summary>
    public static EventNews News(CalendarEvent opened, CalendarEvent left)
    {
        var changed = Between(opened, left) & ~Own;
        return changed == EventPart.None || opened.Attendees.Count + left.Attendees.Count == 0 ? EventNews.Nobody : changed == EventPart.People && opened.Attendees.Count > 0 && Moves(opened, left).Other == 0 ? EventNews.OnlyThoseChanged : EventNews.Everyone;
    }
}

/// <summary>The same thing was changed elsewhere while the event was open. Nothing has been stored, and nobody was told.</summary>
/// <param name="opened">The event as it was opened, as it was left and as it is, all three speaking of the same date of a series.</param>
public sealed class EventClash(EventPart parts, CalendarEvent opened, CalendarEvent left, CalendarEvent now) : MailException(MailError.Conflict, "The event was changed somewhere else while it was open here.")
{
    public EventPart Parts { get; } = parts;
    public CalendarEvent Left { get; } = left;
    public CalendarEvent Now { get; } = now;
    /// <summary>The event as it is with everything that was changed here. Stored as a change to <see cref="Now"/>, it replaces what was done elsewhere.</summary>
    public CalendarEvent Mine => EventChanges.Onto(opened, Left, Now);
    /// <summary>The same without what was changed elsewhere too.</summary>
    public CalendarEvent Theirs => EventChanges.Onto(opened, Left, Now, Parts);
}
