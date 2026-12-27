using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using Ical.Net.Serialization;
using Ics = Ical.Net.CalendarComponents.CalendarEvent;
using IcsAttendee = Ical.Net.DataTypes.Attendee;

namespace Correspo.Controlled;

/// <summary>One event as it travels between mailboxes: the shared facts, without anybody's private settings.</summary>
/// <param name="Intended">How the organiser wants the time shown once accepted.</param>
/// <param name="Excluded">Original starts of the occurrences taken out of the series.</param>
sealed record Shared(CalendarEvent Event, BusyStatus Intended, IReadOnlyList<DateTimeOffset> Excluded, string? Comment = null);

/// <summary>Reads and writes iCalendar text, and works out recurrences in the organiser's time zone.</summary>
static class Itip
{
    const string Html = "X-ALT-DESC", Join = "X-MICROSOFT-SKYPETEAMSMEETINGURL", Busy = "X-MICROSOFT-CDO-INTENDEDSTATUS", Closed = "X-MICROSOFT-DISALLOW-COUNTER", Silent = "X-CORRESPO-NO-RESPONSE";
    const int MaximumOccurrences = 20_000;
    static readonly EvaluationOptions Limits = new() { MaxUnmatchedIncrementsLimit = 1_000 };

    public static TimeZoneInfo? Zone(string? id) => id != null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;
    public static string Iana(string id) => TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    public static DateTimeOffset In(this DateTimeOffset moment, string zone) => TimeZoneInfo.ConvertTime(moment, Zone(zone) ?? TimeZoneInfo.Utc);
    /// <summary>The moment a wall clock in the zone shows this time. A time skipped by a clock change moves forward with the clock.</summary>
    public static DateTimeOffset AtWall(DateTime local, string zone)
    {
        var info = Zone(zone) ?? TimeZoneInfo.Utc;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (info.IsInvalidTime(local)) local += TimeSpan.FromHours(1);
        return new(local, info.GetUtcOffset(local));
    }

    static CalDateTime Stamp(DateTimeOffset moment, CalendarEvent e) => e.AllDay
        ? new CalDateTime(DateOnly.FromDateTime(moment.In(e.TimeZone).DateTime))
        : new CalDateTime(moment.In(e.TimeZone).DateTime, e.TimeZone, true);

    static DateTimeOffset Moment(CalDateTime value, string zone) =>
        !value.HasTime || value.IsFloating ? AtWall(value.Value, zone) : new DateTimeOffset(DateTime.SpecifyKind(value.AsUtc, DateTimeKind.Utc)).In(zone);

    /// <summary>Null when the rule is usable, otherwise what's wrong with it.</summary>
    public static string? Problem(CalendarEvent e)
    {
        if (e.RecurrenceRule == null) return null;
        try
        {
            var rule = new RecurrenceRule(e.RecurrenceRule);
            if (rule.Frequency is not (FrequencyType.Daily or FrequencyType.Weekly or FrequencyType.Monthly or FrequencyType.Yearly) || rule.ByHour.Count + rule.ByMinute.Count + rule.BySecond.Count > 0)
                return "Meetings can repeat daily, weekly, monthly or yearly.";
            return Starts(e).Any() ? null : "That pattern never happens.";
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or EvaluationException) { return "That repeat pattern isn't valid."; }
    }

    /// <summary>Original starts of a series, in order. The rule runs on the organiser's wall clock, so a weekly 10:00 stays 10:00 when the clocks change.</summary>
    public static IEnumerable<DateTimeOffset> Starts(CalendarEvent e)
    {
        if (e.RecurrenceRule == null) return [e.Start];
        var source = new Ics { Start = Stamp(e.Start, e), RecurrenceRule = new RecurrenceRule(e.RecurrenceRule) };
        return source.GetOccurrences(null, Limits).Take(MaximumOccurrences).Select(o => Moment(o.Period.StartTime, e.TimeZone));
    }

    public static string Write(string method, IEnumerable<Shared> events, DateTimeOffset now)
    {
        var calendar = new Calendar { Method = method, ProductId = "-//Correspo//Practice mailbox//EN" };
        foreach (var shared in events)
        {
            var e = shared.Event;
            if (e.TimeZone != "UTC" && calendar.TimeZones.All(z => z.TzId != e.TimeZone)) calendar.AddTimeZone(VTimeZone.FromDateTimeZone(e.TimeZone, e.Start.UtcDateTime.AddYears(-1), false));
            var item = new Ics
            {
                Uid = e.Uid, Sequence = e.Sequence, DtStamp = new CalDateTime(now.UtcDateTime, "UTC", true), Summary = e.Title, Location = e.Location,
                Start = Stamp(e.Start, e), End = Stamp(e.End, e), Organizer = new Organizer(Link(e.Organizer.Address)) { CommonName = e.Organizer.Display },
                Status = method == "CANCEL" ? "CANCELLED" : "CONFIRMED", Class = e.Private ? "PRIVATE" : "PUBLIC", Transparency = shared.Intended == BusyStatus.Free ? "TRANSPARENT" : "OPAQUE",
                Description = Parsed.PlainText(e.BodyHtml).Trim() + (e.OnlineMeetingUrl is { } url ? "\n\nJoin the meeting: " + url : "")
            };
            foreach (var a in e.Attendees)
                item.Attendees.Add(new IcsAttendee(Link(a.Address.Address))
                {
                    CommonName = a.Address.Display, Rsvp = method == "REQUEST" && e.RequestResponses && a.Status == ResponseStatus.NotResponded, Type = a.Resource ? "RESOURCE" : "INDIVIDUAL",
                    Role = a.Resource ? "NON-PARTICIPANT" : a.Optional ? "OPT-PARTICIPANT" : "REQ-PARTICIPANT",
                    ParticipationStatus = a.Status switch { ResponseStatus.Accepted => "ACCEPTED", ResponseStatus.Tentative => "TENTATIVE", ResponseStatus.Declined => "DECLINED", _ => "NEEDS-ACTION" }
                });
            if (e.Occurrence is { } original) item.RecurrenceIdentifier = new RecurrenceIdentifier(Stamp(original, e), null);
            else if (e.RecurrenceRule != null)
            {
                item.RecurrenceRule = new RecurrenceRule(e.RecurrenceRule);
                foreach (var start in shared.Excluded) item.ExceptionDates.Add(Stamp(start, e));
            }
            if (e.BodyHtml.Length > 0) item.AddProperty(Html, e.BodyHtml);
            if (e.OnlineMeetingUrl is { } link) item.AddProperty(Join, link);
            item.AddProperty(Busy, shared.Intended switch { BusyStatus.Free => "FREE", BusyStatus.Tentative => "TENTATIVE", BusyStatus.OutOfOffice => "OOF", BusyStatus.WorkingElsewhere => "WORKINGELSEWHERE", _ => "BUSY" });
            if (!e.AllowProposals) item.AddProperty(Closed, "TRUE");
            if (!e.RequestResponses) item.AddProperty(Silent, "TRUE");
            if (!string.IsNullOrWhiteSpace(shared.Comment)) item.Comments.Add(shared.Comment);
            calendar.Events.Add(item);
        }
        return new CalendarSerializer().SerializeToString(calendar)!;
    }

    /// <summary>Null when the text isn't a usable calendar message. The mail itself is still delivered.</summary>
    public static (string Method, List<Shared> Events)? Read(string text)
    {
        try
        {
            if (Calendar.Load(text) is not { Events.Count: > 0 } calendar) return null;
            // An all-day event has dates only, so its zone comes from the definition sent with it.
            var home = calendar.TimeZones.FirstOrDefault()?.TzId is { } first && Zone(first) != null ? Iana(first) : "UTC";
            return (calendar.Method?.ToUpperInvariant() ?? "", [.. calendar.Events.Where(e => e is { Uid.Length: > 0, Start: not null }).Select(e => Read(e, home))]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; } // Someone else's text can fail anywhere in the parser.
    }

    static Shared Read(Ics e, string home)
    {
        var zone = e.Start!.TzId is { } id && Zone(id) != null ? Iana(id) : home;
        var html = Property(e, Html);
        var start = Moment(e.Start, zone);
        return new(new()
        {
            Account = "", Id = "", Uid = e.Uid!, Sequence = e.Sequence, Title = e.Summary ?? "", Location = e.Location ?? "",
            BodyHtml = html ?? (string.IsNullOrWhiteSpace(e.Description) ? "" : "<p>" + Notices.Escape(e.Description).Replace("&#xA;", "<br>") + "</p>"),
            Start = start, End = e.End is { } end ? Moment(end, zone) : start + (e.IsAllDay ? TimeSpan.FromDays(1) : TimeSpan.Zero), AllDay = !e.Start.HasTime, TimeZone = zone,
            Organizer = new(e.Organizer?.CommonName ?? "", Address(e.Organizer?.Value)),
            Attendees = [.. e.Attendees.Select(a => new Attendee(new(a.CommonName ?? "", Address(a.Value)), a.Role == "OPT-PARTICIPANT",
                a.ParticipationStatus?.ToUpperInvariant() switch { "ACCEPTED" => ResponseStatus.Accepted, "TENTATIVE" => ResponseStatus.Tentative, "DECLINED" => ResponseStatus.Declined, _ => ResponseStatus.NotResponded },
                a.Type is "RESOURCE" or "ROOM"))],
            RecurrenceRule = e.RecurrenceIdentifier == null ? e.RecurrenceRule?.ToString() : null, Occurrence = e.RecurrenceIdentifier is { } original ? Moment(original.StartTime, zone) : null,
            IsException = e.RecurrenceIdentifier != null, OnlineMeetingUrl = Property(e, Join), Private = e.Class is "PRIVATE" or "CONFIDENTIAL", AllowProposals = Property(e, Closed) != "TRUE", RequestResponses = Property(e, Silent) != "TRUE"
        }, Property(e, Busy) switch { "FREE" => BusyStatus.Free, "TENTATIVE" => BusyStatus.Tentative, "OOF" => BusyStatus.OutOfOffice, "WORKINGELSEWHERE" => BusyStatus.WorkingElsewhere, _ => BusyStatus.Busy },
            [.. e.ExceptionDates.GetAllDates().Select(d => Moment(d, zone))], e.Comments.FirstOrDefault());
    }

    static string? Property(Ics e, string name) => e.Properties.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value as string;
    static string Link(string address) => "mailto:" + address.Replace("%", "%25");
    static string Address(Uri? value) => value == null ? "" : Uri.UnescapeDataString(value.OriginalString is var s && s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? s[7..] : s);
}
