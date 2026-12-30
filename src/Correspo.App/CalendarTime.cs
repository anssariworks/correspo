using System.Globalization;
using System.Text.RegularExpressions;

namespace Correspo.Shell;

public enum WeekChoice { Automatic, SundayToThursday, MondayToFriday }

/// <summary>The first day of a week and its five working days.</summary>
public sealed record WeekShape(DayOfWeek First, DayOfWeek Work)
{
    public static WeekShape For(WeekChoice choice, CultureInfo culture) => choice switch
    {
        WeekChoice.SundayToThursday => new(DayOfWeek.Sunday, DayOfWeek.Sunday),
        WeekChoice.MondayToFriday => new(DayOfWeek.Monday, DayOfWeek.Monday),
        _ => new(culture.DateTimeFormat.FirstDayOfWeek, culture.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Sunday ? DayOfWeek.Sunday : DayOfWeek.Monday)
    };
    static int After(DayOfWeek from, DayOfWeek day) => ((int)day - (int)from + 7) % 7;
    public bool Working(DateTime day) => After(Work, day.DayOfWeek) < 5;
    public DateTime WeekOf(DateTime day) => day.Date.AddDays(-After(First, day.DayOfWeek));
    /// <summary>The first working day of the week shown for this day. A weekend belongs to the calendar week it's drawn in.</summary>
    public DateTime WorkWeekOf(DateTime day)
    {
        if (Working(day)) return day.Date.AddDays(-After(Work, day.DayOfWeek));
        return WeekOf(day).AddDays(After(First, Work));
    }
}

/// <summary>Wall clocks, time zones and typed times.</summary>
public static partial class CalendarTime
{
    public static TimeZoneInfo? Zone(string? id) => id is { Length: > 0 } && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;
    public static string Iana(TimeZoneInfo zone) => zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var id) ? id : "UTC";
    /// <summary>The moment a clock in the zone shows this time. A time skipped by a clock change moves forward with the clock.</summary>
    public static DateTimeOffset At(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall += TimeSpan.FromHours(1);
        return new(wall, zone.GetUtcOffset(wall));
    }
    public static DateTimeOffset In(DateTimeOffset moment, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(moment, zone);

    /// <summary>Where an event sits on the user's own calendar. All-day events belong to dates, so they never shift between zones.</summary>
    public static (DateTime Start, DateTime End) Wall(CalendarEvent e, TimeZoneInfo zone)
    {
        if (!e.AllDay) return (In(e.Start, zone).DateTime, In(e.End, zone).DateTime);
        var start = e.Start.Date;
        return (start, e.End.Date > start ? e.End.Date : start.AddDays(1));
    }

    static CultureInfo Culture => CultureInfo.CurrentCulture;
    /// <summary>Windows was given another time zone while Correspo runs.</summary>
    public static event Action? ZoneChanged;
    /// <summary>.NET keeps the zone it knew until it is told to forget it. Every window hears of a new time, and the first one finds the difference.</summary>
    internal static void LookAtZone() { var was = TimeZoneInfo.Local; TimeZoneInfo.ClearCachedData(); if (was.Id != TimeZoneInfo.Local.Id) ZoneChanged?.Invoke(); }
    /// <summary>The time of day, on the clock chosen in the preferences. <see cref="DayClock"/> decides.</summary>
    public static string Clock(DateTime time) => time.ToString("t", Culture);
    public static string Day(DateTime day, bool year = false) => day.ToString(year ? "ddd d MMM yyyy" : "ddd d MMM", Culture);
    /// <summary>"Tue 12 Jan, 14:00–14:45", with the year when it isn't this one.</summary>
    public static string Range(DateTime start, DateTime end, bool allDay, DateTime today)
    {
        bool year = start.Year != today.Year || end.Year != today.Year;
        if (allDay)
        {
            var last = end.AddDays(-1);
            return last > start ? $"{Day(start, year)} to {Day(last, year)}" : Day(start, year) + ", all day";
        }
        return end.Date == start.Date || end == start.Date.AddDays(1) ? $"{Day(start, year)}, {Clock(start)}–{Clock(end)}" : $"{Day(start, year)}, {Clock(start)} to {Day(end, year)}, {Clock(end)}";
    }
    public static string Length(TimeSpan span)
    {
        if (span.TotalMinutes < 60) return $"{span.TotalMinutes:0} min";
        if (span.TotalHours < 24) return span.TotalHours == 1 ? "1 hour" : $"{span.TotalHours.ToString("0.##", Culture)} hours";
        return span.TotalDays == 1 ? "1 day" : $"{span.TotalDays.ToString("0.##", Culture)} days";
    }
    public static string City(TimeZoneInfo zone) => Iana(zone) is "UTC" or "Etc/UTC" ? "UTC" : Iana(zone).Split('/')[^1].Replace('_', ' ');
    public static string Offset(TimeSpan offset) => "UTC" + (offset == default ? "" : (offset < default(TimeSpan) ? "−" : "+") + (offset.Minutes == 0 ? $"{Math.Abs(offset.Hours)}" : offset.Duration().ToString(@"h\:mm")));
    public static string Label(TimeZoneInfo zone, DateTimeOffset when) => City(zone) is "UTC" ? "UTC" : $"{City(zone)} ({Offset(zone.GetUtcOffset(when))})";
    /// <summary>Two names for zones that keep the same time around this date are one zone to the reader.</summary>
    public static bool SameTime(TimeZoneInfo a, TimeZoneInfo b, DateTimeOffset when) => a.GetUtcOffset(when) == b.GetUtcOffset(when);

    [GeneratedRegex(@"^(\d{1,2}?)(?:\s*[:.h]?\s*(\d{2})(?:[:.]\d{2})?)?\s*([ap](?:\.?\s?m\.?)?|ص|م)?$", RegexOptions.IgnoreCase)] private static partial Regex Typed();
    /// <summary>
    /// Reads times the way people type them, on either clock: 9, 930, 9.30, 14:00, 2pm.
    /// On the 12-hour clock "4" alone can be either half of the day. It stays in the half the field was in, so a typed time never goes from the afternoon to the morning by itself.
    /// Twelve is noon to everybody, and midnight only where the field was in the hour after it.
    /// </summary>
    /// <param name="had">The time that stood in the field.</param>
    public static TimeOnly? Read(string? text, TimeSpan? had = null)
    {
        text = string.Concat((text ?? "").Trim().Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c == '\u202F' ? ' ' : c));
        if (Typed().Match(text) is { Success: true } m)
        {
            int hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), minute = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            char half = m.Groups[3].Success ? char.ToLowerInvariant(m.Groups[3].Value[0]) : ' ';
            if (half != ' ' && hour is < 1 or > 12) return null;
            if (half == ' ' && had is { } before && DayClock.Now == Hours.Twelve && hour is >= 1 and <= 12) half = before.Hours >= 12 || hour == 12 && before.Hours > 0 ? 'p' : 'a';
            if (half is 'p' or 'م' && hour < 12) hour += 12; else if (half is 'a' or 'ص' && hour == 12) hour = 0;
            return hour < 24 && minute < 60 ? new TimeOnly(hour, minute) : null;
        }
        // The words of the region for the halves of the day, where it has its own.
        var region = new CultureInfo(Culture.Name); return TimeOnly.TryParseExact(text, [region.DateTimeFormat.ShortTimePattern, region.DateTimeFormat.LongTimePattern], region, DateTimeStyles.AllowWhiteSpaces, out var other) ? other : null;
    }
}

public enum RepeatKind { None, Daily, Weekly, Monthly, Yearly }

/// <summary>A repeat pattern the event window can show and edit, and its RRULE text. Rules it can't express are kept exactly as they came.</summary>
public sealed record Repeat
{
    static readonly string[] codes = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
    static readonly string[] ordinals = ["first", "second", "third", "fourth"];
    public RepeatKind Kind { get; init; }
    public int Every { get; init; } = 1;
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];
    /// <summary>1 to 4, or -1 for the last one. Zero means the pattern uses the day of the month.</summary>
    public int Ordinal { get; init; }
    public int MonthDay { get; init; }
    public int Month { get; init; }
    /// <summary>Where a week begins when a pattern skips weeks. Monday unless the rule says otherwise.</summary>
    public DayOfWeek WeekStart { get; init; } = DayOfWeek.Monday;
    public DateTime? Until { get; init; }
    public int? Count { get; init; }
    /// <summary>The original text of a rule this window can't edit.</summary>
    public string? Foreign { get; init; }

    public static readonly Repeat Never = new();

    public static Repeat Read(string? rule, DateTime start, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(rule)) return Never;
        var foreign = new Repeat { Kind = RepeatKind.Daily, Foreign = rule };
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries)) { int eq = part.IndexOf('='); if (eq > 0) parts[part[..eq].Trim()] = part[(eq + 1)..].Trim(); }
        if (parts.Keys.Any(k => k.ToUpperInvariant() is not ("FREQ" or "INTERVAL" or "BYDAY" or "BYMONTHDAY" or "BYMONTH" or "BYSETPOS" or "UNTIL" or "COUNT" or "WKST"))) return foreign;
        if (!Enum.TryParse<RepeatKind>(parts.GetValueOrDefault("FREQ"), true, out var kind) || !Enum.IsDefined(kind) || kind == RepeatKind.None) return foreign;
        int Number(string key, int fallback) => parts.TryGetValue(key, out var s) ? int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : int.MinValue : fallback;
        int ordinal = Number("BYSETPOS", 0), day = Number("BYMONTHDAY", 0), month = Number("BYMONTH", 0), every = Number("INTERVAL", 1), count = Number("COUNT", 0);
        if (every < 1 || count < 0 || day is < 0 or > 31 || month is < 0 or > 12) return foreign;
        var days = new List<DayOfWeek>();
        foreach (var item in (parts.GetValueOrDefault("BYDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = item.Length >= 2 ? Array.IndexOf(codes, item[^2..].ToUpperInvariant()) : -1; if (at < 0) return foreign;
            if (item.Length > 2) { if (ordinal != 0 || !int.TryParse(item[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ordinal)) return foreign; }
            days.Add((DayOfWeek)at);
        }
        if (ordinal is < -1 or > 4 || kind == RepeatKind.Daily && (days.Count > 0 || day > 0 || month > 0) || kind == RepeatKind.Weekly && (ordinal != 0 || day > 0 || month > 0)) return foreign;
        if (kind is RepeatKind.Monthly or RepeatKind.Yearly && (days.Count > 1 || days.Count == 1 != (ordinal != 0)) || kind == RepeatKind.Monthly && month > 0) return foreign;
        DateTime? until = null;
        if (parts.TryGetValue("UNTIL", out var end))
        {
            if (DateTime.TryParseExact(end, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) until = TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date;
            else if (DateTime.TryParseExact(end, ["yyyyMMdd", "yyyyMMdd'T'HHmmss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var plain)) until = plain.Date;
            else return foreign;
            if (until.Value.Year > 2200) return foreign;
        }
        int first = Math.Max(0, Array.IndexOf(codes, (parts.GetValueOrDefault("WKST") ?? "MO").ToUpperInvariant()));
        return new Repeat
        {
            Kind = kind, Every = every, Ordinal = ordinal, Until = until, Count = count > 0 ? count : null, WeekStart = kind == RepeatKind.Weekly && every > 1 && days.Count > 1 ? (DayOfWeek)first : DayOfWeek.Monday,
            Days = days.Count > 0 ? days : kind == RepeatKind.Weekly ? [start.DayOfWeek] : [],
            MonthDay = kind is RepeatKind.Monthly or RepeatKind.Yearly && ordinal == 0 ? day > 0 ? day : start.Day : 0, Month = kind == RepeatKind.Yearly ? month > 0 ? month : start.Month : 0
        };
    }

    public string? Rule(TimeZoneInfo zone, bool allDay)
    {
        if (Kind == RepeatKind.None) return null;
        if (Foreign != null) return Foreign;
        var text = "FREQ=" + Kind.ToString().ToUpperInvariant();
        if (Every > 1) text += ";INTERVAL=" + Every;
        if (Kind == RepeatKind.Weekly) text += ";BYDAY=" + string.Join(",", Days.Order().Select(d => codes[(int)d])) + (Every > 1 && Days.Count > 1 && WeekStart != DayOfWeek.Monday ? ";WKST=" + codes[(int)WeekStart] : "");
        if (Kind == RepeatKind.Yearly) text += ";BYMONTH=" + Month;
        if (Kind is RepeatKind.Monthly or RepeatKind.Yearly) text += Ordinal != 0 ? $";BYDAY={Ordinal}{codes[(int)Days[0]]}" : ";BYMONTHDAY=" + MonthDay;
        if (Count is { } count) text += ";COUNT=" + count;
        // The last date counts to its end on the event's own clock, which the standard wants written in UTC.
        else if (Until is { } last) text += ";UNTIL=" + (allDay ? last.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : CalendarTime.At(last.Date.AddDays(1).AddSeconds(-1), zone).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        return text;
    }

    public string Describe()
    {
        if (Kind == RepeatKind.None) return "Does not repeat";
        if (Foreign != null) return "Repeats on a custom pattern";
        var names = CultureInfo.CurrentCulture.DateTimeFormat;
        string Which() => $"the {(Ordinal < 0 ? "last" : ordinals[Ordinal - 1])} {names.GetDayName(Days[0])}";
        string text = Kind switch
        {
            RepeatKind.Daily => Every == 1 ? "Every day" : $"Every {Every} days",
            RepeatKind.Weekly => (Every == 1 ? "Every " : $"Every {Every} weeks on ") + Join(Days.Order().Select(d => names.GetDayName(d)).ToList()),
            RepeatKind.Monthly => (Every == 1 ? "Every month" : $"Every {Every} months") + " on " + (Ordinal != 0 ? Which() : "day " + MonthDay),
            _ => (Every == 1 ? "Every year" : $"Every {Every} years") + " on " + (Ordinal != 0 ? Which() + " of " + names.GetMonthName(Month) : $"{MonthDay} {names.GetMonthName(Month)}")
        };
        return text + (Count is { } n ? $", {Plural(n, "time")}" : Until is { } end ? " until " + end.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "");
    }
    static string Join(IReadOnlyList<string> words) => words.Count < 2 ? string.Concat(words) : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];

    /// <summary>Null when the first event is on a day the pattern names, otherwise the first date that is.</summary>
    public DateTime? Moved(DateTime start)
    {
        if (Foreign != null || Kind is RepeatKind.None or RepeatKind.Daily) return null;
        for (var day = start.Date; day < start.Date.AddYears(9); day = day.AddDays(1)) if (On(day)) return day == start.Date ? null : day;
        return null;
    }
    /// <summary>The first date of the pattern on or after a day. Null when there is none, or when only the mailbox can tell.</summary>
    public DateTime? Next(DateTime start, DateTime after)
    {
        if (Kind == RepeatKind.None || after <= start.Date) return start.Date;
        if (Foreign != null) return null;
        int seen = 0; var week = start.Date.AddDays(-(((int)start.DayOfWeek - (int)WeekStart + 7) % 7));
        for (var day = start.Date; day <= after.AddYears(9) && (Until == null || day <= Until); day = day.AddDays(1))
        {
            bool on = Kind switch
            {
                RepeatKind.Daily => (day - start.Date).Days % Every == 0, RepeatKind.Weekly => On(day) && (day - week).Days / 7 % Every == 0,
                RepeatKind.Monthly => On(day) && ((day.Year - start.Year) * 12 + day.Month - start.Month) % Every == 0, _ => On(day) && (day.Year - start.Year) % Every == 0
            };
            if (!on) continue;
            if (++seen > (Count ?? int.MaxValue)) return null;
            if (day >= after.Date) return day;
        }
        return null;
    }
    bool On(DateTime day) => Kind switch
    {
        RepeatKind.Weekly => Days.Contains(day.DayOfWeek),
        _ => (Kind == RepeatKind.Monthly || day.Month == Month) && (Ordinal == 0 ? day.Day == MonthDay : day.DayOfWeek == Days[0] && (Ordinal < 0 ? day.AddDays(7).Month != day.Month : (day.Day - 1) / 7 + 1 == Ordinal))
    };
    public bool Same(Repeat other) => this with { Days = [] } == other with { Days = [] } && Days.SequenceEqual(other.Days);
}
