using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Formats;
using Correspo.Shell;
using Correspo.Verify.GraphMail;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>What is said about a time of day in the checks of both clocks.</summary>
static partial class HourKit
{
    [GeneratedRegex(@"(?<![\d:.+]|UTC-)\d{1,2}:\d{2}(?::\d{2})?(?![\d:])(?!\s?[AP]M\b)")] private static partial Regex Full();
    [GeneratedRegex(@"\d\s?[AP]M\b", RegexOptions.IgnoreCase)] private static partial Regex Half();
    /// <summary>A time in this text is written as the other clock writes it.</summary>
    public static bool Wrong(string text, Hours form) => (form == Hours.Twelve ? Full() : Half()).IsMatch(text);
    public static bool Right(string text, Hours form) => (form == Hours.Twelve ? Half() : Full()).IsMatch(text);
    public static Hours Other(this Hours form) => form == Hours.Twelve ? Hours.TwentyFour : Hours.Twelve;
    public static string Called(this Hours form) => form == Hours.Twelve ? "12-hour" : "24-hour";
    /// <summary>The time as this clock writes it, said here once more and not asked of the program.</summary>
    public static string Said(double hours, Hours form) => (DateTime.Today + TimeSpan.FromHours(hours)).ToString(form == Hours.Twelve ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// One clock for the whole app: that a single place decides it, that nothing stored or sent hears of it, that a typed time never changes its half of the day,
/// and what the rows say of yesterday. The windows themselves are walked through in <see cref="HoursEverywhere"/>.
/// </summary>
sealed class HoursChecks : IChecks
{
    public string Area => "Hours";
    public int Minimum => 60;
    public int Order => 600;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);
    static readonly Hours[] both = [Hours.TwentyFour, Hours.Twelve];

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; Dialog.Answer = (_, _) => 0;
        try
        {
            Judged(suite); Sources(suite); Forms(suite); Rows(suite); Read(suite); Quotes(suite); Kept(suite);
            await GraphAsync(suite); await SameAsync(suite);
        }
        finally { DayClock.Use(Hours.TwentyFour); Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    // ---- One place decides --------------------------------------------------------------------------------------------

    /// <summary>Patterns of its own that a line of source writes or reads a time with. The standard ones, "t" above all, follow the choice and aren't among them.</summary>
    static IEnumerable<string> Patterns(string line)
    {
        foreach (Match m in Regex.Matches(line, """(?<!\\)"((?:[^"\\]|\\.)*)"|:([^{}":]*(?::[^{}":]+)*)\}"""))
            foreach (var text in m.Groups[2].Success ? [m.Groups[2].Value] : Regex.Matches(m.Groups[1].Value, """\{[^{}"]*?:([^{}"]+)\}""").Select(x => x.Groups[1].Value).Append(m.Groups[1].Value))
            {
                string bare = Regex.Replace(text, @"'[^']*'", ""), plain = Regex.Replace(bare, @"\\+", "");
                if (plain.Length > 1 && Regex.IsMatch(plain, @"^[dMyHhmstfzK:.,/\-\s%]+$") && Regex.IsMatch(plain, @"H|(?<![a-z])hh?\W*mm|tt|(?<![a-z])h\s*t(?![a-z])|(?<![a-z])t(?![a-z])")) yield return text;
            }
    }
    /// <summary>The year first and then everything else is how files, logs and servers are written to. Nobody is shown that.</summary>
    static bool Wire(string pattern) => Regex.IsMatch(pattern, @"^yyyy-?MM-?dd");
    /// <summary>The few that are neither shown nor sent as they are, and how often each file has them.</summary>
    static readonly Dictionary<string, (int Times, string Why)> known = new(StringComparer.Ordinal)
    {
        ["Notices.cs HH:mm"] = (1, "quiet hours as they are stored"), ["PreferencesPages.cs HH:mm"] = (2, "the same, on their way there"), ["* ddHH"] = (1, "the id of a menu row"), ["CalendarTime.cs h\\:mm"] = (1, "how long, not when"),
        ["Receipts.cs HH:mm"] = (1, "a receipt for somebody else")
    };

    static void Judged(Suite suite)
    {
        string[] bad = ["var s = at.ToString(\"HH:mm\", CultureInfo.InvariantCulture);", "return $\"{a:h:mm tt}\";", "$\"{until:dddd d MMMM, t}\"", "time.ToString(\"hh\\\\:mm\")", "at.ToString(\"d MMM HH:mm\")", "at.ToString(\"h tt\")", "$\"{at:H:mm}\""];
        string[] good = ["at.ToString(\"t\", CultureInfo.CurrentCulture)", "$\"{until:t}\"", "d.ToString(\"ddd d MMM yyyy\")", "new[] { \"td\", \"th\", \"dt\" }", "\"shot.mdt\"", "$\"{x:0}:{y:00}\"", "\"Enter times such as \""];
        suite.Equal("", string.Join(" | ", bad.Where(b => !Patterns(b).Any())), "a line that writes an hour its own way is found"); suite.Equal("", string.Join(" | ", good.Where(g => Patterns(g).Any())), "and one that leaves it to the choice is not");
        suite.Check(HourKit.Wrong("at 14:30.", Hours.Twelve) && HourKit.Wrong("9:05", Hours.Twelve) && !HourKit.Wrong("2:30 PM, 9:05 AM", Hours.Twelve) && HourKit.Wrong("at 2:30 PM", Hours.TwentyFour) && HourKit.Wrong("2 PM", Hours.TwentyFour) && !HourKit.Wrong("14:30, 3 emails", Hours.TwentyFour), "a text with the other clock in it is known as one");
    }

    static string Root() { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "src", "Correspo.App", "UI.cs"))) return d.FullName; return ""; }
    static void Sources(Suite suite)
    {
        string root = Root(); suite.Check(root.Length > 0, "the source is there to be read"); if (root.Length == 0) return;
        List<string> own = [], other = [], theirs = []; var seen = new Dictionary<string, int>(StringComparer.Ordinal); char s = Path.DirectorySeparatorChar;
        // The practice service plays the other people and their programs, so it writes as they do.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{s}obj{s}") && !f.Contains($"{s}bin{s}") && !f.Contains("Correspo.Controlled")))
        {
            string name = Path.GetFileName(file); bool shown = file.Contains("Correspo.App"); int n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++; if (name == "Hours.cs") continue;
                foreach (var p in Patterns(line).Where(p => !Wire(p))) { string key = $"{name} {p}"; if (!known.ContainsKey(key)) key = "* " + p; if (known.ContainsKey(key)) seen[key] = seen.GetValueOrDefault(key) + 1; else own.Add($"{name}:{n} “{p}”"); }
                if (Regex.IsMatch(line, """ShortTimePattern\s*=|LongTimePattern\s*=|AMDesignator\s*=|CurrentCulture\s*=[^=>]|ToShort?TimeString|ToLongTimeString""")) other.Add($"{name}:{n}");
                if (shown && Regex.IsMatch(line, """ToString\("[tTfFgG]",\s*(?!\s|CultureInfo\.CurrentCulture|Culture\b)""")) other.Add($"{name}:{n}");
                // A module that sends or stores says the invariant culture. The two texts for a person in them are known.
                if (!shown && Regex.IsMatch(line, """ToString\("[tTfFgG]"|:[tTfFgG]\}""")) theirs.Add(name);
            }
        }
        suite.Equal("", string.Join(", ", own), "no place in the source writes or reads a time with a pattern of its own"); suite.Equal("", string.Join(", ", other), "none sets another clock, or asks for one by name");
        suite.Check(seen.All(k => k.Value <= known[k.Key].Times), "the few that are neither shown nor sent have not become more", string.Join(", ", seen.Select(k => $"{k.Key} {k.Value} times: {known[k.Key].Why}")));
        suite.Equal("Outbox.cs, Quotation.cs", string.Join(", ", theirs.Order(StringComparer.Ordinal)), "outside the windows a time is written for a person in two places only: why an email didn't go out, and the Sent line over a quoted one");
    }

    static void Forms(Suite suite)
    {
        var at = new DateTime(2026, 12, 29, 14, 5, 9); var kept = CultureInfo.CurrentCulture;
        foreach (var (form, times) in new[] { (Hours.TwentyFour, "14:05 | 14:05:09 | 00:00 | 12:00 | 09:30 | 14:00 | 00:00"), (Hours.Twelve, "2:05 PM | 2:05:09 PM | 12:00 AM | 12:00 PM | 9:30 AM | 2 PM | 12 AM") })
        {
            DayClock.Use(form); suite.Equal(times, string.Join(" | ", CalendarTime.Clock(at), at.ToString("T"), CalendarTime.Clock(at.Date), CalendarTime.Clock(at.Date.AddHours(12)), CalendarTime.Clock(at.Date.AddHours(9.5)), DayClock.Hour(at.Date.AddHours(14)), DayClock.Hour(at.Date)), form.Called() + ": how times look");
            suite.Check($"{at:t}" == CalendarTime.Clock(at) && at.ToString("f").EndsWith(CalendarTime.Clock(at), StringComparison.Ordinal) && string.Create(CultureInfo.InvariantCulture, $"{at:t}") == "14:05" && Task.Run(() => $"{at:t}").Result == CalendarTime.Clock(at), form.Called() + ": every way of writing one agrees, on another thread too, and the invariant culture stays out of it");
        }
        suite.Check(ReferenceEquals(kept, CultureInfo.CurrentCulture), "the choice changes the one culture that WPF has kept since its start, and never puts another in its place"); DayClock.Use((Hours)7); suite.Equal(Hours.TwentyFour, DayClock.Now, "a choice nobody knows is the 24-hour clock");
        // The language of Windows decides everything else, and some languages have no words for the halves of the day.
        var odd = new List<string>(); try
        {
            foreach (var c in new[] { "en-US", "en-GB", "de-DE", "ar-AE", "fa-IR", "af-ZA", "sv-SE", "fr-FR", "ja-JP", "" }) foreach (var form in both)
            {
                DayClock.Use(form); DayClock.Begin(CultureInfo.GetCultureInfo(c)); if (CalendarTime.Clock(at) != HourKit.Said(14 + 5 / 60d, form) || CalendarTime.Read(CalendarTime.Clock(at)) != new TimeOnly(14, 5) || at.ToString("d MMMM") != at.ToString("d MMMM", CultureInfo.GetCultureInfo(c))) odd.Add($"{c} {form}: {CalendarTime.Clock(at)}");
            }
        }
        finally { DayClock.Use(Hours.TwentyFour); DayClock.Begin(CultureInfo.GetCultureInfo("en-US")); }
        suite.Equal("", string.Join("; ", odd), "whatever language Windows speaks, both clocks look the same and are read back, and its dates stay its own");
        // Correspo has set its clock before a window or a thread writes anything.
        string start = Root() is { Length: > 0 } root ? File.ReadAllText(Path.Combine(root, "src", "Correspo.App", "App.xaml.cs")) : ""; suite.Check(start.IndexOf("DayClock.Begin(", StringComparison.Ordinal) is > 0 and var begun && begun < start.IndexOf("new App(", StringComparison.Ordinal), "the program begins with it, before WPF looks for a culture");
    }

    // ---- The rows of a list -------------------------------------------------------------------------------------------

    static void Rows(Suite suite)
    {
        DateTimeOffset At(int year, int month, int day, int hour, int minute) => new(new DateTime(year, month, day, hour, minute, 0)); var bad = new List<string>();
        void Say(string what, DateTimeOffset now, DateTimeOffset at, string full, string half, string brief, string? briefHalf = null)
        {
            foreach (var form in both) { DayClock.Use(form); string s = Correspo.Shell.When.Short(at, now), b = Correspo.Shell.When.Brief(at, now); if (s != (form == Hours.Twelve ? half : full) || b != (form == Hours.Twelve ? briefHalf ?? brief : brief)) bad.Add($"{what}, {form.Called()}: {s} / {b}"); }
        }
        // 29 December 2026 is a Tuesday.
        var now = At(2026, 12, 29, 0, 5); Say("a minute after midnight", now, At(2026, 12, 29, 0, 1), "00:01", "12:01 AM", "00:01", "12:01 AM"); Say("two minutes before it", now, At(2026, 12, 28, 23, 58), "Mon 23:58", "Mon 11:58 PM", "Mon");
        now = At(2026, 12, 29, 23, 59); Say("today", now, At(2026, 12, 29, 16, 25), "16:25", "4:25 PM", "16:25", "4:25 PM"); Say("yesterday", now, At(2026, 12, 28, 16, 25), "Mon 16:25", "Mon 4:25 PM", "Mon"); Say("the day before", now, At(2026, 12, 27, 9, 5), "Sun 09:05", "Sun 9:05 AM", "Sun");
        Say("six days ago", now, At(2026, 12, 23, 16, 25), "Wed 16:25", "Wed 4:25 PM", "Wed"); Say("a week ago", now, At(2026, 12, 22, 16, 25), "22 Dec 16:25", "22 Dec 4:25 PM", "22 Dec"); Say("last year", now, At(2025, 12, 28, 16, 25), "28 Dec 2025", "28 Dec 2025", "28 Dec 2025");
        Say("on a Monday, Sunday", At(2027, 1, 4, 8, 0), At(2027, 1, 3, 16, 25), "Sun 16:25", "Sun 4:25 PM", "Sun"); Say("on New Year's Day, the evening before", At(2027, 1, 1, 8, 0), At(2026, 12, 31, 22, 0), "Thu 22:00", "Thu 10:00 PM", "Thu"); Say("a clock that is ahead", now, At(2026, 12, 30, 1, 0), "30 Dec 01:00", "30 Dec 1:00 AM", "30 Dec");
        suite.Equal("", string.Join("; ", bad), "today has the time, yesterday and the days before the weekday, and a week ago the date, over midnight, the turn of a week and of a year");
        DayClock.Use(Hours.TwentyFour); suite.Equal("Mon 28 Dec 2026, 16:25", Correspo.Shell.When.Long(At(2026, 12, 28, 16, 25)), "written out it is as before");
        var u = At(2026, 12, 29, 9, 0); suite.Equal("13:00 | 08:00 tomorrow | Friday 1 January, 08:00", string.Join(" | ", Notices.Until(At(2026, 12, 29, 13, 0), u), Notices.Until(At(2026, 12, 30, 8, 0), u), Notices.Until(At(2027, 1, 1, 8, 0), u)), "a pause says when it ends, with the whole time also for a later day");
    }

    // ---- What is typed ------------------------------------------------------------------------------------------------

    static void Read(Suite suite)
    {
        // Typed, the time that stood in the field, and what comes of it on either clock. A dash is no time.
        (string Typed, double Had, string Full, string Half)[] table =
        [
            ("9", 9.25, "09:00", "9:00 AM"), ("9", 15, "09:00", "9:00 PM"), ("4", 9, "04:00", "4:00 AM"), ("4", 15, "04:00", "4:00 PM"), ("4:30", 14, "04:30", "4:30 PM"), ("430", 14, "04:30", "4:30 PM"), ("11.15", 10, "11:15", "11:15 AM"), ("11:15", 22, "11:15", "11:15 PM"),
            ("14", 9, "14:00", "2:00 PM"), ("1430", 9, "14:30", "2:30 PM"), ("14:30", 9, "14:30", "2:30 PM"), ("14h30", 9, "14:30", "2:30 PM"), ("0", 15, "00:00", "12:00 AM"), ("0:15", 15, "00:15", "12:15 AM"), ("00:15", 15, "00:15", "12:15 AM"), ("23:59", 1, "23:59", "11:59 PM"),
            ("2:30 pm", 9, "14:30", "2:30 PM"), ("2:30PM", 9, "14:30", "2:30 PM"), ("2pm", 9, "14:00", "2:00 PM"), ("2 p.m.", 9, "14:00", "2:00 PM"), ("2p", 9, "14:00", "2:00 PM"), ("9 am", 15, "09:00", "9:00 AM"), ("9:05 a.m.", 15, "09:05", "9:05 AM"), ("2:30 م", 9, "14:30", "2:30 PM"),
            ("12", 9, "12:00", "12:00 PM"), ("12", 15, "12:00", "12:00 PM"), ("12:30", 9, "12:30", "12:30 PM"), ("12:30", 0.25, "12:30", "12:30 AM"), ("12am", 15, "00:00", "12:00 AM"), ("12 pm", 0.25, "12:00", "12:00 PM"), ("12:15 am", 15, "00:15", "12:15 AM"),
            ("25:00", 9, "-", "-"), ("24:30", 9, "-", "-"), ("9:60", 9, "-", "-"), ("9:5", 9, "-", "-"), ("later", 9, "-", "-"), ("", 9, "-", "-"), ("-3", 9, "-", "-"), ("99", 9, "-", "-"), ("2:30 xm", 9, "-", "-")
        ];
        foreach (var form in both)
        {
            DayClock.Use(form); var bad = table.Select(t => (t, Got: CalendarTime.Read(t.Typed, TimeSpan.FromHours(t.Had)) is { } r ? CalendarTime.Clock(DateTime.Today + r.ToTimeSpan()) : "-")).Where(x => x.Got != (form == Hours.Twelve ? x.t.Half : x.t.Full)).ToList();
            suite.Equal("", string.Join("; ", bad.Select(b => $"“{b.t.Typed}” over {HourKit.Said(b.t.Had, form)} gives {b.Got}")), $"{form.Called()}: {table.Length} ways of typing a time give what they mean");
            // Every minute, over every hour that can have stood there.
            var lost = new List<string>(); int turned = 0;
            for (int m = 0; m < 24 * 60; m++) for (int h = 0; h < 24; h++)
            {
                var time = TimeSpan.FromMinutes(m); var had = TimeSpan.FromHours(h); string text = CalendarTime.Clock(DateTime.Today + time); if (CalendarTime.Read(text, had)?.ToTimeSpan() != time) lost.Add($"{text} over {h}");
                // Without the letters, as somebody types who knows what they mean.
                if (form == Hours.Twelve && Regex.Replace(text, " .*", "") is var bare && CalendarTime.Read(bare, had)?.ToTimeSpan() is { } read && time.Hours % 12 != 0 && read.Hours >= 12 != h >= 12) turned++;
            }
            suite.Equal("", string.Join(", ", lost.Take(5)), $"{form.Called()}: a time that is written is read as the same time, for every minute of the day and whatever stood there"); suite.Equal(0, turned, $"{form.Called()}: and no typed time ever goes over to the other half of the day by itself");
        }
        // With both ways of writing, the other clock's text is understood as well.
        var across = new List<string>(); foreach (var form in both) for (int m = 0; m < 24 * 60; m += 7) { DayClock.Use(form.Other()); string text = CalendarTime.Clock(DateTime.Today.AddMinutes(m)); DayClock.Use(form); if (CalendarTime.Read(text, TimeSpan.FromHours(9)) is not { } r) across.Add(text); else if (r.ToTimeSpan() != TimeSpan.FromMinutes(m) && !(form == Hours.Twelve && m / 60 is >= 1 and <= 12)) across.Add($"{text} → {r}"); }
        suite.Equal("", string.Join(", ", across.Take(5)), "what the other clock writes is understood too");
    }

    // ---- What other people get ----------------------------------------------------------------------------------------

    static string Alike(string one) => Regex.Replace(Regex.Replace(one, "[0-9a-f]{32}", "ID", RegexOptions.IgnoreCase), "=-[A-Za-z0-9+/=]{16,}", "BOUNDARY");
    static void Quotes(Suite suite)
    {
        var formats = new MessageFormats(); var sent = new DateTimeOffset(new DateTime(2026, 12, 28, 16, 25, 0)); var header = new MessageHeader { Key = new("a", "1"), FolderId = "inbox", From = new("Dana Whitfield", "dana@cove.example"), To = [new("Sam Haddad", "sam@northline.example")], Subject = "Prices", Sent = sent, Received = sent, InternetMessageId = "<1@cove.example>" };
        var got = new List<string>(); foreach (var form in both) { DayClock.Use(form); got.Add(formats.Quote(header, new MessageContent { Key = header.Key, Html = "<p>Hello</p>" })); }
        suite.Equal(got[0], got[1], "the head over a quoted email is the same on both clocks"); string line = Regex.Match(got[1], "<b>Sent:</b> ([^<]*)").Groups[1].Value; suite.Equal(sent.LocalDateTime.ToString("f", new CultureInfo("en-US")).Replace('\u202F', ' '), line, "and has the form that Windows gives a time, as before");
        foreach (var form in both) { DayClock.Use(form); suite.Check(QuotedHeads.Times(line).Contains(sent.LocalDateTime) && QuotedHeads.Times("Monday, 28 December 2026 16:25").Contains(sent.LocalDateTime) && QuotedHeads.Times("Monday, December 28, 2026 4:25 PM").Contains(sent.LocalDateTime), $"{form.Called()}: the heads other people write are read as before", string.Join(", ", QuotedHeads.Times(line))); }
        // The email itself.
        var mails = new List<string>(); foreach (var form in both) { DayClock.Use(form); mails.Add(Alike(Encoding.UTF8.GetString(formats.Encode(new OutgoingMessage { From = new("Sam", "sam@northline.example"), To = [new("Dana", "dana@cove.example")], Subject = "Prices", Html = "<p>At 14:30.</p>", InternetMessageId = "1@northline.example", Date = sent })))); }
        suite.Equal(mails[0], mails[1], "an email that goes out is the same on both clocks, byte for byte"); suite.Check(Regex.IsMatch(mails[1], @"(?m)^Date: Mon, 28 Dec 2026 16:25:00 [+-]\d{4}"), "with its date as the standard wants it");
    }

    static async Task GraphAsync(Suite suite)
    {
        async Task Same(string what, Func<Task<string>> make, params string[] has)
        {
            var got = new List<string>(); foreach (var form in both) { DayClock.Use(form); got.Add(await Task.Run(make)); }
            suite.Check(got[0] == got[1] && got[0].Length > 40, what + ": Microsoft 365 gets the same request on both clocks, byte for byte", got[0] == got[1] ? $"{got[0].Length} characters" : got[0] + "\n\n" + got[1]);
            suite.Check(has.All(h => got[1].Contains(h, StringComparison.Ordinal)), what + ": with its times in the form of the service", got[1]);
        }
        static string All(OtherLab lab) => string.Join("\n", lab.Graph.Requests.Select(r => $"{r.Method} {r.Path}?{r.Query} {r.Prefer} {r.Body?.ToJsonString()}"));
        CalendarEvent Plan(string? rule = null) => GraphOtherCalendarChecks.Plan("Proofs", new(2026, 3, 17, 14, 30, 0), 45, "Europe/London", rule, "lena@cove.example") with { Uid = "one@cove.example" };
        await Same("A meeting", async () => { var lab = new OtherLab(); await GraphOtherCalendarChecks.Save(lab, Plan(), true); return All(lab); }, "\"2026-03-17T14:30:00.0000000\"", "\"2026-03-17T15:15:00.0000000\"");
        await Same("A series, moved and called off once", async () =>
        {
            var lab = new OtherLab(); await GraphOtherCalendarChecks.Save(lab, Plan("FREQ=WEEKLY;BYDAY=TU;UNTIL=20260407T133000Z") with { Attendees = [] }); var all = await GraphOtherCalendarChecks.View(lab, new(2026, 3, 1), 60);
            await GraphOtherCalendarChecks.Save(lab, all[1] with { Start = all[1].Start.AddHours(-3), End = all[1].End.AddHours(-3) }, scope: SeriesScope.ThisOccurrence); await lab.Calendar.CancelEventAsync("ann", all[2].Id, all[2].Occurrence, SeriesScope.ThisOccurrence, false, null, default); return All(lab);
        }, "T14:30:00", "T11:30:00");
        await Same("Who is free", async () => { var lab = new OtherLab(); var from = new DateTimeOffset(2026, 3, 17, 13, 0, 0, TimeSpan.Zero); try { await lab.Calendar.AvailabilityAsync("ann", ["lena@cove.example"], from, from.AddHours(9), default); } catch (MailException) { } return All(lab); }, "2026-03-17T");
        var start = new DateTimeOffset(2026, 3, 20, 17, 30, 0, TimeSpan.FromHours(4));
        await Same("An automatic reply", async () => { var lab = new OtherLab(); await lab.Replies.SetAutomaticRepliesAsync("ann", new(AutoReplyMode.Scheduled, start, start.AddDays(3).AddHours(-9), "<p>In</p>", "<p>Out</p>", ExternalAudience.Everyone), default); return All(lab); }, "\"2026-03-20T13:30:00.0000000\"", "\"2026-03-23T04:30:00.0000000\"");
        await Same("An email for later", async () =>
        {
            await using var world = new GraphMail.World(); var due = GraphMail.World.Start.AddHours(5.5);
            await world.Run(world.Provider.SubmitAsync(GraphMailSendingChecks.Message(with: m => m.Date = GraphMail.World.Start) with { DeferUntil = due }, default));
            // Which folder is the inbox is asked beside it, now before the email and now after it.
            return Alike(string.Join("\n", world.Graph.Requests.Where(r => r.Path != "me/mailFolders/inbox").Select(r => $"{r.Method} {r.Path}?{r.Query} {r.Prefer} {(r.Text.Length > 0 ? r.Text : r.Body?.ToJsonString())}")));
        }, "2026-03-18T14:00:00Z");
    }

    // ---- The settings -------------------------------------------------------------------------------------------------

    static void Kept(Suite suite)
    {
        string file = Path.Combine(suite.Folder("kept"), "settings.json"); suite.Equal(Hours.TwentyFour, new Settings().Hours, "everybody starts with the 24-hour clock"); File.WriteAllText(file, "{ \"Theme\": \"Dark\" }"); suite.Equal(Hours.TwentyFour, Settings.Load(file).Hours, "also who comes from a version that had no such choice");
        new Settings { Hours = Hours.Twelve }.Save(file); suite.Equal(Hours.Twelve, Settings.Load(file).Hours, "the choice is kept in the settings"); string text = File.ReadAllText(file); File.WriteAllText(file, Regex.Replace(text, "(\"Hours\": *)[^,\r\n}]+", "${1}9")); var odd = Settings.Load(file);
        DayClock.Use(Hours.Twelve); DayClock.Use(odd.Hours); suite.Check(DayClock.Now == Hours.TwentyFour && text.Contains("\"Hours\"", StringComparison.Ordinal), "a number from a later version is the 24-hour clock, and the rest is read", text);
    }

    // ---- The same things done on both clocks, through the windows ------------------------------------------------------

    /// <summary>Somebody types the same meeting, the same time to send and the same absence, once in each form. What reaches the mailbox is the same.</summary>
    static async Task SameAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "same", prefs: p => p.Theme = "Light"); var view = await CalendarAsync(w); var book = view.Book; var day = NextMonday(book.Today).AddDays(7);
        List<string> meetings = [], times = [], absences = [];
        foreach (var form in both)
        {
            w.Desk.Pref.Hours = form; w.Desk.Restyle(); string T(double hours) => HourKit.Said(hours, form); string title = "Same " + form;
            var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9), day.AddHours(10))); m.Activate(); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia)]);
            async Task Type(TimeBox into, string text) { into.Focus(); await TypeAsync(into, text); m.TitleBox.Focus(); await World.SettleAsync(80); }
            await Type(m.StartTime, T(14.5)); suite.Check(m.StartTime.Text == T(14.5) && m.EndTime.Text == T(15.5), form.Called() + ": moving the start keeps the length, and both fields say so at once", $"{m.StartTime.Text} to {m.EndTime.Text}");
            // The owner's fear: a few figures typed over an afternoon must not become the morning without a word.
            await Type(m.StartTime, "4"); suite.Equal(form == Hours.Twelve ? "4:00 PM 5:00 PM" : "04:00 05:00", $"{m.StartTime.Text} {m.EndTime.Text}", form.Called() + ": “4” over the afternoon " + (form == Hours.Twelve ? "stays in the afternoon" : "is four in the morning, and the field says 04:00"));
            await Type(m.StartTime, "25:00"); int sent = Mails(w, Nadia, title); World.Click(m.SendButton); await World.SettleAsync(500);
            suite.Check(m.StartTime.Text == "25:00" && !m.StartTime.Valid && m.StartTime.Foreground is System.Windows.Media.SolidColorBrush { Color: var c } && c == Palette.Of("Problem") && w.Desk.Windows.Contains(m) && m.IsVisible && Mails(w, Nadia, title) == sent && CalendarInvites.Texts(m).Contains("Enter times such as " + DayClock.Example), form.Called() + ": what can't be a time stays red, and the invitation doesn't go out", CalendarInvites.Texts(m));
            await Type(m.StartTime, T(16.25)); await Type(m.EndTime, T(17)); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
            var made = (await book.Provider!.EventsAsync(Sam, new(day), new(day.AddDays(1)), default)).Single(e => e.Title == title); suite.Check(made.Start == new DateTimeOffset(day.AddHours(16.25)) && made.End == new DateTimeOffset(day.AddHours(17)), form.Called() + ": the meeting is when it was typed", $"{made.Start} to {made.End}");
            string invitation = w.Service.Inspect(Nadia).Select(i => Encoding.UTF8.GetString(i.Mime)).Single(t => t.Contains(title, StringComparison.Ordinal) && t.Contains("method=REQUEST", StringComparison.OrdinalIgnoreCase)); meetings.Add(Lines(invitation, "DTSTART", "DTEND", "SEQUENCE", "RRULE"));

            DateTimeOffset? due = null; await WithAsync<SendTimeDialog>(() => due = SendTimeDialog.Ask(w.Main, Sam, null), async d => { d.Day.SelectedDate = book.Today.AddDays(2); d.Time.Focus(); await TypeAsync(d.Time, form == Hours.Twelve ? "9:45 pm" : "2145"); CalendarKit.Press(d, "Schedule"); });
            times.Add($"{due:O}");
            var p = await ToolBench.OpenAsync<PreferencesWindow>(() => Tools.AutomaticReplies(w.Main)); await World.UntilAsync(() => p.Replies != null, "the page"); var page = p.Replies!; await page.Ready; ToolBench.Pick(page.Mode, (int)AutoReplyMode.Scheduled); await World.UntilAsync(() => page.EditorReady(page.Side.Selected), "the text", 25); await World.SettleAsync(150);
            await ToolBench.TypeAsync(page.EditorOf(page.Side.Selected)!, "Away"); page.Start.Day.SelectedDate = book.Today.AddDays(3); page.End.Day.SelectedDate = book.Today.AddDays(5); page.Start.Time.Focus(); await TypeAsync(page.Start.Time, T(17.5)); page.End.Time.Focus(); await TypeAsync(page.End.Time, T(8.25)); page.Mode.Focus(); await World.SettleAsync(80);
            World.Click(p.SaveButton); await ToolBench.ClosedAsync(p); var stored = await ((IAutomaticReplies)w.Desk.Work.Provider).AutomaticRepliesAsync(Sam, default); absences.Add($"{stored.Mode} {stored.Start:O} {stored.End:O}");
        }
        suite.Equal(meetings[0], meetings[1], "the invitation that arrives has the same times on both clocks"); suite.Check(meetings[1].Contains("T161500", StringComparison.Ordinal) && meetings[1].Contains("T170000", StringComparison.Ordinal), "in the form of a calendar file", meetings[1]);
        suite.Equal(times[0], times[1], "an email is scheduled for the same moment"); suite.Equal(new DateTimeOffset(book.Today.AddDays(2).AddHours(21.75)).ToString("O"), times[1], "which is the one that was typed");
        suite.Equal(absences[0], absences[1], "and automatic replies run from and until the same moments"); suite.Equal($"Scheduled {new DateTimeOffset(book.Today.AddDays(3).AddHours(17.5)):O} {new DateTimeOffset(book.Today.AddDays(5).AddHours(8.25)):O}", absences[1], "which are the ones that were typed");
        w.Desk.Pref.Hours = Hours.TwentyFour; w.Desk.Restyle();
    }
    static string Lines(string mime, params string[] names) => string.Join("\n", (mime.Contains("base64", StringComparison.OrdinalIgnoreCase) ? MimeKit.MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(mime))).BodyParts.OfType<MimeKit.TextPart>().Select(t => t.Text).Aggregate("", (a, b) => a + "\n" + b) : mime).Split('\n').Select(l => l.Trim()).Where(l => names.Any(n => l.StartsWith(n, StringComparison.Ordinal))));
}
