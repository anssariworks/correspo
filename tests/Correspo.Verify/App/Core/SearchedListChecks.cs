using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>A search as somebody uses it: words typed into the field, the two groups of its results, and the same words marked in the rows and in the open email.</summary>
sealed class SearchedListChecks : IChecks
{
    public string Area => "Search results";
    public int Minimum => 26;
    public int Order => 29;

    const string Quote = "<div><b>From:</b> Dana Whitfield &lt;" + Mail.Dana + "&gt;<br><b>Sent:</b> Monday, 2 March 2026 10:12<br><b>To:</b> Sam Haddad<br><b>Subject:</b> Pages</div>";
    /// <summary>The pieces of a row's text that are drawn as found.</summary>
    static string Marks(MainWindow main, MessageItem item) => string.Join("|", World.All<TextBlock>(main.View(item)).SelectMany(t => t.Inlines.OfType<Run>()).Where(r => r.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue).Select(r => r.Text));

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "searched", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; }); var main = w.Main; await w.IndexedAsync(); int errors = World.Unhandled.Count;
        async Task Mailed(string subject, string html) { w.Clock.Advance(TimeSpan.FromMinutes(1)); await w.DeliverAsync(Mail.Dana, Mail.Sam, subject, html); }
        await Mailed("Pages", "<p>The almanac in spring is ready, and so is the drawing.</p>");
        await Mailed("Including the almanac in spring", "<p>See the drawing.</p>");
        await Mailed("Answer one", "<p>Noted.</p>" + Quote + "<p>The almanac <b>in</b> spring is ready.</p>");
        await Mailed("Loose words", "<p>An almanac lies inside. Spring begins in March.</p>");
        await Mailed("Broken line", "<p>We print the almanac<br>in sp<i>ring</i>, including its cover.</p>" + Quote + "<p>The almanac in spring is ready.</p>");
        await Mailed("Answer two", "<p>Fine with me.</p>" + Quote + "<p>The almanac in spring is ready.</p>");
        await w.IndexedAsync(); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(300);
        string Rows() => string.Join(", ", main.Rows.Select(r => r.Subject));
        async Task Type(string text) { main.Query.Focus(); main.Query.Text = ""; await Browse.TypeAsync(main.Query, text, () => 30); try { await World.UntilAsync(() => main.Place.Scope.Query == text.Trim(), "the search " + text); } catch (TimeoutException) { } await World.SettleAsync(500); }

        const string found = "Broken line, Including the almanac in spring, Pages, Answer two, Answer one";
        await Type("almanac in spring"); suite.Equal(found, Rows(), "Words typed side by side bring the emails that say so themselves, newest first, and then those that only quote it, newest first");
        suite.Check(main.ListSummary.StartsWith("5 matches in all mail", StringComparison.Ordinal), "The count is of these", main.ListSummary);
        string Heads() => string.Join(", ", main.Rows.Where(r => r.Head != null).Select(r => $"{r.Head!.Text} {main.Rows.IndexOf(r)}"));
        suite.Equal("In the email itself 0, Only in the quoted emails 3", Heads(), "A word on the line says where each of the two groups begins"); suite.Check(main.List.Parts.SequenceEqual([0, 3]), "and the list knows how high it is with them");
        await Writing.BothAsync(suite, w, main, "search-groups");
        suite.Equal("almanac in spring", Marks(main, main.Rows.First(r => r.Subject.StartsWith("Including", StringComparison.Ordinal))), "In a row the words are marked where they stand together, and “in” is not marked in “Including”");
        suite.Equal("almanac in spring", Marks(main, main.Rows.First(r => r.Subject == "Broken line")), "also where a line ends between them in the email");
        suite.Equal("almanac in spring", Marks(main, main.Rows.First(r => r.Subject == "Answer one")), "and where one of them is bold");

        var box = World.ById<TextBox>(main.Reader, "Reader.Find"); var result = World.ById<TextBlock>(main.Reader, "Reader.FindResult");
        async Task Open(string subject) { var row = main.Row(h => h.Subject == subject, subject); main.Click(row); await World.UntilAsync(() => main.Reader.Body.Shown == row.Key, subject); await World.SettleAsync(600); }
        await Open("Broken line"); suite.Equal("almanac in spring|1 of 2", $"{box.Text}|{result.Text}", "The open email counts the same places: over the end of a line, with letters in italics, and in what it quotes");
        await Open("Answer one"); suite.Equal("almanac in spring|1 of 1", $"{box.Text}|{result.Text}", "and with a bold word in the middle");
        await Type("subject:pages almanac in spring"); suite.Equal("Today 0", Heads(), "Where every email says it itself, the days are on the line as ever");
        await Type("noted almanac in spring"); suite.Equal("", Rows(), "Words that stand apart stay apart"); await Type("subject:answer almanac in spring"); suite.Equal("Only in the quoted emails 0", Heads(), "Where every email only quotes it, the line says so");
        await Type("almanac"); suite.Equal("almanac", Marks(main, main.Rows.First(r => r.Subject == "Loose words")), "One word alone is marked as before");
        await Type("spring almanac"); suite.Equal("", Rows(), "Two words that never stand together bring nothing"); string empty = World.ById<TextBlock>(main, "List.Empty").Text;
        suite.Check(!empty.Contains("anywhere", StringComparison.OrdinalIgnoreCase) && !main.ListSummary.Contains("anywhere", StringComparison.OrdinalIgnoreCase), "and nothing is offered in their place", $"{main.ListSummary} {empty}");

        await Type("\u200Falmanac in\u200B spring\u200E"); suite.Equal(found, Rows(), "Marks nobody sees, which come with pasted words, change nothing"); suite.Equal("almanac in spring", main.Rows.Count > 0 ? Marks(main, main.Rows.First(r => r.Subject.StartsWith("Including", StringComparison.Ordinal))) : "no rows", "not in the rows either");
        suite.Equal(errors, World.Unhandled.Count, "and nothing breaks over them");
        await Type("almanac in spring -drawing"); suite.Equal("Broken line, Answer two, Answer one", Rows(), "A minus leaves out");

        // Mail that is read while a search for unread mail is on screen stays in it, and in its place.
        await Type("is:unread almanac in spring"); suite.Equal(found, Rows(), "Words and a condition go together");
        var seen = main.Row(h => h.Subject == "Including the almanac in spring", "the email to read"); main.List.FocusRow(seen); main.List.SelectedItem = seen; main.Press(Key.Q, ModifierKeys.Control, MainWindow.PressFrom.List); await World.UntilAsync(() => main.Rows.Any(r => r.Subject == seen.Subject && !r.Header.Unread), "it to be read"); await World.SettleAsync(500);
        suite.Equal(found, Rows(), "An email that is read meanwhile stays where it was, among those that say it themselves");

        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200); var gone = main.Row(h => h.Subject == "Pages", "the email to delete"); await main.OpenAsync(gone); await World.SettleAsync(200); main.List.FocusRow(gone); World.Key(main.Host(gone), Key.Delete); await World.SettleAsync(900);
        await Type("almanac in spring"); suite.Check(main.ListSummary.StartsWith("4 matches in all mail, 1 more in Deleted Items or Junk", StringComparison.Ordinal), "Mail that a search leaves out is spoken of", main.ListSummary);
        await Type("almanac in spring is ready and so is"); suite.Check(main.Rows.Count == 0 && main.ListSummary.StartsWith("No matches in all mail, 1 in Deleted Items or Junk", StringComparison.Ordinal), "also when it is all there is", main.ListSummary);

        // ---- The search of one list, and of the subjects ----
        await main.LeaveSearchAsync(); await main.NavigateAsync(new Place(ListScope.Latest)); await main.ListSearch.TypeAsync("almanac in spring"); await World.UntilAsync(() => main.Narrow == "almanac in spring", "the search of the list"); await World.SettleAsync(300);
        suite.Equal(found.Replace(", Pages", ""), Rows(), "The search of the list on screen gives the same answer"); main.ListSearch.Clear(); await World.SettleAsync(300);
        async Task<string> Subjects(string text) { main.SubjectQuery.Text = text; await World.SettleAsync(250); return string.Join(", ", main.SubjectList.Items.Cast<SubjectItem>().Where(s => !s.Aside).Select(s => s.Folder.Name)); }
        suite.Equal("Including the almanac in spring", await Subjects("almanac in spr"), "The search among the subjects reads the words the same way"); suite.Equal("", await Subjects("spring almanac"), "and finds no subject that has them apart");
        suite.Equal("Including the almanac in spring", await Subjects("lmana"), "A piece of one word still finds a subject"); main.SubjectQuery.Text = "";
    }
}
