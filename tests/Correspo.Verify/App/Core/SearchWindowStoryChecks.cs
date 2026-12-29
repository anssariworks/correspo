using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The same stories in the window: while the words are being typed, and what the open email says about them.</summary>
sealed class SearchWindowStoryChecks : IChecks
{
    public string Area => "Search stories in the window";
    public int Minimum => 13;
    public int Order => 30;

    const string Quote = "<div><b>From:</b> Dana Whitfield &lt;" + Mail.Dana + "&gt;<br><b>Sent:</b> Monday, 2 March 2026 10:12<br><b>To:</b> Sam Haddad<br><b>Subject:</b> Pages</div>";

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "search-stories", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; }); var main = w.Main; await w.IndexedAsync(); int errors = World.Unhandled.Count;
        async Task Mailed(string subject, string html) { w.Clock.Advance(TimeSpan.FromMinutes(1)); await w.DeliverAsync(Mail.Dana, Mail.Sam, subject, html); }
        // The same words, broken by the layout in every way an email knows.
        (string Name, bool Found, string Html)[] ways =
        [
            ("Way of a hard space", true, "<p>The almanac&nbsp;in spring is new.</p>"), ("Way of two spaces", true, "<p>The almanac&nbsp; in&nbsp; spring is new.</p>"), ("Way of a table", true, "<table><tr><td>The almanac in</td><td>spring is new.</td></tr></table>"),
            ("Way of a link", true, "<p>The <a href='https://cove.example'>almanac</a> in <u>spring</u> is new.</p>"), ("Way of a soft hyphen", true, "<p>The alma&shy;nac in spring is new.</p>"), ("Way of a comment", true, "<p>The almanac<!-- note --> in <span></span>spring is new.</p>"),
            // Whether these count is not said anywhere. The list and the open email only have to agree.
            ("Way of a list", false, "<ul><li>The almanac in</li><li>spring is new.</li></ul>"), ("Way of two paragraphs", false, "<p>The almanac in</p><p>spring is new.</p>"), ("Way of a hidden word", false, "<p>The almanac <span style='display:none'>hidden</span>in spring is new.</p>")
        ];
        foreach (var (name, _, html) in ways) await Mailed(name, html);
        await Mailed("Four times", "<p>The almanac in spring is ours now.</p>" + Quote + "<p>The almanac in spring is late.</p>" + Quote + "<p>Who has the almanac in spring?</p>" + Quote + "<p>The almanac in spring is wanted.</p><p>An almanac. Spring in May.</p>");
        await Mailed("Only the first word", "<p>An almanac of tides.</p>"); await Mailed("First and second", "<p>An almanac in blue.</p>");
        await w.IndexedAsync(); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(300);
        var box = World.ById<TextBox>(main.Reader, "Reader.Find"); var result = World.ById<TextBlock>(main.Reader, "Reader.FindResult");
        async Task Search(string text) { main.Query.Focus(); main.Query.Text = ""; await Browse.TypeAsync(main.Query, text, () => 30); await World.UntilAsync(() => main.Place.Scope.Query == text, "the search " + text); await World.SettleAsync(500); }
        async Task Open(string subject) { var row = main.Row(h => h.Subject == subject, subject); main.Click(row); await World.UntilAsync(() => main.Reader.Body.Shown == row.Key, subject); await World.SettleAsync(600); }

        // ---- While it is typed: never an older answer over a newer one ----
        const string typed = "almanac in spring"; string Now() => string.Join(' ', main.Rows.Select(r => r.Key.Id)); string start = Now(); var answers = new List<string>();
        for (int i = 1; i <= typed.Length; i++) answers.Add(string.Join(' ', (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search(typed[..i].Trim()), BoxFilter.All, default)).Rows.Select(r => r.Key.Id)));
        foreach (int gap in new[] { 0, 12, 45 })
        {
            await main.LeaveSearchAsync(); await World.SettleAsync(400); main.Query.Focus(); main.Query.Text = ""; await World.SettleAsync(300); start = Now(); var seen = new List<string>(); void Look() { if (Now() is var now && (seen.Count == 0 || seen[^1] != now)) seen.Add(now); }
            var watch = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(3) }; watch.Tick += (_, _) => Look(); watch.Start();
            await Browse.TypeAsync(main.Query, typed, () => gap); await World.UntilAsync(() => main.Place.Scope.Query == typed, "the search"); await World.SettleAsync(900); watch.Stop(); Look();
            int at = 0; string? wrong = null; foreach (var rows in seen.SkipWhile(r => r == start)) { int to = answers.FindIndex(at, a => a == rows); if (to < 0) { int old = answers.IndexOf(rows); wrong ??= old < 0 ? $"a list that is no answer, {rows.Split(' ').Length} rows" : $"the answer to “{typed[..(old + 1)]}” after “{typed[..(at + 1)]}”"; } else at = to; }
            suite.Check(wrong == null && Now() == answers[^1], $"Typed with {gap} ms between the letters, no older answer ever stands under newer words, and the last is the right one", $"{wrong}; {seen.Count} lists seen, {main.Rows.Count} rows at the end, {answers[^1].Split(' ').Length} expected");
        }

        // ---- What is found is what is marked, however the layout breaks it ----
        await Search(typed); var odd = new List<string>(); var lost = new List<string>();
        foreach (var (name, must, _) in ways)
        {
            if (!main.Rows.Any(r => r.Subject == name)) { if (must) lost.Add(name); continue; }
            await Open(name); if (result.Text != "1 of 1") odd.Add($"{name}: “{result.Text}”");
        }
        suite.Check(lost.Count == 0, "However the layout breaks the words, the email is found", string.Join("; ", lost)); suite.Check(odd.Count == 0, "and every email in the list marks that place once when it is open", string.Join("; ", odd));
        suite.Check(main.Rows.All(r => r.Subject is not ("Only the first word" or "First and second")), "Emails with only some of the words are not in the list");

        // ---- The number in the open email ----
        await Open("Four times"); suite.Equal("1 of 4", result.Text, "Once in the new text and three times in the quotes is 1 of 4"); Button next = World.ById<Button>(main.Reader, "Reader.FindNext"), back = World.ById<Button>(main.Reader, "Reader.FindPrevious");
        var said = new List<string>(); foreach (var press in new[] { next, next, next, next, back }) { string before = result.Text; World.Click(press); await World.SoonAsync(() => result.Text != before, 3); said.Add(result.Text); }
        suite.Equal("2 of 4, 3 of 4, 4 of 4, 1 of 4, 4 of 4", string.Join(", ", said), "The arrows go through these four, round again, and back"); await World.ShotAsync(main, System.IO.Path.Combine(suite.Evidence, "search-four-times.png"));
        await main.LeaveSearchAsync(); await World.SettleAsync(500); await Open("Four times"); main.Press(Key.F, ModifierKeys.Control, MainWindow.PressFrom.List); await World.UntilAsync(() => main.Reader.Finding, "the search of the open email"); box.Focus(); box.Text = ""; await Browse.TypeAsync(box, typed, () => 30);
        await World.SoonAsync(() => result.Text.EndsWith("of 4", StringComparison.Ordinal), 5); suite.Equal("1 of 4", result.Text, "Ctrl+F with the same words says the same number"); World.Key(box, Key.Escape); await World.SettleAsync(300);

        // ---- Among my own drafts, and the way back ----
        async Task Draft(string subject, string text) { var v = await main.WriteAsync(subject); await v.Editor.TypeAsync(text); await v.SaveAsync(); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == v.Id)); }
        await Draft("Draft with them", " The almanac in spring needs a cover."); await Draft("Draft without them", " An almanac. In May it is spring."); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.SettleAsync(400);
        string Subjects() => string.Join(", ", main.Rows.Select(r => r.Header.Subject)); await main.ListSearch.TypeAsync(typed); await World.UntilAsync(() => main.Narrow == typed, "the search of the drafts"); await World.SettleAsync(400);
        suite.Equal("Draft with them", Subjects(), "Among my drafts the same words mean the same"); main.ListSearch.Clear(); await World.SettleAsync(300);
        await Search(typed); suite.Check(main.Rows.Any(r => r.Header.Subject == "Draft with them") && main.Rows.All(r => r.Header.Subject != "Draft without them"), "and in all mail my draft is found as well", Subjects());
        await main.LeaveSearchAsync(); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(400); main.List.ScrollTo(900); await World.SettleAsync(200); double was = main.List.Offset;
        await Search(typed); await Open("Four times"); await main.LeaveSearchAsync(); await World.SettleAsync(600); suite.Check(was > 300 && Math.Abs(main.List.Offset - was) < 60, "After a result was opened and the search left, the list stands where it stood", $"{was:0}, then {main.List.Offset:0}");
        suite.Equal(errors, World.Unhandled.Count, "no unhandled errors while searching");
    }
}
