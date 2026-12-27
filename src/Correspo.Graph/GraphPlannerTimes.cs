using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Moments and time zones between Microsoft's calendar, which knows zones by their Windows names, and Correspo, which keeps IANA names.</summary>
static class EventTimes
{
    public static TimeZoneInfo? Zone(string? id) => id is { Length: > 0 } && TimeZoneInfo.TryFindSystemTimeZoneById(id == "tzone://Microsoft/Utc" ? "UTC" : id, out var zone) ? zone : null;
    public static string Iana(TimeZoneInfo zone) => zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var id) ? id : "UTC";
    public static string Windows(TimeZoneInfo zone) => zone.HasIanaId && TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out var id) ? id : zone.Id;
    public static bool Same(TimeZoneInfo a, TimeZoneInfo b) => a.Id == b.Id || Windows(a) == Windows(b);
    public static DateTimeOffset In(this DateTimeOffset moment, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(moment, zone);

    /// <summary>The moment a clock in the zone shows this time. A time skipped by a clock change moves forward with the clock.</summary>
    public static DateTimeOffset At(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall += TimeSpan.FromHours(1);
        return new(wall, zone.GetUtcOffset(wall));
    }

    /// <summary>Null when the time or its zone can't be read.</summary>
    public static DateTimeOffset? Moment(JsonElement time) =>
        DateTime.TryParse(Text(time, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall) && Zone(Known(time, "timeZone") ?? "UTC") is { } zone ? At(wall, zone) : null;
    public static DateTimeOffset? Original(JsonElement e) =>
        DateTimeOffset.TryParse(Text(e, "originalStart"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : null;

    /// <summary>
    /// The date an all-day event names. Microsoft gives such dates as midnight without saying whose. A time other than midnight is one that was moved to the zone asked for, and belongs to the event's own.
    /// </summary>
    public static DateTimeOffset Midnight(DateTimeOffset given, TimeZoneInfo zone) => At(given.TimeOfDay == TimeSpan.Zero ? given.Date : given.In(zone).DateTime.AddHours(12).Date, zone);

    /// <summary>The zone a moment is sent in. The hour that a clock change repeats has two meanings, and only UTC says which one is meant.</summary>
    public static TimeZoneInfo Sent(DateTimeOffset moment, TimeZoneInfo zone, bool wall) => !wall && zone.IsAmbiguousTime(moment.In(zone).DateTime) ? TimeZoneInfo.Utc : zone;
    /// <param name="wall">The clock matters more than the moment, as it does for whole days and for what repeats.</param>
    public static JsonObject Json(DateTimeOffset moment, TimeZoneInfo zone, bool wall, bool allDay)
    {
        zone = Sent(moment, zone, wall);
        return new() { ["dateTime"] = (allDay ? moment.Date : moment.In(zone).DateTime).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture), ["timeZone"] = Windows(zone) };
    }
    /// <summary>A moment inside an address, always in UTC.</summary>
    public static string Address(DateTimeOffset moment) => moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
