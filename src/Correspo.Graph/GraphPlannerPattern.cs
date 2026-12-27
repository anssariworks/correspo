using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

enum RepeatUnit { Daily, Weekly, Monthly, Yearly }

/// <summary>
/// How a series repeats, in the terms both sides share. Microsoft knows fewer patterns than an RRULE can write, so a rule either means exactly the same there or is refused.
/// </summary>
/// <param name="Days">The days of the week as bits, Sunday first.</param>
/// <param name="Ordinal">1 to 4, or -1 for the last one. Zero means the day of the month counts.</param>
/// <param name="Day">The day of the month. Microsoft takes the last day in months that are shorter.</param>
sealed record RepeatPattern(RepeatUnit Unit, int Every, int Days, int Ordinal, int Day, int Month, DayOfWeek WeekStart, DateOnly? Until, int? Count)
{
    static readonly string[] codes = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
    static readonly string[] places = ["first", "second", "third", "fourth", "last"];
    const string Unknown = "Microsoft 365 can't repeat an event in this way. Choose a daily, weekly, monthly or yearly pattern.";
    static MailException No(string why = Unknown) => new(MailError.NotSupported, why);
    static IEnumerable<int> Bits(int days) => Enumerable.Range(0, 7).Where(d => (days & 1 << d) != 0);
    bool ByDate => Unit is RepeatUnit.Monthly or RepeatUnit.Yearly && Ordinal == 0;

    /// <summary>Drops what makes no difference, so that two patterns are equal when they mean the same.</summary>
    RepeatPattern Settled() => this with
    {
        WeekStart = Unit == RepeatUnit.Weekly && Every > 1 && Bits(Days).Count() > 1 ? WeekStart : DayOfWeek.Monday,
        Day = !ByDate ? 0 : Unit == RepeatUnit.Yearly ? Math.Min(Day, DateTime.DaysInMonth(2024, Month)) : Day, Month = Unit == RepeatUnit.Yearly ? Month : 0
    };

    // The rule as text

    public static RepeatPattern Read(string rule, DateTimeOffset start, TimeZoneInfo zone, bool allDay)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (part.Split('=', 2) is not [var key, var value] || !parts.TryAdd(key.Trim(), value.Trim().ToUpperInvariant())) throw new MailException(MailError.Invalid, "That repeat pattern isn't valid.");
        if (parts.Keys.Any(k => k.ToUpperInvariant() is not ("FREQ" or "INTERVAL" or "BYDAY" or "BYMONTHDAY" or "BYMONTH" or "BYSETPOS" or "UNTIL" or "COUNT" or "WKST"))) throw No();
        int Number(string key, int otherwise) => !parts.TryGetValue(key, out var text) ? otherwise : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : throw No();
        var unit = parts.GetValueOrDefault("FREQ") switch { "DAILY" => RepeatUnit.Daily, "WEEKLY" => RepeatUnit.Weekly, "MONTHLY" => RepeatUnit.Monthly, "YEARLY" => RepeatUnit.Yearly, _ => throw No() };
        int every = Number("INTERVAL", 1), place = Number("BYSETPOS", 0), month = Number("BYMONTH", 0), days = 0, ordinal = 0;
        if (every < 1 || month is < 0 or > 12) throw No();
        foreach (var item in (parts.GetValueOrDefault("BYDAY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int day = item.Length >= 2 ? Array.IndexOf(codes, item[^2..]) : -1;
            if (day < 0 || item.Length > 2 && (ordinal != 0 || days != 0 || !int.TryParse(item[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ordinal)) || item.Length == 2 && ordinal != 0) throw No();
            days |= 1 << day;
        }
        var date = allDay ? start.Date : start.In(zone).Date; bool dated = parts.ContainsKey("BYMONTHDAY"), slow = unit is RepeatUnit.Monthly or RepeatUnit.Yearly;
        if (!slow && (ordinal != 0 || place != 0 || dated || month != 0) || unit == RepeatUnit.Daily && days != 0 || unit == RepeatUnit.Monthly && month != 0) throw No();
        if (unit == RepeatUnit.Weekly && days == 0) days = 1 << (int)date.DayOfWeek;
        if (unit == RepeatUnit.Yearly && month == 0) month = days == 0 && !dated ? date.Month : throw No();
        int dayOfMonth = 0;
        if (slow && days != 0)
        {
            if (dated || ordinal != 0 == (place != 0)) throw No();
            ordinal += place;
            if (ordinal is not (-1 or >= 1 and <= 4)) throw No();
        }
        else if (slow) dayOfMonth = DayOfMonth(parts.GetValueOrDefault("BYMONTHDAY") ?? date.Day.ToString(CultureInfo.InvariantCulture), place, month);
        int week = Array.IndexOf(codes, parts.GetValueOrDefault("WKST") ?? "MO");
        DateOnly? until = parts.TryGetValue("UNTIL", out var end) ? Last(end, allDay ? default : start.In(zone).TimeOfDay, zone) : null;
        int? count = parts.ContainsKey("COUNT") ? Number("COUNT", 0) : null;
        if (week < 0 || count < 1 || until != null && count != null) throw new MailException(MailError.Invalid, "That repeat pattern isn't valid.");
        if (until < DateOnly.FromDateTime(date)) throw new MailException(MailError.Invalid, "The repeat ends before the first event.");
        var pattern = new RepeatPattern(unit, every, days, ordinal, dayOfMonth, month, (DayOfWeek)week, until, count).Settled();
        return pattern.Falls(date) ? pattern : throw new MailException(MailError.Invalid, "The first event has to be on a day the pattern names.");
    }

    /// <summary>A rule that names day 31 skips shorter months, and Microsoft takes their last day. Only a rule that asks for exactly that can be kept.</summary>
    static int DayOfMonth(string text, int place, int month)
    {
        int longest = month == 0 ? 31 : DateTime.DaysInMonth(2024, month), shortest = month == 0 ? 28 : DateTime.DaysInMonth(2023, month);
        if (text == "-1" && place is 0 or 1 or -1) return 31;
        var days = text.Split(',').Select(t => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 31 ? n : throw No()).Order().ToList();
        if (days.Count > 1) return place == -1 && days[0] <= shortest && days[^1] - days[0] == days.Count - 1 && days.Distinct().Count() == days.Count && days[^1] >= shortest ? days[^1] : throw No();
        if (place is not (0 or 1 or -1)) throw No();
        if (days[0] > longest) throw new MailException(MailError.Invalid, "That month has no such day.");
        return days[0] <= shortest ? days[0] : throw No(month == 0
            ? $"Microsoft 365 can't leave out the months without a day {days[0]}. Choose a day up to 28, or a weekday such as the last Friday." : "Microsoft 365 can't leave out the years without a 29 February. Choose another day.");
    }

    /// <summary>The last date an event can start on. The rule may end in the middle of a day, before that day's event.</summary>
    static DateOnly Last(string text, TimeSpan time, TimeZoneInfo zone)
    {
        var none = DateTimeStyles.None; var culture = CultureInfo.InvariantCulture;
        if (DateTime.TryParseExact(text, "yyyyMMdd", culture, none, out var day)) return DateOnly.FromDateTime(day);
        if (DateTime.TryParseExact(text, "yyyyMMdd'T'HHmmss'Z'", culture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var end)) end = new DateTimeOffset(end).In(zone).DateTime;
        else if (!DateTime.TryParseExact(text, "yyyyMMdd'T'HHmmss", culture, none, out end)) throw new MailException(MailError.Invalid, "That repeat pattern isn't valid.");
        return DateOnly.FromDateTime(end.TimeOfDay >= time ? end : end.AddDays(-1));
    }

    bool Falls(DateTime date)
    {
        if (Unit == RepeatUnit.Daily) return true;
        if (Unit == RepeatUnit.Yearly && date.Month != Month) return false;
        int length = DateTime.DaysInMonth(date.Year, date.Month);
        if (ByDate) return date.Day == Math.Min(Day, length);
        if ((Days & 1 << (int)date.DayOfWeek) == 0) return false;
        if (Unit == RepeatUnit.Weekly) return true;
        var fitting = Enumerable.Range(1, length).Where(d => (Days & 1 << (int)new DateTime(date.Year, date.Month, d).DayOfWeek) != 0).ToList();
        return fitting[Ordinal < 0 ? ^1 : Ordinal - 1] == date.Day;
    }

    public string Rule(TimeZoneInfo zone, bool allDay)
    {
        var text = "FREQ=" + Unit.ToString().ToUpperInvariant() + (Every > 1 ? $";INTERVAL={Every}" : "");
        var days = string.Join(',', Bits(Days).Select(d => codes[d]));
        if (Unit == RepeatUnit.Weekly) text += ";BYDAY=" + days + (WeekStart != DayOfWeek.Monday ? ";WKST=" + codes[(int)WeekStart] : "");
        if (Unit == RepeatUnit.Yearly) text += $";BYMONTH={Month}";
        if (ByDate)
        {
            int shortest = Unit == RepeatUnit.Monthly ? 28 : DateTime.DaysInMonth(2023, Month);
            text += ";BYMONTHDAY=" + (Day <= shortest ? Day.ToString(CultureInfo.InvariantCulture) : string.Join(',', Enumerable.Range(shortest, Day - shortest + 1)) + ";BYSETPOS=-1");
        }
        else if (Ordinal != 0) text += Bits(Days).Count() == 1 ? $";BYDAY={Ordinal}{days}" : $";BYDAY={days};BYSETPOS={Ordinal}";
        if (Count is { } count) return text + $";COUNT={count}";
        // The last date counts to its end on the event's own clock, which the standard wants written in UTC.
        return Until is not { } last ? text : text + ";UNTIL=" + (allDay ? last.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : EventTimes.At(last.ToDateTime(default).AddDays(1).AddSeconds(-1), zone).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
    }

    // The same in Microsoft's terms

    /// <summary>Null when the event doesn't repeat, or repeats in a way that is new to Correspo.</summary>
    public static RepeatPattern? Read(JsonElement? recurrence)
    {
        if (recurrence is not { } r || Part(r, "pattern") is not { } p || Part(r, "range") is not { } range) return null;
        static int Named(string day) => Enum.TryParse<DayOfWeek>(day, true, out var d) ? (int)d : 1;
        int days = List(p, "daysOfWeek").Aggregate(0, (all, d) => all | 1 << Named(d.GetString() ?? "")), place = Array.IndexOf(places, Text(p, "index").ToLowerInvariant());
        (RepeatUnit Unit, bool ByDay)? kind = Text(p, "type").ToLowerInvariant() switch
        {
            "daily" => (RepeatUnit.Daily, false), "weekly" => (RepeatUnit.Weekly, true), "absolutemonthly" => (RepeatUnit.Monthly, false), "relativemonthly" => (RepeatUnit.Monthly, true),
            "absoluteyearly" => (RepeatUnit.Yearly, false), "relativeyearly" => (RepeatUnit.Yearly, true), _ => null
        };
        if (kind is not { } k || k.ByDay && days == 0) return null;
        DateOnly? until = Text(range, "type").Equals("endDate", StringComparison.OrdinalIgnoreCase) && DateOnly.TryParseExact(Text(range, "endDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ? last : null;
        int? count = Text(range, "type").Equals("numbered", StringComparison.OrdinalIgnoreCase) ? Number(range, "numberOfOccurrences") : null;
        int ordinal = !k.ByDay || k.Unit == RepeatUnit.Weekly ? 0 : place switch { 4 => -1, < 0 => 1, _ => place + 1 };
        // Without a word about it, a week begins on Sunday there.
        return new RepeatPattern(k.Unit, Math.Max(1, Number(p, "interval")), k.ByDay ? days : 0, ordinal, Math.Clamp(Number(p, "dayOfMonth"), 1, 31), Math.Clamp(Number(p, "month"), 1, 12),
            Known(p, "firstDayOfWeek") is { } first ? (DayOfWeek)Named(first) : DayOfWeek.Sunday, until, count).Settled();
    }

    public JsonObject Json(DateTime start, TimeZoneInfo zone)
    {
        static string Name(int day) => ((DayOfWeek)day).ToString().ToLowerInvariant();
        var pattern = new JsonObject
        {
            ["type"] = Unit switch { RepeatUnit.Daily => "daily", RepeatUnit.Weekly => "weekly", RepeatUnit.Monthly => ByDate ? "absoluteMonthly" : "relativeMonthly", _ => ByDate ? "absoluteYearly" : "relativeYearly" }, ["interval"] = Every
        };
        if (Days != 0) pattern["daysOfWeek"] = new JsonArray([.. Bits(Days).Select(d => (JsonNode)Name(d)!)]);
        if (Unit == RepeatUnit.Weekly) pattern["firstDayOfWeek"] = Name((int)WeekStart);
        if (Ordinal != 0) pattern["index"] = places[Ordinal < 0 ? 4 : Ordinal - 1];
        if (ByDate) pattern["dayOfMonth"] = Day;
        if (Unit == RepeatUnit.Yearly) pattern["month"] = Month;
        static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var range = new JsonObject { ["type"] = Count != null ? "numbered" : Until != null ? "endDate" : "noEnd", ["startDate"] = Date(DateOnly.FromDateTime(start)), ["recurrenceTimeZone"] = EventTimes.Windows(zone) };
        if (Count is { } count) range["numberOfOccurrences"] = count;
        else if (Until is { } last) range["endDate"] = Date(last);
        return new() { ["pattern"] = pattern, ["range"] = range };
    }
}
