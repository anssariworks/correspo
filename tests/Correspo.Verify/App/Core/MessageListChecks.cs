using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>What the checks of the message list share: rows as the pointer meets them, and pictures that include what opens over the window.</summary>
static class ListKit
{
    public static MessageRowView View(this MainWindow main, MessageItem item)
    {
        main.List.ScrollIntoView(item); main.List.UpdateLayout();
        return World.All<MessageRowView>(main.List).First(v => ReferenceEquals(v.DataContext, item));
    }
    public static ListBoxItem Host(this MainWindow main, MessageItem item) { main.List.ScrollIntoView(item); main.List.UpdateLayout(); return (ListBoxItem)main.List.ItemContainerGenerator.ContainerFromItem(item); }
    /// <summary>The pointer arrives or leaves. The session may be locked, so the event is raised and the real pointer stays where it is.</summary>
    public static void Point(UIElement at, bool on) => at.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = on ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
    /// <summary>The same with the tint the list gives a row under the pointer, for a picture.</summary>
    public static void Hover(this MainWindow main, MessageItem item, bool on)
    {
        var host = main.Host(item); Point(host, on);
        if (on) host.SetResourceReference(Control.BackgroundProperty, "Hover"); else host.ClearValue(Control.BackgroundProperty);
    }
    public static Rect Box(FrameworkElement e, Visual within) => e.TransformToAncestor(within).TransformBounds(new(0, 0, e.ActualWidth, e.ActualHeight));
    public static Button? Action(MessageRowView view, string id) => World.All<Button>(view).FirstOrDefault(b => b.IsVisible && AutomationProperties.GetAutomationId(b) == id);
    public static bool Shows(MessageRowView view, string text) => World.All<TextBlock>(view).Any(t => t.IsVisible && t.Text == text);
    /// <summary>Where every text of a row lies, to prove that nothing moved.</summary>
    public static string Texts(MessageRowView view) => string.Join(" | ", World.All<TextBlock>(view).Where(t => t.IsVisible && t.Text.Length > 2 && UI.Ancestor<Button>(t) == null).Select(t => { var b = Box(t, view); return $"{b.X:0.#},{b.Y:0.#},{b.Width:0.#},{b.Height:0.#}"; }));

    /// <summary>Only where they begin: a name may end sooner to make room.</summary>
    public static string Starts(MessageRowView view) => Starts(Texts(view));
    public static string Starts(string texts) => string.Join(" | ", texts.Split(" | ").Select(t => string.Join(',', t.Split(',').Take(2))));

    /// <summary>A picture of the window with what stands over it: a menu or a list of suggestions is a window of its own, which the picture of the window leaves out.</summary>
    public static async Task ShotWithAsync(FrameWindow window, string file, FrameworkElement over, FrameworkElement below, double gap, bool end = false)
    {
        await World.ShotAsync(window, file);
        over.UpdateLayout(); var content = (FrameworkElement)window.Content; double scale = 1.5 * window.TextScale;
        BitmapSource shot; using (var s = File.OpenRead(file)) shot = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        // A menu that ends where its field ends is drawn there.
        var at = below.TransformToAncestor(content).Transform(new(end ? below.ActualWidth : 0, below.ActualHeight + gap)); if (end) at.X -= over.ActualWidth;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(shot, new(0, 0, shot.PixelWidth, shot.PixelHeight));
            dc.PushTransform(new ScaleTransform(scale, scale));
            var place = new Rect(Math.Min(at.X, content.ActualWidth - over.ActualWidth - 4), at.Y, over.ActualWidth, over.ActualHeight);
            dc.DrawRectangle(new VisualBrush(over) { Stretch = Stretch.Fill }, null, place);
        }
        var bitmap = new RenderTargetBitmap(shot.PixelWidth, shot.PixelHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        await using var stream = File.Create(file); encoder.Save(stream);
    }
}

/// <summary>Attempts to break the search of the list on screen.</summary>
sealed class ListSearchReviewChecks : IChecks
{
    public string Area => "List search under review";
    public int Minimum => 66;
    public int Order => 13;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);
    public Task RunAsync(Suite suite) => ListSearchChecks.ReviewAsync(suite);
}

/// <summary>The search of the list on screen: it keeps to that list, suggests from it, and leaves the open email, a draft and the history alone.</summary>
sealed class ListSearchChecks : IChecks
{
    public string Area => "List search";
    public int Minimum => 78;
    public int Order => 13;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    public Task RunAsync(Suite suite) => Built(suite);
    /// <summary>The review has a mailbox of its own, so it is an area of its own and runs beside the first part.</summary>
    internal static Task ReviewAsync(Suite suite) => BreakListReview(suite);

    static async Task Built(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "listsearch", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; }); var main = w.Main; await w.IndexedAsync();
        var box = w.Desk.Work.Mailbox; var find = main.ListSearch; const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        // Read from the emails of the list and not asked of the search, which would only prove itself.
        async Task<HashSet<MessageKey>> Truth(string text, ListScope scope, BoxFilter filter = BoxFilter.All)
        {
            var rows = (await box.ListAsync(scope, filter, default)).Rows.Select(r => r.Header).ToList();
            if (text == "is:unread") rows = [.. rows.Where(h => h.Unread)];
            else if (text.StartsWith("subject:", StringComparison.Ordinal)) rows = [.. rows.Where(h => h.Subject.Contains(text[8..], StringComparison.OrdinalIgnoreCase))];
            else if (text.Length > 0)
            {
                var texts = await ((Mailbox)box).Store.ReadAsync((db, _) => db.All("SELECT m.item, b.text FROM message m JOIN body b ON b.id = m.id", r => (Item: r.GetString(0), Text: r.GetString(1))).DistinctBy(t => t.Item).ToDictionary(t => t.Item, t => t.Text), default);
                var beside = new Regex(@"(?<![\p{L}\p{N}])" + string.Join(@"[^\p{L}\p{N}]+", text.Split(' ').Select(Regex.Escape)), RegexOptions.IgnoreCase);
                rows = [.. rows.Where(h => beside.IsMatch(texts.GetValueOrDefault(h.Key.Id, "")) || new[] { h.Subject, h.From.ToString() }.Concat(h.To.Concat(h.Cc).Select(p => p.ToString())).Concat(h.AttachmentNames).Any(t => beside.IsMatch(t) || !text.Contains(' ') && t.Contains(text, StringComparison.OrdinalIgnoreCase)))];
            }
            return rows.Select(h => h.Key).ToHashSet();
        }
        HashSet<MessageKey> Shown() => main.Rows.Select(r => r.Key).ToHashSet();
        async Task Followed(string what) { await World.UntilAsync(() => main.Narrow == find.Applied, "the list to follow " + what); await World.SettleAsync(150); }
        async Task Type(string text) { await find.TypeAsync(text); await Followed(text); }
        async Task Clear() { find.Clear(); await Followed("the empty field"); }
        MessageKey? Selected() => (main.List.SelectedItem as MessageItem)?.Key;
        List<ListSearch.Offer> Offers() => find.Open ? [.. find.Suggestions.Items.Cast<ListBoxItem>().Select(i => (ListSearch.Offer)i.DataContext)] : [];
        string EmptyText() => World.ById<TextBlock>(main, "List.Empty").Text;

        // ---- Inside one subject: the matches, and everything else left as it was ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await main.SubjectAsync("route 03", Mail.Route); var route = main.Place.Scope; var whole = Shown(); string count = main.ListSummary;
        main.List.ScrollTo(99999); await World.SettleAsync(80); var read = main.Rows[^6]; await main.OpenAsync(read); await main.Reader.Body.ScrollToAsync(140); await World.SettleAsync(80);
        double listAt = main.List.Offset, readAt = await main.Reader.OffsetAsync();
        suite.Check(listAt > 500 && !main.ForwardButton.IsEnabled, "the list is scrolled down and nothing lies ahead before the search", $"{listAt}");
        await Browse.TypeAsync(find.Box, "page", () => 70); await Followed("page");
        var here = await Truth("page", route);
        suite.Check(Shown().SetEquals(here) && here.Count > 0 && here.Count < whole.Count && here.IsSubsetOf(whole), "typing in the list's own field shows the matches of this subject and nothing from elsewhere", $"{main.Rows.Count} shown, {here.Count} in the subject, {whole.Count} in all of it");
        suite.Check(find.Text == "page" && find.Box.CaretIndex == 4, "every letter arrives, in order", find.Text);
        suite.Check(main.Place.Scope == route && main.ListTitle == Mail.Route && main.Query.Text == "", "the list stays the subject it is, and the search of all mail stays empty", $"{main.Place.Scope.Kind} {main.ListTitle} {main.Query.Text}");
        suite.Check(main.ListSummary.StartsWith($"{here.Count:N0} matches in this subject", StringComparison.Ordinal), "the summary says how many matches there are, and where", main.ListSummary);
        suite.Check(main.Reader.Body.Shown == read.Key && main.Reader.IsVisible && Math.Abs(await main.Reader.OffsetAsync() - readAt) < 2, "typing leaves the open email and the line being read alone");
        await World.ShotAsync(main, Shot("list-search-subject-light"));
        await Type("zzyzx quux");
        suite.Check(main.Rows.Count == 0 && main.ListSummary.StartsWith("No matches in this subject", StringComparison.Ordinal) && EmptyText().StartsWith("Nothing here matches.", StringComparison.Ordinal), "a search without matches says so, and how to get the list back", $"{main.ListSummary} / {EmptyText()}");
        suite.Check(main.Reader.Body.Shown == read.Key && main.Reader.Row?.Key == read.Key && main.Reader.IsVisible, "and the open email stays open though no row shows it");
        await Clear();
        suite.Check(Shown().SetEquals(whole) && main.ListSummary == count, "clearing the field shows the whole list again", $"{main.Rows.Count} of {whole.Count}. {main.ListSummary}");
        suite.Equal(read.Key, Selected(), "with the email that was selected");
        suite.Check(Math.Abs(main.List.Offset - listAt) < 2, "at the very place the list was scrolled to", $"{listAt} then {main.List.Offset}");
        suite.Check(main.Reader.Body.Shown == read.Key && Math.Abs(await main.Reader.OffsetAsync() - readAt) < 2, "and with the email still at the line being read");
        suite.Check(!main.ForwardButton.IsEnabled, "nothing was added ahead");
        await main.TravelAsync(false);
        suite.Equal(ScopeKind.Latest, main.Place.Scope.Kind, "no letter became a step for Back: one step back is the list before this subject");
        await main.TravelAsync(true); await World.SettleAsync(150);
        suite.Check(main.Place.Scope == route && Shown().SetEquals(whole) && find.Text == "", "and Forward returns to the whole subject");

        // ---- An email chosen among the matches ----
        await Type("approved"); var hit = main.Rows.First(r => r.Key != read.Key && !r.Header.Draft); await main.OpenAsync(hit);
        await Clear();
        suite.Check(Selected() == hit.Key && main.Reader.Body.Shown == hit.Key, "an email chosen among the matches stays open when the search ends");
        { int at = main.Rows.IndexOf(main.Rows.First(r => r.Key == hit.Key)); var view = main.List.Scroll!; suite.Check(Shown().SetEquals(whole) && at * 80 >= view.VerticalOffset - 1 && at * 80 + 80 <= view.VerticalOffset + view.ViewportHeight + 1, "and the whole list is shown around it", $"row {at}, list at {view.VerticalOffset}"); }

        // ---- With All, Inbox and Sent ----
        await Type("page"); int all = main.Rows.Count;
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Inbox }); await World.SettleAsync(150); int inbox = main.Rows.Count;
        suite.Check(inbox > 0 && main.Rows.All(r => !r.Header.Outgoing) && Shown().SetEquals(await Truth("page", route, BoxFilter.Inbox)) && find.Text == "page" && main.Narrow == "page", "Inbox narrows the matches and keeps the search", $"{inbox} rows, field {find.Text}");
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Sent }); await World.SettleAsync(150);
        suite.Check(main.Rows.Count > 0 && main.Rows.All(r => r.Header.Outgoing) && Shown().SetEquals(await Truth("page", route, BoxFilter.Sent)), "Sent shows the matches I wrote");
        suite.Equal(all, inbox + main.Rows.Count, "matches in Inbox and in Sent add up to the matches in All");
        await Clear();
        suite.Check(main.Place.Filter == BoxFilter.Sent && Shown().SetEquals(await Truth("", route, BoxFilter.Sent)), "clearing the search keeps the filter");
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.All }); await World.SettleAsync(100);

        // ---- Every kind of list ----
        foreach (var r in main.Rows.Where(r => !r.Header.Draft && r.Header.Flag.State == FlagState.None).Take(2).ToList()) await w.Desk.SetFlagAsync([r.Row], new(FlagState.Flagged));
        World.Click(main.CommandButton(MailCommand.New)); var note = await main.ComposerAsync(); note.To.Add([new("", Mail.Dana)]); note.SubjectBox.Text = "Harbour budget notes"; await note.Editor.TypeAsync("Figures follow."); await note.SaveAsync();
        await main.CloseDraftAsync(main.Drafts.First(d => d.Id == note.Id)); await World.SettleAsync(200);
        var folder = box.Folders.First(f => f.Account == Mail.Sam && f.Kind == FolderKind.Inbox);
        foreach (var (name, scope) in new[] { ("Latest mail", ListScope.Latest), ("Unread", new ListScope(ScopeKind.Unread)), ("Sent", new ListScope(ScopeKind.Sent)), ("Flagged", new ListScope(ScopeKind.Flagged)), ("Drafts", new ListScope(ScopeKind.Drafts)), ("A folder", ListScope.Folder(folder.Account, folder.Id)) })
        {
            await main.NavigateAsync(new Place(scope)); await World.SettleAsync(200); var before = Shown();
            var pick = main.Rows.Select(r => (Row: r, Word: Regex.Match(r.Subject, "[A-Za-z]{5,}").Value)).FirstOrDefault(p => p.Word.Length > 0);
            if (pick.Row == null) { suite.Check(false, name + ": the search keeps to this list", "the list is empty"); suite.Check(false, name + ": clearing shows the list as it was"); continue; }
            string words = "subject:" + pick.Word; await Type(words); var truth = await Truth(words, scope);
            suite.Check(Shown().SetEquals(truth) && Shown().IsSubsetOf(before) && Shown().Contains(pick.Row.Key) && main.Place.Scope == scope && main.Rows.All(r => r.Header.Subject.Contains(pick.Word, StringComparison.OrdinalIgnoreCase)),
                name + ": the search keeps to this list", $"{words}: {main.Rows.Count} shown, {truth.Count} that have the word, {before.Count} before. {main.ListSummary}");
            if (scope.Kind == ScopeKind.Latest) await World.ShotAsync(main, Shot("list-search-latest-light"));
            await Clear();
            suite.Check(Shown().SetEquals(before) && find.Text == "", name + ": clearing shows the list as it was", $"{main.Rows.Count} of {before.Count}");
        }
        suite.Check(main.ListSummary.Length > 0 && !main.ListSummary.Contains("match", StringComparison.Ordinal), "a list that isn't searched counts messages, not matches", main.ListSummary);

        // ---- A draft that is being written ----
        await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => h.From.Address == Mail.Dana, "Dana"));
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var draft = await main.ComposerAsync(note); await draft.Editor.TypeAsync("Half a sentence"); int tabs = main.Drafts.Count;
        await Browse.TypeAsync(find.Box, "page", () => 60); await Followed("page");
        suite.Check(main.Compose == draft && draft.IsVisible && main.Drafts.Count == tabs && (await draft.Editor.HtmlAsync()).Contains("Half a sentence", StringComparison.Ordinal) && main.Rows.Count < whole.Count, "typing in the list's field never closes a draft that is being written");
        await Clear();
        suite.Check(main.Compose == draft && draft.IsVisible && main.Drafts.Count == tabs, "and neither does clearing it");
        await main.CloseDraftAsync(main.Drafts.First(d => d.Id == draft.Id)); await World.SettleAsync(200); whole = Shown();

        // ---- Suggestions: the people of this list ----
        var wrote = main.Rows.Where(r => !r.Header.Draft).Select(r => r.Header.From.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var got = main.Rows.SelectMany(r => r.Header.To).Select(p => p.Address).ToHashSet(StringComparer.OrdinalIgnoreCase); var copied = main.Rows.SelectMany(r => r.Header.Cc).Select(p => p.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await find.TypeAsync("from:"); var offers = Offers();
        suite.Check(find.Open && offers.Count > 1 && offers.All(o => o.Person != null && wrote.Contains(o.Person.Address)) && !offers.Any(o => o.Person!.Address.EndsWith("@meridian.example", StringComparison.Ordinal)), "from: suggests the people who wrote in this list and nobody from elsewhere", string.Join(", ", offers.Select(o => o.Title)));
        suite.Check(main.Narrow == "" && main.Rows.Count == whole.Count && find.Applied == "", "an expression that still lacks its value doesn't search");
        await ListKit.ShotWithAsync(main, Shot("list-suggestions-light"), find.Card, find.Frame, 4);
        await find.TypeAsync("from:da"); offers = Offers();
        suite.Check(offers.Count > 0 && offers[0].Person?.Address == Mail.Dana && offers.All(o => o.Title.Contains("Da", StringComparison.OrdinalIgnoreCase) || o.Detail.Contains("da", StringComparison.OrdinalIgnoreCase)), "typing on narrows the people to those that match", string.Join(", ", offers.Select(o => o.Title)));
        World.Key(find.Box, Key.Down); bool chosen = find.Suggestions.SelectedIndex == 0; World.Key(find.Box, Key.Enter); await Followed("the chosen person");
        suite.Check(chosen && find.Text == "from:\"Dana Whitfield\" " && !find.Open, "the down arrow and Enter put the person into the field", find.Text);
        suite.Check(main.Rows.Count > 0 && main.Rows.Count < whole.Count && main.Rows.All(r => r.Header.From.Address == Mail.Dana), "and the list shows what they wrote", $"{main.Rows.Count}");
        suite.Check(find.Marked && (string)find.FilterButton.ToolTip == "Filter, in use", "the filter button shows that a filter is in use");
        await find.TypeAsync("to:"); offers = Offers(); find.Suggestions.UpdateLayout();
        suite.Check(offers.Count > 0 && offers.All(o => o.Person != null && got.Contains(o.Person.Address)), "to: suggests the people this list's mail went to", string.Join(", ", offers.Select(o => o.Title)));
        var second = (ListBoxItem)find.Suggestions.Items[Math.Min(1, offers.Count - 1)]; var who = ((ListSearch.Offer)second.DataContext).Person!;
        second.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent }); await Followed("the clicked person");
        suite.Check(find.Text.StartsWith("to:", StringComparison.Ordinal) && find.Text.EndsWith(' ') && !find.Open && main.Rows.Count > 0 && main.Rows.All(r => r.Header.To.Concat(r.Header.Cc).Any(p => p.Address.Equals(who.Address, StringComparison.OrdinalIgnoreCase))), "a click chooses a person as well", $"{find.Text}: {main.Rows.Count}");
        await find.TypeAsync("cc:"); offers = Offers();
        suite.Check(offers.Count > 0 && offers.All(o => o.Person != null && copied.Contains(o.Person.Address)), "cc: suggests the people who were copied", string.Join(", ", offers.Select(o => o.Title)));
        await find.TypeAsync("fr"); offers = Offers();
        suite.Check(offers.Count == 1 && offers[0].Insert == "from:", "a word that begins an expression's name offers that expression", string.Join(", ", offers.Select(o => o.Insert)));
        World.Key(find.Box, Key.Down); World.Key(find.Box, Key.Enter); await World.UntilAsync(() => find.Open && Offers().All(o => o.Person != null), "the people after from:");
        suite.Check(find.Text == "from:" && find.Box.CaretIndex == 5, "choosing it leaves the caret where the value goes, with the people on offer", find.Text);
        await find.TypeAsync("att"); string files = string.Join(",", Offers().Select(o => o.Insert)); await find.TypeAsync("unr"); string unread = string.Join(",", Offers().Select(o => o.Insert)); await find.TypeAsync("bef");
        suite.Equal("has:attachment / is:unread / before:", $"{files} / {unread} / {string.Join(",", Offers().Select(o => o.Insert))}", "attachments, unread and dates are offered by name");
        await find.TypeAsync("is:"); string states = string.Join(",", Offers().Select(o => o.Insert)); await find.TypeAsync("after:"); string days = string.Join(",", Offers().Select(o => o.Title));
        suite.Equal("is:unread,is:read,is:flagged / today,yesterday,this week,last week,this month,last month", $"{states} / {days}", "a state and a day can be picked from what the search understands");
        await find.TypeAsync("p"); bool one = find.Open; await find.TypeAsync("page"); bool word = find.Open; await Followed("page");
        suite.Check(!one && !word && main.Narrow == "page", "an ordinary word offers nothing and is simply searched for");

        // Esc: the suggestions first, the text second.
        await find.TypeAsync("page from:"); bool open = find.Open; World.Key(find.Box, Key.Escape);
        suite.Check(open && !find.Open && find.Text == "page from:", "Esc closes the suggestions and keeps the text", find.Text);
        World.Key(find.Box, Key.Escape); await Followed("the empty field");
        suite.Check(find.Text == "" && Shown().SetEquals(whole) && main.Place.Scope == route, "Esc again clears the field, and the whole list is back");
        await Type("page"); World.Key(main.Host(main.Rows[0]), Key.Escape); await Followed("the empty field");
        suite.Check(find.Text == "" && Shown().SetEquals(whole) && main.Place.Scope == route, "Esc in the list ends the search of the list, and stays in the subject");

        // ---- The filter menu: the same expressions, written into the field ----
        MenuItem Item(string id) => find.FilterMenu().OfType<MenuItem>().First(m => AutomationProperties.GetAutomationId(m) == id);
        suite.Equal("Unread, Flagged, Has attachments, To me, -, From…", string.Join(", ", find.FilterMenu().Select(c => c is MenuItem m ? (string)m.Header : "-")), "the filter button offers Outlook's filters");
        suite.Check(!find.Marked && (string)find.FilterButton.ToolTip == "Filter", "with no filter the button is plain");
        World.Click(Item("Filter.Unread")); await Followed("is:unread");
        suite.Check(find.Text == "is:unread" && find.Marked && Item("Filter.Unread").IsChecked && !Item("Filter.Flagged").IsChecked, "a filter is text in the field, a dot on the button and a tick in the menu", find.Text);
        suite.Check(main.Rows.Count > 0 && main.Rows.All(r => r.Header.Unread) && Shown().SetEquals(await Truth("is:unread", route)), "Unread shows the unread mail of this list", $"{main.Rows.Count}");
        World.Click(Item("Filter.Files")); await Followed("two filters"); string two = find.Text; World.Click(Item("Filter.Unread")); await Followed("one filter");
        suite.Check(two == "is:unread has:attachment" && find.Text == "has:attachment" && main.Rows.Count > 0 && main.Rows.All(r => r.Header.AttachmentNames.Count > 0), "filters add up, and choosing one again takes it out", $"{two} then {find.Text}");
        var menu = find.OpenFilter(); await World.SettleAsync(250);
        {
            // The theme lets a menu slide into its place. It is measured where it comes to rest.
            double was = double.NaN; for (int i = 0; i < 20; i++) { double now = ((FrameworkElement)VisualTreeHelper.GetChild(menu, 0)).PointToScreen(new(0, 0)).Y; if (now == was) break; was = now; await World.SettleAsync(150); }
            // Where the menu really opened on the screen: under the field and no wider than it, so it never lies over the reader.
            var card = (FrameworkElement)VisualTreeHelper.GetChild(menu, 0); if (card is Decorator { Child: FrameworkElement inner } && card.Margin == default) card = inner;
            Point a = card.PointToScreen(new(0, 0)), b = card.PointToScreen(new(card.ActualWidth, card.ActualHeight)), fa = find.Frame.PointToScreen(new(0, 0)), fb = find.Frame.PointToScreen(new(find.Frame.ActualWidth, find.Frame.ActualHeight)), reader = main.Reader.PointToScreen(new(0, 0));
            // Only its sides are checked: the screen the checks run on is lower than the window, and Windows moves a menu up that would end below the screen.
            suite.Check(Math.Abs(b.X - fb.X) <= 3 && a.X >= fa.X - 1 && b.X < reader.X, "The filter menu belongs to the search field: it is no wider than the field and ends where the field ends, inside the pane of the list and not over the reader", $"menu {a.X:0}-{b.X:0} from {a.Y:0}, field {fa.X:0}-{fb.X:0} to {fb.Y:0}, reader from {reader.X:0}");
            var keys = menu.Items.OfType<MenuItem>().Select(i => World.All<TextBlock>(i).FirstOrDefault(t => t.Name == "InputGestureText")).Where(t => t != null).ToList();
            suite.Check(keys.Count >= 5 && keys.All(t => t!.Foreground is SolidColorBrush ink && ink.Color == Palette.Of("Sub")), "The expression beside each filter is written in the secondary text colour, not in the colour of disabled text", string.Join(", ", keys.Select(t => (t!.Foreground as SolidColorBrush)?.Color.ToString())));
        }
        await ListKit.ShotWithAsync(main, Shot("list-filter-menu-light"), menu, find.Frame, 4, true); menu.IsOpen = false;
        World.Click(Item("Filter.Files")); await Followed("no filter");
        suite.Check(find.Text == "" && !find.Marked && Shown().SetEquals(whole), "taking the last filter out shows the whole list");
        World.Click(Item("Filter.Flagged")); await Followed("is:flagged"); bool flags = main.Rows.Count > 0 && main.Rows.All(r => r.Header.Flag.State == FlagState.Flagged); await Clear();
        World.Click(Item("Filter.ToMe")); await Followed("to me");
        suite.Check(flags && find.Text == "to:" + Mail.Sam && main.Rows.Count > 0 && main.Rows.All(r => r.Header.To.Concat(r.Header.Cc).Any(p => p.Address == Mail.Sam)), "Flagged and To me filter by flag and by my own address", find.Text);
        await Clear(); World.Click(Item("Filter.From")); await World.UntilAsync(() => find.Open, "the people after From…");
        suite.Check(find.Text == "from:" && Offers().Count > 1 && Offers().All(o => o.Person != null) && Shown().SetEquals(whole), "From… writes from: and opens the people of this list", find.Text);
        find.Clear(); await World.SettleAsync(100);

        // ---- What the search doesn't know, it says ----
        await Type("size:>5MB");
        suite.Check(main.ListSummary.StartsWith("No matches in this subject", StringComparison.Ordinal) && main.ListSummary.Contains("size: isn't supported, so it was searched as a word.", StringComparison.Ordinal), "an expression that isn't supported says so, as the search of all mail does", main.ListSummary);
        await Clear();

        // ---- Right-to-left names ----
        // She writes from an address of her own. Under the address of Nadia Khoury, who has mail in this list already, the Arabic name would be
        // a second name of the same person, and choosing her would rightly show all of that person's mail and put the address into the field.
        var nadia = new MailAddress("نادية خوري", "nadia.alkhoury@northline.example");
        await w.Service.WriteAsync(world => { Correspo.Controlled.Mailboxes.Create(world, new(nadia), nadia.Name); return 0; }, null, default);
        await using (var sender = w.Service.Connect(nadia.Address))
        {
            var id = Guid.NewGuid().ToString("N") + "@checks.example";
            var message = new OutgoingMessage { From = nadia, To = [new("", Mail.Sam)], Subject = "مراجعة الصفحة 14", Html = "<p dir=\"rtl\">نرجو مراجعة الجدول قبل نهاية الأسبوع.</p>", InternetMessageId = id, Date = w.Clock.GetUtcNow(), Attachments = [] };
            await sender.SubmitAsync(new(nadia.Address, id, nadia, message.To, [], [], w.Desk.Work.Formats.Encode(message), id), CancellationToken.None); await box.SyncAsync(CancellationToken.None);
        }
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.From.Name == nadia.Name), "the mail with an Arabic name", 20); await World.SettleAsync(200);
        var arabic = main.Row(h => h.From.Name == nadia.Name, "the Arabic sender"); var row = main.View(arabic);
        suite.Check(World.All<TextBlock>(row).Any(t => t.IsVisible && t.Text == nadia.Name && t.FlowDirection == FlowDirection.RightToLeft) && row.Initials.Length > 0, "a row shows an Arabic name right to left, with its initials in the circle", row.Initials);
        await find.TypeAsync("from:نا"); offers = Offers(); find.Suggestions.UpdateLayout();
        var line = find.Suggestions.Items.Cast<ListBoxItem>().FirstOrDefault(i => ((ListSearch.Offer)i.DataContext).Person?.Name == nadia.Name);
        suite.Check(offers.Count == 1 && line != null && World.All<TextBlock>(line).Any(t => t.Text == nadia.Name && t.FlowDirection == FlowDirection.RightToLeft), "an Arabic name is found by its first letters and suggested right to left", string.Join(", ", offers.Select(o => o.Title)));
        await ListKit.ShotWithAsync(main, Shot("list-suggestions-arabic-light"), find.Card, find.Frame, 4);
        World.Key(find.Box, Key.Down); World.Key(find.Box, Key.Enter); await Followed("the Arabic name");
        suite.Check(find.Text == $"from:\"{nadia.Name}\" " && main.Rows.Count == 1 && main.Rows[0].Key == arabic.Key, "choosing it finds their mail", $"{find.Text}: {main.Rows.Count}");
        await World.ShotAsync(main, Shot("list-search-arabic-light"));

        // ---- Leaving the list ends its search ----
        await main.SubjectAsync("route 03", Mail.Route);
        suite.Check(find.Text == "" && main.Narrow == "" && Shown().SetEquals(whole) && !find.Marked, "another list starts without the search of the last one");
        await Type("page"); await main.TravelAsync(false); await World.SettleAsync(200);
        suite.Check(main.Place.Scope.Kind == ScopeKind.Latest && find.Text == "" && main.Narrow == "" && !main.ListSummary.Contains("match", StringComparison.Ordinal), "Back from a searched list shows the list before it, whole", $"{main.Place.Scope.Kind} {find.Text} {main.ListSummary}");
        await main.TravelAsync(true); await World.SettleAsync(200);
        suite.Check(main.Place.Scope == route && find.Text == "" && Shown().SetEquals(whole), "and Forward returns to the subject, whole as well");

        // ---- Keys ----
        suite.Check(main.Press(Key.E, ctrl | shift, MainWindow.PressFrom.List) && main.Press(Key.E, ctrl | shift, MainWindow.PressFrom.Reader) && main.Press(Key.E, ctrl | shift, MainWindow.PressFrom.Field), "Ctrl+Shift+E is handled from the list, the reader and a field");
        await World.SettleAsync(100);
        suite.Check(ReferenceEquals(FocusManager.GetFocusedElement(main), find.Box), "and goes to the search of the list", FocusManager.GetFocusedElement(main)?.ToString());
        suite.Check(main.Press(Key.E, ctrl, MainWindow.PressFrom.List), "Ctrl+E is handled"); await World.SettleAsync(100);
        suite.Check(ReferenceEquals(FocusManager.GetFocusedElement(main), main.Query), "and still goes to the search of all mail", FocusManager.GetFocusedElement(main)?.ToString());
        suite.Check(((string)find.Box.ToolTip).Contains(MainWindow.ListSearchKeys, StringComparison.Ordinal) && MainWindow.ListSearchKeys == "Ctrl+Shift+E" && !MainWindow.ListSearchKeys.Contains("Alt", StringComparison.Ordinal), "the field's tooltip names its key, which doesn't use Alt", (string)find.Box.ToolTip);
        suite.Check(KeyList.All.SelectMany(g => g.Keys).Count(k => k.Label == MainWindow.ListSearchKeys && k.Text == "Search the list on screen") == 1 && KeyList.All.SelectMany(g => g.Keys).Any(k => k.Label == "Ctrl+E or F3"), "the list of shortcuts in Preferences names both searches");
        suite.Check(AutomationProperties.GetName(find.Box).Length > 0 && AutomationProperties.GetName(find.FilterButton).Length > 0 && AutomationProperties.GetName(find.Suggestions) == "Suggestions", "the field, its filter button and its suggestions have names", $"{AutomationProperties.GetName(find.Box)}, {AutomationProperties.GetName(find.FilterButton)}");

        // ---- Dark ----
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(350);
        await find.TypeAsync("from:"); await ListKit.ShotWithAsync(main, Shot("list-suggestions-dark"), find.Card, find.Frame, 4);
        find.Clear(); await World.SettleAsync(100); await Type("is:unread"); menu = UI.Pop(find.FilterButton, find.FilterMenu()); await World.SettleAsync(250); await ListKit.ShotWithAsync(main, Shot("list-filter-menu-dark"), menu, find.FilterButton, 2); menu.IsOpen = false; await Clear();
        await Type("page"); await World.ShotAsync(main, Shot("list-search-subject-dark")); await Clear();
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    // ====================================================================================================================
    // The adversarial review of the list's search and filters (BreakList, December 2026).
    // Every id starts with "review:". A check here that fails names a defect of the product. It is fixed in the product, never by changing the check.
    // The mailbox keeps the usual rule for marking as read (when the selection moves on), because that is what the owner uses.
    // ====================================================================================================================
    static async Task BreakListReview(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "breaklist", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        var box = w.Desk.Work.Mailbox; var find = main.ListSearch; const double extent = 96; var same = StringComparer.OrdinalIgnoreCase; int errors = World.Unhandled.Count;
        HashSet<MessageKey> Shown() => main.Rows.Select(r => r.Key).ToHashSet();
        async Task Followed(string what) { await World.UntilAsync(() => main.Narrow == find.Applied, "the list to follow " + what); await World.SettleAsync(200); }
        async Task Type(string text) { await find.TypeAsync(text); await Followed(text); }
        async Task Clear() { find.Clear(); await Followed("the empty field"); }
        async Task Latest() { if (find.Text.Length > 0) await Clear(); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(250); }
        static string Mid(string id) => id.Trim('<', '>', ' ');
        MessageKey? Open() => main.Reader.IsVisible ? main.Reader.Row?.Key : null;
        // What the practice service itself holds, past the program under test: where every copy lies and whether it is unread. Flags are read from the index.
        async Task<HashSet<string>> State()
        {
            await World.SettleAsync(450); var lines = new HashSet<string>();
            foreach (var account in new[] { Mail.Sam, Mail.Reports, Mail.Freelance })
                foreach (var i in w.Service.Inspect(account)) lines.Add($"{account} {Mail.Parse(i.Mime).MessageId} {i.Folder.Kind} {(i.Unread ? "unread" : "read")}");
            foreach (var r in (await box.ListAsync(ListScope.Latest, BoxFilter.All, default)).Rows) lines.Add($"flag {Mid(r.Header.InternetMessageId)} {r.Header.Flag.State}");
            return lines;
        }
        static HashSet<string> Touched(HashSet<string> before, HashSet<string> after) { var changed = new HashSet<string>(before); changed.SymmetricExceptWith(after); return changed.Select(l => l.Split(' ')[1]).ToHashSet(); }
        HashSet<string> OnScreen() { var ids = main.Rows.Select(r => Mid(r.Header.InternetMessageId)).ToHashSet(); if (main.Reader.IsVisible && main.Reader.Row is { } open) ids.Add(Mid(open.Header.InternetMessageId)); return ids; }
        async Task Send(MailAddress from, string to, string subject, string html = "<p>Nothing in particular.</p>")
        {
            await using var sender = w.Service.Connect(from.Address); var id = Guid.NewGuid().ToString("N") + "@checks.example";
            var message = new OutgoingMessage { From = from, To = to.Split(',').Select(a => new MailAddress("", a)).ToArray(), Subject = subject, Html = html, InternetMessageId = id, Date = w.Clock.GetUtcNow(), Attachments = [] };
            var result = await sender.SubmitAsync(new(from.Address, id, from, message.To, [], [], w.Desk.Work.Formats.Encode(message), id), CancellationToken.None);
            if (result.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The practice service refused a check message: " + result.Message);
            w.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        async Task Arrived(string subject, int count = 1) { await box.SyncAsync(CancellationToken.None); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.StartsWith(subject, StringComparison.Ordinal)) >= count, "mail called " + subject, 25); await World.SettleAsync(300); }
        // One attack that stops early must not take the others with it.
        async Task Attack(string name, Func<Task> run)
        {
            try { await run(); }
            catch (Exception ex) { suite.Check(false, $"review: {name}: the attack runs to its end", $"{ex.GetType().Name}: {ex.Message}"); }
            try { if (find.Text.Length > 0) { find.Clear(); await World.SettleAsync(400); } } catch (TimeoutException) { }
        }
        (MessageItem[] Stay, MessageItem[] Go, string Sender) Split()
        {
            var mails = main.Rows.Where(r => !r.Header.Draft && !r.Header.Outgoing && r.Key.Account == Mail.Sam && r.Header.Kind == ItemKind.Mail).Take(80).ToList();
            var most = mails.GroupBy(r => r.Header.From.Address, same).OrderByDescending(g => g.Count()).First();
            return ([.. most.Take(2)], [.. mails.Where(r => !same.Equals(r.Header.From.Address, most.Key)).Take(2)], most.Key);
        }

        // ---- A shared mailbox's copy under a filter. It runs last, so that the email it leaves in two states is in nobody's way. ----
        Func<Task> sharedCopy = async () =>
        {
            const string both = "Review: one email for two mailboxes";
            await Send(new("", Mail.Dana), $"{Mail.Reports},{Mail.Sam}", both, "<p>For Sam and the team</p>"); await Latest(); await Arrived(both);
            var mine = main.Row(h => h.Subject == both, both); string whose = mine.Key.Account;
            await Commands.RunAsync(main, MailCommand.MarkRead, [mine.Row]); await World.SettleAsync(500);
            string before = $"{w.CopiesIn(Mail.Sam, both)} / {w.CopiesIn(Mail.Reports, both)}";
            await Type("is:unread");
            var row = main.Rows.FirstOrDefault(r => r.Header.Subject == both);
            suite.Check(whose == Mail.Sam && before == "Inbox:read / Inbox:unread" && (row == null || row.Key.Account == Mail.Sam && !row.Header.Unread), "review: an email I have read isn't shown as unread because a shared mailbox holds an unread copy of it",
                $"the list's row was the copy of {whose}; copies {before}; under is:unread the row is {(row == null ? "not shown" : $"the copy of {row.Key.Account}, {(row.Header.Unread ? "unread" : "read")}")}");
            if (row != null) { await Commands.RunAsync(main, MailCommand.Delete, [row.Row]); await World.SettleAsync(600); }
            string after = $"{w.CopiesIn(Mail.Sam, both)} / {w.CopiesIn(Mail.Reports, both)}";
            suite.Check(w.CopiesIn(Mail.Reports, both) == "Inbox:unread", "review: and Delete on a row of the filtered list never reaches the copy that colleagues use in the shared mailbox", $"copies before {before}, after Delete under the filter {after}");
            if (w.CopiesIn(Mail.Reports, both) != "Inbox:unread" && w.Desk.UndoTitle != null) { await w.Desk.UndoAsync(); await World.SettleAsync(500); }
            suite.Metric("review.copiesAfterUndo", $"{w.CopiesIn(Mail.Sam, both)} / {w.CopiesIn(Mail.Reports, both)}");
            await Clear();
        };

        // ---- A filter from the menu while from: still waits for its person ----
        await Attack("a filter chosen while from: waits", async () =>
        {
            await Latest(); var unread = main.Rows.Where(r => r.Header.Unread).Select(r => r.Key).ToHashSet(); int whole = main.Rows.Count;
            MenuItem Item(string name) => find.FilterMenu().OfType<MenuItem>().First(m => AutomationProperties.GetAutomationId(m) == name);
            World.Click(Item("Filter.From")); await World.UntilAsync(() => find.Text == "from:" && find.Open, "from: in the field, with people on offer"); await World.SettleAsync(200);
            World.Click(Item("Filter.Unread")); await World.SettleAsync(300); await Followed("the filter");
            var shown = Shown();
            suite.Check(unread.Count > 0 && unread.Count < whole && shown.SetEquals(unread), "review: Unread chosen from the menu while from: still waits for its person shows the unread mail of the list",
                $"the field holds '{find.Text}': {shown.Count} shown, {unread.Count} unread in the list, {unread.Count(k => !shown.Contains(k))} of them hidden. {main.ListSummary}");
        });

        // ---- Several selected, then a filter that hides some of them, then commands ----
        await Attack("a selection, then a filter", async () =>
        {
            foreach (bool stays in new[] { false, true })
            {
                await Latest(); var (stay, go, sender) = Split(); string how = stays ? "the email clicked first still matches" : "the email clicked first is hidden by the filter";
                await main.OpenAsync(stays ? stay[0] : go[0]); main.List.SelectMany(new object[] { go[0], stay[0], stay[1], go[1] }); await World.SettleAsync(250);
                bool several = main.Chosen.Count == 4 && main.Shows("4 messages selected");
                await Type("from:" + sender);
                var seen = Shown(); var open = Open(); var aim = main.Chosen.Select(r => r.Key).ToList();
                suite.Check(several && main.Rows.Count >= 2 && main.Rows.All(r => same.Equals(r.Header.From.Address, sender)) && aim.All(k => seen.Contains(k) || k == open),
                    $"review: four emails selected, then a filter that hides two ({how}): whatever a command would act on is on screen", $"four selected before: {several}; {main.Rows.Count} rows; aimed at {aim.Count}, on screen {aim.Count(k => seen.Contains(k) || k == open)}");
                suite.Check(!(main.Shows("messages selected") && main.List.SelectedItems.Count < 2), $"review: and the pane beside the list offers no commands for a selection that is gone ({how})", $"{main.List.SelectedItems.Count} selected in the list");
                string wrong = ""; int done = 0;
                foreach (var command in new[] { MailCommand.MarkUnread, MailCommand.MarkRead, MailCommand.ToggleFlag, MailCommand.Archive, MailCommand.Delete })
                {
                    var before = await State(); var screen = OnScreen(); var aimed = main.Chosen.Select(r => Mid(r.Header.InternetMessageId)).ToHashSet();
                    await Commands.RunAsync(main, command, main.Chosen);
                    var touched = Touched(before, await State()); done += touched.Count;
                    if (!touched.IsSubsetOf(screen) || !touched.IsSubsetOf(aimed)) wrong += $"{command} changed {touched.Count(t => !screen.Contains(t))} emails that were not on screen and {touched.Count(t => !aimed.Contains(t))} it was not aimed at. ";
                }
                suite.Check(wrong.Length == 0 && done > 0, $"review: Mark unread, Mark read, Flag, Archive and Delete under that filter change only mail that is on screen ({how})", $"{wrong}{done} changes in all");
                await Clear();
            }
        });

        // ---- Select all under a filter ----
        await Attack("Select all under a filter", async () =>
        {
            await Latest(); int whole = main.Rows.Count; await main.OpenAsync(main.Rows.First(r => !r.Header.Draft));
            await Type("has:attachment"); int matches = main.Rows.Count; main.List.SelectAll(); await World.SettleAsync(250);
            var aim = main.Chosen.Select(r => r.Key).ToHashSet();
            suite.Check(matches > 1 && matches < whole && aim.SetEquals(Shown()), "review: Select all under a filter selects the matches and nothing else", $"{aim.Count} aimed at, {matches} shown of {whole}");
            var before = await State(); var screen = OnScreen();
            await Commands.RunAsync(main, MailCommand.ToggleFlag, main.Chosen);
            var touched = Touched(before, await State());
            suite.Check(touched.Count > 1 && touched.Count <= matches && touched.IsSubsetOf(screen), "review: and Flag then changes those emails only", $"{touched.Count} changed, {touched.Count(t => !screen.Contains(t))} of them not on screen, {matches} shown");
            await w.Desk.UndoAsync(); await World.SettleAsync(400);
            await Type("has:attachment is:unread"); var left = Shown(); var open = Open();
            suite.Check(main.Chosen.All(r => left.Contains(r.Key) || r.Key == open) && main.List.SelectedItems.Cast<MessageItem>().All(i => left.Contains(i.Key)), "review: a filter made tighter after Select all leaves nothing selected that is no longer shown", $"{main.List.SelectedItems.Count} selected, {left.Count} shown");
            main.List.SelectAll(); await World.SettleAsync(200); int under = main.List.SelectedItems.Count; await Clear();
            suite.Check(main.List.SelectedItems.Count <= Math.Max(1, under) && main.Chosen.Count <= Math.Max(1, under), "review: clearing the filter never turns Select all of the matches into a larger selection", $"{under} selected under the filter, {main.List.SelectedItems.Count} after it was cleared, of {main.Rows.Count}");
        });

        // ---- Shift and click, where the row the range began at is hidden by now ----
        await Attack("Shift and click across a filter", async () =>
        {
            await Latest();
            var range = typeof(ListBox).GetMethod("MakeAnchorSelection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var anchor = typeof(ListBox).GetProperty("AnchorItem", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var (_, go, sender) = Split(); await main.OpenAsync(go[0]); await World.SettleAsync(150); var began = main.Rows.First(r => r.Key == go[0].Key); await World.UntilAsync(() => main.Host(began) != null, "the row to be drawn", 5); anchor?.SetValue(main.List, began);
            await Type("from:" + sender); var end = main.Rows[Math.Min(3, main.Rows.Count - 1)]; string? threw = range == null || anchor == null ? "this version of WPF selects a range in another way" : null;
            try { range?.Invoke(main.List, [main.Host(end), true]); } catch (Exception ex) { threw = (ex.InnerException ?? ex).Message; }
            await World.SettleAsync(250);
            var picked = main.List.SelectedItems.Cast<MessageItem>().Select(i => i.Key).ToHashSet(); var seen = Shown(); var open = Open();
            suite.Check(threw == null && picked.Count >= 1 && picked.IsSubsetOf(seen) && !picked.Contains(go[0].Key) && main.Chosen.All(r => seen.Contains(r.Key) || r.Key == open), "review: Shift and click after a filter hid the row the range began at selects only rows that are shown", $"{threw}; {picked.Count} selected, {picked.Count(k => !seen.Contains(k))} of them hidden");
        });

        // ---- A filter while Undo is still on offer ----
        await Attack("Undo under a filter", async () =>
        {
            await Latest(); var x = main.Rows.First(r => !r.Header.Draft && !r.Header.Outgoing && !r.Header.Unread && r.Header.AttachmentNames.Count == 0 && r.Key.Account == Mail.Sam && r.Header.Kind == ItemKind.Mail);
            await main.OpenAsync(x); var first = await State(); string id = Mid(x.Header.InternetMessageId);
            await Commands.RunAsync(main, MailCommand.Delete, main.Chosen); await World.UntilAsync(() => main.Rows.All(r => r.Key != x.Key), "the row to leave"); await World.SettleAsync(300);
            await Type("has:attachment"); var shown = Shown(); var open = Open(); bool offered = w.Desk.UndoTitle != null;
            await w.Desk.UndoAsync(); var after = await State(); var changed = Touched(first, after);
            suite.Check(offered && changed.Count == 0, "review: Undo of a Delete, pressed after a filter was typed, puts back that email and changes no other", $"still different from before the Delete: {string.Join(", ", changed.Take(4))}");
            suite.Check(Shown().SetEquals(shown) && Open() == open && find.Text == "has:attachment", "review: and neither the filtered list nor the open email moves because of it", $"{main.Rows.Count} rows, {shown.Count} before");
            await Clear();
            suite.Check(main.Rows.Any(r => Mid(r.Header.InternetMessageId) == id), "review: and the email is in the list again when the filter is cleared");
        });

        // ---- Typing, the filter menu and Esc with an unread email open ----
        await Attack("the open email", async () =>
        {
            await Send(new("", Mail.Dana), Mail.Sam, "Review open: quarterly note"); await Latest(); await Arrived("Review open");
            main.List.ScrollTo(0); var e = main.Row(h => h.Subject == "Review open: quarterly note", "the unread email"); await main.OpenAsync(e); await World.SettleAsync(300);
            bool Unread() => w.Service.Inspect(Mail.Sam).Any(i => i.Key == e.Key && i.Unread);
            bool Still() => main.Reader.Row?.Key == e.Key && main.Reader.Body.Shown == e.Key && main.Reader.IsVisible;
            bool fresh = Unread();
            await Browse.TypeAsync(find.Box, "has:attachment", () => 35); await Followed("has:attachment"); await World.SettleAsync(500);
            suite.Check(fresh && !Shown().Contains(e.Key) && Still() && Unread(), "review: typing a filter that hides the open email leaves it open, and unread though the selection is gone", $"unread before {fresh}, open {Still()}, unread after {Unread()}");
            MenuItem Item(string name) => find.FilterMenu().OfType<MenuItem>().First(m => AutomationProperties.GetAutomationId(m) == name);
            string steps = "";
            foreach (string name in new[] { "Filter.Flagged", "Filter.Files", "Filter.ToMe", "Filter.Flagged", "Filter.ToMe" }) { World.Click(Item(name)); await Followed(name); steps += $"{find.Text}: {(Still() && Unread() ? "kept" : "LOST")}; "; }
            suite.Check(!steps.Contains("LOST", StringComparison.Ordinal) && Still() && Unread(), "review: choosing and taking back filters in the menu leaves it open and unread as well", steps);
            if (find.Open) World.Key(find.Box, Key.Escape); World.Key(find.Box, Key.Escape); await Followed("the empty field");
            suite.Check(find.Text == "" && (main.List.SelectedItem as MessageItem)?.Key == e.Key && main.List.SelectedItems.Count == 1 && Still() && Unread(), "review: Esc gives the list back with that email selected, open and still unread", $"field '{find.Text}', {main.List.SelectedItems.Count} selected, unread {Unread()}");
        });

        // ---- Clearing restores a selection of several and the place the list was scrolled to ----
        await Attack("what clearing restores", async () =>
        {
            await Latest(); int whole = main.Rows.Count; int at = 22; var picks = new[] { main.Rows[at], main.Rows[at + 1], main.Rows[at + 3] };
            await main.OpenAsync(picks[0]); main.List.SelectMany(picks); main.List.ScrollTo(at * extent - 130); await World.SettleAsync(300);
            double offset = main.List.Offset; string summary = main.ListSummary; var keys = picks.Select(p => p.Key).ToHashSet();
            HashSet<MessageKey> Picked() => main.List.SelectedItems.Cast<MessageItem>().Select(i => i.Key).ToHashSet();
            await Type("from:" + Mail.Dana); main.List.ScrollTo(160); await World.SettleAsync(150);
            World.Key(main.Host(main.Rows[0]), Key.Escape); await Followed("the empty field");
            suite.Check(offset > 1000 && Picked().SetEquals(keys) && Math.Abs(main.List.Offset - offset) < 2 && main.Rows.Count == whole && main.ListSummary == summary && main.Shows("3 messages selected"),
                "review: Esc in a filtered list restores three selected emails and the scroll position to the pixel", $"selected {Picked().Count(keys.Contains)} of 3 and {Picked().Count} in all; list at {main.List.Offset}, was {offset}; {main.ListSummary}");
            await Type("from:" + Mail.Dana);
            World.Click(main.Filter.Part(2)); await World.UntilAsync(() => main.Place.Filter == BoxFilter.Sent, "Sent"); await World.SettleAsync(250); bool sent = main.Narrow == find.Applied && main.Rows.All(r => r.Header.Outgoing);
            World.Click(main.Filter.Part(0)); await World.UntilAsync(() => main.Place.Filter == BoxFilter.All, "All"); await World.SettleAsync(250); bool kept = find.Text.StartsWith("from:", StringComparison.Ordinal) && main.Narrow == find.Applied && main.Rows.Count > 0;
            await Clear();
            suite.Check(sent && kept && Picked().SetEquals(keys) && Math.Abs(main.List.Offset - offset) < 2 && main.Rows.Count == whole, "review: after All, Sent and All again under a search, clearing still restores the selection and the scroll position",
                $"search kept under Sent {sent} and back under All {kept}; selected {Picked().Count(keys.Contains)} of 3 and {Picked().Count} in all; list at {main.List.Offset}, was {offset}");
        });

        // ---- Leaving the list ends its search, also with suggestions open and letters still on their way ----
        await Attack("leaving a searched list", async () =>
        {
            // Latest mail leads to the Inbox, so its whole list is what was received.
            await Latest(); main.ShowLatest(); await World.UntilAsync(() => main.Place.Filter == BoxFilter.Inbox, "the Inbox"); await World.SettleAsync(300); int latest = main.Rows.Count;
            await main.SubjectAsync("route 03", Mail.Route); var route = main.Place.Scope; int whole = main.Rows.Count; var open = main.Reader.Row?.Key;
            await find.TypeAsync("page from:"); bool offered = await World.SoonAsync(() => find.Open);
            main.ShowLatest(); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest && main.ListTitle == "Latest mail", "Latest mail"); await World.SettleAsync(400);
            suite.Check(offered && !find.Open && find.Text == "" && main.Narrow == "" && !find.Marked && main.Rows.Count == latest && !main.ListSummary.Contains("match", StringComparison.Ordinal), "review: going to Latest mail with suggestions open closes them and shows Latest mail whole", $"suggestions open {find.Open}, field '{find.Text}', {main.Rows.Count} of {latest}. {main.ListSummary}");
            await main.TravelAsync(false); await World.SettleAsync(300);
            suite.Check(main.Place.Scope == route && main.Rows.Count == whole && find.Text == "" && main.Reader.Row?.Key == open, "review: Back then shows the subject whole, with the email that was open in it", $"{main.Place.Scope.Kind}, {main.Rows.Count} of {whole}, field '{find.Text}'");
            await Browse.TypeAsync(find.Box, "page", () => 12); main.ShowLatest();
            await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest && main.ListTitle == "Latest mail", "Latest mail"); await World.SettleAsync(700);
            suite.Check(find.Text == "" && main.Narrow == "" && main.Rows.Count == latest && !main.ListSummary.Contains("match", StringComparison.Ordinal), "review: letters typed a moment before the list changes don't search the next list", $"field '{find.Text}', searched for '{main.Narrow}', {main.Rows.Count} of {latest}. {main.ListSummary}");
        });

        // ---- People in the suggestions: the text put into the field must read back as that person ----
        await Attack("people in the suggestions", async () =>
        {
            const string bea = "bea@oakquill.example", otis = "otis@oakquill.example";
            // The three with unusual names write from addresses of their own. The review had lent them the addresses of Rolf Halden, Type Notes and
            // Mats Lindgren, who have mail in this list under those names: that made each of them one person with two names, which is Bea's case below,
            // where choosing the person must show all the mail of the address. Their own check asks for the mail under this one name.
            var comma = new MailAddress("Halden, Rolf (Print)", "print.desk@haldenprint.example"); var quoted = new MailAddress("Sky \"Lark\" Bookings", "bookings@skylark.example");
            var signs = new MailAddress("O'Neill & Sons: Type-Notes", "oneill@typenotes.example"); var arabic = new MailAddress("سلمى عبد الله", "salma.abdullah@solaria.example");
            await w.Service.WriteAsync(world => { foreach (var p in new[] { comma, signs, arabic }) Correspo.Controlled.Mailboxes.Create(world, new(p), p.Name); return 0; }, null, default);
            foreach (var person in new MailAddress[] { comma, quoted, signs, arabic, new("B. Lindqvist", bea), new("Bea Lindqvist", bea), new("Otis Grant", otis), new("Otis Grant-Pugh", "gareth.pugh@tarnwater.example") }) await Send(person, Mail.Sam, "Review people: " + person.Name);
            await Latest(); await Arrived("Review people", 8);
            var whole = main.Rows.Select(r => r.Row).ToList();
            async Task<(string Text, List<MessageItem> Rows, ListSearch.Offer? Offer)> Choose(string typed, string address, bool mouse = false)
            {
                // The person is offered once the index has answered, which takes longer on a busy PC. Nobody picks a name before it is there.
                await find.TypeAsync(typed); List<ListBoxItem> lines; int at;
                for (int turn = 0; ; turn++)
                {
                    lines = find.Open ? find.Suggestions.Items.Cast<ListBoxItem>().ToList() : []; at = lines.FindIndex(i => ((ListSearch.Offer)i.DataContext).Person?.Address == address);
                    if (at >= 0 || turn == 60) break; await World.SettleAsync(50);
                }
                if (at < 0) return ($"{typed} offers {string.Join(", ", lines.Select(i => ((ListSearch.Offer)i.DataContext).Title))}", [], null);
                if (mouse) { find.Suggestions.UpdateLayout(); lines[at].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent }); }
                else { for (int i = 0; i <= at; i++) World.Key(find.Box, Key.Down); World.Key(find.Box, Key.Enter); }
                await Followed("the chosen person"); return (find.Text, [.. main.Rows], (ListSearch.Offer)lines[at].DataContext);
            }
            static string Who(IEnumerable<MessageItem> rows) => string.Join("; ", rows.Select(r => r.Header.From.ToString()).Distinct().Take(4));
            foreach (var (person, typed, what, mouse) in new[] { (comma, "from:hal", "a name with a comma and brackets", false), (signs, "from:o'n", "a name with an apostrophe, an ampersand and a colon", true), (arabic, "from:سل", "an Arabic name of three words", false) })
            {
                var got = await Choose(typed, person.Address, mouse);
                suite.Check(got.Offer?.Title == person.Name && got.Rows.Count > 0 && got.Rows.All(r => r.Header.From == person) && got.Text.EndsWith(' ') && !find.Open, $"review: {what}, chosen from the suggestions by {(mouse ? "mouse" : "keyboard")}, reads back as that person's mail", $"{got.Text}: {got.Rows.Count} rows from {Who(got.Rows)}");
                await Clear();
            }
            { var got = await Choose("from:sky", quoted.Address); var want = whole.Where(r => r.Header.From.Address == quoted.Address).Select(r => r.Key).ToHashSet();
              suite.Check(got.Offer?.Title == quoted.Name && got.Text == $"from:{quoted.Address} " && want.Count > 0 && got.Rows.Select(r => r.Key).ToHashSet().SetEquals(want), "review: a name that holds quotation marks goes into the field as the address, and reads back as that person's mail", $"{got.Text}: {got.Rows.Count} rows, {want.Count} from that address");
              await Clear(); }
            { var got = await Choose("from:bea", bea); var want = whole.Where(r => r.Header.From.Address == bea).ToList(); var shown = got.Rows.Select(r => r.Key).ToHashSet();
              suite.Check(got.Offer != null && want.Count >= 2 && shown.SetEquals(want.Select(r => r.Key)), "review: someone who writes under two names from one address is one suggestion, and choosing it shows all their mail",
                  $"{got.Text}: {shown.Count} shown of {want.Count} from {bea}. Hidden: {string.Join("; ", want.Where(r => !shown.Contains(r.Key)).Select(r => $"{r.Header.From.Name}, {r.Header.Subject}").Take(3))}");
              await Clear(); }
            { var got = await Choose("from:otis", otis);
              suite.Check(got.Offer != null && got.Rows.Count > 0 && got.Rows.All(r => r.Header.From.Address == otis), "review: choosing a person doesn't bring in the mail of somebody else whose name begins with theirs", $"{got.Text}: {got.Rows.Count} rows from {Who(got.Rows)}");
              await Clear(); }
            await find.TypeAsync("from:"); List<ListSearch.Offer> offers = find.Open ? find.Suggestions.Items.Cast<ListBoxItem>().Select(i => (ListSearch.Offer)i.DataContext).ToList() : [];
            var counts = whole.Where(r => !r.Header.Draft).GroupBy(r => r.Header.From.Address, same).ToDictionary(g => g.Key, g => g.Count(), same);
            var theirs = offers.Select(o => counts.GetValueOrDefault(o.Person?.Address ?? "")).ToList();
            suite.Check(offers.Count == 8 && theirs.SequenceEqual(counts.Values.OrderByDescending(c => c).Take(8)), "review: from: offers the eight people who wrote most in this list, the most frequent first", string.Join(", ", offers.Zip(theirs, (o, c) => $"{o.Title} {c}")));
            if (find.Open) World.Key(find.Box, Key.Escape);
        });

        // ---- Truth: what the list shows against an independent count of the list itself ----
        await Attack("truth", async () =>
        {
            async Task Truth(string where, string what, string query, Func<MessageHeader, bool> match)
            {
                var whole = main.Rows.Select(r => r.Row).ToList(); await Type(query);
                var shown = Shown(); var want = whole.Where(r => match(r.Header)).Select(r => r.Key).ToHashSet();
                var missing = whole.Where(r => want.Contains(r.Key) && !shown.Contains(r.Key)).Select(r => r.Header.Subject).Take(3); var extra = main.Rows.Where(r => !want.Contains(r.Key)).Select(r => $"{r.Header.Subject} [{r.Key.Account}]").Take(3);
                suite.Check(want.Count > 0 && want.Count < whole.Count && shown.SetEquals(want), $"review: {where}: {what} shows exactly what an independent count of that list finds", $"{query}: {shown.Count} shown, {want.Count} counted of {whole.Count}. Missing: {string.Join("; ", missing)}. Too many: {string.Join("; ", extra)}");
                await Clear();
            }
            await Latest();
            foreach (var r in main.Rows.Where(r => !r.Header.Draft && r.Header.Flag.State == FlagState.None && r.Key.Account == Mail.Sam).Skip(4).Take(2).ToList()) await w.Desk.SetFlagAsync([r.Row], new(FlagState.Flagged));
            await World.SettleAsync(500);
            suite.Metric("review.kindsInLatest", string.Join(", ", main.Rows.GroupBy(r => r.Header.Kind).Select(g => $"{g.Key} {g.Count()}")));
            var middle = main.Rows[main.Rows.Count / 2].Header.Received.ToLocalTime().Date; string day = $"{middle.Day}/{middle.Month}/{middle.Year}";
            bool From(MessageHeader h, string a) => same.Equals(h.From.Address, a) || h.Sender is { } s && same.Equals(s.Address, a);
            await Truth("Latest mail", "unread", "is:unread", h => h.Unread);
            await Truth("Latest mail", "flagged", "is:flagged", h => h.Flag.State == FlagState.Flagged);
            await Truth("Latest mail", "with attachments", "has:attachment", h => h.AttachmentNames.Count > 0);
            await Truth("Latest mail", "from one person", "from:" + Mail.Dana, h => From(h, Mail.Dana));
            await Truth("Latest mail", "to me", "to:" + Mail.Sam, h => h.To.Any(p => same.Equals(p.Address, Mail.Sam)));
            await Truth("Latest mail", "before a day", "before:" + day, h => h.Received.ToLocalTime().Date < middle);
            await Truth("Latest mail", "after a day", "after:" + day, h => h.Received.ToLocalTime().Date > middle);
            await Truth("Latest mail", "not unread", "-is:unread", h => !h.Unread);
            await Truth("Latest mail", "unread or flagged", "is:unread OR is:flagged", h => h.Unread || h.Flag.State == FlagState.Flagged);
            await Truth("Latest mail", "read, with attachments, in capitals", "HAS:ATTACHMENT -IS:UNREAD", h => h.AttachmentNames.Count > 0 && !h.Unread);
            await main.SubjectAsync("route 03", Mail.Route); await World.SettleAsync(200);
            await Truth("a subject", "with attachments", "has:attachment", h => h.AttachmentNames.Count > 0);
            await Truth("a subject", "from one person", "from:" + Mail.Dana, h => From(h, Mail.Dana));
            await Truth("a subject", "mail I sent, not unread", "-is:unread from:" + Mail.Sam, h => !h.Unread && From(h, Mail.Sam));
        });

        // ---- Mail that arrives while a search is on ----
        await Attack("mail arriving during a search", async () =>
        {
            await Latest(); await main.OpenAsync(main.Rows.First(r => !r.Header.Draft && r.Header.To.Any(p => p.Address == Mail.Sam)));
            await Type("to:" + Mail.Sam); int rows = main.Rows.Count; main.List.ScrollTo(5 * extent + 20); await World.SettleAsync(200);
            double offset = main.List.Offset; var top = main.Rows[5]; var open = Open(); var chosen = (main.List.SelectedItem as MessageItem)?.Key;
            await Send(new("", Mail.Dana), Mail.Reports, "Review arrival for the team"); await box.SyncAsync(CancellationToken.None); await World.SettleAsync(1200);
            suite.Check(rows > 12 && offset > 300 && main.Rows.Count == rows && main.Rows.All(r => r.Header.Subject != "Review arrival for the team") && Math.Abs(main.List.Offset - offset) < 1, "review: mail that arrives during a search and doesn't match stays out, and the list doesn't move", $"{main.Rows.Count} rows, {rows} before; list at {main.List.Offset}, was {offset}");
            await Send(new("", Mail.Dana), Mail.Sam, "Review arrival for me"); await Arrived("Review arrival for me");
            int now = main.Rows.IndexOf(top);
            suite.Check(main.Rows.Count == rows + 1 && now == 6 && Math.Abs(main.List.Offset - (offset + extent)) < 1, "review: mail that matches appears, and the rows on screen stay exactly where they were", $"{main.Rows.Count} rows, {rows} before; the row at the top is now row {now}; list at {main.List.Offset}, was {offset}");
            suite.Check(Open() == open && (main.List.SelectedItem as MessageItem)?.Key == chosen && find.Text == "to:" + Mail.Sam, "review: and neither arrival changes the open email, the selection or the field");
            await Clear(); await Type("quillfeather"); bool none = main.Rows.Count == 0;
            await Send(new("", Mail.Dana), Mail.Sam, "Review arrival in words", "<p>Here is the quillfeather sample you asked for.</p>"); await box.SyncAsync(CancellationToken.None);
            try { await World.UntilAsync(() => main.Rows.Count == 1, "the email found by its text", 20); } catch (TimeoutException) { }
            suite.Check(none && main.Rows.Count == 1 && main.Rows[0].Header.Subject == "Review arrival in words", "review: mail that matches by a word in its text appears as soon as that text has been read", $"{main.Rows.Count} rows. {main.ListSummary}");
        });

        // ---- An earlier answer must not replace a later one ----
        await Attack("answers out of order", async () =>
        {
            await Latest(); int whole = main.Rows.Count;
            find.Box.Text = "the"; var one = main.NarrowAsync(); find.Box.Text = "zzyzx quillon"; var two = main.NarrowAsync(); await Task.WhenAll(one, two); await World.SettleAsync(400);
            bool last = main.Rows.Count == 0 && main.Narrow == "zzyzx quillon" && main.ListSummary.StartsWith("No matches", StringComparison.Ordinal);
            find.Box.Text = "the"; one = main.NarrowAsync(); find.Clear(); await one; await Followed("the empty field");
            bool cleared = main.Rows.Count == whole && main.Narrow == "" && !main.ListSummary.Contains("match", StringComparison.Ordinal);
            string text = "has:attachment"; for (int i = 1; i <= text.Length; i++) { find.Box.Text = text[..i]; if (i % 3 == 0) _ = main.NarrowAsync(); await Task.Delay(4); }
            await Followed(text); int with = main.Rows.Count; bool burst = with > 0 && with < whole && main.Rows.All(r => r.Header.AttachmentNames.Count > 0);
            suite.Check(last && cleared && burst, "review: of searches asked for in quick succession only the last one is shown, and a clearing in between wins", $"last search shown {last}, cleared {cleared}, burst {burst} with {with} rows of {whole}");
        });

        // ---- What the field can't make sense of ----
        await Attack("input the search can't use", async () =>
        {
            await Latest(); int whole = main.Rows.Count; string claims = "";
            foreach (string sign in new[] { ":", "*", "(", "\"", "-", "OR" }) { await Type(sign); if (main.Rows.Count == whole && main.ListSummary.Contains("match", StringComparison.Ordinal)) claims += $"'{sign}' gives \"{main.ListSummary}\"; "; }
            await Clear();
            suite.Check(claims.Length == 0, "review: a field that holds only a sign, such as a lone colon or a star, doesn't call the whole list its matches", claims);
            await Type("before:31/2/2026"); string said = main.ListSummary; bool dot = find.Marked; await Clear();
            suite.Check(said.Contains("before:", StringComparison.OrdinalIgnoreCase), "review: before: with a day that doesn't exist says in the list that the date wasn't understood", $"\"{said}\", with the filter button marked as in use: {dot}");
            string? stuck = null;
            foreach (string text in new[] { "\"", "from:\"", "from:(", "NEAR(a b)", "a NEAR/3 b", "-(", "((((", "))))", "a OR", "OR OR OR", "subject:* *", "from:- to:-", "is:unread OR", "\u202Eevil", "نا OR \"", new string('x', 3000), string.Concat(Enumerable.Repeat("from:a OR ", 300)), "before:1/1/0001", "after:31/12/9999", "category:\"", "has:attachment has:attachment has:attachment" })
            {
                try { await Type(text); } catch (TimeoutException) { stuck ??= text.Length > 30 ? text[..30] + "…" : text; }
            }
            await Clear();
            suite.Check(stuck == null && World.Unhandled.Count == errors && main.Rows.Count == whole, "review: quotes, brackets, NEAR, OR, very long input and impossible dates typed into the field raise no error and never leave the list stuck", $"stuck at: {stuck}; errors {World.Unhandled.Count - errors}; {main.Rows.Count} of {whole} after clearing");
        });

        // ---- Unread: as a filter, and as a list that is searched ----
        await Attack("unread mail that is read under a filter", async () =>
        {
            foreach (string name in new[] { "Review unread one", "Review unread two", "Review unread three", "Quartz memo one", "Quartz memo two" }) await Send(new("", Mail.Dana), Mail.Sam, name);
            await Latest(); await Arrived("Quartz memo", 2);
            World.Click(find.FilterMenu().OfType<MenuItem>().First(m => AutomationProperties.GetAutomationId(m) == "Filter.Unread")); await Followed("is:unread");
            // Read from the top down, as a person does: the newer one first, then the one below it.
            var one = main.Row(h => h.Subject == "Review unread three", "the upper unread email"); var two = main.Row(h => h.Subject == "Review unread two", "the unread email below it"); int place = main.Rows.IndexOf(two);
            await main.OpenAsync(one); await World.SettleAsync(300); await main.OpenAsync(two);
            await World.UntilAsync(() => !w.Service.Inspect(Mail.Sam).Any(i => i.Key == one.Key && i.Unread), "the first email to count as read", 8); await World.SettleAsync(1200);
            suite.Check(main.Rows.Any(r => r.Key == one.Key) && main.Rows.IndexOf(two) == place, "review: under the Unread filter an email that has just been read keeps its row until the filter is left, as it does in the Unread list",
                $"the email read a moment ago is {(main.Rows.Any(r => r.Key == one.Key) ? "still shown" : "gone from the list")}; the email now open moved from row {place + 1} to row {main.Rows.IndexOf(two) + 1} under the pointer");
            await Clear();
            await main.NavigateAsync(new Place(new ListScope(ScopeKind.Unread))); await World.SettleAsync(300);
            var first = main.Row(h => h.Subject == "Quartz memo one", "memo one"); var second = main.Row(h => h.Subject == "Quartz memo two", "memo two");
            await main.OpenAsync(first); await World.SettleAsync(300); await main.OpenAsync(second);
            await World.UntilAsync(() => !w.Service.Inspect(Mail.Sam).Any(i => i.Key == first.Key && i.Unread), "the memo to count as read", 8); await World.SettleAsync(1200);
            bool stays = main.Rows.Any(r => r.Key == first.Key);
            await Type("quartz memo one");
            suite.Check(stays && main.Rows.Any(r => r.Key == first.Key), "review: in the Unread list an email that is still shown after being read is found when its own subject is typed into the field", $"shown before the search: {stays}; after typing its subject: {main.Rows.Count} rows. {main.ListSummary}");
            await Clear();
        });

        // ---- Known from the builders: the three choices in a narrow window and at large text, and rows kept ready beyond the edge ----
        await Attack("a narrow window", async () =>
        {
            await Latest(); main.List.ScrollTo(0); await World.SettleAsync(200);
            string Choices()
            {
                main.UpdateLayout(); var bar = main.Filter; double edge = main.Panes.ColumnDefinitions.Take(3).Sum(c => c.ActualWidth), right = ListKit.Box(bar, main.Panes).Right, room = edge - Metric.PaneWide;
                var cut = new List<string>();
                for (int i = 0; i < 3; i++)
                {
                    var part = bar.Part(i); var label = World.All<TextBlock>(part).FirstOrDefault(); if (label == null) continue;
                    label.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); double needs = label.DesiredSize.Width; label.InvalidateMeasure();
                    var at = ListKit.Box(part, main.Panes); if (needs > part.ActualWidth + .5 || at.Right > edge + .5) cut.Add($"{label.Text} needs {needs:0.#} and has {part.ActualWidth:0.#}, ending at {at.Right:0.#}");
                }
                main.UpdateLayout();
                return right > room + .5 || cut.Count > 0 ? $"the control ends at {right:0.#}, the list pane at {edge:0.#} with {Metric.PaneWide} to keep free, so {Math.Max(0, right - room):0.#} too far; {string.Join("; ", cut)}" : "";
            }
            main.Width = 960; main.Height = 640; await World.SettleAsync(400); string narrow = Choices();
            suite.Check(narrow.Length == 0, "review: at 960 px wide All, Inbox and Sent end inside the list pane with every word whole", narrow);
            main.Width = 720; main.Height = 460; await World.SettleAsync(400); string least = Choices();
            suite.Check(least.Length == 0, "review: in the smallest window, 720 px wide, they still do", least);
            main.Width = 1440; main.Height = 900; await World.SettleAsync(300);

            // Rows the list keeps ready beyond its edge. Inside a subject a row divides the message's words over two lines by the width it has, so a row laid out for the wide window is the one that could show wrong.
            await main.SubjectAsync("route 03", Mail.Route); main.List.ScrollTo(0); await World.SettleAsync(300);
            main.Width = 960; main.Height = 640; await World.SettleAsync(400);
            double view = main.List.Scroll!.ViewportWidth;
            var ready = World.All<MessageRowView>(main.List).Where(v => v.DataContext is MessageItem && v.ActualWidth > view + .5).ToList();
            suite.Metric("review.rowsKeptReadyTooWideAfterNarrowing", $"{ready.Count} of {World.All<MessageRowView>(main.List).Count()} rows, {string.Join(", ", ready.Take(4).Select(v => $"{v.ActualWidth:0.#}"))} wide in a list {view:0.#} wide; on screen among them: {ready.Count(v => v.IsVisible && ListKit.Box(v, main.List) is var at && at.Bottom > 0 && at.Top < main.List.ActualHeight)}");
            // The second line of a row holds the first part of the words and must show all of it: the third line goes on where the second was meant to end.
            static bool Second(TextBlock t) => t.Parent is DockPanel line && Grid.GetRow(line) == 1;
            // Every row as it comes into view, one row at a time: what is wider than the list, what lies beyond its row, and which first line of words is cut.
            async Task<(HashSet<string> Wide, Dictionary<string, string> Cut)> Scan()
            {
                var wide = new HashSet<string>(); var cut = new Dictionary<string, string>();
                for (int step = 0; step <= 40; step++)
                {
                    main.List.Scroll!.ScrollToVerticalOffset(step * extent); main.List.UpdateLayout(); await World.SettleAsync(30);
                    foreach (var v in World.All<MessageRowView>(main.List).Where(v => v.IsVisible && v.DataContext is MessageItem && ListKit.Box(v, main.List) is var at && at.Bottom > 0 && at.Top < main.List.ActualHeight))
                    {
                        if (v.ActualWidth > view + .5) wide.Add($"a row {v.ActualWidth:0.#} wide in a list {view:0.#} wide");
                        if (World.All<TextBlock>(v).FirstOrDefault(t => t.IsVisible && t.Text.Length > 0 && ListKit.Box(t, v).Right > v.ActualWidth + .5) is { } beyond) wide.Add($"'{beyond.Text}' ends at {ListKit.Box(beyond, v).Right:0.#} in a row {v.ActualWidth:0.#} wide");
                        if (World.All<TextBlock>(v).FirstOrDefault(t => t.IsVisible && Second(t)) is { } line)
                        {
                            double has = line.ActualWidth; line.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); double needs = line.DesiredSize.Width; line.InvalidateMeasure(); main.List.UpdateLayout();
                            if (needs > has + 1) cut[line.Text] = $"'{line.Text}' ({line.Text.Length} letters at size {line.FontSize:0.#}) needs {needs:0.#} and has {has:0.#}";
                        }
                    }
                }
                main.List.ScrollTo(0); await World.SettleAsync(200); return (wide, cut);
            }
            var narrowed = await Scan();
            // The same list, laid out narrow from the start.
            await Latest(); await main.SubjectAsync("route 03", Mail.Route); main.List.ScrollTo(0); await World.SettleAsync(300);
            var fresh = await Scan();
            suite.Check(narrowed.Wide.Count == 0 && narrowed.Cut.Keys.All(fresh.Cut.ContainsKey), "review: after the window is made narrower, rows that come into view one at a time are laid out as rows that were narrow from the start",
                $"{string.Join("; ", narrowed.Wide.Take(3))} Cut only after narrowing: {string.Join("; ", narrowed.Cut.Where(c => !fresh.Cut.ContainsKey(c.Key)).Select(c => c.Value).Take(3))}");
            suite.Check(fresh.Wide.Count == 0 && fresh.Cut.Count == 0, "review: inside a subject at 960 px wide, the first line of a message's words is never cut short while the next line goes on after it",
                $"{fresh.Cut.Count} rows of the subject lose the end of that line: {string.Join("; ", fresh.Cut.Values.Take(3))}. {string.Join("; ", fresh.Wide.Take(2))}");
            main.List.ScrollTo(0); main.Width = 1440; main.Height = 900; await World.SettleAsync(300); await Latest();
            FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(400);
            try
            {
                string large = Choices(); suite.Check(large.Length == 0, "review: at 150% text size All, Inbox and Sent end inside the list pane with every word whole", large);
                main.Width = 960; main.Height = 640; await World.SettleAsync(400); string both = Choices();
                suite.Check(both.Length == 0, "review: and at 150% text size in a window 960 px wide", both);
            }
            finally { FrameWindow.ForcedTextScale = null; main.Rescale(); main.Width = 1440; main.Height = 900; }
            await World.SettleAsync(300);
        });
        // ---- Added with the fixes: what they changed beyond the review's own cases ----
        await Attack("after the fixes", async () =>
        {
            await Latest(); int whole = main.Rows.Count;
            await Type("from: "); string waiting = main.ListSummary; int shown = main.Rows.Count;
            suite.Check(shown == whole && !waiting.Contains("match", StringComparison.Ordinal), "after the fixes: from: with a space behind it and no name yet leaves the list whole and doesn't call it matches", $"{shown} of {whole}: {waiting}");
            await Type("from: dana"); var spaced = Shown(); bool marked = find.Marked; await Type("from:dana");
            suite.Check(spaced.Count > 0 && spaced.Count < whole && spaced.SetEquals(Shown()) && marked, "after the fixes: from: dana, with a space, finds what from:dana finds, and the filter button shows that a filter is in use", $"{spaced.Count} and {main.Rows.Count} of {whole}; marked: {marked}");
            await Type("is:unr"); string half = main.ListSummary; await Type("is:urgent"); string wrong = main.ListSummary; await Clear();
            suite.Check(!half.Contains("understood", StringComparison.Ordinal) && wrong.Contains("is:urgent wasn't understood", StringComparison.Ordinal), "after the fixes: a value that is still being typed isn't called a mistake, and one that can't become right is", $"is:unr gives \"{half}\"; is:urgent gives \"{wrong}\"");

            // The review left one command untried under a filter: moving to a folder. It must reach the row's own copy and nothing else.
            const string moved = "After the fixes: one email for two mailboxes, to be filed";
            await Send(new("", Mail.Dana), $"{Mail.Reports},{Mail.Sam}", moved); await Latest(); await Arrived(moved);
            await Type("is:unread"); var row = main.Row(h => h.Subject == moved, moved); var before = await State();
            await w.Desk.MoveAsync([row.Row], FolderKind.Archive, "Archived"); await World.SettleAsync(600); var touched = Touched(before, await State());
            suite.Check(row.Key.Account == Mail.Sam && w.CopiesIn(Mail.Sam, moved) == "Archive:unread" && w.CopiesIn(Mail.Reports, moved) == "Inbox:unread" && touched.Count == 1,
                "after the fixes: moving a row of a filtered list to a folder moves my own copy, and neither the shared mailbox's copy nor any other email", $"mine {w.CopiesIn(Mail.Sam, moved)}, the shared mailbox's {w.CopiesIn(Mail.Reports, moved)}; emails touched: {touched.Count}");
            await Clear();
        });
        await Attack("a copy in a shared mailbox", sharedCopy);
        suite.Equal(errors, World.Unhandled.Count, "review: no unhandled errors during the review");
    }
}

/// <summary>One row of the message list: who it is from at a glance, what can be done to it under the pointer, and nothing that changes size.</summary>
sealed class MessageRowChecks : IChecks
{
    public string Area => "Message rows";
    public int Minimum => 72;
    public int Order => 20;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rows", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; }); var main = w.Main; await w.IndexedAsync();
        string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        MessageItem Now(MessageKey key) => main.Rows.First(r => r.Key == key);
        async Task Run(Func<Task> act) { await act(); await World.SettleAsync(250); }
        static string Tip(FrameworkElement e) => e.ToolTip as string ?? "";

        await main.SubjectAsync("route 03", Mail.Route); main.List.ScrollTo(0); await World.SettleAsync(150);

        // ---- The circle ----
        var dana = main.Row(h => !h.Outgoing && h.From.Address == Mail.Dana, "Dana"); var toDana = main.Row(h => h.Outgoing && !h.Draft && h.To.Count > 0 && h.To[0].Address == Mail.Dana, "my mail to Dana"); var tom = main.Row(h => !h.Outgoing && h.From.Address == Mail.Tom, "Tom");
        var face = main.View(dana); string hers = face.Initials; var tint = ((Border)face.Face).Background; var size = (face.Face.ActualWidth, face.Face.ActualHeight, ((Border)face.Face).CornerRadius.TopLeft);
        suite.Equal((36d, 36d, 18d), size, "a row begins with a circle of 36 px");
        suite.Check(hers == "DW" && Tip(face.Face).Contains(Mail.Dana, StringComparison.Ordinal), "the circle holds the sender's initials and names them on request", $"{hers} {Tip(face.Face)}");
        var mine = main.View(toDana);
        suite.Check(mine.Initials == "DW" && ReferenceEquals(((Border)mine.Face).Background, tint), "mail I sent shows its first recipient, in that person's own tint", mine.Initials);
        suite.Check(!ReferenceEquals(Faces.Tint(Mail.Dana), Faces.Tint(Mail.Tom)) && ReferenceEquals(Faces.Tint(Mail.Dana), Faces.Tint(Mail.Dana.ToUpperInvariant())), "a tint belongs to an address, however it is written");
        suite.Check(main.View(tom).Initials == "TE", "another sender has their own initials", main.View(tom).Initials);

        // ---- Three lines, and the line between rows ----
        var third = main.Rows[3]; var plain = main.View(third); double start = plain.TextStart;
        // The time is smaller than the name beside it and sits a pixel lower, on the same line.
        var tops = World.All<TextBlock>(plain).Where(t => t.IsVisible && t.Text.Length > 3).Select(t => Math.Round((ListKit.Box(t, plain).Y + ListKit.Box(t, plain).Bottom) / 24)).Distinct().Order().ToList();
        suite.Check(plain.ActualHeight == 92 && tops.Count == 3, "a row is 92 px high and has three lines of text", $"{plain.ActualHeight}: {string.Join(", ", tops)}");
        suite.Check(start == 63 && plain.LineStart == start && ListKit.Box(plain.Face, plain).Right < start, "the line between two rows starts where the text starts, to the right of the circle", $"text {start}, line {plain.LineStart}");
        main.List.SelectedItem = main.Rows[0]; await World.SettleAsync(200);
        // Where a day begins, the thin line with its name stands over the row, and a second one would be too many. Which rows those are depends on the hour.
        bool Lined(int i) => main.View(main.Rows[i]).Seen.Line == (main.Rows[i].Head == null);
        suite.Check(!main.View(main.Rows[0]).Seen.Line && !main.View(main.Rows[1]).Seen.Line && Lined(2) && Lined(3), "the first row and the row under the selected one have no line above them, the others have");
        main.List.SelectedItem = third; await World.SettleAsync(200);
        suite.Check(!main.View(third).Seen.Line && !main.View(main.Rows[4]).Seen.Line && Lined(1) && Lined(2), "the lines follow the selection", string.Join(", ", main.Rows.Take(6).Select(r => $"{r.Head?.Text ?? "-"} {main.View(r).Seen.Line}")));
        await World.ShotAsync(main, Shot("rows-subject-light"));

        // ---- Under the pointer: two actions above the time, and nothing moves ----
        { var red = main.Rows.First(r => r.Header.Flag.State == FlagState.Flagged); var under = main.Rows[main.Rows.IndexOf(red) + 1];
          suite.Check(main.View(red).Seen.Tint && !main.View(red).Seen.Line && !main.View(under).Seen.Line && !ReferenceEquals(red, third) && !ReferenceEquals(under, third), "a flagged row is set apart by its tint, with no line along its edges"); }
        var fifth = main.Rows.Skip(6).First(r => !r.Header.Draft && !r.Header.Unread && r.Header.Flag.State == FlagState.None); var over = main.View(fifth); var below = main.Rows[main.Rows.IndexOf(fifth) + 1];
        string texts = ListKit.Texts(over); double high = main.Host(fifth).ActualHeight; bool timed = over.Seen.Time, lined = over.Seen.Line && main.View(below).Seen.Line;
        main.Hover(fifth, true); await World.SettleAsync(120);
        Button Flag() => ListKit.Action(over, "Row.Flag")!; Button Delete() => ListKit.Action(over, "Row.Delete")!;
        suite.Check(timed && over.Seen.Time && Flag() != null && Delete() != null && World.All<Button>(over).Count(b => b.IsVisible && b != over.Switch) == 2, "under the pointer Flag and Delete appear and the date stays; reading and unreading is the bar's, not a third button's");
        suite.Check(new[] { Flag()!, Delete()! }.All(b => b.ActualWidth >= 32 && b.ActualHeight >= 32), "each of them is a target of 32 px", $"{Flag()!.ActualWidth} × {Flag()!.ActualHeight}");
        suite.Equal("Flag, Delete", $"{Tip(Flag()!)}, {Tip(Delete()!)}", "each says what it does");
        suite.Check(over.ActualHeight == 92 && main.Host(fifth).ActualHeight == high && ListKit.Starts(over) == ListKit.Starts(texts), "the row keeps its height, and no text in it moves", $"{texts} then {ListKit.Texts(over)}");
        { var edge = ListKit.Box(over, main.List); var last = ListKit.Box(Delete()!, main.List); var first = ListKit.Box(Flag()!, main.List); suite.Check(last.Right <= edge.Right + .5 && first.Left > edge.Left + start && first.Top >= edge.Top && last.Bottom <= edge.Bottom, "the actions lie inside the row, at its right end", $"{first} {last} in {edge}");
          var date = ListKit.Box(over.Moment, over); var bin = ListKit.Box(World.All<TextBlock>(Delete()!).First(), over);
          suite.Check(Math.Abs((date.Top + date.Bottom) / 2 - 46) <= 1.5 && Math.Abs(date.Right - bin.Right) <= 1.5 && bin.Bottom < date.Top, "the date stands halfway up the row, and the bin's right edge is right above its right edge", $"date {date}, bin {bin} in 92"); }
        suite.Check(lined && !over.Seen.Line && !main.View(below).Seen.Line, "the row under the pointer has no line above or below it");
        await World.ShotAsync(main, Shot("rows-hover-light"));
        main.Hover(fifth, false); await World.SettleAsync(120);
        suite.Check(over.Seen.Time && over.Seen.Line && main.View(below).Seen.Line && ListKit.Action(over, "Row.Flag") == null && ListKit.Texts(over) == texts, "when the pointer leaves, the name has its whole line again and the lines are back");

        // ---- The unread bar is a switch ----
        var fresh = main.Rows.First(r => r.Header.Unread && !r.Header.Draft); var bold = main.View(fresh);
        { var at = ListKit.Box(bold.Switch, main.List); var edge = ListKit.Box(main.Host(fresh), main.List); var bar = ListKit.Box(bold.Bar, main.List);
          suite.Check(at.Width == 16 && at.Height == 92 && at.Left <= edge.Left + ((Thickness)Application.Current.Resources["RowInset"]).Left + 1, "the switch is 16 px wide, as high as the row, and begins at the row's very edge", $"{at} in {edge}");
          suite.Check(bold.News && bold.NameColour == "Accent" && World.All<TextBlock>(bold).Where(x => x.IsVisible && x.Text.Length > 1).First().FontWeight == FontWeights.SemiBold && main.View(fifth) is { News: false, NameColour: "Ink" } calm && World.All<TextBlock>(calm).Where(x => x.IsVisible && x.Text.Length > 2).First().FontWeight == FontWeights.SemiBold, "names are strong whether read or not, and the colour says which: an unread email has its name in the accent and a dot beside its time", $"{bold.NameColour} {bold.News}, {main.View(fifth).NameColour} {main.View(fifth).News}");
          suite.Check(bold.Seen.Bar == 1 && bar.Width is > 2.5 and < 3.5 && bar.Height >= 40 && bar.Left >= at.Left && bar.Right <= at.Right, "an unread email shows its bar inside the switch", $"{bar}, opacity {bold.Seen.Bar}"); }
        suite.Check(Tip(bold.Switch) == "Mark as read" && bold.Switch.Cursor == Cursors.Hand, "the switch says what a click does", Tip(bold.Switch));
        var quiet = main.View(fifth); double none = quiet.Seen.Bar; ListKit.Point(quiet.Switch, true); double hint = quiet.Seen.Bar;
        suite.Check(none == 0 && hint is > .2 and < .6 && Tip(quiet.Switch) == "Mark as unread", "over a read email the pointer shows a faint bar where a click would put one", $"{none} then {hint}");
        main.Hover(fifth, true); await World.ShotAsync(main, Shot("rows-unread-hint-light")); main.Hover(fifth, false);
        ListKit.Point(quiet.Switch, false); suite.Check(quiet.Seen.Bar == 0, "and takes it away again");
        World.Click(quiet.Switch); await World.UntilAsync(() => Now(fifth.Key).Header.Unread, "the click to mark unread", 5); await World.SettleAsync(150);
        suite.Check(main.View(Now(fifth.Key)).Seen.Bar == 1 && w.Service.Inspect(Mail.Sam).First(i => i.Key == fifth.Key).Unread, "a click on the bar's place marks a read email unread");
        World.Click(main.View(Now(fifth.Key)).Switch); await World.UntilAsync(() => !Now(fifth.Key).Header.Unread, "the click to mark read", 5); await World.SettleAsync(150);
        suite.Check(main.View(Now(fifth.Key)).Seen.Bar == 0 && !w.Service.Inspect(Mail.Sam).First(i => i.Key == fifth.Key).Unread, "and a click on the bar marks it read again");
        suite.Check(main.Place.Scope.Kind == ScopeKind.Subject && main.Reader.Row?.Key == third.Key, "the switch doesn't open the email it belongs to", main.Reader.Row?.Header.Subject);

        // ---- Flags ----
        main.Hover(fifth, true); await World.SettleAsync(80); World.Click(Flag()); await World.UntilAsync(() => Now(fifth.Key).Header.Flag.State == FlagState.Flagged, "the flag", 5); await World.SettleAsync(150);
        suite.Check(over.Seen.Tint && over.Yellow == Palette.Of("FlagOver") && Tip(Flag()) == "Remove flag" && Flag().Content is FlagSign { Shape: FlagShape.Filled }, "the row's flag action flags the email and then offers to remove the flag", Tip(Flag()));
        main.Hover(fifth, false); await World.SettleAsync(120);
        suite.Check(over.Seen.Tint && ListKit.Shows(over, Icons.FlagFilled) && Now(fifth.Key).Spoken.Contains("Flagged", StringComparison.Ordinal), "a flagged row has a tint and a filled flag");
        suite.Check(over.ActualHeight == 92 && ListKit.Texts(over).StartsWith(texts.Split(" | ")[0], StringComparison.Ordinal), "and is exactly as high as before, with its name where it was");
        await Run(() => w.Desk.SetFlagAsync([Now(fifth.Key).Row], new(FlagState.Flagged, new DateTimeOffset(w.Desk.Work.Now.LocalDateTime.Date.AddDays(1).AddMinutes(1)))));
        suite.Check(ListKit.Shows(over, "Tomorrow") && Tip(World.All<FlagSign>(over).First()).StartsWith("Follow up by ", StringComparison.Ordinal), "the day a follow-up is due stands beside the flag");
        main.List.SelectedItem = Now(fifth.Key); await World.SettleAsync(250);
        // "change the shade of yellow to more/less grey … but still yellow"
        suite.Check(over.Seen.Tint && over.Yellow == Palette.Of("FlagOpen") && ListKit.Shows(over, Icons.FlagFilled), "a flagged email that is chosen is still yellow, in a shade of its own");
        foreach (var look in new[] { "Light", "Dark" })
        {
            w.Desk.Pref.Theme = look; w.Desk.Restyle(); await World.SettleAsync(300); var shades = new[] { "FlagTint", "FlagOver", "FlagOpen" }.Select(Palette.Of).ToArray(); static double Warm(Color c) => Math.Min(c.R, c.G) - c.B;
            suite.Check(shades.All(c => Warm(c) >= 12) && shades.Distinct().Count() == 3, $"{look}: at rest, under the pointer and chosen it is yellow, and each can be told from the others", string.Join(" ", shades));
            // The accent keeps its strength there, as it does on a grey row that is chosen: the owner wants it unbleached (26 December 2026).
            double Least(Color c, params string[] inks) => inks.Min(t => Palette.Ratio(Palette.Of(t), c));
            suite.Check(shades.All(c => Least(c, "Ink", "Sub", "Problem") >= 4.5) && Least(shades[0], "Accent") >= 4.5 && shades.All(c => Least(c, "Accent") >= 3), $"{look}: everything written on them can be read", string.Join(" ", shades.Select(c => $"{Least(c, "Ink", "Sub", "Problem"):0.00}/{Least(c, "Accent"):0.00}")));
            await World.ShotAsync(main, Shot("flag-chosen-" + look.ToLowerInvariant())); main.List.SelectedItem = third; main.Hover(Now(fifth.Key), true); await World.SettleAsync(200); await World.ShotAsync(main, Shot("flag-pointer-" + look.ToLowerInvariant())); main.Hover(Now(fifth.Key), false); main.List.SelectedItem = Now(fifth.Key); await World.SettleAsync(200);
        }
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(300);
        // The other look: the open email filled with the accent.
        Color On(FrameworkElement part, string key) => ((SolidColorBrush)part.FindResource(key)).Color; bool Boxed(MessageRowView v, Color c) => World.All<Border>(UI.Ancestor<ListBoxItem>(v)!).Any(b => b.Name == "box" && b.Background is SolidColorBrush s && s.Color == c);
        suite.Check(!Boxed(over, Palette.Of("AccentFill")) && On(over, "Ink") == Palette.Of("Ink"), "the open email is outlined unless the settings say otherwise");
        w.Desk.Pref.Open = OpenLook.Filled; w.Desk.Restyle(); await World.SettleAsync(250);
        Border Circle(MessageRowView v) => (Border)v.Face; TextBlock Initials(MessageRowView v) => World.All<TextBlock>(Circle(v)).Single(); Color? Ground(MessageRowView v) => (Circle(v).Background as SolidColorBrush)?.Color;
        var letters = World.All<TextBlock>(over).Where(t => t != Initials(over) && t.IsVisible && t.Text.Length > 1 && t.Foreground is SolidColorBrush).ToList(); double faint = letters.Min(t => Palette.Ratio(((SolidColorBrush)t.Foreground).Color, Palette.Of("AccentFill")));
        suite.Check(Boxed(over, Palette.Of("AccentFill")) && letters.Count >= 4 && faint >= 4.5, "filled, it has the accent as its ground, and every word on it can be read", $"{letters.Count} at {faint:0.00}");
        suite.Check(Ground(over) == Palette.Of("OpenInk") && Initials(over).Foreground is SolidColorBrush { Color: var drawn } && Palette.Ratio(drawn, Palette.Of("OpenInk")) >= 4.5, "its circle is black or white there, whichever stands out, with letters in the colour of the row", $"{Ground(over)}");
        main.List.SelectedItem = third; await World.SettleAsync(250);
        suite.Check(Ground(over) is { A: < 255 } && Initials(over).Foreground is SolidColorBrush { Color: var again } && again == Palette.Of("Ink"), "and has its person's tint again once another email is open", $"{Ground(over)}"); suite.Check(Circle(main.View(third)).Background is ImageBrush, "a person's picture stays a picture there");
        suite.Check(!Boxed(over, Palette.Of("AccentFill")) && On(over, "Ink") == Palette.Of("Ink") && On(over, "Sub") == Palette.Of("Sub") && Boxed(main.View(third), Palette.Of("AccentFill")), "the next one takes it over, and the row it leaves has its own colours again");
        await Writing.BothAsync(suite, w, main, "rows-filled"); main.List.SelectedItem = Now(fifth.Key); await World.SettleAsync(250); await Writing.BothAsync(suite, w, main, "rows-filled-letters"); main.List.SelectedItem = third; await World.SettleAsync(250);
        w.Desk.Pref.Open = OpenLook.Outlined; w.Desk.Restyle(); await World.SettleAsync(250); suite.Check(On(main.View(third), "Ink") == Palette.Of("Ink") && !Boxed(main.View(third), Palette.Of("AccentFill")), "and back to the outline at once");
        main.List.SelectedItem = third; await World.SettleAsync(250);
        var second = main.Rows.Skip(main.Rows.IndexOf(Now(fifth.Key)) + 2).First(r => !r.Header.Draft && r.Header.Flag.State == FlagState.None); await Run(() => w.Desk.SetFlagAsync([second.Row], new(FlagState.Complete)));
        var ticked = main.View(Now(second.Key));
        suite.Check(ListKit.Shows(ticked, Icons.Tick) && !ticked.Seen.Tint && !ListKit.Shows(ticked, Icons.FlagFilled) && Now(second.Key).Spoken.Contains("Completed", StringComparison.Ordinal), "a completed flag is a tick, without the tint");
        main.List.ScrollIntoView(Now(fifth.Key)); await World.ShotAsync(main, Shot("rows-flagged-light"));
        main.Hover(Now(fifth.Key), true); await World.SettleAsync(80); World.Click(ListKit.Action(main.View(Now(fifth.Key)), "Row.Flag")!); await World.UntilAsync(() => Now(fifth.Key).Header.Flag.State != FlagState.Flagged, "the flag to go", 5); await World.SettleAsync(150);
        suite.Equal(FlagState.None, Now(fifth.Key).Header.Flag.State, "the row's flag action on a flagged email removes the flag and doesn't mark it complete");
        main.Hover(Now(fifth.Key), false); await World.SettleAsync(100);
        suite.Check(!main.View(Now(fifth.Key)).Seen.Tint && !ListKit.Shows(main.View(Now(fifth.Key)), Icons.FlagFilled), "and tint and flag are gone");

        // ---- Several selected rows, a draft, and a message on its way ----
        var some = main.Rows.Skip(1).Take(3).ToList(); main.List.SelectMany(some); await World.SettleAsync(250);
        suite.Check(some.All(r => !main.View(r).Seen.Line && main.View(r).ActualHeight == 92 && main.View(r).Face.IsVisible) && !main.View(main.Rows[4]).Seen.Line && Lined(7), "selected rows lie together without lines between them, each with its circle");
        await World.ShotAsync(main, Shot("rows-selection-light"));
        // As a click does it: the others are let go. Only naming the selected row once more would leave all three.
        main.List.SelectMany([third]); await World.SettleAsync(200); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var reply = await main.ComposerAsync(); await reply.Editor.TypeAsync("Kept for later"); await reply.SaveAsync(); await main.CloseDraftAsync(main.Drafts.First(d => d.Id == reply.Id));
        await World.UntilAsync(() => main.Rows.Any(r => r.Header.Draft), "the draft's row", 10); await World.SettleAsync(200);
        var draft = main.Rows.First(r => r.Header.Draft); var paper = main.View(draft); string words = ListKit.Texts(paper);
        suite.Check(paper.Switch.Visibility != Visibility.Visible && paper.Seen.Bar == 0 && ListKit.Shows(paper, "Draft") && paper.ActualHeight == 92 && paper.Initials.Length > 0 && words.Length > 0, "a draft has no read state to switch, says Draft, and shows who it is for", paper.Initials);
        // The list may still replace the row that was just written. A pointer that rests there is over the new one as well, which Windows says by itself and a check has to say again.
        await World.SoonAsync(() => { draft = main.Rows.First(r => r.Header.Draft); if (!World.All<Button>(main.View(draft)).Any(b => b.IsVisible)) main.Hover(draft, true); return World.All<Button>(main.View(draft)).Any(b => b.IsVisible); });
        var acts2 = World.All<Button>(main.View(draft)).Where(b => b.IsVisible).ToList(); suite.Check(acts2.Count == 1 && AutomationProperties.GetName(acts2[0]).Contains("Discard", StringComparison.Ordinal), "under the pointer a draft offers one action, its bin, and none of those for received mail", $"{string.Join(", ", acts2.Select(AutomationProperties.GetName))}; account '{draft.Key.Account}', drafts {main.Rows.Count(r => r.Header.Draft)}, row in view {main.View(draft).IsVisible}, {World.All<Button>(main.View(draft)).Count()} buttons made");
        main.Hover(draft, false); draft.Stage = "Waiting"; await World.SettleAsync(60);
        suite.Check(ListKit.Shows(paper, "Waiting") && !ListKit.Shows(paper, "Draft") && paper.ActualHeight == 92, "a message that waits to be sent says so in the same place");
        await World.ShotAsync(main, Shot("rows-draft-light")); draft.Stage = "Draft";

        // ---- A mailbox that can't be changed ----
        w.Service.Faults.ReadOnly = true; string? why = w.Desk.Obstacle(Capability.ChangeState);
        main.Hover(Now(fifth.Key), true); await World.SettleAsync(120); var locked = main.View(Now(fifth.Key));
        suite.Check(why != null && !locked.Switch.IsEnabled && Tip(locked.Switch) == why && ToolTipService.GetShowOnDisabled(locked.Switch), "in a read-only mailbox the switch can't be pressed and says why", $"{why} / {Tip(locked.Switch)}");
        { var acts = new[] { "Row.Flag", "Row.Delete" }.Select(id => World.All<Button>(locked).First(b => AutomationProperties.GetAutomationId(b) == id)).ToList();
          suite.Check(acts.All(b => b.IsVisible && !b.IsEnabled && Tip(b).Length > 0 && Tip(b) == why && ToolTipService.GetShowOnDisabled(b)), "the actions stay in their places and explain themselves the same way", string.Join(" | ", acts.Select(Tip))); }
        ListKit.Point(locked.Switch, true); suite.Check(locked.Seen.Bar == 0, "and no faint bar promises what a click can't do"); ListKit.Point(locked.Switch, false);
        main.Hover(Now(fifth.Key), false); w.Service.Faults.ReadOnly = false; main.Hover(Now(fifth.Key), true); await World.SettleAsync(120);
        suite.Check(locked.Switch.IsEnabled && Tip(locked.Switch) == "Mark as unread" && ListKit.Action(locked, "Row.Delete") is { IsEnabled: true }, "when the mailbox can be changed again, so can the row");

        // ---- Delete ----
        var gone = fifth.Key; string sent = Now(gone).Header.InternetMessageId.Trim('<', '>', ' '); int kept = main.Rows.Count;
        bool Deleted() => w.Service.Inspect(Mail.Sam).Any(i => i.Folder.Kind == FolderKind.Deleted && Mail.Parse(i.Mime).MessageId == sent);
        bool early = Deleted(); World.Click(ListKit.Action(locked, "Row.Delete")!); await World.UntilAsync(() => main.Rows.All(r => r.Key != gone), "the row to leave", 8); await World.SettleAsync(250);
        foreach (var host in World.All<ListBoxItem>(main.List)) { ListKit.Point(host, false); host.ClearValue(Control.BackgroundProperty); }
        suite.Check(!early && Deleted() && main.Rows.Count == kept - 1, "the row's Delete moves that email, and only that one, to Deleted Items", $"{kept} then {main.Rows.Count}");
        suite.Check(main.Reader.Row?.Key == third.Key && (main.List.SelectedItem as MessageItem)?.Key == third.Key, "and the open email stays open");

        // ---- Only rows near the screen exist ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(250); int built = World.All<MessageRowView>(main.List).Count();
        main.List.ScrollTo(main.Rows.Count * 40); await World.SettleAsync(200); int midway = World.All<MessageRowView>(main.List).Count();
        suite.Check(main.Rows.Count > 60 && built is > 5 and < 40 && midway is > 5 and < 40, "of a long list only the rows near the screen are built", $"{built} then {midway} of {main.Rows.Count}");
        { var seen = World.All<MessageRowView>(main.List).Where(v => v.IsVisible && v.DataContext is MessageItem).ToList(); var wrong = seen.Where(v => v.Initials != ReaderView.Initials(Faces.Of(((MessageItem)v.DataContext).Header)?.Display ?? "")).Select(v => ((MessageItem)v.DataContext).Who).ToList();
          suite.Check(seen.Count > 5 && wrong.Count == 0, "a row that is used again for another email shows that email's person", string.Join(", ", wrong)); }
        main.List.ScrollTo(0); await World.SettleAsync(200); await World.ShotAsync(main, Shot("rows-latest-light"));
        { var chosen = main.Rows.First(r => !r.Header.Draft && !r.Header.Unread && !r.Header.Flag.Overdue(w.Desk.Work.Now)); string before = main.View(chosen).NameColour; main.List.SelectedItem = chosen; await World.SettleAsync(150); string during = main.View(chosen).NameColour; main.List.SelectedItem = main.Rows.First(r => r != chosen); await World.SettleAsync(150);
          var title = World.All<TextBlock>(main.View(chosen)).First(x => x.IsVisible && x.Text == chosen.Subject);
          suite.Check(during == "Accent" && main.View(chosen).NameColour == "Ink" && title.FontWeight == FontWeights.SemiBold, "the chosen email has its name in the accent too, and gives it back; its subject is strong although it was read", $"{before} {during} {main.View(chosen).NameColour} {title.FontWeight}"); }

        // ---- Compact rows, a narrow window, large text, dark ----
        w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(300);
        var small = main.View(main.Rows[2]); string tight = ListKit.Texts(small); main.Hover(main.Rows[2], true); await World.SettleAsync(100);
        suite.Check(small.ActualHeight == 52 && small.Face.ActualWidth == 28 && small.Switch.ActualWidth == 16 && small.Switch.ActualHeight == 52 && ListKit.Starts(small) == ListKit.Starts(tight) && small.Seen.Time && ListKit.Action(small, "Row.Flag") is { ActualHeight: >= 28 and <= 52 } && ListKit.Box(ListKit.Action(small, "Row.Delete")!, small).Right <= ListKit.Box(small.Moment, small).Left && Math.Abs(ListKit.Box(small.Moment, small).Top + ListKit.Box(small.Moment, small).Bottom - 52) <= 3, "compact rows are 52 px with a smaller circle, and the pointer changes no size there either", $"{small.ActualHeight} {small.Face.ActualWidth} {small.Switch.ActualWidth} × {small.Switch.ActualHeight}, action {ListKit.Action(small, "Row.Flag")?.ActualHeight}, {tight} then {ListKit.Texts(small)}");
        await World.ShotAsync(main, Shot("rows-compact-light")); main.Hover(main.Rows[2], false); w.Desk.Pref.Compact = false; w.Desk.Restyle(); await World.SettleAsync(300);
        await main.SubjectAsync("route 03", Mail.Route); await World.SettleAsync(200);
        // Rows on the screen. The list also keeps some beyond its edge ready, which nobody sees until they scroll there.
        bool InView(MessageRowView v) => v.IsVisible && ListKit.Box(v, main.List) is var at && at.Bottom > 0 && at.Top < main.List.ActualHeight;
        List<string> Cut() => [.. World.All<MessageRowView>(main.List).Where(InView).SelectMany(v => World.All<TextBlock>(v).Where(t => t.IsVisible && t.Text.Length > 0).Where(t => ListKit.Box(t, v) is var b && (b.Right > v.ActualWidth + .5 || b.Left < -.5 || b.Bottom > v.ActualHeight + .5)).Select(t => $"{t.Text} at {ListKit.Box(t, v)} in {v.ActualWidth:0.#} × {v.ActualHeight:0.#}")).Take(5)];
        main.Width = 960; main.Height = 640; await World.SettleAsync(300);
        suite.Check(Cut().Count == 0 && World.All<MessageRowView>(main.List).Where(InView).All(v => v.ActualWidth - v.TextStart > 150), "at 960 px wide no text leaves its row and the text keeps its room", string.Join(", ", Cut()));
        await World.ShotAsync(main, Shot("rows-960-light"));
        { var short_ = main.Rows.Where(r => !r.Header.Draft).Select(main.View).Where(v => v != null && InView(v)).ToList(); var names = short_.Select(v => v!.Who).ToList();
          suite.Check(names.Count > 1 && names.All(t => t.ActualWidth > 90 || t.ActualWidth + 1 >= UI.TextWidth(t)), "in a narrow list the time says only the day, so names keep room to be read", string.Join(", ", names.Select(t => $"{t.ActualWidth:0} of {UI.TextWidth(t):0}"))); }
        var narrow = new List<string>(); foreach (int rowsDown in new[] { 3, 6, 9, 14 }) { main.List.ScrollTo(rowsDown * 96 + 30); await World.SettleAsync(120); narrow.AddRange(Cut()); }
        suite.Check(narrow.Count == 0, "and the rows that scroll into view in the narrow window fit it as well", string.Join(", ", narrow.Take(4)));
        main.List.ScrollTo(0); main.Width = 1440; main.Height = 900;
        FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(350);
        try
        {
            var big = World.All<MessageRowView>(main.List).First(v => v.IsVisible);
            suite.Check(Cut().Count == 0 && big.ActualHeight == 92 && big.Switch.ActualWidth == 16, "at 150% text size no text leaves its row", string.Join(", ", Cut()));
            await World.ShotAsync(main, Shot("rows-text-150-light"));
        }
        finally { FrameWindow.ForcedTextScale = null; main.Rescale(); }
        await World.SettleAsync(200);
        var flagged =main.Rows.First(r => r.Header.Flag.State == FlagState.Flagged); var dark = main.View(flagged);
        static double Light(Color c) { static double L(byte v) { double s = v / 255d; return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); } return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B); }
        static double Contrast(Color a, Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05); }
        static Color Over(Color top, Color under) { double a = top.A / 255d; return Color.FromRgb((byte)(top.R * a + under.R * (1 - a)), (byte)(top.G * a + under.G * (1 - a)), (byte)(top.B * a + under.B * (1 - a))); }
        foreach (var theme in new[] { "Dark", "Light" })
        {
            w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(350);
            var paperColour = Palette.Of("Paper"); double worst = new[] { Mail.Dana, Mail.Tom, Mail.Marcus, Mail.Priya, Mail.Jonas, Mail.Leen, Mail.Sam, Mail.Reports, "a@b.example", "c@d.example", "e@f.example", "g@h.example" }.Min(a => Contrast(Palette.Of("Ink"), Over(((SolidColorBrush)Faces.Tint(a)).Color, paperColour)));
            suite.Check(worst >= 4.5 && Contrast(Palette.Of("Ink"), Palette.Of("FlagTint")) >= 4.5 && Contrast(Palette.Of("Sub"), Palette.Of("FlagTint")) >= 4.5 && new[] { "Paper", "FlagTint" }.All(p => Contrast(Palette.Of("Accent"), Palette.Of(p)) >= 4.5 && Contrast(Palette.Of("Problem"), Palette.Of(p)) >= 4.5 && Contrast(Palette.Of("Flag"), Palette.Of(p)) >= 3) && Contrast(Palette.Of("Accent"), Over(Palette.Of("Hover"), paperColour)) >= 4.5, theme + ": initials on every tint, and text on a flagged row, have enough contrast", $"{worst:0.0}, {Contrast(Palette.Of("Sub"), Palette.Of("FlagTint")):0.0}; accent on paper {Contrast(Palette.Of("Accent"), paperColour):0.0}, on a flag {Contrast(Palette.Of("Accent"), Palette.Of("FlagTint")):0.0}, selected {Contrast(Palette.Of("Accent"), Over(Palette.Of("Pick"), paperColour)):0.0}; red on paper {Contrast(Palette.Of("Problem"), paperColour):0.0}, on a flag {Contrast(Palette.Of("Problem"), Palette.Of("FlagTint")):0.0}");
            if (theme == "Dark") { suite.Check(dark.Seen.Tint || main.List.SelectedItem == (object)flagged, "a flagged row keeps its tint in the dark theme"); main.Hover(main.Rows[2], true); await World.SettleAsync(100); await World.ShotAsync(main, Shot("rows-subject-dark")); main.Hover(main.Rows[2], false); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(250); await World.ShotAsync(main, Shot("rows-latest-dark")); await main.SubjectAsync("route 03", Mail.Route); }
        }
        await LetGo(suite, w);
        await Pictures(suite, w, Shot);
        await Header(suite, w, Shot);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>
    /// The list makes new rows each time it is filled again. Rows it has let go used to stay for as long as the window, each of them still told
    /// about every list that followed: memory grew with every list that was opened, and so did the work of opening the next one.
    /// </summary>
    static async Task LetGo(Suite suite, World w)
    {
        var main = w.Main; var made = new List<WeakReference>(); var subject = main.SubjectList.Items.Cast<SubjectItem>().First();
        void Note() { foreach (var v in World.All<MessageRowView>(main.List)) if (!made.Any(m => ReferenceEquals(m.Target, v))) made.Add(new(v)); }
        for (int i = 0; i < 16; i++) { await main.NavigateAsync(new Place(i % 2 == 0 ? ListScope.Latest : ListScope.Subject(subject.Folder.Id))); await World.SettleAsync(60); Note(); }
        await World.SettleAsync(300);
        GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); GC.Collect(2, GCCollectionMode.Forced, true, true);
        int now = World.All<MessageRowView>(main.List).Count(), alive = made.Count(m => m.IsAlive);
        suite.Check(made.Count > now * 3 && alive <= now + 30, "rows the list has let go are gone: after sixteen lists no more rows exist than one list needs", $"{alive} of the {made.Count} rows that were made still exist, {now} are in the list");
    }

    // ====================================================================================================================
    // Pictures in the circles. The practice mailbox has one for two newsletters and two people. Everybody else keeps initials.
    // ====================================================================================================================
    static async Task Pictures(Suite suite, World w, Func<string, string> Shot)
    {
        var main = w.Main; const string digest = "digest@reportcraft.example", notes = "hello@typenotes.example";
        var people = (IDirectory)w.Desk.Work.Provider; string me = w.Desk.Work.Primary!.Id;
        static BitmapSource Decoded(byte[] bytes) { using var s = new MemoryStream(bytes); return BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); }
        static bool Pictured(FrameworkElement face) => ((Border)face).Background is ImageBrush && !World.All<TextBlock>(face).Any(t => t.IsVisible);
        static bool Lettered(FrameworkElement face) => ((Border)face).Background is SolidColorBrush && World.All<TextBlock>(face).Any(t => t.IsVisible);

        var files = new List<byte[]?>(); foreach (string a in new[] { digest, notes, Mail.Priya, Mail.Jonas, Mail.Dana, Mail.Tom }) files.Add(await people.PictureAsync(me, a, default));
        suite.Check(files.Take(4).All(f => f is { Length: > 200 and < 64 * 1024 } && Decoded(f) is { PixelWidth: 96, PixelHeight: 96 }) && files.Take(4).Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f ?? []))).Distinct().Count() == 4 && files[4] == null && files[5] == null,
            "the practice mailbox has a picture of 96 px for two newsletters and two people, each their own, and none for anybody else", string.Join(", ", files.Select(f => f == null ? "none" : f.Length + " bytes")));

        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(250);
        List<MessageItem> From(string address) => [.. main.Rows.Where(r => !r.Header.Outgoing && !r.Header.Draft && r.Header.From.Address == address)];
        var news = main.View(From(digest)[0]); await World.UntilAsync(() => Pictured(news.Face), "the newsletter's picture", 8);
        var circle = (Border)news.Face; var brush = (ImageBrush)circle.Background; var image = (BitmapSource)brush.ImageSource; string letters = news.Initials;
        suite.Check(brush.Stretch == Stretch.UniformToFill && circle.ActualWidth == 36 && circle.CornerRadius.TopLeft == 18 && image.PixelWidth is > 35 and <= 96 && image.PixelHeight is > 35 and <= 96 && brush.IsFrozen && image.IsFrozen,
            "a sender who has a picture shows it in the circle: it fills the circle, is cut round, and is kept no larger than 96 px", $"{image.PixelWidth} × {image.PixelHeight}, {brush.Stretch}");
        suite.Check(news.Initials == ReaderView.Initials("ReportCraft Weekly") && news.Initials.Length > 0 && (news.Face.ToolTip as string ?? "").Contains(digest, StringComparison.Ordinal),
            "the initials make way for the picture, and the circle still names its sender on request", $"{news.Initials} {news.Face.ToolTip}");
        var hers = main.View(From(Mail.Dana)[0]);
        suite.Check(Lettered(hers.Face) && ReferenceEquals(((Border)hers.Face).Background, Faces.Tint(Mail.Dana)) && hers.Initials == "DW", "a sender who has none keeps initials on their own tint", hers.Initials);
        { var again = main.View(From(digest)[1]); await World.UntilAsync(() => Pictured(again.Face), "the newsletter's second row", 8);
          suite.Check(ReferenceEquals(((Border)again.Face).Background, brush), "a picture is read once, and every row of that sender shows the same one"); }
        { var shown = new List<string>(); foreach (string a in new[] { notes, Mail.Priya, Mail.Jonas }) { if (From(a) is not [var first, ..]) { shown.Add(a + ": no mail"); continue; } var v = main.View(first); try { await World.UntilAsync(() => Pictured(v.Face), a, 8); } catch (TimeoutException) { } if (!Pictured(v.Face) || ReferenceEquals(((Border)v.Face).Background, brush)) shown.Add(a + ": no picture of their own"); }
          suite.Check(shown.Count == 0, "the other newsletter and the two people show theirs", string.Join(", ", shown)); }

        // Rows are used again as the list scrolls. A picture must never stay behind in a row that went to somebody else.
        var known = new HashSet<string>([digest, notes, Mail.Priya, Mail.Jonas], StringComparer.OrdinalIgnoreCase); var wrong = new List<string>(); int with = 0, without = 0;
        bool Right(MessageRowView v) { var who = Faces.Of(((MessageItem)v.DataContext).Header); return who != null && known.Contains(who.Address) ? Pictured(v.Face) : Lettered(v.Face) && ReferenceEquals(((Border)v.Face).Background, Faces.Tint(who?.Address ?? "")); }
        for (int step = 0; step < 36; step++)
        {
            main.List.ScrollTo(step * 732); await World.SettleAsync(50);
            var seen = World.All<MessageRowView>(main.List).Where(v => v.IsVisible && v.DataContext is MessageItem).ToList();
            if (seen.Any(v => !Right(v))) await World.SettleAsync(300);
            foreach (var v in seen.Where(v => v.DataContext is MessageItem)) { var who = Faces.Of(((MessageItem)v.DataContext).Header); if (who != null && known.Contains(who.Address)) with++; else without++; if (!Right(v)) wrong.Add(((MessageItem)v.DataContext).Who); }
        }
        suite.Check(wrong.Count == 0 && with > 3 && without > 30, "while the list scrolls every row shows its own sender: a picture where there is one, initials on the sender's tint where there is none", $"{with} with a picture, {without} without; wrong: {string.Join(", ", wrong.Take(5))}");

        // Above the open email.
        main.List.ScrollTo(0); await World.SettleAsync(150);
        Border Above() => World.All<Border>(main.Reader).First(b => b.IsVisible && b.Child is TextBlock && b.Width == Metric.Command + Space.X1 && b.CornerRadius.TopLeft == b.Width / 2);
        await main.OpenAsync(From(digest)[0]); await World.UntilAsync(() => Above().Background is ImageBrush, "the picture above the email", 8);
        suite.Check(ReferenceEquals(Above().Background, brush) && !Above().Child.IsVisible && ((TextBlock)Above().Child).Text == letters, "the open email shows the same picture above it", $"{Above().Background.GetType().Name}, {((TextBlock)Above().Child).Text}");
        await World.ShotAsync(main, Shot("rows-pictures-light"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(350);
        suite.Check(ReferenceEquals(Above().Background, brush) && Pictured(main.View(From(digest)[0]).Face) && Lettered(main.View(From(Mail.Dana)[0]).Face), "in the dark theme the pictures stay, and the others keep their initials");
        await World.ShotAsync(main, Shot("rows-pictures-dark")); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(350);
        await main.OpenAsync(From(Mail.Dana)[0]); await World.SettleAsync(150);
        suite.Check(Above().Background is SolidColorBrush && Above().Child is TextBlock { IsVisible: true, Text: "DW" }, "and initials again above an email whose sender has none", (Above().Child as TextBlock)?.Text ?? "");

        // In the suggestions of the list's search.
        var find = main.ListSearch; await find.TypeAsync("from:pri"); await World.SoonAsync(() => find.Suggestions.Items.Cast<ListBoxItem>().Any(i => ((ListSearch.Offer)i.DataContext).Person?.Address == Mail.Priya)); find.Suggestions.UpdateLayout();
        var line = find.Suggestions.Items.Cast<ListBoxItem>().FirstOrDefault(i => ((ListSearch.Offer)i.DataContext).Person?.Address == Mail.Priya);
        var small = line == null ? null : World.All<Border>((DependencyObject)line.Content).FirstOrDefault(b => b.Width == Space.X6 && b.Child is TextBlock);
        suite.Check(small is { Background: ImageBrush, Child.Visibility: Visibility.Hidden }, "a person suggested in the list's search shows the same picture there", line == null ? "Priya wasn't suggested" : small?.Background?.GetType().Name ?? "no circle");
        find.Clear(); await World.SettleAsync(400);

        // What arrives as a picture is not trusted.
        byte[] good = files[0] ?? [];
        static byte[] Plain(int wide, int high) { int stride = (wide * 3 + 3) & ~3; var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(wide, high, 96, 96, PixelFormats.Bgr24, null, new byte[stride * high], stride))); using var s = new MemoryStream(); encoder.Save(s); return s.ToArray(); }
        var noise = new byte[4000]; new Random(7).NextBytes(noise);
        var tried = new (string Name, byte[]? Bytes, bool? Picture)[]
        {
            ("nothing", null, false), ("no bytes", [], false), ("noise", noise, false), ("a text", "<html>not a picture</html>"u8.ToArray(), false), ("half a picture", good[..(good.Length / 2)], null),
            ("a picture of more than 512 KB", [.. good, .. new byte[600_000]], false), ("a picture 5,000 px wide", Plain(5000, 40), false), ("a good one", good, true), ("a wide one", Plain(300, 120), true),
        };
        var failed = new List<string>(); Brush? wide = null;
        foreach (var t in tried)
        {
            Brush? got = null; string? threw = null;
            // Away from the window, as the program reads them.
            try { got = await Task.Run(() => Portraits.Try(t.Bytes)); } catch (Exception ex) { threw = ex.GetType().Name; }
            if (threw != null || t.Picture is { } expected && got != null != expected || got is { IsFrozen: false }) failed.Add($"{t.Name}: {threw ?? (got == null ? "no picture" : "a picture")}");
            if (t.Name == "a wide one") wide = got;
        }
        suite.Check(failed.Count == 0, "what a mailbox hands over as a picture is not trusted: nothing, noise, a text, a broken, a too heavy or an enormous picture leave the initials, and none of them stops the program", string.Join("; ", failed));
        suite.Check(wide is ImageBrush { ImageSource: BitmapSource { PixelHeight: 96, PixelWidth: 240 } }, "a picture that isn't square is made small by its shorter side, so it fills the circle", wide is ImageBrush { ImageSource: BitmapSource b } ? $"{b.PixelWidth} × {b.PixelHeight}" : "none");
    }

    // ====================================================================================================================
    // The header of the list at every width: its name with the count under it, All | Inbox | Sent at the other end, and Search below.
    // A name too long to stand beside the three choices takes the first line whole, and they stand beside the count. Where neither fits they
    // go below. A name longer than the list ends in an ellipsis and is named in full on request, and so does the count. The field keeps the
    // whole width, with its glyph, its hint in full and Filter inside it, and the three choices are equal parts with every word whole.
    // ====================================================================================================================
    static async Task Header(Suite suite, World w, Func<string, string> Shot)
    {
        var main = w.Main; var find = main.ListSearch;
        var name = World.ById<TextBlock>(main, "List.Title"); var count = World.ById<TextBlock>(main, "List.Summary"); var field = find.Frame; var head = UI.Ancestor<StackPanel>(name)!;
        var choice = World.All<SlidingSelector>(head).First(); var hint = World.All<TextBlock>(field).First(t => t.Text == "Search"); var glyph = World.All<TextBlock>(field).First(t => t.Text == Icons.Search);
        var clear = World.All<Button>(field).First(b => (b.ToolTip as string ?? "").StartsWith("Clear search", StringComparison.Ordinal));
        static double Needs(TextBlock t) => new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentUICulture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
        bool Cut() => name.ActualWidth + .5 < Needs(name);
        List<string> Faults()
        {
            var bad = new List<string>(); double wide = head.ActualWidth; Rect At(FrameworkElement e) => ListKit.Box(e, head);
            Rect t = At(name), c = At(count), f = At(field), s = At(choice);
            foreach (var (what, box) in new[] { ("the name", t), ("the count", c), ("the field", f), ("All | Inbox | Sent", s) })
                if (box.Left < -.5 || box.Right > wide + .5 || box.Width < 1 || box.Height < 1) bad.Add($"{what} leaves the header: {box.Left:0.#} to {box.Right:0.#} of {wide:0.#}");
            if (new[] { (t, c), (t, s), (c, s) }.Any(p => p.Item1.Left + .5 < p.Item2.Right && p.Item2.Left + .5 < p.Item1.Right && p.Item1.Top + .5 < p.Item2.Bottom && p.Item2.Top + .5 < p.Item1.Bottom) || Math.Max(Math.Max(t.Bottom, c.Bottom), s.Bottom) > f.Top + .5) bad.Add($"they overlap: name to {t.Bottom:0.#}, count {c.Top:0.#} to {c.Bottom:0.#}, field {f.Top:0.#} to {f.Bottom:0.#}, choice {s}");
            if (s.Left > .5 && Math.Abs(s.Right - wide) > .5) bad.Add($"the three choices end neither where the list ends nor begin where it begins: {s}");
            if (Needs(name) + 188 < wide && Needs(count) + 188 < wide && (s.Top > t.Bottom || s.Bottom < t.Top)) bad.Add($"the three choices don't stand beside the name although there is room: {s} beside {t}");
            { var mine = ListKit.Box(head, main); var rows = ListKit.Box(main.List, main); if (mine.Bottom > rows.Top + .5 || mine.Right > rows.Right + .5 || mine.Left < rows.Left - .5) bad.Add($"the header leaves its pane or reaches into the rows: {mine} over {rows}"); }
            // The name: whole when it has room, otherwise cut with an ellipsis and named in full on request.
            if (name.TextTrimming != TextTrimming.CharacterEllipsis || name.ToolTip is not string { Length: > 0 }) bad.Add("a name that is cut wouldn't end in an ellipsis or be named in full");
            if (Cut() && Needs(name) <= wide) bad.Add($"the name is cut although it has room: it needs {Needs(name):0.#} of {wide:0.#}");
            if (count.TextWrapping == TextWrapping.NoWrap ? count.TextTrimming != TextTrimming.CharacterEllipsis || count.ToolTip as string != count.Text : count.ActualWidth > wide + .5) bad.Add("the count could be cut without saying so");
            // The field: as wide as the header, with everything it holds inside it and nothing over anything else.
            if (Math.Abs(f.Width - wide) > .5) bad.Add($"the field is {f.Width:0.#} wide in a header of {wide:0.#}");
            Rect In(FrameworkElement e) => ListKit.Box(e, field);
            var inside = find.Text.Length == 0 ? new (string, FrameworkElement)[] { ("the search glyph", glyph), ("the hint", hint), ("Filter", find.FilterButton) } : [("the search glyph", glyph), ("the text", find.Box), ("Clear", clear), ("Filter", find.FilterButton)];
            foreach (var (what, e) in inside) if (!e.IsVisible || In(e).Left < -.5 || In(e).Right > field.ActualWidth + .5 || In(e).Width < 8) bad.Add($"{what} isn't whole inside the field: {In(e)}");
            for (int i = 1; i < inside.Length; i++) if (In(inside[i - 1].Item2).Right > In(inside[i].Item2).Left + .5) bad.Add($"{inside[i - 1].Item1} runs into {inside[i].Item1}");
            if (find.Text.Length == 0 && hint.ActualWidth + .5 < Needs(hint)) bad.Add($"the hint is cut: {hint.ActualWidth:0.#} of {Needs(hint):0.#}");
            if (find.Text.Length > 0 && In(find.Box).Width < 60) bad.Add($"the text has {In(find.Box).Width:0.#} px to be typed in");
            // All | Inbox | Sent.
            if (Math.Abs(s.Width - 168) > .5 && Math.Abs(s.Width - Math.Min(232, wide)) > .5) bad.Add($"All | Inbox | Sent is {s.Width:0.#} wide in a header of {wide:0.#}");
            var parts = Enumerable.Range(0, 3).Select(choice.Part).ToList();
            // A width that doesn't divide by three leaves one whole pixel, which one of the three takes.
            if (parts.Max(p => p.ActualWidth) - parts.Min(p => p.ActualWidth) > 1.01) bad.Add($"All, Inbox and Sent aren't equally wide: {string.Join(", ", parts.Select(p => p.ActualWidth.ToString("0.#")))}");
            foreach (var p in parts) { var word = World.All<TextBlock>(p).FirstOrDefault(x => x.IsVisible); if (word == null || word.ActualWidth + .5 < Needs(word) || ListKit.Box(word, p) is var b && (b.Left < -.5 || b.Right > p.ActualWidth + .5)) bad.Add($"{p.Content} is cut"); }
            return bad;
        }

        var longest = main.SubjectList.Items.Cast<SubjectItem>().MaxBy(s => s.Folder.Name.Length)!;
        double keptList = w.Desk.Pref.ListWidth; bool keptSide = w.Desk.Pref.Collapse; var faults = new List<string>(); var reached = new List<string>(); bool cut = false, whole = false, narrowest = true;
        async Task Wide(double width, bool collapse, double window) { if (main.Width != window) main.Width = window; w.Desk.Pref.Collapse = collapse; w.Desk.Pref.ListWidth = width; w.Desk.Restyle(); await World.SettleAsync(70); }
        try
        {
            foreach (string theme in new[] { "Light", "Dark" })
                foreach (double scale in new[] { 1, 1.5, 2 })
                {
                    w.Desk.Pref.Theme = theme; FrameWindow.ForcedTextScale = scale; main.Rescale(); w.Desk.Restyle(); await World.SettleAsync(300);
                    double least = double.MaxValue, most = 0;
                    foreach (bool subject in new[] { false, true })
                    {
                        await main.NavigateAsync(new Place(subject ? ListScope.Subject(longest.Folder.Id) : ListScope.Latest)); await World.SettleAsync(150);
                        // In the window as it is, and then in a very wide one without the sidebar, which is where a list can be widest when the text is large.
                        foreach (var (width, collapse, window) in new[] { (280d, false, 1440d), (300, false, 1440), (330, false, 1440), (376, false, 1440), (440, false, 1440), (520, true, 2320), (620, true, 2320), (720, true, 2320) })
                        {
                            await Wide(width, collapse, window); double got = main.Widths.List; least = Math.Min(least, got); most = Math.Max(most, got);
                            if (Cut()) cut = true; else whole = true;
                            faults.AddRange(Faults().Select(f => $"{theme}, text {scale * 100:0}%, list {got:0} px, {name.Text}: {f}"));
                            if (width == 280 && subject && (theme == "Light" && scale == 1 || theme == "Dark" && scale == 2)) await World.ShotAsync(main, Shot(theme == "Light" ? "rows-head-narrowest-light" : "rows-head-narrowest-200-dark"));
                            if (width == 280 && !subject && theme == "Dark" && scale == 1) await World.ShotAsync(main, Shot("rows-head-narrowest-dark"));
                            if (width == 720 && subject && theme == "Light" && scale == 1.5) await World.ShotAsync(main, Shot("rows-head-widest-150-light"));
                        }
                        if (subject)
                        {
                            // The narrowest list while it is searched: the text, Clear and Filter share the field, and a notice under the name takes the lines it needs.
                            await Wide(280, false, 1440); await find.TypeAsync("flyer foo:bar"); await main.NarrowAsync(); await World.SettleAsync(200);
                            faults.AddRange(Faults().Select(f => $"{theme}, text {scale * 100:0}%, list {main.Widths.List:0} px, searched with a notice: {f}"));
                            if (count.TextWrapping != TextWrapping.Wrap || !count.Text.Contains("foo:", StringComparison.Ordinal)) faults.Add($"{theme}, text {scale * 100:0}%: the notice isn't shown in full: {count.Text}");
                            if (theme == "Light" && scale == 2) await World.ShotAsync(main, Shot("rows-head-notice-200-light"));
                            find.Clear(); await main.NarrowAsync(); await World.SettleAsync(150);
                        }
                    }
                    narrowest &= least <= 280.5; reached.Add($"{theme} {scale * 100:0}%: {least:0} to {most:0} px");
                }
        }
        finally
        {
            FrameWindow.ForcedTextScale = null; w.Desk.Pref.Theme = "Light"; w.Desk.Pref.Collapse = keptSide; w.Desk.Pref.ListWidth = keptList; main.Width = 1440; main.Rescale(); w.Desk.Restyle();
        }
        await World.SettleAsync(300);
        suite.Check(faults.Count == 0, "the list's name, its count, Search and All | Inbox | Sent never leave the list, are never cut without saying so and never run into each other, at any width, at 100%, 150% and 200% text, light and dark", string.Join(" / ", faults.Take(6)) + (faults.Count > 6 ? $" and {faults.Count - 6} more" : ""));
        suite.Check(narrowest && cut && whole, "that was seen from the narrowest list there can be, with a long name that had to give way and a short one that didn't", string.Join("; ", reached));
        suite.Metric("rows.headerWidths", string.Join("; ", reached));
    }
}
