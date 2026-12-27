using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Correspo.Formats;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>What the occurrences of a series have in common.</summary>
sealed record SeriesFacts(string Id, string Uid, string? Rule);

/// <summary>Events as Microsoft writes them and as Correspo does.</summary>
static partial class EventMap
{
    public const string Fields = "id,changeKey,iCalUId,type,seriesMasterId,originalStart,originalStartTimeZone,subject,location,body,start,end,isAllDay,organizer,isOrganizer,attendees,responseStatus,showAs,"
        + "isReminderOn,reminderMinutesBeforeStart,recurrence,isCancelled,sensitivity,isOnlineMeeting,onlineMeeting,onlineMeetingUrl,allowNewTimeProposals,hideAttendees,responseRequested,hasAttachments,categories";
    const string Named = "String {b1f0c6de-52a4-4c0e-9d57-3f6a8e2174cb} Name ";
    /// <summary>The Uid Correspo gave a new event. Exchange gives it one of its own, so this is how the event is found again.</summary>
    public const string OurUid = Named + "CorrespoUid";
    /// <summary>A fingerprint of the description as it was sent, because Exchange stores it in other words.</summary>
    public const string OurBody = Named + "CorrespoBody";
    /// <summary>How often the organiser has sent the meeting again. Only the property behind the event says so.</summary>
    public const string Sequence = "Integer {00062002-0000-0000-C000-000000000046} Id 0x8201";
    /// <summary>Stands for a pattern that is new to Correspo. The event window shows it as a custom one, and it is never sent back.</summary>
    const string Foreign = "FREQ=X-OTHER";
    static readonly HashSet<string> own = ["showAs", "isReminderOn", "reminderMinutesBeforeStart", "sensitivity", "categories"];
    static readonly MessageFormats formats = new();

    // Reading

    /// <param name="local">Stands in for a zone Outlook made up itself. The moment stays right.</param>
    public static CalendarEvent Read(Account account, JsonElement e, SeriesFacts? series, TimeZoneInfo local)
    {
        var zone = ZoneOf(e, local); bool allDay = Yes(e, "isAllDay");
        DateTimeOffset At(DateTimeOffset? given) => given is not { } g ? default : allDay ? EventTimes.Midnight(g, zone) : g.In(zone);
        var organizer = Address(Part(e, "organizer"));
        List<Attendee> attendees = [.. List(e, "attendees").Select(a => new Attendee(Address(a), Text(a, "type") == "optional", Answer(Part(a, "status") is { } s ? Text(s, "response") : ""), Text(a, "type") == "resource") { Answered = Part(a, "status") is { } told && Text(told, "time") is { Length: > 0 } at && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when) && when.Year > 1900 ? when : null, Proposed = Slot(a, zone) })
            .Where(a => a.Address.Address.Length > 0 && !a.Address.Same(organizer.Address))];
        bool occurrence = Text(e, "type") is "occurrence" or "exception";
        return new()
        {
            Account = account.Id, Id = Text(e, "id"), Uid = series?.Uid ?? (occurrence ? WholeUid(Text(e, "iCalUId")) : Text(e, "iCalUId")), Title = Text(e, "subject"), Location = Part(e, "location") is { } place ? Text(place, "displayName") : "",
            BodyHtml = Body(e), Start = At(Part(e, "start") is { } start ? EventTimes.Moment(start) : null), End = At(Part(e, "end") is { } end ? EventTimes.Moment(end) : null), AllDay = allDay, TimeZone = EventTimes.Iana(zone),
            Organizer = organizer, Attendees = attendees,
            MyResponse = Yes(e, "isOrganizer") ? attendees.Count > 0 ? ResponseStatus.Organizer : ResponseStatus.None : Answer(Part(e, "responseStatus") is { } mine ? Text(mine, "response") : ""),
            ShowAs = Text(e, "showAs") switch { "free" => BusyStatus.Free, "tentative" => BusyStatus.Tentative, "oof" => BusyStatus.OutOfOffice, "workingElsewhere" => BusyStatus.WorkingElsewhere, _ => BusyStatus.Busy },
            ReminderMinutes = Yes(e, "isReminderOn") ? Number(e, "reminderMinutesBeforeStart") : null,
            RecurrenceRule = occurrence ? series?.Rule : Rule(e, local), Occurrence = occurrence && EventTimes.Original(e) is { } original ? At(original) : null,
            IsException = Text(e, "type") == "exception", Cancelled = Yes(e, "isCancelled"), Sequence = int.TryParse(Property(e, "0x8201"), out var n) ? n : 0,
            OnlineMeetingUrl = (Part(e, "onlineMeeting") is { } online ? Known(online, "joinUrl") : null) ?? Known(e, "onlineMeetingUrl"), Private = Text(e, "sensitivity") is "private" or "confidential",
            HasFiles = Yes(e, "hasAttachments"), HideAttendees = Yes(e, "hideAttendees"), RequestResponses = !No(e, "responseRequested"), AllowProposals = !No(e, "allowNewTimeProposals"), Categories = [.. List(e, "categories").Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!)]
        };
    }
    public static string? Rule(JsonElement e, TimeZoneInfo local) => Part(e, "recurrence") is { } r ? RepeatPattern.Read(r)?.Rule(ZoneOf(e, local), Yes(e, "isAllDay")) ?? Foreign : null;
    public static TimeZoneInfo ZoneOf(JsonElement e, TimeZoneInfo local) =>
        EventTimes.Zone(Text(e, "originalStartTimeZone")) ?? (Part(e, "recurrence") is { } r && Part(r, "range") is { } range ? EventTimes.Zone(Text(range, "recurrenceTimeZone")) : null) ?? local;
    static ResponseStatus Answer(string text) => text switch
    {
        "organizer" => ResponseStatus.Organizer, "accepted" => ResponseStatus.Accepted, "tentativelyAccepted" => ResponseStatus.Tentative, "declined" => ResponseStatus.Declined, _ => ResponseStatus.NotResponded
    };
    static bool No(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.False };
    static TimeSlot? Slot(JsonElement attendee, TimeZoneInfo zone) => Part(attendee, "proposedNewTime") is { } p && Part(p, "start") is { } a && Part(p, "end") is { } b && EventTimes.Moment(a) is { } from && EventTimes.Moment(b) is { } to ? new(from.In(zone), to.In(zone)) : null;
    static string Body(JsonElement e)
    {
        if (Part(e, "body") is not { } body || Text(body, "content") is not { Length: > 0 } content) return "";
        if (Text(body, "contentType").Equals("text", StringComparison.OrdinalIgnoreCase)) return $"<p>{WebUtility.HtmlEncode(content.ReplaceLineEndings("\n")).Replace("\n", "<br>")}</p>";
        return Empty(content) ? "" : content;
    }
    public static string? Property(JsonElement e, string name) =>
        List(e, "singleValueExtendedProperties").Where(p => Text(p, "id").EndsWith(name, StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "value")).FirstOrDefault();

    /// <summary>Exchange writes the date of an occurrence into its iCalUId. Without it, this is the Uid the whole series has, also in invitations.</summary>
    public static string WholeUid(string uid) => Dated().IsMatch(uid) ? uid[..32] + "00000000" + uid[40..] : uid;
    /// <summary>The Uid of a meeting to which somebody was invited for this one date only. Null when the Uid isn't Exchange's own.</summary>
    public static string? UidOn(string uid, DateTimeOffset day) => Dated().IsMatch(uid) ? $"{uid[..32]}{day.Year:X4}{day.Month:X2}{day.Day:X2}{uid[40..]}" : null;
    [GeneratedRegex("^040000008200E00074C5B7101A82E008[0-9A-F]{8}(?:[0-9A-F]{2})+$", RegexOptions.IgnoreCase)] private static partial Regex Dated();

    // Writing

    static bool Empty(string html) => !html.Contains("<img", StringComparison.OrdinalIgnoreCase) && Plain(html).Length == 0;
    static string Plain(string html) => Spaces().Replace(formats.PlainText(html), " ").Trim();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    static string Print(string html) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html)));
    /// <summary>The same for every attempt to create this event, so Exchange itself turns a second one away.</summary>
    public static string Ticket(string uid) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("Correspo event " + uid)).AsSpan(0, 16)).ToString("D");
    static JsonObject Kept(string id, string value) => new() { ["id"] = id, ["value"] = value };
    static DateTime LastDay(CalendarEvent e) => e.End.Date > e.Start.Date ? e.End.Date : e.Start.Date.AddDays(1);
    static string Kind(Attendee a) => a.Resource ? "resource" : a.Optional ? "optional" : "required";

    static void Times(JsonObject into, CalendarEvent e, TimeZoneInfo zone, bool repeats)
    {
        into["start"] = EventTimes.Json(e.Start, zone, e.AllDay || repeats, e.AllDay);
        into["end"] = EventTimes.Json(e.AllDay ? new(LastDay(e), default) : e.End, zone, e.AllDay || repeats, e.AllDay);
        into["isAllDay"] = e.AllDay;
    }
    static void Reminder(JsonObject into, int? minutes)
    {
        into["isReminderOn"] = minutes != null;
        if (minutes is { } m) into["reminderMinutesBeforeStart"] = m;
    }
    static void Description(JsonObject into, string html) => into["body"] = new JsonObject { ["contentType"] = "html", ["content"] = html };
    static JsonArray People(CalendarEvent e) => [.. e.Attendees.Select(a => new JsonObject { ["type"] = Kind(a), ["emailAddress"] = new JsonObject { ["address"] = a.Address.Address, ["name"] = a.Address.Display } })];
    static void Online(JsonObject into) => (into["isOnlineMeeting"], into["onlineMeetingProvider"]) = (true, "teamsForBusiness");
    static JsonArray Names(IEnumerable<string> names) => [.. names.Select(n => JsonValue.Create(n))];
    static string Shown(BusyStatus s) => s switch { BusyStatus.Free => "free", BusyStatus.Tentative => "tentative", BusyStatus.OutOfOffice => "oof", BusyStatus.WorkingElsewhere => "workingElsewhere", _ => "busy" };

    public static JsonObject New(CalendarEvent e, TimeZoneInfo zone)
    {
        var made = new JsonObject
        {
            ["subject"] = e.Title, ["location"] = new JsonObject { ["displayName"] = e.Location }, ["showAs"] = Shown(e.ShowAs), ["sensitivity"] = e.Private ? "private" : "normal", ["transactionId"] = Ticket(e.Uid),
            ["singleValueExtendedProperties"] = new JsonArray(Kept(OurUid, e.Uid), Kept(OurBody, Print(e.BodyHtml)))
        };
        Description(made, e.BodyHtml); Times(made, e, zone, e.RecurrenceRule != null); Reminder(made, e.ReminderMinutes);
        if (e.Attendees.Count > 0) made["attendees"] = People(e);
        if (e.RecurrenceRule is { } rule) made["recurrence"] = RepeatPattern.Read(rule, e.Start, zone, e.AllDay).Json(e.AllDay ? e.Start.Date : e.Start.In(zone).Date, zone);
        // Any link asks for a meeting that can be joined online. Its address is for Microsoft to give.
        if (e.OnlineMeetingUrl != null) Online(made);
        // Left out while they are as usual.
        if (e.HideAttendees) made["hideAttendees"] = true;
        if (!e.RequestResponses) made["responseRequested"] = false;
        if (!e.AllowProposals) made["allowNewTimeProposals"] = false;
        if (e.Categories.Count > 0) made["categories"] = Names(e.Categories);
        return made;
    }

    /// <summary>
    /// Only what differs. Everything sent here is an update to everyone invited, so saving the same thing again has to come out empty. That is also how a save whose answer was lost is recognised.
    /// </summary>
    /// <param name="one">A single occurrence, which can't have a pattern of its own.</param>
    /// <param name="lenient">The caller says that nothing others see has changed, so a description that only reads differently is none.</param>
    public static JsonObject Changes(JsonElement raw, CalendarEvent now, CalendarEvent next, TimeZoneInfo zone, bool one, bool lenient)
    {
        var changes = new JsonObject();
        if (now.Title.Trim() != next.Title.Trim()) changes["subject"] = next.Title;
        if (now.Location.Trim() != next.Location.Trim()) changes["location"] = new JsonObject { ["displayName"] = next.Location };
        bool repeats = !one && next.RecurrenceRule != null; var was = EventTimes.Zone(now.TimeZone)!;
        bool moved = now.AllDay != next.AllDay || (next.AllDay ? (now.Start.Date, LastDay(now)) != (next.Start.Date, LastDay(next)) : now.Start != next.Start || now.End != next.End || !EventTimes.Same(was, EventTimes.Sent(next.Start, zone, repeats)));
        if (moved) Times(changes, next, zone, repeats);
        if (!one)
        {
            var before = RepeatPattern.Read(Part(raw, "recurrence")); bool pattern = next.RecurrenceRule != now.RecurrenceRule;
            if (repeats && (moved || pattern) && RepeatPattern.Read(next.RecurrenceRule!, next.Start, zone, next.AllDay) is var after && (moved || after != before)) changes["recurrence"] = after.Json(next.AllDay ? next.Start.Date : next.Start.In(zone).Date, zone);
            else if (!repeats && Part(raw, "recurrence") != null) changes["recurrence"] = null;
        }
        if (!SameBody(raw, now.BodyHtml, next.BodyHtml, lenient))
        {
            Description(changes, next.BodyHtml);
            changes["singleValueExtendedProperties"] = new JsonArray(Kept(OurBody, Print(next.BodyHtml)));
        }
        static HashSet<string> Set(CalendarEvent e) => [.. e.Attendees.Select(a => Kind(a) + " " + a.Address.Address.ToLowerInvariant())];
        if (!Set(now).SetEquals(Set(next))) changes["attendees"] = People(next);
        if (next.OnlineMeetingUrl != null && now.OnlineMeetingUrl == null && !Yes(raw, "isOnlineMeeting")) Online(changes);
        if (now.HideAttendees != next.HideAttendees) changes["hideAttendees"] = next.HideAttendees;
        if (now.RequestResponses != next.RequestResponses) changes["responseRequested"] = next.RequestResponses;
        if (!now.Categories.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(next.Categories)) changes["categories"] = Names(next.Categories);
        if (now.ShowAs != next.ShowAs) changes["showAs"] = Shown(next.ShowAs);
        if (now.ReminderMinutes != next.ReminderMinutes) Reminder(changes, next.ReminderMinutes);
        if (now.Private != next.Private) changes["sensitivity"] = next.Private ? "private" : "normal";
        return changes;
    }
    /// <summary>Whether a change concerns the others in a meeting, and not only the user's own calendar.</summary>
    public static bool Shared(JsonObject changes) => changes.Any(c => !own.Contains(c.Key));

    static bool SameBody(JsonElement raw, string now, string next, bool lenient)
    {
        if (now == next || Empty(now) && Empty(next)) return true;
        // Microsoft adds the joining details of a Teams meeting below what was written.
        string there = Plain(now), wanted = Plain(next);
        bool words = there == wanted || Yes(raw, "isOnlineMeeting") && there.StartsWith(wanted, StringComparison.Ordinal);
        return words && (lenient || Property(raw, "CorrespoBody") == Print(next));
    }
}
