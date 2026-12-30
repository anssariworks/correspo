using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>What the search fields suggest, Tab that takes a suggestion, and the pill that searches the open email.</summary>
sealed class FindingChecks : IChecks
{
    public string Area => "Finding";
    public int Minimum => 22;
    public int Order => 29;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "finding", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); var card = main.Suggest; string Shot(string name) => System.IO.Path.Combine(suite.Evidence, name + ".png");
        List<ListSearch.Offer> Offers(SuggestCard c) => c.Open ? [.. c.Options.Items.Cast<ListBoxItem>().Select(i => (ListSearch.Offer)i.DataContext)] : [];
        async Task Type(TextBox box, string text) { box.Focus(); box.Text = text; box.CaretIndex = text.Length; await World.SettleAsync(260); }

        // ---- The search of all mail ----
        await Type(main.Query, "da"); await World.UntilAsync(() => card.Open, "suggestions for da"); var offers = Offers(card);
        suite.Check(offers.Any(o => o.Person?.Address == Mail.Dana && o.Insert == "from:\"Dana Whitfield\""), "the search of all mail offers the people whose names begin so", string.Join(", ", offers.Select(o => o.Insert)));
        await Type(main.Query, "cove"); offers = Offers(card);
        suite.Check(offers.Any(o => o.Insert.StartsWith("subject:\"Cove Energy", StringComparison.Ordinal)), "and the subjects", string.Join(", ", offers.Select(o => o.Insert)));
        await ListKit.ShotWithAsync(main, Shot("search-all-suggestions-light"), card.Card, World.ById<FrameworkElement>(main, "Search"), 4);
        World.Key(main.Query, Key.Tab); await World.SettleAsync(80); suite.Check(main.Query.Text.StartsWith("subject:\"Cove Energy", StringComparison.Ordinal) && ReferenceEquals(FocusManager.GetFocusedElement(main), main.Query) && !card.Open, "Tab takes the first suggestion and stays in the field", $"{main.Query.Text}, {main.Query.IsKeyboardFocusWithin}, {card.Open}, {FocusManager.GetFocusedElement(main)}");
        await World.UntilAsync(() => main.Place.Scope == ListScope.Search(main.Query.Text.Trim()) && main.Rows.Count > 0, "the search"); await World.SettleAsync(300); suite.Check(main.Rows.All(r => r.Header.Subject.Contains("Cove Energy", StringComparison.OrdinalIgnoreCase)), "and that is what is searched for", $"{main.Rows.Count}");
        await Type(main.Query, "to:nin"); offers = Offers(card); suite.Check(offers.Count > 0 && offers.All(o => o.Insert.StartsWith("to:", StringComparison.Ordinal)), "after to: only people are offered", string.Join(", ", offers.Select(o => o.Insert)));
        World.Key(main.Query, Key.Down); World.Key(main.Query, Key.Enter); await World.SettleAsync(80); suite.Check(main.Query.Text.StartsWith("to:\"Nina", StringComparison.Ordinal), "the arrow and Enter choose one", main.Query.Text);
        await Type(main.Query, "zzqx"); suite.Check(!card.Open && !Taken(main.Query), "with nothing to offer, Tab goes on to the next field");
        await Type(main.Query, "da"); World.Key(main.Query, Key.Escape); suite.Check(!card.Open && main.Query.Text == "da", "Esc closes the suggestions and keeps the words"); await main.LeaveSearchAsync(); await World.SettleAsync(150);

        // ---- The search of one list ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(150); var find = main.ListSearch; await find.TypeAsync("nin"); var words = find.Suggestions.Items.Cast<ListBoxItem>().Select(i => (ListSearch.Offer)i.DataContext).ToList();
        suite.Check(find.Open && words.Any(o => o.Person?.Name.StartsWith("Nina", StringComparison.Ordinal) == true), "the search of a list offers its people for a bare word", string.Join(", ", words.Select(o => o.Insert)));
        World.Key(find.Box, Key.Tab); await World.SettleAsync(250); suite.Check(find.Text.Contains("Nina", StringComparison.Ordinal) && ReferenceEquals(FocusManager.GetFocusedElement(main), find.Box) && main.Rows.Count > 0, "Tab takes it", find.Text);
        await find.TypeAsync("subject:arab"); suite.Check(find.Open, "after subject: the subjects of the list are offered"); find.Clear(); await World.SettleAsync(200);

        // ---- Grey completions where the list filters at once ----
        var ghost = main.SubjectGhost; await Type(main.SubjectQuery, "merid"); suite.Check(ghost.Text.StartsWith("ian Bank", StringComparison.Ordinal), "the subjects' own search shows the rest of the name in grey", ghost.Text);
        await World.ShotAsync(main, Shot("subject-completion-light")); int shown = World.ById<TextBox>(main, "Subjects.Search").Text.Length;
        World.Key(main.SubjectQuery, Key.Tab); suite.Check(main.SubjectQuery.Text.StartsWith("Meridian Bank", StringComparison.OrdinalIgnoreCase) && main.SubjectQuery.CaretIndex == main.SubjectQuery.Text.Length && ghost.Text.Length == 0 && main.SubjectQuery.Text.Length > shown, "Tab takes the grey rest", main.SubjectQuery.Text);
        suite.Check(!Taken(main.SubjectQuery), "and pressed again it goes on"); await Type(main.SubjectQuery, "quays"); main.SubjectQuery.CaretIndex = 2; await World.SettleAsync(40); suite.Check(ghost.Text.Length == 0, "nothing is suggested in the middle of a text"); main.SubjectQuery.Text = "";
        suite.Equal("ian|gn||", $"{Ghost.Rest("merid", ["Meridian"])}|{Ghost.Rest("route desi", ["Cove | Design route"])}|{Ghost.Rest("m", ["Meridian"])}|{Ghost.Rest("xy", ["Meridian"])}", "a name is finished, or else the word that is being typed, and one letter is too little");

        // ---- The pill ----
        await main.SubjectAsync("route 03", Mail.Route); var read = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(read); await World.UntilAsync(() => main.Reader.Body.Shown == read.Key, "the email");
        suite.Check(main.Press(Key.F, ModifierKeys.Control, MainWindow.PressFrom.List), "Ctrl+F is taken from the list as well"); await World.UntilAsync(() => main.Reader.Finding, "the pill"); var box = World.ById<TextBox>(main.Reader, "Reader.Find"); var result = World.ById<TextBlock>(main.Reader, "Reader.FindResult");
        string word = "route"; await Type(box, word); await World.UntilAsync(() => result.Text.Contains(" of ", StringComparison.Ordinal), "the count", 8); int of = int.Parse(result.Text.Split(' ')[^1]);
        suite.Check(of > 0 && result.Text.StartsWith("1 of", StringComparison.Ordinal), "it says which match it is at, and how many there are", result.Text); await World.ShotAsync(main, Shot("find-pill-light"));
        if (of > 1) { World.Key(box, Key.Enter); await World.UntilAsync(() => result.Text.StartsWith("2 of", StringComparison.Ordinal), "the next match", 6); World.Click(World.ById<Button>(main.Reader, "Reader.FindPrevious")); await World.UntilAsync(() => result.Text.StartsWith("1 of", StringComparison.Ordinal), "the match before", 6); }
        suite.Check(result.Text.StartsWith("1 of", StringComparison.Ordinal), "Enter goes on and the arrow up goes back", result.Text);
        await Type(box, "zzqx"); await World.UntilAsync(() => result.Text == "None", "no match", 6); suite.Check(true, "a word that isn't there says so");
        var pill = UI.Ancestor<Border>(VisualTreeHelper.GetParent(UI.Ancestor<Border>(box)!))!; suite.Check(pill.CornerRadius.TopLeft == ((CornerRadius)Application.Current.FindResource("ControlRadius")).TopLeft && pill.CornerRadius.TopLeft is >= 8 and <= 12 && pill.ActualHeight <= 44 && pill.ActualWidth < 440, "it is one box on one line, with the corners of the other fields", $"{pill.ActualWidth:0} × {pill.ActualHeight:0}, {pill.CornerRadius.TopLeft}");
        World.Key(box, Key.Escape); suite.Check(!main.Reader.Finding, "Esc closes it"); suite.Equal(MailCommand.Forward, Shortcuts.For(Key.F, ModifierKeys.Control | ModifierKeys.Shift, true), "Ctrl+Shift+F forwards, next to Ctrl+Shift+R for Reply All");
        World.Click(World.ById<Button>(main, "Nav.Sidebar")); World.Click(World.ById<Button>(main, "Nav.Sidebar"));

        // ---- The marks of a search belong to the email that was searched ----
        async Task<int> Marks() { await World.SettleAsync(700); return await Marked(main.Reader.Body); }
        var other = main.Row(h => h.Key != read.Key && h.From.Address != Mail.Dana, "another email of the subject"); suite.Equal(0, await Marks(), "an email nobody searches has no marks");
        main.Reader.OpenFind(); await Type(box, "the"); await World.UntilAsync(() => result.Text.Contains(" of ", StringComparison.Ordinal), "the count", 8); int during = await Marks(); suite.Check(during > 20, "a search marks what it finds", during.ToString());
        await main.OpenAsync(other); await World.UntilAsync(() => main.Reader.Body.Shown == other.Key, "the next email"); suite.Check(!main.Reader.Finding, "the next email closes the search");
        int after = await Marks(); suite.Equal(0, after, "and nothing in it is marked");
        await main.OpenAsync(read); await World.UntilAsync(() => main.Reader.Body.Shown == read.Key, "the first email again"); suite.Equal(0, await Marks(), "nor in the one that was searched, when it is opened again");
        // Closed while the browser is still starting to look.
        main.Reader.OpenFind(); box.Text = "the"; World.Key(box, Key.Escape); suite.Equal(0, await Marks(), "a search closed at once leaves no marks");
        // Other colours draw the same email anew, and the search goes on in it.
        main.Reader.OpenFind(); await Type(box, "the"); await World.UntilAsync(() => result.Text.Contains(" of ", StringComparison.Ordinal), "the count", 8); w.Desk.Pref.ReaderZoom = 1.1; w.Desk.Pref.Theme = "Navy"; w.Desk.Restyle();
        int anew = await Marks(); for (int i = 0; i < 8 && anew <= 20; i++) anew = await Marks();
        suite.Check(anew > 20 && main.Reader.Finding, "an email drawn anew keeps the search that is open over it"); World.Key(box, Key.Escape); suite.Equal(0, await Marks(), "and closing it then takes the marks away");
        // An answer is written while the search is on.
        main.Reader.OpenFind(); await Type(box, "the"); await World.UntilAsync(() => result.Text.Contains(" of ", StringComparison.Ordinal), "the count", 8);
        await Commands.RunAsync(main, MailCommand.Reply, [read.Row]); await World.UntilAsync(() => main.Compose is { IsVisible: true, Ready: true }, "the answer"); await World.SettleAsync(500);
        string html = await main.Compose!.Editor.HtmlAsync(); suite.Check(html.Contains("the", StringComparison.Ordinal) && !html.Contains("<mark", StringComparison.OrdinalIgnoreCase) && !html.Contains("255, 255, 0", StringComparison.Ordinal) && !html.Contains("255, 150, 50", StringComparison.Ordinal), "an answer written during a search has none of its marks");
        await Searched(suite, w, Shot);
    }
    /// <summary>An email that is opened from a search shows where the words are.</summary>
    static async Task Searched(Suite suite, World w, Func<string, string> shot)
    {
        var main = w.Main; if (main.Compose is { } draft) await w.Desk.DiscardAsync(draft.Id); await World.SettleAsync(300);
        string lines = string.Concat(Enumerable.Range(1, 90).Select(i => $"<p>Point {i} of the minutes was noted.</p>"));
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Minutes of the site visit", lines + "<p>The scaffolding stays until the lighthouse is painted.</p>" + lines + "<p>The scaffolding stays for now.</p><p>Scaffolding: stays.</p>"); await w.DeliverAsync(Mail.Dana, Mail.Sam, "Costs", "<p>The scaffolding costs less now.</p>"); await w.DeliverAsync(Mail.Dana, Mail.Sam, "Scaffolding", "<p>See the drawing.</p>"); await World.SettleAsync(500);
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(300);
        var box = World.ById<TextBox>(main.Reader, "Reader.Find"); var result = World.ById<TextBlock>(main.Reader, "Reader.FindResult"); var body = main.Reader.Body;
        async Task Search(string text) { main.Query.Focus(); main.Query.Text = text; await World.UntilAsync(() => main.Place.Scope.Query == text && main.Rows.Count > 0, "the search " + text, 10); await World.SettleAsync(400); }
        async Task Open(string subject) { var row = main.Row(h => h.Subject == subject, subject); main.List.SelectedItem = row; main.List.FocusRow(row); try { await World.UntilAsync(() => body.Shown == row.Key, subject, 6); } catch (TimeoutException) { throw new TimeoutException($"{subject}: shown {body.Shown?.Id}, wanted {row.Key.Id}, reader {main.Reader.Row?.Header.Subject}, chosen {(main.List.SelectedItem as MessageItem)?.Header.Subject}, place {main.Place.Selected?.Id}, failed {World.All<TextBlock>(main.Reader).Any(t => t.IsVisible && t.Text.StartsWith("This message could not"))}, unhandled {string.Join(" | ", World.Unhandled)}"); } await World.SettleAsync(500); }
        await Search("scaffolding stays"); await Open("Minutes of the site visit"); suite.Equal("scaffolding stays|1 of 3|True", $"{box.Text}|{result.Text}|{main.Reader.Finding}", "An email opened from a search shows the words in the find box, and how many there are"); suite.Check(await body.ScrollOffsetAsync() > 400, "and goes to them, far down in a long email", $"{await body.ScrollOffsetAsync()}");
        suite.Check(main.List.IsKeyboardFocusWithin || ReferenceEquals(Ancestor(FocusManager.GetFocusedElement(main)), main.List), "The keyboard stays in the list", $"{FocusManager.GetFocusedElement(main)}"); await World.ShotAsync(main, shot("searched-light"));
        World.Click(World.ById<Button>(main.Reader, "Reader.FindNext")); await World.UntilAsync(() => result.Text == "2 of 3", "the next word", 5); World.Key(box, Key.Down); await World.UntilAsync(() => result.Text == "3 of 3", "the one after", 5); World.Key(box, Key.Up); await World.UntilAsync(() => result.Text == "2 of 3", "back", 5); suite.Equal("2 of 3", result.Text, "The arrows go from one to the next, on screen and on the keyboard");
        await Search("scaffolding"); suite.Equal("scaffolding|1 of 3", $"{box.Text}|{result.Text}", "Other words of a search are marked in the open email at once"); await Open("Costs"); suite.Equal("scaffolding|1 of 1", $"{box.Text}|{result.Text}", "The next result has its own"); await Open("Scaffolding"); suite.Equal("None", result.Text, "One that is only about it in its subject says so");
        World.Click(World.ById<Button>(main.Reader, "Reader.FindClose")); await Open("Costs"); suite.Check(!main.Reader.Finding, "Closed once, the box stays away for the rest of this search"); main.Reader.OpenFind(); await World.SettleAsync(300); suite.Equal("scaffolding|1 of 1", $"{box.Text}|{result.Text}", "until it is asked for, and then it has the words");
        await main.LeaveSearchAsync(); await World.SettleAsync(400); suite.Check(!main.Reader.Finding, "It goes with the search"); suite.Equal(0, await body.SeekOnAsync(false) is (_, var left) ? left : -1, "and so do the marks"); await Open("Minutes of the site visit"); suite.Check(!main.Reader.Finding && await body.ScrollOffsetAsync() == 0, "An email opened from its folder starts at the top, without marks");
        await main.ListSearch.TypeAsync("lighthouse"); await World.SettleAsync(500); await Open("Minutes of the site visit"); suite.Equal("lighthouse|1 of 1", $"{box.Text}|{result.Text}", "The search of one list does the same"); main.ListSearch.Clear(); await World.SettleAsync(400);
        await Search("lighthouse"); await main.OpenTabAsync(main.Row(h => h.Subject == "Minutes of the site visit", "it").Row); await World.SettleAsync(900); var tab = World.All<ReaderView>(main).First(r => r != main.Reader); suite.Equal("lighthouse|1 of 1", $"{World.ById<TextBox>(tab, "Reader.Find").Text}|{World.ById<TextBlock>(tab, "Reader.FindResult").Text}", "An email in a tab does too"); await main.LeaveSearchAsync();
        suite.Equal("the cover|\"final approval\"", string.Join("|", SearchWords.Of("from:dana the cover -draft \"final approval\" subject:route has:attachment OR (").InText), "Only what can stand in the text is looked for there, and words side by side are one piece");
    }
    static object? Ancestor(object? of) { for (var e = of as DependencyObject; e != null; e = VisualTreeHelper.GetParent(e)) if (e is VirtualList) return e; return null; }
    /// <summary>How many points of the shown email have one of the browser's own colours for what a search found.</summary>
    static async Task<int> Marked(Correspo.Surface.MailReaderView view)
    {
        using var s = new MemoryStream(); await view.CoreWebView2!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, s); s.Position = 0;
        var picture = new FormatConvertedBitmap(BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0); var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4]; picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
        int n = 0; for (int i = 0; i < pixels.Length; i += 4) if (pixels[i + 2] > 240 && (pixels[i + 1] > 240 && pixels[i] < 20 || pixels[i + 1] is > 135 and < 165 && pixels[i] is > 35 and < 65)) n++; return n;
    }
    /// <summary>Whether the field kept Tab for itself.</summary>
    static bool Taken(TextBox box)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, Environment.TickCount, Key.Tab) { RoutedEvent = Keyboard.PreviewKeyDownEvent }; box.RaiseEvent(e); return e.Handled;
    }
}
