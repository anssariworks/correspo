using System.Globalization;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>What somebody types into the search, the emails they want for it and those they don't. Words that stand side by side are looked for side by side.</summary>
public sealed class SideBySideChecks : IChecks
{
    public string Area => "Search side by side";
    public int Minimum => 72;

    /// <summary>The emails below, as Outlook and other programs would quote them under an answer.</summary>
    const string Chain = "\n\nFrom: Nora Haddad <nora@cove.example>\nSent: Monday, 2 March 2026 10:12\nTo: Sara Mansour <sara@beacon.example>\nSubject: Timeline\n\nThe year in review pages are ready. The theme of the year is tides.\n\nFrom: Omar Nasser <omar@meridian.example>\nSent: Sunday, 1 March 2026 09:00\nTo: Nora Haddad\nSubject: Timeline\n\nWho writes the year in review?";

    public async Task RunAsync(Suite suite)
    {
        var culture = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try { await TypedAsync(suite); await ArabicAsync(suite); await PlacesAsync(suite); await BetweenAsync(suite); await OlderAsync(suite); await CutAsync(suite); } finally { CultureInfo.CurrentCulture = culture; }
    }

    static async Task TypedAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "typed"); DateTimeOffset Day(int day, int hour = 10) => new(2026, 3, day, hour, 0, 0, TimeSpan.Zero);
        w.Mail("Timeline", Nora, body: "The year in review pages are ready. The theme of the year is tides.", id: "first", date: Day(2));
        w.Mail("RE: Timeline", Omar, body: "Noted, thank you." + Chain, id: "noted", date: Day(9));
        w.Mail("RE: Timeline", Tala, body: "Fine with me." + Chain, id: "fine", date: Day(11));
        w.Mail("RE: Timeline", Omar, body: "I moved the year\nin review behind the letter." + Chain, id: "moved", date: Day(8));
        w.Mail("Year in Review 2025", Lina, body: "See the drawing.", id: "titled", date: Day(4));
        w.Mail("Files", Lina, body: "Here they are.", id: "filed", date: Day(5), with: h => h with { AttachmentNames = ["Year_in_Review_final.pdf"] });
        w.Mail("Minutes", Hadi, body: "Last year we met twice. The review is in the annex, including the notes of the chairman.", id: "loose", date: Day(10));
        w.Mail("Notes", Hadi, body: "A review of the year, and the theme of next year.", id: "turned", date: Day(12));
        w.Mail("Handling", Hadi, body: "DO NOT PRINT this page before Tuesday.", id: "sign", date: Day(6));
        w.Mail("Handling", Hadi, body: "Do print page 7. It is not the last one.", id: "printing", date: Day(7));
        w.Mail("Cover", new("Mira Lind", "mira@tern.example"), body: "The approval follows on Monday. The cover is at v3 now.", id: "mira", date: Day(3));
        w.Mail("Cover", Hadi, body: "We have Mira's approval for cover v4.", id: "cover", date: Day(3, 8));
        w.Mail("Old", Nora, body: "The year in review was here too.", id: "thrown", folder: "deleted", date: Day(1));
        await w.OpenAsync(suite);
        async Task Typed(string typed, string wanted, string what) => suite.Equal(wanted, string.Join(' ', await w.Ids(ListScope.Search(typed))), $"“{Seen(typed)}”: {what}");

        const string own = "moved filed titled first", chain = "fine noted";
        // ---- The words as they stand together, the emails that say it themselves first, and then those that only quote it. Newest first in both. ----
        await Typed("year in review", $"{own} {chain}", "the emails that contain these words together, and none that only has a year, an in and a review somewhere");
        await Typed("year in rev", $"{own} {chain}", "the last word may be unfinished");
        await Typed("year in", $"{own} {chain}", "and the search says the same while it is typed");
        await Typed("Year in Review", $"{own} {chain}", "capitals make no difference");
        await Typed("\"year in review\"", $"{own} {chain}", "quotation marks still work"); await Typed("“year in review”", $"{own} {chain}", "in the curly form too");
        await Typed("theme of the year", "first fine noted moved", "small words count like the others, and an email that only quotes it stands in the second group though its own text is about the year");
        await Typed("review year in", "", "another order is another text"); await Typed("ear in review", "", "the first word is a whole word");
        await Typed("of the", "turned loose first fine noted moved", "two small words are looked for together");
        await Typed("who writes the year in review", "fine noted moved", "what only the oldest quoted email says is found as well");
        // ---- A sentence is found as it is written. ----
        await Typed("DO NOT PRINT", "sign", "NOT in capitals is a word of the sentence"); await Typed("NOT PRINT", "sign", "at its beginning as well");
        await Typed("print -tuesday", "printing", "without is a minus"); await Typed("-tuesday print", "printing", "wherever it stands"); await Typed("print -\"last one\"", "sign", "also before words in quotation marks");
        await Typed("page before tuesday", "sign", "a word that is a condition elsewhere is a word here");
        // ---- Two words that don't stand together. ----
        await Typed("mira approval", "", "nothing, where the two never stand side by side"); await Typed("from:mira approval", "mira", "the person and the word"); await Typed("approval from:mira", "mira", "in either order"); await Typed("from: mira approval", "mira", "with a space after the colon too");
        await Typed("cover v3", "", "nothing for these either"); await Typed("cover v4", "cover", "until they do stand together"); await Typed("subject:cover v3", "mira", "and a condition beside a word combines");
        // ---- Conditions, OR and one word alone work as before. ----
        await Typed("year in review from:nora", "first", "a condition after the words"); await Typed("from:omar year in review", "moved noted", "or before them, and the groups stay"); await Typed("has:attachment year in review", "filed", "with files");
        await Typed("subject:\"year in review\"", "titled", "in the subject only"); await Typed("subject:(year in review)", "titled", "in brackets as well"); await Typed("attachment:\"year in review\"", "filed", "in the names of files");
        await Typed("cover v4 OR do not print", "sign cover", "OR takes one text or the other"); await Typed("(cover v4 OR mira) from:hadi", "cover", "and brackets hold it together");
        await Typed("review", $"turned loose {own} {chain}", "one word alone"); await Typed("revi", $"turned loose {own} {chain}", "unfinished as well"); await Typed("before:4/3/2026 year in review", "first", "with a day");
        // ---- What a person pastes. ----
        await Typed("\u200Fyear in review\u200E", $"{own} {chain}", "direction marks at its ends"); await Typed("year\u200B in re\u00ADview", $"{own} {chain}", "a mark without width and a soft hyphen inside"); await Typed("\uFEFFfrom:nora year in review", "first", "a mark in front of a condition");
        await Typed("\u2066-tuesday\u2069 print", "printing", "and in front of a minus"); await Typed("year\u00A0in\u202Freview", $"{own} {chain}", "spaces that don't break"); await Typed("year in review.", $"{own} {chain}", "a full stop at the end"); await Typed("\u200B\u200E", string.Join(' ', await w.Ids(ListScope.Search(""))), "marks alone ask for nothing, and the list isn't empty");
        await Typed("Year_in_Review_final.pdf", "filed", "the name of a file"); await Typed("Year in Review | 2025", "titled", "a subject with bars"); await Typed("the year (in review)", "moved first fine noted", "brackets that are only signs in the text");

        async Task<string?> Line(string typed, string id) => (await w.Box.ListAsync(ListScope.Search(typed), BoxFilter.All, None)).Rows.FirstOrDefault(r => r.Key.Id == id)?.Snippet;
        suite.Check(await Line("year in review", "moved") is { } a && a.Contains("moved the year in review behind", StringComparison.Ordinal), "The line under a result shows the place where the words stand together, over the end of a line", await Line("year in review", "moved"));
        suite.Check(await Line("who writes the year in review", "noted") is { } b && b.Contains("Who writes the year in review?", StringComparison.Ordinal), "and not an earlier place that has one of them", await Line("who writes the year in review", "noted"));
        suite.Equal("Year_in_Review_final.pdf", await Line("year in review", "filed"), "A file is shown by its name");
        async Task<MessageList> Ask(string typed) => await w.Box.ListAsync(ListScope.Search(typed), BoxFilter.All, None);
        suite.Equal("6 rows, 4 their own, 1 more in Deleted Items", await Ask("year in review") is var all ? $"{all.Rows.Count} rows, {all.Own} their own, {all.Away} more in Deleted Items" : "", "The answer says how many say it themselves, and how many lie in Deleted Items, which it leaves out");
        suite.Equal("thrown 0", await Ask("year in review folder:deleted") is var there ? $"{string.Join(' ', there.Rows.Select(r => r.Key.Id))} {there.Away}" : "", "and there they are found, when they are asked for");
    }

    static async Task ArabicAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "attached"); DateTimeOffset Day(int day) => new(2026, 3, day, 10, 0, 0, TimeSpan.Zero);
        w.Mail("One", Omar, body: "مرحبا، التقرير السنوي جاهز للمراجعة.", id: "a1", date: Day(1));
        w.Mail("Two", Omar, body: "أرسلت لكم الملاحظات الخاصة بالتقرير السنوي أمس.", id: "a2", date: Day(2));
        w.Mail("Three", Omar, body: "نحتاج صورا للتقرير السنوي وللغلاف.", id: "a3", date: Day(3));
        w.Mail("Four", Omar, body: "والتقرير السنوي أيضا، وكتقرير أول لا بأس به.", id: "a4", date: Day(4));
        w.Mail("Five", Omar, body: "هذا تقرير شهري فقط، والاجتماع السنوي في مايو.", id: "a5", date: Day(5));
        w.Mail("Six", Omar, body: "تقرير\nسنوي قصير، فالغلاف والتقارير لاحقا.", id: "a6", date: Day(6));
        w.Mail("مراجعة الغلاف", Omar, body: "انظر الملف.", id: "a7", date: Day(7));
        await w.OpenAsync(suite);
        async Task Typed(string typed, string wanted, string what) => suite.Equal(wanted, string.Join(' ', await w.Ids(ListScope.Search(typed))), $"“{typed}”: {what}");
        await Typed("تقرير", "a6 a5 a4 a3 a2 a1", "the plain word finds it with every letter that is written onto it");
        await Typed("التقرير", "a4 a3 a2 a1", "with its article it finds it with another letter in front, and not without the article");
        await Typed("التقرير السنوي", "a4 a3 a2 a1", "side by side, with letters written onto the first word"); await Typed("تقرير سنوي", "a6 a4 a3 a2 a1", "and onto both, over the end of a line");
        await Typed("السنوي التقرير", "", "in this order only"); await Typed("غلاف", "a7 a6 a3", "in a subject as well"); await Typed("تقرير سن", "a6 a4 a3 a2 a1", "the last word may be unfinished");
        await Typed("\"تقرير\"", "a6 a5", "in quotation marks it is meant as it stands"); await Typed("تقرير -غلاف", "a5 a4 a2 a1", "a word that is left out is left out in all its forms");
        suite.Check((await w.Box.ListAsync(ListScope.Search("تقرير سنوي"), BoxFilter.All, None)).Rows.FirstOrDefault(r => r.Key.Id == "a2")?.Snippet?.Contains("بالتقرير السنوي", StringComparison.Ordinal) == true, "The line under it shows that place");
    }

    static async Task PlacesAsync(Suite suite)
    {
        // A draft that is still on this PC is found by the same rules as the mail around it.
        await using var w = new StoreWorld(suite, "drafts"); await w.Drafts.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "a", From = Me, Subject = "Plan", Updated = w.Clock.GetUtcNow(), Html = "The year in review comes first." }, None);
        await w.Drafts.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "a", From = Me, Subject = "Loose", Updated = w.Clock.GetUtcNow(), Html = "This year. A review in May." }, None); await w.Drafts.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "a", From = Me, Subject = "Answer", Updated = w.Clock.GetUtcNow(), Html = "Thank you." + Chain }, None);
        w.Mail("Timeline", Nora, body: "The year in review pages are ready.", id: "first"); await w.OpenAsync(suite);
        async Task<string> Subjects(string typed) => string.Join(' ', (await w.Box.ListAsync(ListScope.Search(typed), BoxFilter.All, None)).Rows.Select(r => r.Header.Subject));
        suite.Equal("Plan Timeline Answer", await Subjects("year in review"), "Drafts of this PC follow the same rule, and stand in the same two groups");
        suite.Equal("Plan", await Subjects("year in review comes"), "with an unfinished sentence"); suite.Equal("Loose", await Subjects("subject:loose review"), "and with conditions");
    }

    /// <summary>Answers written between the lines, in programs that mark each quoted line.</summary>
    static async Task BetweenAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "between");
        w.Mail("Pages", Nora, id: "between", body: "See below.\n\nOn Tue, 3 Mar 2026 at 10:12, Omar Nasser <omar@meridian.example> wrote:\n> The year in review pages are ready.\n> Which chapter is the best one?\nThe tide chapter, by far.\n>\n> And the cover?\nBlue.");
        await w.OpenAsync(suite); async Task<string> Group(string typed) => (await w.Box.ListAsync(ListScope.Search(typed), BoxFilter.All, None)).Rows is [var row] ? row.Quoted ? "quoted" : "own" : "nothing";
        suite.Equal("own own quoted quoted", $"{await Group("the tide chapter")} {await Group("see below")} {await Group("year in review")} {await Group("and the cover")}", "What somebody writes between the quoted lines is their own word, and the lines around it are not");
        await LinesAsync(suite);
    }

    /// <summary>A drawn line parts an agenda or a form as well. Only a header under it makes it the start of an older email.</summary>
    static async Task LinesAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "lines"); const string line = "\n________________________________\n";
        w.Mail("Agenda", Nora, id: "agenda", body: "Dear all," + line + "Opening\nThe tide pages\nAny other business"); w.Mail("Form", Nora, id: "form", body: "Name:\n____________________\nPlease sign the tide pages below."); w.Mail("Call", Nora, id: "call", body: line + "Microsoft Teams meeting\nWe go through the tide pages.");
        string[][] heads = [["From", "Sent", "To", "Subject"], ["Von", "Gesendet", "An", "Betreff"], ["De", "Envoyé", "À", "Objet"], ["من", "تاريخ الإرسال", "إلى", "الموضوع"]];
        for (int i = 0; i < heads.Length; i++) w.Mail("RE: Agenda", Omar, id: "answer" + i, body: "Thanks." + line + $"\n{heads[i][0]}: Nora Haddad <nora@cove.example>\n{heads[i][1]}: 2 March 2026 10:12\n{heads[i][2]}: Omar Nasser\n{heads[i][3]}: Agenda\n\nThe tide pages are first.");
        await w.OpenAsync(suite); var list = await w.Box.ListAsync(ListScope.Search("the tide pages"), BoxFilter.All, None); string Names(bool quoted) => string.Join(' ', list.Rows.Where(r => r.Quoted == quoted).Select(r => r.Key.Id).Order(StringComparer.Ordinal));
        suite.Equal("agenda call form", Names(false), "A line somebody drew under a greeting, in a form or above an invitation quotes nobody");
        suite.Equal("answer0 answer1 answer2 answer3", Names(true), "With the header of an older email under it, it does, in English, German, French and Arabic");
    }

    /// <summary>An index from 1.0.0 to 1.2.0 doesn't know yet which words are quoted.</summary>
    static async Task OlderAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "older"); DateTimeOffset Day(int day) => new(2026, 3, day, 10, 0, 0, TimeSpan.Zero);
        w.Mail("Timeline", Nora, body: "The year in review pages are ready.", id: "first", date: Day(2)); w.Mail("RE: Timeline", Omar, body: "Noted." + Chain, id: "noted", date: Day(9)); w.Mail("RE: Timeline", Omar, body: "The year in review can go." + Chain, id: "go", date: Day(8));
        for (int i = 0; i < 45; i++) w.Mail("RE: Timeline", Tala, body: $"Answer {i}." + Chain, id: "answer" + i, date: Day(1).AddMinutes(-i));
        await w.OpenAsync(suite); await w.Box.DisposeAsync(); w.Provider.Forget();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False")) { c.Open(); using var command = c.CreateCommand(); command.CommandText = Undivided; command.ExecuteNonQuery(); }
        await w.OpenAsync(suite); int told = 0; w.Box.Changed += change => { if (change is { Aspects: MailboxAspect.Messages, Added.Count: 0, Updated.Count: 0, Removed.Count: 0 }) Interlocked.Increment(ref told); };
        async Task<string> First() { var list = await w.Box.ListAsync(ListScope.Search("year in review"), BoxFilter.All, None); return $"{string.Join(' ', list.Rows.Take(3).Select(r => r.Key.Id))}, {list.Own} of {list.Rows.Count}"; }
        suite.Equal("noted go first, 48 of 48", await First(), "An index of an earlier version opens and answers at once, and mail nobody has looked at yet counts as saying it itself");
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(1)); return w.Stored("SELECT count(*) FROM message WHERE quoted < 0") == 0 && Volatile.Read(ref told) > 0; }, "older mail to be looked at", 40);
        suite.Equal("go first noted, 2 of 48", await First(), "A little later the quoted ones stand behind the others");
        suite.Equal("0 fetched, told once", $"{w.Provider.Fetched.Count + w.Provider.TextsAsked.Count} fetched, told {(told == 1 ? "once" : told + " times")}", "Nothing was fetched again for it, and a list on screen is put in order once");
        await w.Box.DisposeAsync(); await w.OpenAsync(suite); suite.Equal("go first noted, 2 of 48", await First(), "and so it stays after the next start");
    }

    /// <summary>Before 1.3 only the first 500,000 letters of an email were kept. Those that were cut are read again, and no others.</summary>
    static async Task CutAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "cut"); const string line = "Nothing of interest stands in this line of the minutes.\n";
        w.Mail("Long", Nora, body: string.Concat(Enumerable.Repeat(line, 600_000 / line.Length)) + "The pelican sleeps here.", id: "long"); w.Mail("Short", Nora, body: "The walrus sleeps here.", id: "short");
        await w.OpenAsync(suite); await w.Box.DisposeAsync(); w.Provider.Forget();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False"))
        {
            c.Open(); using var command = c.CreateCommand(); command.CommandText = Undivided + " DELETE FROM words WHERE rowid IN (SELECT id FROM body WHERE length(text) > 500000); UPDATE body SET text = substr(text, 1, 500000) WHERE length(text) > 500000;"; command.ExecuteNonQuery();
        }
        await w.OpenAsync(suite); suite.Equal("", await w.Find("pelican sleeps"), "The end of a very long email from before isn't found at first");
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(1)); return w.Stored("SELECT count(*) FROM message WHERE quoted < 0 OR indexed = 0") == 0; }, "older mail to be looked at", 40);
        suite.Equal("long, long", $"{await w.Find("pelican sleeps")}, {string.Join(' ', w.Provider.Fetched.Concat(w.Provider.TextsAsked).Select(k => k.Id).Distinct())}", "A little later it is, and only that email was read again");
    }

    static string Seen(string typed) => string.Concat(typed.Select(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format || c is '\u00A0' or '\u202F' ? $"[{(int)c:X4}]" : c.ToString()));
}
