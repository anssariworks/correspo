using System.Globalization;

namespace Correspo;

/// <summary>Dates as people type them in a search: today, last week, 5/3/2026, 2026-03-05, a range with .. or a comparison.</summary>
internal static class DateWords
{
    /// <param name="text">Already folded, so digits are ASCII and letters are lower case.</param>
    /// <returns>UTC ticks, from inclusive to exclusive. Null when the text isn't a date.</returns>
    public static (long From, long To)? Parse(string text, DateTimeOffset now, TimeZoneInfo zone, DayOfWeek weekStart)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        string sign = text.StartsWith(">=", StringComparison.Ordinal) || text.StartsWith("<=", StringComparison.Ordinal) ? text[..2]
            : text.StartsWith('>') || text.StartsWith('<') ? text[..1] : "";
        if (sign.Length > 0)
        {
            if (Days(text[sign.Length..].Trim()) is not { } day) return null;
            return sign switch
            {
                ">" => (After(day.Last), long.MaxValue),
                ">=" => (Start(day.First), long.MaxValue),
                "<" => (0, Start(day.First)),
                _ => (0, After(day.Last)),
            };
        }
        int dots = text.IndexOf("..", StringComparison.Ordinal);
        if (dots < 0) return Days(text) is { } one ? (Start(one.First), After(one.Last)) : null;

        string left = text[..dots].Trim(), right = text[(dots + 2)..].Trim();
        var from = Days(left);
        var to = Days(right);
        if ((from == null && to == null) || (from == null && left.Length > 0) || (to == null && right.Length > 0)) return null;
        if (from is { } a && to is { } b && a.First > b.First) (from, to) = (to, from);
        return (from is { } f ? Start(f.First) : 0, to is { } t ? After(t.Last) : long.MaxValue);

        (DateOnly First, DateOnly Last)? Days(string words)
        {
            var week = today.AddDays(-(((int)today.DayOfWeek - (int)weekStart + 7) % 7));
            var month = new DateOnly(today.Year, today.Month, 1);
            switch (words.Replace(" ", ""))
            {
                case "today": return (today, today);
                case "yesterday": return (today.AddDays(-1), today.AddDays(-1));
                case "thisweek": return (week, week.AddDays(6));
                case "lastweek": return (week.AddDays(-7), week.AddDays(-1));
                case "thismonth": return (month, month.AddMonths(1).AddDays(-1));
                case "lastmonth": return (month.AddMonths(-1), month.AddDays(-1));
                case "thisyear": return (new(today.Year, 1, 1), new(today.Year, 12, 31));
                case "lastyear": return (new(today.Year - 1, 1, 1), new(today.Year - 1, 12, 31));
            }
            return DateOnly.TryParseExact(words, ["d/M/yyyy", "yyyy-M-d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? (date, date) : null;
        }

        long After(DateOnly day) => day == DateOnly.MaxValue ? long.MaxValue : Start(day.AddDays(1));

        // Some zones change their clocks at midnight. A skipped midnight starts at the change, a repeated one at its first occurrence.
        long Start(DateOnly day)
        {
            var midnight = day.ToDateTime(TimeOnly.MinValue);
            var offset = zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight);
            return Math.Max(0, midnight.Ticks - offset.Ticks);
        }
    }
}
