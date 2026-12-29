using System.Globalization;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>What a person expects of a search and no other check asks for yet, on the index alone.</summary>
sealed class SearchStoryChecks : IChecks
{
    public string Area => "Search stories";
    public int Minimum => 18;
    public int Order => 28;

    public async Task RunAsync(Suite suite)
    {
        var culture = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try { await WordAsync(suite); await SpacesAsync(suite); await MixedAsync(suite); await DeepAsync(suite); } finally { CultureInfo.CurrentCulture = culture; }
    }

    /// <summary>One word, wherever it stands and in whichever account.</summary>
    static async Task WordAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "word"); DateTimeOffset Day(int day) => new(2026, 3, day, 10, 0, 0, TimeSpan.Zero); w.AddAccount("b", new("Sara Mansour", "sara@quill.example"));
        w.Mail("Farm", Nora, body: "The goat ate the proofs.", id: "text", date: Day(3)); w.Mail("Goats for the cover", Omar, body: "See below.", id: "subject", date: Day(6), account: "b");
        w.Mail("Hello", new("Billy Goat", "billy@farm.example"), body: "Good morning.", id: "person", date: Day(5)); w.Mail("Map", Hadi, body: "Attached.", id: "file", date: Day(4), with: h => h with { AttachmentNames = ["Goat_map_v2.pdf"] });
        w.Mail("Blame", Lina, body: "I am not your scapegoat.", id: "scape", date: Day(8)); w.Mail("Ships", Lina, body: "The boat is late.", id: "boat", date: Day(7));
        await w.OpenAsync(suite); async Task<string> Found(string typed, string? account = null) => string.Join(' ', await w.Ids(ListScope.Search(typed) with { Account = account }));
        suite.Equal("subject person file text", await Found("goat"), "One word finds the text, the subject, the person and the file, in every account, newest first, and “goats” too, but not “scapegoat”");
        suite.Equal("subject", await Found("goat", "b"), "with one account chosen only in that one"); suite.Equal("person file text", await Found("goat", "a"), "and in the other only there");
        suite.Equal("person", await Found("billy goat"), "a first and a last name stand side by side"); suite.Equal("file", await Found("goat map"), "and so do the words of a file's name"); suite.Equal("scape", await Found("scapegoat"), "The longer word is found by itself");
    }

    /// <summary>What stands between the words, in the email and in what is typed.</summary>
    static async Task SpacesAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "spaces"); (string Id, string Text)[] ways = [("two", "The almanac  in   spring"), ("tab", "The almanac\tin\tspring"), ("hard", "The almanac\u00A0in\u202Fspring"), ("line", "The almanac in\r\n    spring"), ("dash", "The almanac – in spring"), ("soft", "The alma\u00ADnac in spring"), ("quoted", "The “almanac” in spring")];
        foreach (var (id, text) in ways) w.Mail("Note", Nora, body: text + " is ready.", id: id); w.Mail("Note", Nora, body: "The almanac lies in the drawer. Spring is late.", id: "apart");
        await w.OpenAsync(suite); string all = string.Join(' ', ways.Select(x => x.Id).Order(StringComparer.Ordinal));
        suite.Equal(all, await w.Find("almanac in spring"), "Two spaces, a tab, a hard space, the end of a line, a dash, a soft hyphen or quotation marks between the words of an email make no difference");
        foreach (var (typed, what) in new[] { ("almanac in spring\r\n", "a line break at the end"), ("almanac\r\nin spring", "a line break in the middle"), ("almanac – in spring", "a dash"), ("almanac — in spring", "a long dash"), ("  almanac   in spring ", "spaces all over"), ("“almanac in spring", "one curly quotation mark that never closes"), ("almanac in spring…", "three dots at the end") })
            suite.Equal(all, await w.Find(typed), "Pasted with " + what + " it finds the same");
    }

    /// <summary>An Arabic sentence with an English name in it.</summary>
    static async Task MixedAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "mixed"); w.Mail("One", Omar, body: "أرسلنا تقرير Meridian السنوي أمس.", id: "one"); w.Mail("Two", Omar, body: "تقرير السنوي عن شركة Meridian.", id: "two"); w.Mail("Three", Omar, body: "نراجع بتقرير Meridian الأول.", id: "three"); await w.OpenAsync(suite);
        suite.Equal("one", await w.Find("تقرير Meridian السنوي"), "An Arabic sentence with an English name in it is found as it stands"); suite.Equal("one three", await w.Find("تقرير meridian"), "and so are its first two words, whatever is written onto the Arabic one");
        suite.Equal("", await w.Find("Meridian تقرير"), "and not the other way round");
    }

    /// <summary>Words at the very end of an enormous chain are found, or it is said that they weren't looked for.</summary>
    static async Task DeepAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "deep"); string Lines(int letters) { const string line = "Nothing of interest stands in this line of the minutes.\n"; return string.Concat(Enumerable.Repeat(line, letters / line.Length)); }
        w.Mail("Long", Nora, body: Lines(400_000) + "The walrus sleeps here.", id: "long"); w.Mail("Enormous", Nora, body: Lines(700_000) + "The pelican sleeps here.", id: "enormous"); await w.OpenAsync(suite);
        suite.Equal("long", await w.Find("walrus sleeps"), "Words at the end of 400,000 letters are found");
        var list = await w.Box.ListAsync(ListScope.Search("pelican sleeps"), BoxFilter.All, None); suite.Check(list.Rows.Count == 1 || list.Notice != null, "Words at the end of 700,000 letters are found, or it is said that they weren't looked for", $"{list.Rows.Count} rows, notice: {list.Notice ?? "none"}");
    }
}
