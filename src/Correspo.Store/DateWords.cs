using System.Globalization;

namespace Correspo;

/// <summary>Dates as people type them in a search: today, last week, monday, march, march 2025, 2025, 5/3/2026, 2026-03-05, a range with .. or a comparison.</summary>
internal static class DateWords
{
    static readonly DateTimeFormatInfo names = CultureInfo.InvariantCulture.DateTimeFormat;
    /// <summary>Days and months by name, the way they are looked for: whole, or by their first three letters.</summary>
    internal static readonly string[] Named = [.. names.DayNames.Concat(names.MonthNames.Where(m => m.Length > 0)).Select(n => n.ToLowerInvariant())];
    /// <summary>Whether Windows writes the month before the day here, as in 3/27/2026. What Correspo shows and what somebody types are then the same.</summary>
    internal static bool MonthFirst(CultureInfo culture) { string p = culture.DateTimeFormat.ShortDatePattern; return p.IndexOf('M') is >= 0 and var m && p.IndexOf('d') is >= 0 and var d && m < d; }

    /// <param name="text">Already folded, so digits are ASCII and letters are lower case.</param>
    /// <param name="monthFirst">What 5/3/2026 means. A day that can only be read the other way round is read that way.</param>
    /// <returns>UTC ticks, from inclusive to exclusive. Null when the text isn't a date.</returns>
    public static (long From, long To)? Parse(string text, DateTimeOffset now, TimeZoneInfo zone, DayOfWeek weekStart, bool monthFirst = false)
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
            foreach (string way in monthFirst ? new[] { "M/d/yyyy", "d/M/yyyy" } : ["d/M/yyyy", "M/d/yyyy"])
                if (DateOnly.TryParseExact(words, way, CultureInfo.InvariantCulture, DateTimeStyles.None, out var slashed)) return (slashed, slashed);
            if (DateOnly.TryParseExact(words, ["yyyy-M-d", "yyyy/M/d", "d.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return (date, date);
            // A name alone is the last one that has begun: on a Wednesday, monday is two days ago and friday is last week's.
            string[] parts = words.Split(' ', StringSplitOptions.RemoveEmptyEntries); if (parts.Length is 0 or > 2) return null;
            bool Year(string t, out int year) => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out year) && year is >= 1970 and < 2200;
            if (parts.Length == 1 && Year(parts[0], out int whole)) return (new(whole, 1, 1), new(whole, 12, 31));
            int name = Array.FindIndex(Named, n => n == parts[0] || parts[0].Length == 3 && n.StartsWith(parts[0], StringComparison.Ordinal)); if (name < 0) return null;
            if (name < 7) { if (parts.Length > 1) return null; var last = today.AddDays(-(((int)today.DayOfWeek - name + 7) % 7)); return (last, last); }
            int which = name - 6, of = which <= today.Month ? today.Year : today.Year - 1; if (parts.Length > 1 && !Year(parts[1], out of)) return null;
            var begin = new DateOnly(of, which, 1); return (begin, begin.AddMonths(1).AddDays(-1));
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
