using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Correspo.Shell;

/// <summary>What a meeting message says about its meeting. Reads the few properties the reader needs and ignores everything it doesn't know.</summary>
public sealed partial record Invite
{
    public string Method { get; init; } = "";
    public string Uid { get; init; } = "";
    public DateTimeOffset? Occurrence { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public bool AllDay { get; init; }
    /// <summary>The zone the sender wrote the time in. Null for UTC and floating times.</summary>
    public TimeZoneInfo? Zone { get; init; }
    public string Title { get; init; } = "";
    public string Location { get; init; } = "";
    public string? Comment { get; init; }
    public string? Url { get; init; }
    public string? Rule { get; init; }
    public int Sequence { get; init; }
    public bool Cancelled { get; init; }
    public MailAddress Organizer { get; init; } = new("", "");
    public IReadOnlyList<Attendee> Attendees { get; init; } = [];

    sealed record Property(string Name, Dictionary<string, string> With, string Value);

    /// <param name="local">Used for times without a zone.</param>
    public static Invite? Read(string? text, TimeZoneInfo local)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string method = ""; var events = new List<List<Property>>(); List<Property>? now = null; int inside = 0;
        foreach (var line in Unfold(text))
        {
            if (Parse(line) is not { } p) continue;
            switch (p.Name)
            {
                case "BEGIN" when now == null && p.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase): events.Add(now = []); break;
                // An alarm inside the event has a description and times of its own.
                case "BEGIN" when now != null: inside++; break;
                case "END" when inside > 0: inside--; break;
                case "END" when p.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase): now = null; break;
                case "METHOD" when now == null: method = p.Value.Trim().ToUpperInvariant(); break;
                default: if (inside == 0) now?.Add(p); break;
            }
        }
        // A series can travel with its changed occurrences. The one without RECURRENCE-ID is the series itself.
        var chosen = events.FirstOrDefault(e => !e.Any(p => p.Name == "RECURRENCE-ID")) ?? events.FirstOrDefault();
        return chosen == null ? null : Build(method, chosen, local);
    }

    static Invite? Build(string method, List<Property> all, TimeZoneInfo local)
    {
        Property? One(string name) => all.FirstOrDefault(p => p.Name == name);
        string Text(string name) => One(name) is { } p ? Plain(p.Value).Trim() : "";
        if (Text("UID") is not { Length: > 0 } uid || One("DTSTART") is not { } from || Moment(from, local) is not { } start) return null;
        var end = One("DTEND") is { } to && Moment(to, local) is { } e ? e.At : One("DURATION") is { } d && Span(d.Value) is { } span ? start.At + span : start.Day ? start.At.AddDays(1) : start.At;
        return new Invite
        {
            Method = method, Uid = uid, Start = start.At, End = end < start.At ? start.At : end, AllDay = start.Day, Zone = start.Zone,
            Occurrence = One("RECURRENCE-ID") is { } id ? Moment(id, local)?.At : null, Title = Text("SUMMARY"), Location = Text("LOCATION"), Comment = Text("COMMENT") is { Length: > 0 } c ? c : null,
            Url = Text("X-MICROSOFT-SKYPETEAMSMEETINGURL") is { Length: > 0 } u ? u : null, Rule = One("RRULE")?.Value.Trim(), Sequence = int.TryParse(Text("SEQUENCE"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0,
            Cancelled = Text("STATUS").Equals("CANCELLED", StringComparison.OrdinalIgnoreCase), Organizer = One("ORGANIZER") is { } o ? Person(o) : new("", ""),
            Attendees = all.Where(p => p.Name == "ATTENDEE").Select(p => new Attendee(Person(p), p.With.GetValueOrDefault("ROLE")?.Equals("OPT-PARTICIPANT", StringComparison.OrdinalIgnoreCase) == true,
                p.With.GetValueOrDefault("PARTSTAT")?.ToUpperInvariant() switch { "ACCEPTED" => ResponseStatus.Accepted, "TENTATIVE" => ResponseStatus.Tentative, "DECLINED" => ResponseStatus.Declined, _ => ResponseStatus.NotResponded },
                p.With.GetValueOrDefault("CUTYPE")?.ToUpperInvariant() is "ROOM" or "RESOURCE")).Where(a => a.Address.Address.Length > 0).ToList()
        };
    }

    static IEnumerable<string> Unfold(string text)
    {
        var line = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var part = raw.TrimEnd('\r');
            if (part.Length > 0 && part[0] is ' ' or '\t') { line.Append(part, 1, part.Length - 1); continue; }
            if (line.Length > 0) yield return line.ToString();
            line.Clear().Append(part);
        }
        if (line.Length > 0) yield return line.ToString();
    }
    static Property? Parse(string line)
    {
        bool quoted = false; int colon = -1; var cuts = new List<int>();
        for (int i = 0; i < line.Length && colon < 0; i++)
        {
            if (line[i] == '"') quoted = !quoted; else if (!quoted && line[i] == ';') cuts.Add(i); else if (!quoted && line[i] == ':') colon = i;
        }
        if (colon <= 0) return null;
        var with = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); cuts.Add(colon);
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            var part = line[(cuts[i] + 1)..cuts[i + 1]]; int eq = part.IndexOf('=');
            if (eq > 0) with[part[..eq].Trim()] = part[(eq + 1)..].Trim().Trim('"');
        }
        return new(line[..cuts[0]].Trim().ToUpperInvariant(), with, line[(colon + 1)..]);
    }
    static string Plain(string value) => Escaped().Replace(value, m => m.Groups[1].Value is "n" or "N" ? "\n" : m.Groups[1].Value);
    [GeneratedRegex(@"\\(.)")] private static partial Regex Escaped();
    static MailAddress Person(Property p)
    {
        var value = p.Value.Trim(); if (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        if (!Recipients.Valid(value) && p.With.GetValueOrDefault("EMAIL") is { } email) value = email;
        return new(p.With.GetValueOrDefault("CN") is { } name && !name.Equals(value, StringComparison.OrdinalIgnoreCase) ? name : "", value);
    }

    static (DateTimeOffset At, bool Day, TimeZoneInfo? Zone)? Moment(Property p, TimeZoneInfo local)
    {
        var value = p.Value.Trim();
        if (DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return Sane(day) ? (CalendarTime.At(day, local), true, null) : null;
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) return Sane(utc) ? (new(utc), false, null) : null;
        if (!DateTime.TryParseExact(value, ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall) || !Sane(wall)) return null;
        var zone = Zoned(p.With.GetValueOrDefault("TZID"));
        return (CalendarTime.At(wall, zone ?? local), false, zone);
    }
    /// <summary>Dates at the very edge of the calendar would overflow when moved between zones.</summary>
    static bool Sane(DateTime t) => t.Year is > 1600 and < 5000;
    /// <summary>Zone names come as IANA, as Windows names, or with a vendor's path in front.</summary>
    static TimeZoneInfo? Zoned(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var parts = id.Trim('/').Split('/');
        for (int i = 0; i < parts.Length; i++) if (CalendarTime.Zone(string.Join('/', parts[i..])) is { } zone) return zone;
        return null;
    }
    [GeneratedRegex(@"^([+-]?)P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$", RegexOptions.IgnoreCase)] private static partial Regex Duration();
    static TimeSpan? Span(string value)
    {
        if (Duration().Match(value.Trim()) is not { Success: true } m || m.Groups[1].Value == "-") return null;
        int N(int g) => int.TryParse(m.Groups[g].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? Math.Min(n, 100000) : 0;
        return new TimeSpan(N(2) * 7 + N(3), N(4), N(5), N(6));
    }

    /// <summary>The same facts in the shape the rest of the calendar works with.</summary>
    public CalendarEvent As(string account) => new()
    {
        Account = account, Id = "", Uid = Uid, Title = Title, Location = Location, Start = Start, End = End, AllDay = AllDay, TimeZone = Zone != null ? CalendarTime.Iana(Zone) : "UTC", Organizer = Organizer, Attendees = Attendees,
        MyResponse = ResponseStatus.NotResponded, RecurrenceRule = Rule, Occurrence = Occurrence, Sequence = Sequence, OnlineMeetingUrl = Url
    };
}
