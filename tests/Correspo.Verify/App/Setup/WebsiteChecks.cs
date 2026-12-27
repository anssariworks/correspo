using System.Net;
using System.Text.RegularExpressions;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The two pages for a website. Anybody can read them, and one day Google's reviewers, so they must say the same as the policy in docs, ask nobody else for anything, and show the program as it is.</summary>
sealed partial class WebsiteChecks : IChecks
{
    public string Area => "Website";
    public int Minimum => 15;

    public async Task RunAsync(Suite suite)
    {
        string site = Path.Combine(ProgramFileChecks.Source, "site"), home = File.ReadAllText(Path.Combine(site, "index.html")), policy = File.ReadAllText(Path.Combine(site, "privacy.html")), style = File.ReadAllText(Path.Combine(site, "style.css"));
        string written = File.ReadAllText(Path.Combine(ProgramFileChecks.Source, "docs", "PRIVACY.md"));
        suite.Equal(Plain(Marks().Replace(Link().Replace(written, "$1"), "")), Words(policy), "the policy on the website has the words of docs\\PRIVACY.md");
        suite.Equal(string.Join(" ", Link().Matches(written).Select(m => m.Groups[2].Value)), string.Join(" ", Address().Matches(policy).Select(m => m.Groups[2].Value).Where(a => a.StartsWith("https:", StringComparison.Ordinal))), "and its links");
        // Google's own sign-in page and the sentence its reviewers look for belong together.
        suite.Equal(AccountSetup.GooglePage, Words(policy).Contains("The use of information received from Google Workspace scopes will adhere to the Google User Data Policy, including the Limited Use requirements.", StringComparison.Ordinal), "Google's sentence stands there word for word exactly when Correspo shows Google's page");
        suite.Equal(AccountSetup.GooglePage, Words(home).Contains("Google data", StringComparison.Ordinal), "and the home page speaks of Google's data then only");
        // Whoever publishes Correspo is named where the law and the reader look for it, and nowhere else.
        string contact = written.TrimEnd().Split('\n')[^1].Trim(), who = contact.Split(',')[0], mail = contact.Split(',')[^3].Trim(); suite.Check(Regex.IsMatch(contact, @"^[^\[\]]+, [^@\s,]+@[^@\s,]+\.[a-z]+, [^\[\]]+, [^\[\]]+$") && Words(policy).EndsWith(contact, StringComparison.Ordinal) && Words(home).EndsWith(contact, StringComparison.Ordinal) && Words(policy).Contains($"published by {who}.", StringComparison.Ordinal), "the policy and both pages say who publishes Correspo and how to reach them");
        suite.Check(!new[] { written, policy, home }.Any(t => t.Contains('[' + "name]", StringComparison.Ordinal) || t.Contains("contact address]", StringComparison.Ordinal) || t.Contains("Draft.", StringComparison.Ordinal)), "nothing in them is left to fill in");
        string[] theirs = [Path.Combine("docs", "PRIVACY.md"), Path.Combine("site", "privacy.html"), Path.Combine("site", "index.html")];
        var elsewhere = new[] { "", "docs", "site", "src", "tests" }.SelectMany(f => Directory.EnumerateFiles(Path.Combine(ProgramFileChecks.Source, f), "*", f is "src" or "tests" ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)).Where(f => Path.GetExtension(f) is ".cs" or ".md" or ".html" or ".xaml" or ".csproj" or ".props" or ".ps1" or ".js" or ".json" or ".css")
            .Select(f => Path.GetRelativePath(ProgramFileChecks.Source, f)).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !theirs.Contains(f) && File.ReadAllText(Path.Combine(ProgramFileChecks.Source, f)) is var text && (text.Contains(who, StringComparison.OrdinalIgnoreCase) || text.Contains(mail, StringComparison.OrdinalIgnoreCase))).ToArray(); suite.Check(elsewhere.Length == 0, "and their name and address stand nowhere else", string.Join(" ", elsewhere));
        suite.Check(home.Contains("href=\"privacy.html\"", StringComparison.Ordinal), "the home page links to the policy");
        foreach (var (name, page) in new[] { ("index.html", home), ("privacy.html", policy) })
        {
            suite.Check(!Active().IsMatch(page), $"{name} has no script, form or frame", Active().Match(page).Value);
            var loads = Address().Matches(page).Where(m => m.Groups[1].Value != "href" || page[..m.Index].LastIndexOf("<link", StringComparison.Ordinal) > page[..m.Index].LastIndexOf('>')).Select(m => m.Groups[2].Value).ToArray();
            suite.Check(loads.Length > 0 && loads.All(l => !l.Contains(':') && !l.StartsWith("//", StringComparison.Ordinal) && File.Exists(Path.Combine(site, l))), $"everything {name} shows lies beside it", string.Join(" ", loads));
        }
        suite.Check(!style.Contains("url(", StringComparison.Ordinal) && !style.Contains("@import", StringComparison.Ordinal), "and the style asks for nothing either");
        suite.Check(!Directory.EnumerateFiles(site).Any(f => Path.GetFileName(f) is not ("index.html" or "privacy.html" or "style.css" or "correspo.png" or "correspo-light.png" or "correspo-dark.png")), "nothing else is published with them");

        // The pictures on the home page are made here. After a change to the window, copy them from the results to site.
        await using var w = await World.OpenAsync(suite, "website", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); await World.SettleAsync(900);
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "correspo-light.png")); w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(900); await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "correspo-dark.png"));
        suite.Check(World.Unhandled.Count == 0 && w.Main.Rows.Count > 5, "the window for the pictures shows the practice mailbox");
    }
    /// <summary>What the main part of a page says. Every element stands on a line of its own or inside a sentence, so taking the tags away leaves the text.</summary>
    static string Words(string page) => Plain(WebUtility.HtmlDecode(Tag().Replace(page[page.IndexOf("<main", StringComparison.Ordinal)..page.IndexOf("</main>", StringComparison.Ordinal)], "")));
    static string Plain(string text) => Space().Replace(text, " ").Trim();

    [GeneratedRegex(@"\[([^\]]+)\]\((https://[^)]+)\)")] private static partial Regex Link();
    [GeneratedRegex(@"\*\*|`|^#+ |^- |^\d\. ", RegexOptions.Multiline)] private static partial Regex Marks();
    [GeneratedRegex("<[^>]+>")] private static partial Regex Tag();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
    [GeneratedRegex("(href|src|srcset)=\"([^\"]*)\"")] private static partial Regex Address();
    [GeneratedRegex(@"<(script|form|iframe|object|embed|video|audio)\b|\son\w+=|javascript:|http-equiv", RegexOptions.IgnoreCase)] private static partial Regex Active();
}
