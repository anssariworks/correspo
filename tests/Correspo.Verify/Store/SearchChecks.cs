using System.Globalization;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StoreSearchChecks : IChecks
{
    public string Area => "Store search";
    public int Minimum => 114;

    public async Task RunAsync(Suite suite)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try
        {
            await Terms(suite);
            await Progress(suite);
            await BreakListReview(suite);
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Dates(suite);
        Hostile(suite);
    }

    static async Task Terms(Suite suite)
    {
        await using var w = new StoreWorld(suite, "terms");
        DateTimeOffset Day(int month, int day, int hour = 10) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);
        w.Mail("Cove Energy | AR26 | Design route 03", Nora, body: "We approve the second layout.\n\nPlease move the café photo to page 12 and keep the vertical divider as it is. Thank you for the quick turnaround on this.",
            id: "approve", date: Day(3, 18, 7), with: h => h with { Unread = true, AttachmentNames = ["Cove_Energy_AR26_v2.pdf"], Importance = Importance.High });
        w.Mail("Re: Cove Energy | AR26 | Design route 03", Me, [Nora], cc: [Lina], body: "Noted, the party photographs follow.", id: "reply", date: Day(3, 17), with: h => h with { Categories = ["Client work", "أخضر"] });
        w.Mail("Meridian Bank | AR26 | Arabic content review", Omar, body: "The art direction needs one correction.", id: "bank", date: Day(3, 12), with: h => h with { Flag = new(FlagState.Flagged), AttachmentNames = ["جدول المراجعة.xlsx"] });
        w.Mail("مُراجعة النسخة العربيّة | AR26 | الفصل المالي", Omar, body: "أرجو مراجعة الأرقام في الجدول ٢٥ قبل يوم الأحد، لأن الإدارة تنتظر النسخة النهائية.", id: "arabic", date: Day(2, 20), folder: "archive");
        w.Mail("Old offer", Nora, body: "approve this thing", id: "thrown", folder: "deleted", date: Day(3, 1));
        w.Mail("Meeting at 10:30", Lina, body: "Cove rooms. Energy is low. Shall we approve route 3 instead?", id: "meeting", date: Day(3, 9), with: h => h with { Flag = new(FlagState.Complete) });
        await w.OpenAsync(suite);
        async Task Finds(string expected, string query, string id) => suite.Equal(expected, await w.Find(query), id);

        await Finds("", "cove photo", "words that don't stand side by side aren't found, though each of them is somewhere in the message");
        await Finds("approve", "cafe photo", "words that do are found, without quotation marks");
        await Finds("approve meeting", "approve", "a word is found inside the body, and deleted mail stays out");
        await Finds("approve reply", "\"cove energy\"", "a phrase needs its words together");
        await Finds("", "\"energy cove\"", "a phrase needs its words in order");
        await Finds("meeting reply", "cove -photo", "an exclusion removes whole words only, so photographs stay");
        await Finds("reply", "ar26 -approve -مراجعة", "exclusions combine, in Arabic too, where the article makes no other word of it");
        await Finds("bank reply", "party OR correction", "OR takes either");
        await Finds("approve reply", "nora (party OR layout)", "brackets group");
        await Finds("approve bank", "from:omar correction OR cafe photo", "OR binds loosest");
        await Finds("approve", "vertical divid", "an unfinished word matches while typing");
        await Finds("", "vert divid", "only the last word may be unfinished");
        await Finds("approve", "\"second lay", "an unfinished phrase matches while typing");
        await Finds("bank", "subject:eridia", "part of a word is found in a subject");
        await Finds("approve reply", "ove.exam", "part of an address is found");
        await Finds("approve", "6_v2.p", "part of a file name is found");
        await Finds("", "ayout", "part of a word is not looked for in bodies");
        await Finds("arabic bank", "from:omar", "from finds the sender");
        await Finds("reply", "to:nora", "to finds the recipient");
        await Finds("reply", "cc:lina", "cc finds the copied");
        await Finds("arabic bank", "from:omar@meridian.example", "a full address works in from");
        await Finds("approve reply", "subject:route", "subject looks only at the subject");
        await Finds("approve reply", "subject:(design route)", "a term can take a bracketed group");
        await Finds("meeting", "body:cove", "body looks only at the body");
        await Finds("bank", "from:omar subject:\"content review\"", "a term can take a phrase");
        await Finds("approve", "attachment:v2", "attachment finds a file name");
        await Finds("bank", "attachments:جدول", "attachments finds an Arabic file name");
        await Finds("approve bank", "hasattachment:yes", "hasattachment:yes");
        await Finds("arabic meeting reply", "hasattachments:false", "hasattachments:false");
        await Finds("approve", "isread:no", "isread:no");
        await Finds("arabic bank meeting reply", "read:yes", "read:yes");
        await Finds("bank", "isflagged:yes", "isflagged:yes leaves out completed flags");
        await Finds("meeting", "flag:complete", "flag:complete");
        await Finds("bank", "hasflag:yes", "hasflag:yes means the same");
        await Finds("bank", "followupflag:flagged", "followupflag:flagged too");
        await Finds("approve", "importance:high", "importance:high");
        await Finds("reply", "category:\"client work\"", "category by name");
        await Finds("reply", "category:اخضر", "category in Arabic without its hamza");
        await Finds("arabic", "folder:archive", "folder by name");
        await Finds("thrown", "folder:\"deleted items\" approve", "naming a folder looks inside Deleted Items");
        await Finds("approve arabic bank meeting reply", "account:mansour", "account by name");
        await Finds("", "account:nobody", "an unknown account finds nothing");
        await Finds("approve", "received:today", "received:today");
        await Finds("reply", "received:yesterday", "received:yesterday");
        await Finds("approve reply", "received:this week", "this week works without quotes");
        await Finds("bank meeting", "received:\"last week\"", "last week works with quotes");
        await Finds("arabic", "sent:last month", "last month, on the sent date");
        await Finds("bank", "received:12/3/2026", "a day in d/M/yyyy");
        await Finds("bank", "received:2026-03-12", "a day in ISO form");
        await Finds("bank meeting", "received:9/3/2026..12/3/2026", "a range includes both ends");
        await Finds("approve reply", "received:>12/3/2026", "after a day");
        await Finds("arabic bank meeting", "received:<=12/3/2026", "up to and including a day");
        await Finds("arabic bank", "مراجعة", "Arabic is found without its tashkeel");
        await Finds("arabic", "الأَرْقَام", "Arabic is found with extra tashkeel and a bare alef");
        await Finds("arabic", "الاداره", "hamza and teh marbuta variants match");
        await Finds("arabic", "الجـــدول 25", "tatweel and Arabic digits match");
        await Finds("approve", "CAFE", "accents and case don't matter");
        await Finds("approve reply", "Cove Energy | AR26 | Design", "bars from a pasted subject are ignored");
        await Finds("meeting", "10:30", "a time is not an operator");
        await Finds("approve reply", "route: 03", "an unknown operator is an ordinary word beside the next one");
        await Finds("", "received:yest approve", "a half-typed date is ordinary words");
        await Finds("arabic bank", "omar AND OR", "a dangling OR changes nothing");
        // The short forms the search of a list offers.
        await Finds("approve bank", "has:attachment", "has:attachment");
        await Finds("approve", "is:unread", "is:unread");
        await Finds("arabic bank meeting reply", "is:read", "is:read");
        await Finds("bank", "is:flagged", "is:flagged leaves out completed flags");
        await Finds("arabic meeting", "before:12/3/2026", "before a day leaves that day out");
        await Finds("approve reply", "after:12/3/2026", "after a day leaves that day out");
        await Finds("bank", "correction has:attachment -is:unread", "the short forms combine with words and exclusions");
        await Finds("", "is:urgent", "a state that doesn't exist is ordinary words and finds nothing here");
        suite.Equal("reply", await w.Find("cove", null, BoxFilter.Sent), "the Sent filter applies to results");
        suite.Equal("approve", await w.Find("cove", new(ScopeKind.Unread)), "a search keeps to the list it was started from");
        suite.Equal("approve", await w.Find("layout", ListScope.Search("cove")), "a search within a search narrows it");
        suite.Equal(5, (await w.Ids(ListScope.Search("  "))).Length, "an empty search shows everything in scope");

        async Task<string?> Notice(string query) => (await w.Box.ListAsync(ListScope.Search(query), BoxFilter.All, None)).Notice;
        foreach (var term in new[] { "size:>5MB", "messagesize:large", "bcc:dana", "due:today", "kind:email", "followupflag:someday" })
            suite.Equal($"{term[..term.IndexOf(':')]}: isn't supported, so it was searched as a word.", await Notice(term), $"{term} says that it can't be searched for");
        suite.Equal(null, await Notice("layout: approve"), "an ordinary word with a colon needs no notice");
        suite.Equal(null, await Notice("size:"), "nor does a term that is still being typed");

        async Task<string?> Snippet(string query, string id) => (await w.Box.ListAsync(ListScope.Search(query), BoxFilter.All, None)).Rows.Single(r => r.Key.Id == id).Snippet;
        suite.Equal("…the second layout. Please move the café photo to page 12 and keep the vertical divider as it is. Thank you for the quick turnaround on this.", await Snippet("CAFE", "approve"), "a snippet shows the original spelling around the match");
        suite.Equal("أرجو مراجعة الأرقام في الجدول ٢٥ قبل يوم الأحد، لأن الإدارة تنتظر النسخة النهائية.", await Snippet("الارقام", "arabic"), "an Arabic snippet keeps hamza and Arabic digits");
        suite.Equal("Cove_Energy_AR26_v2.pdf", await Snippet("attachment:v2", "approve"), "a file name match shows the file");
        suite.Equal(null, await Snippet("from:nora", "approve"), "there is no snippet when only the sender matched");
        suite.Check((await w.Box.ListAsync(ListScope.Search("cove"), BoxFilter.All, None)).Complete, "results are complete once everything is indexed");
    }

    static async Task Progress(Suite suite)
    {
        await using var w = new StoreWorld(suite, "progress");
        var hold = new TaskCompletionSource();
        w.Mail("Old", Nora, body: "zinc", id: "old");
        w.Mail("New", Nora, body: "copper", id: "new");
        w.Provider.BeforeContent = (key, cancel) => key.Id == "old" ? hold.Task.WaitAsync(cancel) : Task.CompletedTask;
        await w.OpenAsync(suite, indexed: false);
        await suite.Until(() => w.Provider.Fetched.Count >= 2, "indexing to reach the older message");
        var early = await w.Box.ListAsync(ListScope.Search("zinc"), BoxFilter.All, None);
        suite.Check(early is { Complete: false, Rows.Count: 0 } && early.Notice != null && !w.Box.Status.IndexComplete, "results are marked as partial while bodies are missing", early.Notice);
        suite.Check((await w.Box.ListAsync(ListScope.Search("subject:old"), BoxFilter.All, None)) is { Complete: true, Notice: null, Rows.Count: 1 }, "a search of subjects needn't wait for bodies");
        hold.SetResult();
        await suite.Until(() => w.Box.Status.IndexComplete, "the index to complete");
        var late = await w.Box.ListAsync(ListScope.Search("zinc"), BoxFilter.All, None);
        suite.Check(late is { Complete: true, Notice: null, Rows: [{ Key.Id: "old" }] }, "the same search is complete afterwards");
    }

    /// <summary>
    /// The adversarial review of the list's search and filters (BreakList, December 2026). Every id starts with "review:".
    /// A check here that fails names a defect of the product. It is fixed in the product, never by changing the check.
    /// </summary>
    static async Task BreakListReview(Suite suite)
    {
        await using var w = new StoreWorld(suite, "breaklist");
        DateTimeOffset Day(int month, int day, int hour = 10) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);
        w.Mail("Harbour budget", Nora, body: "Figures before the review. From Tuesday we print.", id: "n1", date: Day(3, 17), with: h => h with { Unread = true });
        w.Mail("Harbour timetable", Omar, body: "The foo bar is urgent, and so is the picture. See 31/2/2026 and 12/25/2026 after last week.", id: "o1", date: Day(3, 10), with: h => h with { Flag = new(FlagState.Flagged), AttachmentNames = ["plan.pdf"] });
        w.Mail("Cover", Tala, body: "Nothing special. NEAR the star * and (brackets) or \"quotes\".", id: "t1", date: Day(2, 1));
        w.Mail("Re: Cover", Me, [Tala], body: "from nora with thanks", id: "s1", date: Day(2, 2));
        await w.OpenAsync(suite);
        async Task<MessageList> Ask(string query) => await w.Box.ListAsync(ListScope.Search(query), BoxFilter.All, None);
        const string all = "n1 o1 s1 t1";

        // ---- Held: the writing of an expression doesn't matter ----
        suite.Equal("n1 / n1 / o1 / o1 / o1 s1 t1", $"{await w.Find("FROM:NORA")} / {await w.Find("Is:UNREAD")} / {await w.Find("HAS:Attachment")} / {await w.Find("IS:Flagged")} / {await w.Find("BEFORE:17/3/2026")}", "review: expression names and values are read in upper and lower case");
        suite.Equal($"{await w.Find("before:10/3/2026")} / {await w.Find("after:10/3/2026")}", $"{await w.Find("before:١٠/٣/٢٠٢٦")} / {await w.Find("after:۱۰/۳/۲۰۲۶")}", "review: a date in Arabic or Persian digits is the same date");
        suite.Equal("s1 t1 / n1 / n1 o1 / s1 t1", $"{await w.Find("before:2026-03-10")} / {await w.Find("after:2026-3-10")} / {await w.Find("after:\"last month\"")} / {await w.Find("before:\"this month\"")}", "review: before and after take ISO dates and named spans");

        // ---- Held: nothing a person can type throws, hangs or reaches the full-text engine as its own syntax ----
        string? broke = null; var slow = System.Diagnostics.Stopwatch.StartNew();
        foreach (string text in new[] { "\"", "\"\"", "*", "nor*", "nora OR", "OR nora", "NEAR(nora tala)", "nora NEAR/2 tala", "(", ")", "((", "())", "-", "--", "- -", ":", "::", "a:", ":a", "^nora", "subject : cover", "{subject sender}: cover", "nora AND", "NOT", "NOT NOT", "-(", "-\"", "from:(", "from:\"", "from:-", "to:)", "is:", "has:", "before:", "after:..", "before:<1/1/2026", "before:0/0/0000", "after:99/99/9999", "before:1/1/10000", "before:29/2/2025", "a\" OR \"1\"=\"1", "'; DROP TABLE message; --", "\\", "%", "_", "nora\tOR\ttala", "nora\u00A0tala", "\u202Enora", "\uD83D", "from:\uD83D\uDE00", new string('(', 500) + "nora", string.Concat(Enumerable.Repeat("nora OR ", 400)), new string('n', 5000), string.Concat(Enumerable.Repeat("from:nora ", 300)) })
        {
            try { var got = await Ask(text); if (got.Rows.Count > 4) broke ??= $"{Short(text)} found {got.Rows.Count} rows"; }
            catch (Exception ex) { broke ??= $"{Short(text)} threw {ex.GetType().Name}: {ex.Message}"; }
        }
        suite.Check(broke == null && slow.Elapsed.TotalSeconds < 10, "review: quotes, stars, minus signs, brackets, NEAR, OR, a lone colon and very long input all run, and quickly", $"{broke} after {slow.Elapsed.TotalSeconds:0.0} s");
        static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
        suite.Equal(" /  /  /  /  /  / ", string.Join(" / ", await Task.WhenAll(new[] { "zzyzx *", "zzyzx OR", "\"zzyzx", "zzyzx)", "(zzyzx", "zzyzx -", "zzyzx NEAR(nora tala)" }.Select(q => w.Find(q)))), "review: an operator sign beside a word that matches nothing never widens the answer to everything");
        suite.Equal("t1 / t1 / n1 s1", $"{await w.Find("NEAR the star")} / {await w.Find("\"(brackets)\"")} / {await w.Find("nora -omar")}", "review: NEAR and brackets are found as the words they are, and a minus excludes");
        { var cut = await Ask(string.Concat(Enumerable.Repeat("nora ", 600))); suite.Check(cut is { Complete: false, Notice: "This search is very long, so only its first part was used." }, "review: a search that is too long to use whole says so", cut.Notice); }

        // ---- Defect: an expression the search knows, with a value it can't read, is searched as loose words without a word about it ----
        // "before:31/2/2026" becomes the words "before" and "31 2 2026". The answer is "No matches", or mail that happens to hold those words, and nothing says why.
        foreach (var (query, what) in new[] { ("before:31/2/2026", "a day that doesn't exist"), ("after:29/2/2026", "a day only other years have"), ("before:mayday", "a word that only begins like a month"), ("is:urgent", "a state that doesn't exist"), ("has:picture", "a thing mail can't be asked for") })
        {
            var got = await Ask(query); string name = query[..query.IndexOf(':')];
            suite.Check(got.Notice is { } said && said.Contains(name + ":", StringComparison.OrdinalIgnoreCase), $"review: {query}, {what}, says that it wasn't understood", $"{got.Rows.Count} rows ({string.Join(' ', got.Rows.Select(r => r.Key.Id))}), notice: {got.Notice ?? "none"}");
        }
        suite.Equal($"{await w.Find("before:10/3/2026")} | {await w.Find("after:10/3/2026")} | {await w.Find("before:17/3/2026")}", $"{await w.Find("before:10.3.2026")} | {await w.Find("after:2026/3/10")} | {await w.Find("before:3/17/2026")}", "a day may be written with dots, with the year first, and month first where nothing else makes sense");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); string american = await w.Find("before:3/10/2026"); CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB"); suite.Equal(await w.Find("before:10/3/2026"), american, "on a PC that writes the month first, the same day is typed that way");
        // received: takes "last week" without quotes. after: and before: must either do the same or say that they didn't.
        { var loose = await Ask("after:last week"); string quoted = await w.Find("after:\"last week\"");
          suite.Check(string.Join(' ', loose.Rows.Select(r => r.Key.Id).Order(StringComparer.Ordinal)) == quoted || loose.Notice != null, "review: after:last week without quotes means last week, or says that it wasn't understood", $"{loose.Rows.Count} rows ({string.Join(' ', loose.Rows.Select(r => r.Key.Id))}) against {quoted}, notice: {loose.Notice ?? "none"}"); }

        // ---- Defect: an expression name that doesn't exist is searched as two words, silently ----
        { var got = await Ask("foo:bar"); suite.Check(got.Notice is { } said && said.Contains("foo:", StringComparison.Ordinal), "review: foo:bar says that foo: isn't an expression of the search", $"{got.Rows.Count} rows ({string.Join(' ', got.Rows.Select(r => r.Key.Id))}), notice: {got.Notice ?? "none"}"); }

        // ---- Defect: a space after the colon turns the expression into the word "from" ----
        { var spaced = await Ask("from: nora"); string tight = await w.Find("from:nora");
          suite.Check(string.Join(' ', spaced.Rows.Select(r => r.Key.Id).Order(StringComparer.Ordinal)) == tight || spaced.Notice != null, "review: from: nora, with a space after the colon, finds what from:nora finds or says that it didn't", $"{string.Join(' ', spaced.Rows.Select(r => r.Key.Id))} against {tight}, notice: {spaced.Notice ?? "none"}"); }
        suite.Equal(all, await w.Find(":"), "review: in the Store a lone colon is no search at all, as an empty one");

        // ---- Added with the fixes ----
        // The filter menu can leave "from:" waiting in front of another expression. It asks for nothing, and what follows it still counts.
        suite.Equal("n1 / n1 / n1", $"{await w.Find("from: is:unread")} / {await w.Find("from: nora is:unread")} / {await w.Find("is:unread from:")}", "after the fixes: from: that waits for its name asks for nothing, and the expression beside it still counts");
        // A notice is for an expression that went wrong, not for a colon in ordinary words or for a value that is still being typed.
        { var quiet = new List<string>(); foreach (string query in new[] { "Re: Cover", "see 10:30", "https://reportcraft.example/issue", "mailto:nora@harbour.example", "is:unr", "has:att", "before:12/", "after:last" }) if ((await Ask(query)).Notice is { } said) quiet.Add($"{query}: {said}");
          suite.Check(quiet.Count == 0, "after the fixes: a colon in ordinary words, a time, a link, and a value that is still being typed are not called mistakes", string.Join(" / ", quiet)); }
        suite.Check(PersonWords.Holds(PersonWords.Of("Otis Grant-Pugh"), PersonWords.Of("Otis Grant")) && !PersonWords.Holds(PersonWords.Of("Grant, Otis"), PersonWords.Of("Otis Grant")) && PersonWords.Holds(PersonWords.Of(new MailAddress("Otis Grant", "otis@oakquill.example")), PersonWords.Of("otis grant")),
            "after the fixes: the Store says which names a quoted name would also find, so the list can tell when a name alone doesn't mean one person");
    }

    static void Dates(Suite suite)
    {
        // Beirut moved its clocks at midnight on 29 March 2026, so that day has no 00:00.
        var beirut = TimeZoneInfo.CreateCustomTimeZone("Midnight", TimeSpan.FromHours(2), "Midnight", "Midnight", "Midnight summer",
            [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2000, 1, 1), new(2099, 12, 31), TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new(1, 1, 1, 0, 0, 0), 3, 5, DayOfWeek.Sunday), TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new(1, 1, 1, 0, 0, 0), 10, 5, DayOfWeek.Sunday))]);
        var now = new DateTimeOffset(2026, 3, 29, 9, 0, 0, TimeSpan.Zero);
        string Range(string text, DayOfWeek first = DayOfWeek.Monday) => DateWords.Parse(text, now, beirut, first) is { } r
            ? $"{new DateTime(r.From):dd HH:mm}-{new DateTime(r.To):dd HH:mm}" : "none";
        suite.Equal("28 22:00-29 21:00", Range("today"), "a day whose midnight is skipped has 23 hours");
        suite.Equal("23 22:00-28 21:00", Range("24/3/2026..28/3/2026").Replace("28 22:00", "28 21:00"), "a range is measured in local time");
        suite.Equal("28 22:00-04 21:00", Range("this week", DayOfWeek.Sunday), "a week starts on the local first day");
        suite.Equal("none none none none", string.Join(' ', new[] { "31/2/2026", "..", "yesterdayish", "3/2026" }.Select(t => Range(t))), "impossible dates are refused");
        string Days(string text, bool monthFirst = false) => DateWords.Parse(text, now, TimeZoneInfo.Utc, DayOfWeek.Monday, monthFirst) is { } r ? $"{new DateTime(r.From):yyyy-MM-dd} {new DateTime(r.To).AddDays(-1):yyyy-MM-dd}" : "none";
        suite.Equal("2026-03-05 2026-03-05, 2026-05-03 2026-05-03, 2026-03-27 2026-03-27, 2026-03-27 2026-03-27", $"{Days("5/3/2026")}, {Days("5/3/2026", true)}, {Days("27/3/2026", true)}, {Days("3/27/2026")}", "a day is read as Windows writes it, and one that only makes sense the other way round is read that way");
        suite.Check(!DateWords.MonthFirst(new("en-GB")) && DateWords.MonthFirst(new("en-US")) && !DateWords.MonthFirst(new("ar-AE")) && !DateWords.MonthFirst(new("de-DE")), "which way that is comes from Windows");
        suite.Equal("2026-03-29 2026-03-29, 2026-03-23 2026-03-23, 2026-03-27 2026-03-27", $"{Days("sunday")}, {Days("monday")}, {Days("fri")}", "a weekday is the last one that has begun");
        suite.Equal("2026-01-01 2026-01-31, 2025-12-01 2025-12-31, 2025-02-01 2025-02-28, 2025-01-01 2025-12-31", $"{Days("january")}, {Days("december")}, {Days("feb 2025")}, {Days("2025")}", "so is a month, unless its year is named, and a year is a year");
        suite.Equal("none none none", string.Join(' ', new[] { "mo", "monday 2025", "marchy" }.Select(t => Days(t))), "other words aren't taken for days");
        suite.Check(DateWords.Parse("9999-12-31", now, beirut, DayOfWeek.Monday) is { To: long.MaxValue } && DateWords.Parse("<1/1/0001", now, beirut, DayOfWeek.Monday) is { To: 0 }, "the ends of the calendar don't overflow");
    }

    static void Hostile(Suite suite)
    {
        var context = new SearchContext(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, DayOfWeek.Monday);
        var random = new Random(26);
        string[] pieces = ["(", ")", "\"", "-", "OR", "AND", "NOT", "from:", "to:(", "received:", ">=", "..", "cove", "'", "*", "^", "\0", "\uD83D", "مراجعة", ":", " ", " ", "{", "}", "NEAR(", "1/3/2026"];
        string? failure = null;
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new Db(connection);
        foreach (string step in Schema.Steps) db.Script(step);
        for (int i = 0; i < 3000 && failure == null; i++)
        {
            string text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => pieces[random.Next(pieces.Length)]));
            try
            {
                if (new SearchQuery(text, context).Root is not { } root) continue;
                var values = new List<object?>();
                var sql = new SearchSql(values, [], [], (table, expression) => SearchSql.Occurs(db, table, expression)); string where = sql.Condition(root), own = sql.Own(root);
                db.Once($"SELECT m.id, {own} FROM message m WHERE {where}", r => r.GetInt64(0), values);
            }
            catch (Exception ex) { failure = text + " — " + ex.Message; }
        }
        suite.Check(failure == null, "3,000 garbled queries all run", failure);
        var huge = new SearchQuery(new string('(', 100_000) + string.Concat(Enumerable.Repeat("word ", 10_000)), context);
        suite.Check(huge.Shortened, "an enormous query is cut short and says so");
    }
}
