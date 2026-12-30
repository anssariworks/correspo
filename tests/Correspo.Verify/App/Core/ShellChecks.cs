using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

static class Frames
{
    public static FrameworkElement Root(this FrameWindow window) => (FrameworkElement)window.Content;
    /// <summary>Where an element lies inside another, in the sizes the layout is written in.</summary>
    public static Rect In(this FrameworkElement e, Visual root) => e.TransformToAncestor(root).TransformBounds(new(0, 0, e.ActualWidth, e.ActualHeight));
    public static string IdOf(DependencyObject e) => AutomationProperties.GetAutomationId(e);
    public static bool Glyph(DependencyObject root, string glyph) => World.All<TextBlock>(root).Any(t => t.Text == glyph);
    /// <summary>The width a text would take with all the room in the world.</summary>
    public static double Natural(TextBlock t)
    {
        var whole = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = t.FontWeight }; whole.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return whole.DesiredSize.Width;
    }
    public static bool Cut(TextBlock t) => Natural(t) > t.ActualWidth + 1;
    public static async Task ThemeAsync(World w, string theme) { w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(300); }
    /// <summary>The part of a window's picture that shows one element, as its pixels are.</summary>
    public static System.Windows.Media.Imaging.BitmapSource Part(string shot, FrameWindow window, FrameworkElement e)
    {
        using var file = File.OpenRead(shot); var all = new System.Windows.Media.Imaging.FormatConvertedBitmap(System.Windows.Media.Imaging.BitmapFrame.Create(file, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad), PixelFormats.Pbgra32, null, 0);
        double per = all.PixelWidth / window.Root().ActualWidth; var at = e.In(window.Root());
        var part = new System.Windows.Media.Imaging.CroppedBitmap(all, new Int32Rect((int)Math.Round(at.Left * per), (int)Math.Round(at.Top * per), (int)Math.Round(at.Width * per), (int)Math.Round(at.Height * per))); part.Freeze();
        return part;
    }
    /// <summary>A small picture made large enough to look at, each pixel a square.</summary>
    public static System.Windows.Media.Imaging.BitmapSource Enlarged(System.Windows.Media.Imaging.BitmapSource picture, int times)
    {
        var visual = new DrawingVisual(); System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen()) dc.DrawImage(picture, new Rect(0, 0, picture.PixelWidth * times, picture.PixelHeight * times));
        var large = new System.Windows.Media.Imaging.RenderTargetBitmap(picture.PixelWidth * times, picture.PixelHeight * times, 96, 96, PixelFormats.Pbgra32); large.Render(visual);
        return large;
    }
    /// <summary>How many pixels of a picture are there at all, how many are blue, and how many amber or orange.</summary>
    public static (int All, int Blue, int Warm) Colours(System.Windows.Media.Imaging.BitmapSource picture)
    {
        var ink = FoundationChecks.Pixels(new System.Windows.Media.Imaging.FormatConvertedBitmap(picture, PixelFormats.Pbgra32, null, 0)).Select(p => (A: (p >> 24) & 255, R: (p >> 16) & 255, G: (p >> 8) & 255, B: p & 255)).Where(p => p.A > 200).ToList();
        return (ink.Count, ink.Count(p => p.B > p.R + 24), ink.Count(p => p.R > p.B + 40 && p.R > 140));
    }
}

/// <summary>Version 0.2, the window: two bars where there were three. The search for all mail is in the title band, which still moves the window,
/// Back and Forward are a preference, and the command bar keeps every command at any width.</summary>
sealed class ShellChecks : IChecks
{
    public string Area => "Window";
    public int Minimum => 68;
    public int Order => 22;

    internal static readonly MailCommand[] Every = [MailCommand.New, MailCommand.Reply, MailCommand.ReplyAll, MailCommand.Forward, MailCommand.Delete, MailCommand.Archive, MailCommand.Move, MailCommand.Flag, MailCommand.ToggleRead, MailCommand.Categorise, MailCommand.Undo];

    static readonly MailCommand[][] Groups = [[MailCommand.New], [MailCommand.Reply, MailCommand.ReplyAll, MailCommand.Forward], [MailCommand.Delete, MailCommand.Archive, MailCommand.Move], [MailCommand.Flag, MailCommand.ToggleRead, MailCommand.Categorise], [MailCommand.Undo]];

    [DllImport("user32")] static extern nint SendMessage(nint window, int message, nint w, nint l);
    static nint Where(FrameWindow window, double x, double y) { var p = window.Root().PointToScreen(new(x, y)); return ((int)p.Y << 16) | ((int)p.X & 0xFFFF); }
    /// <summary>What Windows is told lies at a point of the window: 2 is the caption, which moves, maximises and snaps the window, and 1 is the application's own.</summary>
    static int Hit(FrameWindow window, double x, double y) => (int)SendMessage(new WindowInteropHelper(window).Handle, 0x84, 0, Where(window, x, y));
    static void Extra(UIElement target, MouseButton button) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button) { RoutedEvent = UIElement.PreviewMouseDownEvent });
    static object? Pointed(Button b) { b.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent }); return b.ToolTip; }
    static TextBlock Title(Button tab) => (TextBlock)((StackPanel)tab.Content).Children[1];

    /// <summary>Where the buttons of the command bar lie. Empty when each has a place of its own, whole, inside the bar and inside the window.</summary>
    internal static string Places(MainWindow main)
    {
        var bad = new List<string>(); var root = main.Root(); var room = main.CommandBar.In(root); double right = Math.Min(room.Right, root.ActualWidth);
        var shown = World.All<Button>(main.CommandBar).Where(b => b.IsVisible).Select(b => (Id: Frames.IdOf(b), At: b.In(root), Button: b)).OrderBy(b => b.At.Left).ToList();
        if (shown.Count < 5) return $"only {shown.Count} buttons are on the bar";
        // Every pair, not only neighbours: a button that slid under the far end has other neighbours than it should.
        for (int i = 0; i < shown.Count; i++) for (int j = i + 1; j < shown.Count; j++) if (shown[i].At.Right > shown[j].At.Left + .5 && shown[j].At.Right > shown[i].At.Left + .5) bad.Add($"{shown[i].Id} lies over {shown[j].Id}");
        if (shown[0].At.Left < Space.X2 || shown[^1].At.Right > right - Space.X2 + .5) bad.Add($"the bar runs from {shown[0].At.Left:0} to {shown[^1].At.Right:0} in {right:0}");
        foreach (var b in shown)
        {
            if (b.At.Width < 28 || b.At.Height < 28) bad.Add(b.Id + " has no room");
            if (b.At.Top < room.Top - .5 || b.At.Bottom > room.Bottom + .5) bad.Add(b.Id + " stands out of the bar");
            foreach (var text in World.All<TextBlock>(b.Button).Where(x => x.IsVisible && x.Text.Length > 1)) if (Frames.Cut(text) || text.In(root).Right > b.At.Right + .5) bad.Add($"the label of {b.Id} is cut");
        }
        return string.Join("; ", bad);
    }
    /// <summary>Everything that may go wrong in the command bar at one width. Empty when nothing does.</summary>
    internal static string Bar(MainWindow main)
    {
        var bad = new List<string>(); var moved = main.Moved;
        if (moved.Length > 0 && Every.Any(main.CaptionShown)) bad.Add("a button left the bar while labels were still shown");
        foreach (var group in Groups) if (group.Except(moved).Select(main.CaptionShown).Distinct().Count() > 1) bad.Add($"the group of {group[0]} has labels on some buttons only");
        foreach (var c in Every.Except(moved)) if (!main.CommandButton(c).IsVisible) bad.Add(c + " is not on the bar");
        if (Places(main) is { Length: > 0 } places) bad.Add(places);
        var more = main.More().ToList(); var ids = more.Select(Frames.IdOf).Where(i => i.Length > 0).ToList(); int rule = more.FindIndex(i => i is Separator);
        foreach (var twice in ids.GroupBy(i => i).Where(g => g.Count() > 1)) bad.Add("More says " + twice.Key + " twice");
        foreach (var c in moved)
        {
            int at = more.FindIndex(i => c == MailCommand.ToggleRead ? Frames.IdOf(i) is "Menu.MarkRead" or "Menu.MarkUnread" : Frames.IdOf(i) == "Menu." + c);
            if (at < 0) bad.Add(c + " is neither on the bar nor in More"); else if (at > rule) bad.Add(c + " is not at the top of More");
        }
        return string.Join("; ", bad);
    }
    /// <summary>Everything that may go wrong in the title band at one width.</summary>
    static string Band(MainWindow main, double least)
    {
        var bad = new List<string>(); var root = main.Root(); var at = main.SearchFrame.In(root); var strip = main.Tabs.In(root);
        if (at.Width < least - .5) bad.Add($"the field is {at.Width:0} wide");
        if (at.Top < 0 || at.Bottom > main.BandHeight) bad.Add("the field leaves the band");
        foreach (var id in new[] { "Tab.Mail", "Tab.Calendar" }) { var tab = World.ById<Button>(main, id); var t = tab.In(root); if (!tab.IsVisible || t.Width < 28 || t.Left < 0 || t.Right > strip.Left + .5) bad.Add(id + " is out of reach"); }
        if (strip.Width > 0 && at.Left < strip.Right + Space.X3 - .5) bad.Add("the field touches the tabs");
        var buttons = World.All<Button>(root).Where(b => b.IsVisible && b.In(root) is { Top: < 1 } r && r.Left > at.Right).Select(b => b.In(root)).ToList();
        if (buttons.Count != 3) bad.Add($"{buttons.Count} window buttons"); else if (buttons.Min(b => b.Left) - at.Right < Space.X8 - .5) bad.Add($"only {buttons.Min(b => b.Left) - at.Right:0} left to take the window by");
        if (buttons.Count == 3 && Hit(main, at.Right + Space.X8 / 2, main.BandHeight / 2) != 2) bad.Add("the strip beside the field does not move the window");
        if (Hit(main, at.Left + at.Width / 2, main.BandHeight / 2) != 1) bad.Add("the field does not take clicks");
        return string.Join("; ", bad);
    }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "window", prefs: p => p.Theme = "Light"); var main = w.Main; var root = main.Root(); await w.IndexedAsync();
        try
        {
            await main.SubjectAsync("route 03", Mail.Route); var read = main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"); await main.OpenAsync(read);
            main.SubjectQuery.Text = ""; await World.SettleAsync(200);
            var bar = main.CommandBar; var field = main.SearchFrame; var at = field.In(root);

            // ---- Two bars ----
            suite.Check(main.BandHeight == 48 && bar.ActualHeight == 48 && Math.Abs(bar.In(root).Top - 48) < .5 && main.Panes.In(root).Top - bar.In(root).Bottom is >= 0 and <= 1.5, "a title band of 48, a command bar of 48, and the mail right under them", $"{main.BandHeight} {bar.ActualHeight} {bar.In(root).Top} {main.Panes.In(root).Top}");
            suite.Check(at.Bottom <= 48 && at.Width == 520 && at.Height == 32 && Math.Abs((at.Left + at.Right) / 2 - root.ActualWidth / 2) < 1, "the search for all mail is in the title band: 520 wide, 32 high, in the middle of the window", at.ToString());
            suite.Check(AutomationProperties.GetName(main.Query) == "Search all mail" && main.Shows("Search all mail") && Frames.Glyph(field, Icons.Search), "it says that it searches all mail, beside a magnifier");
            suite.Check(!World.All<Button>(main).Any(b => Frames.IdOf(b) == "Search.Scope") && !main.Shows("This subject") && !main.Shows("This folder"), "nothing asks where to search");

            // ---- The mark ----
            var logo = World.All<Image>(root).First(); var picture = (System.Windows.Media.Imaging.BitmapSource)logo.Source; double need = logo.Width * VisualTreeHelper.GetDpi(main).DpiScaleX * main.TextScale;
            // Looked at as the band draws it: the picture of the whole window, and of that the part where the mark is.
            string wholeShot = Path.Combine(suite.Evidence, "window-light.png"); await World.ShotAsync(main, wholeShot);
            var markDrawn = Frames.Part(wholeShot, main, logo); var inBand = Frames.Colours(markDrawn); var held = Frames.Colours(picture);
            suite.Check(logo.In(root) is { Bottom: <= 48, Width: 20, Height: 20 } && inBand.Blue > inBand.All / 6 && inBand.Warm == 0 && held.Blue > held.All / 3 && held.Warm == 0, "the mark in the title band is the blue envelope of the new icon, with nothing amber left in it", $"drawn: {inBand.Blue} of {inBand.All} pixels blue, {inBand.Warm} amber; the picture it is drawn from: {held.Blue} of {held.All} blue, {held.Warm} amber");
            suite.Check(picture.PixelWidth >= need - .5 && picture.PixelWidth < need * 2, "and it is drawn from the picture the icon holds for that size, not from a smaller one enlarged", $"a picture of {picture.PixelWidth} for {need:0.#} pixels");
            FoundationChecks.Save(Frames.Enlarged(markDrawn, 8), Path.Combine(suite.Evidence, "window-mark.png"));

            // ---- The band still moves the window ----
            var calendar = World.ById<Button>(main, "Tab.Calendar").In(root);
            int before = Hit(main, (calendar.Right + at.Left) / 2, 24), after = Hit(main, at.Right + 60, 24), over = Hit(main, at.Left + 60, 24), tab = Hit(main, calendar.Left + 20, 24), mark = Hit(main, 20, 24);
            suite.Check(before == 2 && after == 2 && mark == 2, "the empty band on both sides of the field, and the mark, move the window", $"{before} {after} {mark}");
            suite.Check(over == 1 && tab == 1, "the field and the tabs take clicks instead", $"{over} {tab}");
            // From a window that is smaller than any screen, so that there is always something to fill.
            main.Width = 960; main.Height = 640; await World.SettleAsync(250); at = field.In(root);
            SendMessage(new WindowInteropHelper(main).Handle, 0xA3, 2, Where(main, at.Right + 40, 24)); await World.SettleAsync(400); bool filled = main.WindowState == WindowState.Maximized; double screen = root.ActualWidth; var wide = field.In(root);
            if (filled) { SendMessage(new WindowInteropHelper(main).Handle, 0xA3, 2, Where(main, wide.Right + 40, 24)); await World.SettleAsync(400); }
            suite.Check(filled && screen > 960 && main.WindowState == WindowState.Normal && Math.Abs(main.ActualWidth - 960) < 1, "a double click on the empty band fills the screen, and another brings the window back", $"{filled} {screen:0} {main.WindowState} {main.ActualWidth:0}");
            main.WindowState = WindowState.Normal; main.Width = 1440; main.Height = 900; await World.SettleAsync(250); at = field.In(root);

            // ---- The search itself ----
            var clear = World.ById<Button>(main, "Search.Clear"); var refine = World.ById<Button>(main, "Search.Refine");
            suite.Check(!clear.IsVisible && refine.IsVisible && field.IsAncestorOf(refine) && field.IsAncestorOf(clear), "the filter builder is inside the field, and an empty field offers nothing to clear");
            // Two fields with a funnel are in sight at once. Each funnel says what it filters, so the one in the title bar names all mail.
            suite.Check(refine.ToolTip is string tip && tip.Contains("all mail", StringComparison.Ordinal) && System.Windows.Automation.AutomationProperties.GetName(refine).Contains("all mail", StringComparison.Ordinal), "and its funnel says that it filters the search of all mail, not the list", refine.ToolTip as string);
            var began = main.Place.Scope; main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope is { Kind: ScopeKind.Search, Query: "page" } && main.Rows.Count > 0, "results"); await World.SettleAsync(200);
            int everywhere = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("page"), BoxFilter.All, default)).Rows.Count, here = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("page", began), BoxFilter.All, default)).Rows.Count;
            suite.Check(main.Rows.Count == everywhere && everywhere > here && main.Place.Scope.Within == null && main.ListSummary.Contains("in all mail", StringComparison.Ordinal) && clear.IsVisible, "typed while a subject is open, it still searches all mail", $"{main.Rows.Count} shown, {everywhere} in all mail, {here} in the subject. {main.ListSummary}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-search-light.png"));
            World.Click(main.Refine().OfType<MenuItem>().First(i => i.Header as string == "From…")); await World.SettleAsync(80);
            suite.Check(main.Query.Text == "page from:" && main.Query.CaretIndex == main.Query.Text.Length, "the filter builder adds a term and leaves the caret where its value goes", main.Query.Text);
            World.Key(main.Query, Key.Escape); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "the subject again"); await World.SettleAsync(200);
            suite.Check(main.Query.Text == "" && main.ListTitle == Mail.Route && !clear.IsVisible, "Esc empties the field and returns to where the search began", $"{main.Query.Text} {main.ListTitle}");

            // ---- Back and Forward ----
            var toggle = World.ById<Button>(main, "Nav.Sidebar"); var create = main.CommandButton(MailCommand.New); double creates = create.In(root).Left;
            suite.Check(!w.Desk.Pref.ShowBackForward && !main.BackButton.IsVisible && !main.ForwardButton.IsVisible && World.All<Button>(bar).Where(b => b.IsVisible).OrderBy(b => b.In(root).Left).Skip(3).First() == create, "Back and Forward are not shown unless asked for: New mail follows the accounts button, the sidebar button and Get new mail");
            await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(100);
            Extra(main.List, MouseButton.XButton1); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "the way back"); await World.SettleAsync(150);
            Extra(main.List, MouseButton.XButton2); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest, "the way forward"); await World.SettleAsync(150);
            suite.Check(true, "the mouse's own Back and Forward buttons travel all the same");
            // As in a browser and in Foldera: from the list, from a field, from inside the open email, and from a draft.
            const int alt = 0x12; bool AltLeft(UIElement at) => FoundationChecks.Sys(at, Key.Left, false, alt); bool AltRight(UIElement at) => FoundationChecks.Sys(at, Key.Right, false, alt);
            Task Back(string way) => World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "the way back " + way); Task Ahead(string way) => World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest, "the way forward " + way);
            suite.Check(AltLeft(main.List), "Alt+Left is Correspo's own and never reaches Windows"); await Back("with Alt+Left"); await World.SettleAsync(150); AltRight(main.List); await Ahead("with Alt+Right"); await World.SettleAsync(150);
            main.Query.Focus(); AltLeft(main.Query); await Back("from a field"); await World.SettleAsync(150); AltRight(main.Query); await Ahead("from a field"); await World.SettleAsync(150);
            foreach (var from in new[] { MainWindow.PressFrom.Reader, MainWindow.PressFrom.Editor }) { suite.Check(main.Press(Key.Left, ModifierKeys.Alt, from), $"Alt+Left works from the {(from == MainWindow.PressFrom.Reader ? "open email" : "text of a draft")}"); await Back("from " + from); await World.SettleAsync(150); main.Press(Key.Right, ModifierKeys.Alt, from); await Ahead("from " + from); await World.SettleAsync(150); }
            main.Press(Key.Left, ModifierKeys.Alt, MainWindow.PressFrom.Reader, true); FoundationChecks.Sys(main.List, Key.LeftAlt, false, alt); FoundationChecks.Sys(main.List, Key.LeftAlt, true); FoundationChecks.Sys(main.List, Key.Left, false, alt, 0x11, 0xA2); FoundationChecks.Sys(main.List, Key.Left, false, alt, 0x10, 0xA0); await World.SettleAsync(300);
            suite.Check(main.Place.Scope.Kind == ScopeKind.Latest, "a key that is held down goes one step only, and Alt alone, Ctrl+Alt+Left and Shift+Alt+Left go nowhere", main.Place.Scope.Kind.ToString());
            w.Desk.Pref.ShowBackForward = true; w.Desk.Restyle(); await World.SettleAsync(250);
            Rect t = World.ById<Button>(main, "Nav.Sync").In(root), b = main.BackButton.In(root), f = main.ForwardButton.In(root);
            suite.Check(main.BackButton.IsVisible && main.ForwardButton.IsVisible && Math.Abs(b.Left - t.Right - 4) < .5 && Math.Abs(f.Left - b.Right - 4) < .5 && create.In(root).Left > f.Right, "with the preference on they stand after Get new mail", $"{t.Right:0} {b.Left:0} {f.Left:0} {create.In(root).Left:0}");
            World.Click(main.BackButton); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "Back"); await World.SettleAsync(150); bool onward = main.ForwardButton.IsEnabled;
            World.Click(main.ForwardButton); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest, "Forward"); await World.SettleAsync(150);
            suite.Check(onward && !main.ForwardButton.IsEnabled && main.BackButton.IsEnabled, "and travel through the same history, which ends where it ended before");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-backforward-light.png"));
            w.Desk.Pref.ShowBackForward = false; w.Desk.Restyle(); await World.SettleAsync(250);
            suite.Check(!main.BackButton.IsVisible && Math.Abs(create.In(root).Left - creates) < .5, "turned off again, they leave no gap behind");
            await main.SubjectAsync("route 03", Mail.Route); read = main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"); await main.OpenAsync(read); main.SubjectQuery.Text = ""; await World.SettleAsync(200);

            // ---- The command bar ----
            main.Width = 1920; main.Height = 1040; await World.SettleAsync(300);
            suite.Equal("Nav.Accounts Nav.Sidebar Nav.Sync Command.New Command.Reply Command.ReplyAll Command.Forward Command.Delete Command.Archive Command.Move Command.Flag Command.ToggleRead Command.Categorise Command.Undo Command.More Command.Settings",
                string.Join(' ', World.All<Button>(bar).Where(x => x.IsVisible).OrderBy(x => x.In(root).Left).Select(Frames.IdOf)), "the bar reads: accounts, sidebar, Get new mail, New mail, reply, organise, mark, Undo, and at the right end More, Settings");
            Rect R(MailCommand c) => main.CommandButton(c).In(root);
            suite.Check(Every.All(c => main.CommandButton(c) is { ActualHeight: 36, Padding: { Left: 12, Right: 12 } }), "command buttons are 36 high with 12 at each side", string.Join(' ', Every.Select(c => $"{main.CommandButton(c).ActualHeight:0}/{main.CommandButton(c).Padding.Left:0}")));
            suite.Check(Math.Abs(R(MailCommand.ReplyAll).Left - R(MailCommand.Reply).Right - 4) < .01 && Math.Abs(R(MailCommand.Delete).Left - R(MailCommand.Forward).Right - 16) < .01 && Math.Abs(R(MailCommand.Undo).Left - R(MailCommand.Categorise).Right - 16) < .01, "with 4 between buttons and 16 between groups", $"{R(MailCommand.ReplyAll).Left - R(MailCommand.Reply).Right} {R(MailCommand.Delete).Left - R(MailCommand.Forward).Right}");
            var parts = ((StackPanel)main.CommandButton(MailCommand.Reply).Content).Children.Cast<FrameworkElement>().ToList();
            suite.Check(Math.Abs(parts[1].In(root).Left - parts[0].In(root).Right - 12) < .01, "and 12 between an icon and its label", $"{parts[1].In(root).Left - parts[0].In(root).Right}");
            var ends = new[] { "Nav.Sidebar", "Nav.Sync", "Command.More", "Command.Settings" }.Select(id => World.ById<Button>(main, id)).ToList();
            suite.Check(ends.All(e => e is { ActualWidth: 32, ActualHeight: 32 }) && root.ActualWidth - ends[^1].In(root).Right is >= 8 and <= 16 && World.All<System.Windows.Shapes.Path>(create).Count() == 1, "icon buttons are 32 square, none touches the edge, and New mail is an envelope with a plus");

            // ---- Every size, light and dark ----
            foreach (var (width, height) in new[] { (1920d, 1040d), (1440, 900), (1180, 760), (960, 640), (720, 480) })
            {
                main.Width = width; main.Height = height; await World.SettleAsync(250); string size = $"{width:0} × {height:0}";
                string wrong = Bar(main); suite.Check(wrong.Length == 0, size + ": labels go before buttons do and group by group, nothing overlaps, and what left the bar is at the top of More", wrong);
                wrong = Band(main, 240); suite.Check(wrong.Length == 0, size + ": the search field is at least 240 wide, clear of the tabs, with room left to take the window by", wrong);
                if (width >= 1440) suite.Check(main.Moved.Length == 0 && Every.Where(c => root.ActualWidth >= 1520 || !(c is MailCommand.Undo or MailCommand.Flag or MailCommand.ToggleRead or MailCommand.Categorise)).All(main.CaptionShown) && field.ActualWidth == 520, size + ": every command is on the bar with its label, those of Undo and the marks being the first to go, and the field is 520 wide", $"{string.Join(' ', main.Moved)} {string.Join(' ', Every.Where(c => !main.CaptionShown(c)))} {field.ActualWidth:0} in {root.ActualWidth:0}");
                if (width == 720) suite.Check(main.Moved.Length > 0 && !Every.Any(main.CaptionShown) && !main.Moved.Contains(MailCommand.New), size + ": the bar is short of room, so its last commands are in More and New mail stays", $"moved {string.Join(' ', main.Moved)}; named {string.Join(' ', Every.Where(main.CaptionShown))}; {root.ActualWidth:0} wide");
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-{width:0}-light.png"));
                await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-{width:0}-dark.png")); await Frames.ThemeAsync(w, "Light");
            }

            // ---- A command in More still works ----
            w.Desk.Pref.ShowBackForward = true; w.Desk.Restyle(); await World.SettleAsync(250);
            suite.Check(main.Moved.Contains(MailCommand.ToggleRead) && Bar(main).Length == 0 && Band(main, 240).Length == 0, "at 720 Back and Forward take their room from the last commands, and those are in More too", string.Join(' ', main.Moved) + " " + Bar(main));
            var chosen = (MessageItem)main.List.SelectedItem!; bool unread = chosen.Header.Unread;
            World.Click(main.More().OfType<MenuItem>().First(i => Frames.IdOf(i) is "Menu.MarkRead" or "Menu.MarkUnread")); await World.UntilAsync(() => main.Rows.First(r => r.Key == chosen.Key).Header.Unread != unread, "the mark", 5);
            suite.Check(true, "a command that moved into More works from there");
            w.Desk.Pref.ShowBackForward = false; w.Desk.Restyle(); await World.SettleAsync(200);

            // ---- Large text ----
            FrameWindow.ForcedTextScale = 1.5; main.Rescale();
            foreach (double width in new[] { 1440d, 960, 720 })
            {
                // Tall enough for the email to keep some room: a reader with none can't be pictured.
                main.Width = width; main.Height = Math.Max(700, width * .66); await World.SettleAsync(350);
                string wrong = Bar(main) + Band(main, width > 720 ? 240 : 200); suite.Check(wrong.Length == 0 && field.ActualHeight == 32, $"150% text at {width:0}: both bars keep everything in reach", wrong + $" in {root.ActualWidth:0}");
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-text-150-{width:0}-light.png"));
            }
            await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-text-150-720-dark.png")); await Frames.ThemeAsync(w, "Light");
            FrameWindow.ForcedTextScale = null; main.Rescale(); main.Width = 1440; main.Height = 900; await World.SettleAsync(300);

            // ---- The smallest window, and a low one ----
            var area = SystemParameters.WorkArea; int sides = 0;
            foreach (double scale in new[] { 1, 1.5, 2 })
            {
                // Asked for at the size the fault was seen at, 720 by 475 with 150% text. A window never gets smaller than it may be.
                FrameWindow.ForcedTextScale = scale == 1 ? null : scale; main.Rescale(); main.Width = 720; main.Height = 475; await World.SettleAsync(350);
                double body = main.Reader.Body.ActualHeight, rows = main.List.ActualHeight;
                suite.Check(main.ActualHeight >= Math.Min(area.Height, 460 * scale) - 1 && main.Reader.Body.IsVisible && body >= 96 && rows >= Metric.MessageRow, $"{scale:P0} text in the smallest window: the email keeps room to be read, and the list a whole row", $"window {main.ActualWidth:0} × {main.ActualHeight:0}, email {body:0}, list {rows:0}");
                if (body > 0) await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-least-{scale * 100:0}-light.png"));
                // As wide as the screen and as low as a window may be: where the sidebar shows, its links give way before its subjects do.
                main.Width = area.Width; main.Height = 1; await World.SettleAsync(350);
                bool side = main.SidePane.IsVisible; var pane = main.SidePane; double subjects = main.SubjectList.ActualHeight, sought = side ? main.SubjectFrame.In(pane).Bottom : 0, list = side ? main.SubjectList.In(pane).Top : 0; if (side) sides++;
                body = main.Reader.Body.ActualHeight; rows = main.List.ActualHeight;
                suite.Check(body >= 96 && rows >= Metric.MessageRow && (!side || subjects >= 2 * Metric.SubjectRow && sought <= list + .5 && list + subjects <= pane.ActualHeight + .5), $"{scale:P0} text in a wide window as low as it may be: every pane keeps room, and the sidebar two subjects under their search field", $"window {main.ActualWidth:0} × {main.ActualHeight:0}, email {body:0}, list {rows:0}, sidebar {(side ? $"with {subjects:0} for subjects from {list:0}, field to {sought:0}, in {pane.ActualHeight:0}" : "not shown")}");
                if (body > 0 && scale < 2) await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-low-{scale * 100:0}-light.png"));
            }
            suite.Check(sides >= 2, "and the sidebar was there to be looked at, at two text sizes at least", sides.ToString());
            FrameWindow.ForcedTextScale = null; main.Rescale(); main.Width = 1440; main.Height = 900; await World.SettleAsync(300);
            var linkView = World.All<ScrollViewer>(main.SidePane).First();
            suite.Check(linkView.ScrollableHeight == 0 && World.ById<Button>(main, "Go.Latest").In(main.SidePane).Top >= 0 && World.ById<Button>(main, "Go.Folders").In(main.SidePane).Bottom <= main.SubjectFrame.In(main.SidePane).Top, "in a window of ordinary height every link of the sidebar is in view, with nothing to scroll", $"{linkView.ScrollableHeight:0} to scroll");

            // ---- Compact ----
            w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(300);
            suite.Check(main.BandHeight == 42 && bar.ActualHeight == 40 && main.CommandButton(MailCommand.Reply).ActualHeight == 32 && field.ActualHeight == 28 && Bar(main).Length == 0 && Band(main, 240).Length == 0, "Compact brings the earlier sizes back: 42, 40, buttons of 32 and a field of 28", $"{main.BandHeight} {bar.ActualHeight} {main.CommandButton(MailCommand.Reply).ActualHeight} {field.ActualHeight} {Bar(main)}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-compact-light.png"));
            w.Desk.Pref.Compact = false; w.Desk.Restyle(); await World.SettleAsync(300);
            suite.Check(main.BandHeight == 48 && bar.ActualHeight == 48 && field.ActualHeight == 32, "and leaving Compact brings the roomy ones back at once");

            // ---- Many drafts ----
            var every = World.ById<Button>(main, "Tab.All"); int made = 0; bool early = true;
            foreach (var title in new[] { "Cove Energy annual report, corrections to pages 14 to 22", "Weekly status", "Translation schedule for the Arabic edition, second round", "Budget", "Photography brief for the site visit in March", "Note", "Printer proofs: sign-off list and delivery dates", "Cover options" })
            {
                var last = main.Compose; World.Click(create); var view = await main.ComposerAsync(last); view.SubjectBox.Text = title; await World.SettleAsync(80);
                if (++made == 2) early = !every.IsVisible && !main.Tabs.Overflows && field.ActualWidth > 240;
            }
            var tabs = main.Drafts.Select(d => d.Tab).ToList(); var mail = World.ById<Button>(main, "Tab.Mail");
            string Drafts(double least, bool whole = true)
            {
                var bad = new List<string>(); var strip = main.Tabs.In(root); var open = main.Drafts.First(d => d.View == main.Compose).Tab.In(root);
                // A strip with no room for one whole tab shows none, and the list of drafts stands in for all of them.
                if (strip.Width < 1 && !whole) { if (!every.IsVisible) bad.Add("no tab and no list of drafts"); }
                else if (open.Left < strip.Left - .5 || open.Right > strip.Right + .5) bad.Add($"the open draft's tab is out of sight: {open.Left:0}–{open.Right:0} in {strip.Left:0}–{strip.Right:0}");
                foreach (var x in tabs.Where(x => x.ActualWidth < TabStrip.Least - 20 && Frames.Cut(Title(x)))) bad.Add($"a tab of {x.ActualWidth:0} is cut short");
                if (tabs.Any(x => x.ActualWidth > 260)) bad.Add("a tab is wider than a tab should be");
                if (main.Tabs.Overflows != every.IsVisible) bad.Add("the list of drafts is shown when all tabs are, or missing when some are not");
                if (every.IsVisible && (every.In(root).Left < strip.Right - .5 || every.In(root).Right > field.In(root).Left - Space.X3 + .5 || Hit(main, every.In(root).Left + 16, 24) != 1)) bad.Add("the list of drafts has no place of its own");
                return string.Join("; ", bad) + Band(main, least);
            }
            suite.Check(early, "two drafts have their tabs side by side, with no list and a field wider than 240");
            var closes = tabs.Select(x => World.All<Button>(x).Single()).ToList(); var shared = (Style)Application.Current.FindResource("Icon");
            string Closes() => string.Join("; ", tabs.Zip(closes).SelectMany(p =>
            {
                var place = p.Second.In(p.First); var bad = new List<string>();
                if (!ReferenceEquals(p.Second.Style, shared)) bad.Add("not the shared icon button");
                if (place.Width < 24 || place.Height < 24) bad.Add($"only {place.Width:0} × {place.Height:0} to hit");
                if (place.Left < 0 || place.Top < 0 || place.Right > p.First.ActualWidth + .5 || place.Bottom > p.First.ActualHeight + .5) bad.Add($"outside its tab: {place.Left:0}–{place.Right:0} in {p.First.ActualWidth:0}");
                if (p.Second.ToolTip is not string { Length: > 0 } || AutomationProperties.GetName(p.Second).Length == 0) bad.Add("no tool tip");
                if (!Frames.Glyph(p.Second, Icons.Close)) bad.Add("no cross");
                return bad;
            }).Distinct());
            suite.Check(closes.Count == 8 && Closes().Length == 0, "the button that closes a draft's tab is the shared icon button with a cross: at least 24 to hit each way, inside its tab, with a tool tip", Closes());
            foreach (double width in new[] { 1440d, 960, 720 })
            {
                main.Width = width; main.Height = width * .625; await World.SettleAsync(300);
                // At 720 one whole tab is worth more than the last of the field's 240.
                string wrong = Drafts(width > 720 ? 240 : 200); suite.Check(wrong.Length == 0 && tabs.Count == 8, $"eight drafts at {width:0}: the field keeps {(width > 720 ? 240 : 200)}, the open draft's tab is in view, and Mail and Calendar stay in reach", wrong + $" field {field.ActualWidth:0}");
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"window-drafts-{width:0}-light.png"));
                if (width == 1440) suite.Check(!main.TabsIconsOnly && Pointed(mail) == null && tabs.Any(x => Frames.Cut(Title(x)) && Pointed(x) as string == AutomationProperties.GetName(x)) && tabs.Any(x => !Frames.Cut(Title(x)) && Pointed(x) == null), "a title that is cut short ends in an ellipsis and can be read by pointing at it, and a whole one says nothing twice");
                if (width == 720) suite.Check(main.TabsIconsOnly && Pointed(mail) as string == "Mail" && main.Tabs.Hidden == (true, false), "when nothing else can give way Mail and Calendar keep their icons and say their names, and the tabs out of sight fade at that end", $"{main.TabsIconsOnly} {Pointed(mail)} {main.Tabs.Hidden}");
            }
            await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-drafts-720-dark.png")); await Frames.ThemeAsync(w, "Light");
            var listed = main.EveryDraft().OfType<MenuItem>().ToList();
            suite.Check(every.IsVisible && listed.Count == 8 && listed.Select(i => i.Header as string).SequenceEqual(main.Drafts.Select(d => d.Title)) && listed.Count(i => i.IsChecked) == 1 && listed[^1].IsChecked, "tabs that are out of sight are all in the list of drafts, with the open one marked", string.Join(" | ", listed.Select(i => i.Header)));
            World.Click(listed[2]); await World.UntilAsync(() => main.Compose == main.Drafts[2].View, "the third draft"); await World.SettleAsync(250); var third = tabs[2].In(root); var room = main.Tabs.In(root);
            suite.Check(third.Left >= room.Left - .5 && third.Right <= room.Right + .5 && main.EveryDraft().OfType<MenuItem>().ElementAt(2).IsChecked, "a draft chosen from the list opens, and its tab comes into view", $"{third.Left:0}–{third.Right:0} in {room.Left:0}–{room.Right:0}");
            World.Click(tabs[0]); await World.SettleAsync(250); var first = tabs[0].In(root); room = main.Tabs.In(root);
            suite.Check(main.Compose == main.Drafts[0].View && first.Left >= room.Left - .5 && first.Right <= room.Right + .5, "a tab that is chosen comes into view", $"{first.Left:0}–{first.Right:0} in {room.Left:0}–{room.Right:0}");
            FrameWindow.ForcedTextScale = 1.5; main.Rescale(); main.Width = 720; main.Height = 700; await World.SettleAsync(350);
            string tight = Drafts(TitleRow.Tight, false) + Bar(main); suite.Check(tight.Length == 0, "eight drafts at 150% text in the smallest window: the field stays wide enough to type in, every draft is in the list, and no command is lost", tight + $" field {field.ActualWidth:0} in {root.ActualWidth:0}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-drafts-text-150-light.png"));
            // The smallest window keeps no tab in view, so the crosses are looked at in a wider one: at 150% text, and then in Compact.
            int InView() => tabs.Count(x => x.IsVisible && x.In(main.Tabs) is var spot && spot.Left >= -.5 && spot.Right <= main.Tabs.ActualWidth + .5);
            main.Width = 1440; await World.SettleAsync(350);
            suite.Check(InView() >= 1 && Closes().Length == 0, "and the closing buttons keep their size and place at 150% text, with a tab in view", $"{InView()} tabs in view. {Closes()}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-drafts-text-150-1440-light.png"));
            FrameWindow.ForcedTextScale = null; main.Rescale(); main.Height = 900; w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(350);
            suite.Check(InView() >= 3 && Closes().Length == 0, "and in Compact", $"{InView()} tabs in view. {Closes()}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-drafts-compact-light.png"));
            await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "window-drafts-compact-dark.png")); await Frames.ThemeAsync(w, "Light");
            w.Desk.Pref.Compact = false; w.Desk.Restyle(); await World.SettleAsync(300);
            int count = main.Drafts.Count; World.Click(closes[^1]); await World.UntilAsync(() => main.Drafts.Count == count - 1, "the draft's tab to close", 8);
            suite.Check(main.Drafts.Count == 7 && !main.Tabs.Children.Contains(tabs[^1]), "a click on it closes that draft's tab and no other");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
        finally { FrameWindow.ForcedTextScale = null; }
    }
}

/// <summary>The command bar at every width a window can have, at three text sizes, in both themes and both spacings, and directly after each of them changes.
/// No two buttons may ever share a place or leave the window, and the same room must always end in the same bar, however the window came to it.</summary>
/// <param name="size">The text size this part walks through every width. Without one it is the part for what remains. Four parts, so they can run side by side.</param>
abstract class CommandBarChecks(double? size) : IChecks
{
    public string Area => size is { } s ? $"Command bar {s * 100:0}" : "Command bar";
    public int Minimum => size == null ? 4 : 8;
    public int Order => 22;
    public TimeSpan Limit => TimeSpan.FromMinutes(8);

    /// <summary>The moment the window has finished laying itself out, with no waiting after it: what a person sees directly after a change.</summary>
    /// <remarks>A window that lays itself out again and again never gets there. It fails here, with its size, instead of taking the whole area with it.</remarks>
    static async Task Idle()
    {
        try { await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle).Task.WaitAsync(TimeSpan.FromSeconds(12 * Suite.Patience)); }
        catch (TimeoutException)
        {
            var main = Application.Current.Windows.OfType<MainWindow>().First(); var moves = new List<string>();
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, e) => { var f = (FrameworkElement)s; moves.Add($"{f.GetType().Name} {System.Windows.Automation.AutomationProperties.GetAutomationId(f)}{(f is TextBlock b ? "\"" + b.Text[..Math.Min(20, b.Text.Length)] + "\"" : "")} {e.PreviousSize.Width:0.#}x{e.PreviousSize.Height:0.#} to {e.NewSize.Width:0.#}x{e.NewSize.Height:0.#}"); }), true);
            var work = new Dictionary<string, int>(); void Count(object? s, System.Windows.Threading.DispatcherHookEventArgs e) { string name = e.Operation.Priority + " " + typeof(System.Windows.Threading.DispatcherOperation).GetProperty("Name", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation); work[name] = work.GetValueOrDefault(name) + 1; }
            main.Dispatcher.Hooks.OperationStarted += Count; await Task.Delay(500); main.Dispatcher.Hooks.OperationStarted -= Count;
            throw new TimeoutException($"The window never comes to rest at {main.Width:0} by {main.Height:0} with {FrameWindow.ForcedTextScale ?? 1:P0} text. In half a second {moves.Count} sizes changed: {string.Join("; ", moves.GroupBy(m => m).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Count() + "x " + g.Key))}. Work: {string.Join("; ", work.OrderByDescending(w => w.Value).Take(8).Select(w => w.Value + "x " + w.Key))}");
        }
    }
    /// <summary>For every command whether it shows its label, only its icon, or has moved into More.</summary>
    static string Shape(MainWindow main) { var moved = main.Moved; return string.Concat(ShellChecks.Every.Select(c => moved.Contains(c) ? '-' : main.CaptionShown(c) ? 'L' : 'i')); }
    static string Few(List<string> wrong) => wrong.Count == 0 ? "" : $"{wrong.Count} widths, the first: " + string.Join(" | ", wrong.Take(4));

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "commandbar", prefs: p => p.Theme = "Light"); var main = w.Main; var root = main.Root(); await w.IndexedAsync();
        try
        {
            await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas")); main.SubjectQuery.Text = ""; await World.SettleAsync(200);
            var area = SystemParameters.WorkArea; double widest = Math.Floor(area.Width); main.Left = area.Left; main.Top = area.Top; main.Height = Math.Min(900, area.Height);
            var pref = w.Desk.Pref; var watch = System.Diagnostics.Stopwatch.StartNew(); int sizes = 0, changes = 0;
            async Task<string> LookAsync(string theme, bool compact) { pref.Theme = theme; pref.Compact = compact; w.Desk.Restyle(); changes++; await Idle(); return ShellChecks.Places(main); }

            foreach (double scale in size is { } mine ? new[] { mine } : [])
            {
                FrameWindow.ForcedTextScale = scale == 1 ? null : scale; main.Rescale(); main.Width = widest; await World.SettleAsync(300);
                string text = $"{scale:P0} text"; int least = (int)Math.Ceiling(main.MinWidth), most = (int)widest;
                suite.Check(Math.Abs(main.ActualWidth - widest) < 1 && Math.Abs(root.ActualWidth * scale - widest) < 2, text + ": the window is as wide as the screen and its content fills it", $"{main.ActualWidth:0} and {root.ActualWidth * scale:0} of {widest:0}");

                // ---- Every width, narrowing and then widening ----
                var shapes = new Dictionary<int, string>(); var narrowing = new List<string>(); var widening = new List<string>(); var differs = new List<string>();
                for (int width = most; width >= least; width--) { main.Width = width; await Idle(); sizes++; if (ShellChecks.Places(main) is { Length: > 0 } bad) narrowing.Add($"{width}: {bad}"); shapes[width] = Shape(main); }
                suite.Check(narrowing.Count == 0, text + $", every width from {most} down to {least}: each button keeps a place of its own inside the window, and no label is cut", Few(narrowing));
                // Where the bar changes, and the width just before it: the places where a wrong sum shows first.
                var turns = Enumerable.Range(least, most - least).Where(x => shapes[x] != shapes[x + 1]).SelectMany(x => new[] { x, x + 1 }).ToList();
                if (await LookAsync("Dark", false) is { Length: > 0 } dark) widening.Add($"{least} turned dark: {dark}");
                for (int width = least; width <= most; width++)
                {
                    main.Width = width; await Idle(); sizes++; if (ShellChecks.Places(main) is { Length: > 0 } bad) widening.Add($"{width}: {bad}");
                    if (Shape(main) != shapes[width]) differs.Add($"{width}: {Shape(main)} widening in the dark theme, {shapes[width]} narrowing in the light one");
                }
                if (await LookAsync("Light", false) is { Length: > 0 } light) widening.Add($"{most} turned light: {light}");
                suite.Check(widening.Count == 0, text + $", every width from {least} up to {most} in the dark theme: the same", Few(widening));
                suite.Check(differs.Count == 0, text + ": a width shows the same labels and buttons whether the window grew or shrank to it, in either theme", Few(differs));
                var back = Enumerable.Range(least, most - least).Where(x => shapes[x].Zip(shapes[x + 1]).Any(c => "-iL".IndexOf(c.First) > "-iL".IndexOf(c.Second))).Select(x => $"{x}: {shapes[x]} then {shapes[x + 1]}").ToList();
                suite.Check(turns.Count >= 6 && back.Count == 0, text + ": more room only ever brings labels and buttons back, never takes one away", $"{turns.Count / 2} turns. " + Few(back));

                // ---- Theme and spacing changed at a width, looked at directly afterwards ----
                var after = new List<string>(); var other = new List<string>(); var compact = new Dictionary<int, string>();
                foreach (int width in turns.Concat(Enumerable.Range(0, (most - least) / 48 + 1).Select(i => least + i * 48)).Append(most).Distinct().OrderBy(x => x))
                {
                    main.Width = width; await Idle();
                    void Note(string what, string bad, string? expected) { if (bad.Length > 0) after.Add($"{width} {what}: {bad}"); else if (expected != null && Shape(main) != expected) other.Add($"{width} {what}: {Shape(main)}, not {expected}"); }
                    Note("dark", await LookAsync("Dark", false), shapes[width]);
                    Note("dark and compact", await LookAsync("Dark", true), null); compact[width] = Shape(main);
                    Note("light and compact", await LookAsync("Light", true), compact[width]);
                    Note("light again", await LookAsync("Light", false), shapes[width]);
                    if (ShellChecks.Bar(main) is { Length: > 0 } wrong) after.Add($"{width}: {wrong}");
                }
                suite.Check(after.Count == 0, text + ": directly after a change of theme or spacing, at every width where the bar changes and every 48 between, each button has its place", Few(after));
                suite.Check(other.Count == 0, text + ": a theme changes no label and no button, and going back to roomy spacing brings the roomy bar back", Few(other));
            }

            void Finish() { suite.Metric("Command bar sweep", $"{sizes} widths and {changes} changes in {watch.Elapsed.TotalSeconds:0} s"); suite.Equal(0, World.Unhandled.Count, "no unhandled errors"); }
            if (size != null) { Finish(); return; }

            // ---- Text size changed at a width ----
            FrameWindow.ForcedTextScale = 2; main.Rescale(); int from = (int)Math.Ceiling(main.MinWidth); var sized = new List<string>(); var kept = new Dictionary<(int, double), string>();
            foreach (int width in Enumerable.Range(0, ((int)widest - from) / 40 + 1).Select(i => from + i * 40).Append((int)widest))
                foreach (double scale in new[] { 1, 1.5, 2, 1.5, 1, 2 })
                {
                    FrameWindow.ForcedTextScale = scale == 1 ? null : scale; main.Rescale(); main.Width = width; await Idle(); changes++;
                    if (ShellChecks.Places(main) is { Length: > 0 } bad) sized.Add($"{width} at {scale:P0}: {bad}");
                    else if (kept.TryGetValue((width, scale), out var before) && before != Shape(main)) sized.Add($"{width} at {scale:P0}: {Shape(main)}, and {before} the first time");
                    kept[(width, scale)] = Shape(main);
                }
            suite.Check(sized.Count == 0, "directly after a change of text size the bar fits the room that is left, and a size reached twice shows the same bar", Few(sized));

            // ---- Back and Forward take their room at any width ----
            FrameWindow.ForcedTextScale = null; main.Rescale(); var arrows = new List<string>();
            foreach (int width in Enumerable.Range(0, ((int)widest - 720) / 40 + 1).Select(i => 720 + i * 40))
            {
                main.Width = width; await Idle(); string before = Shape(main);
                pref.ShowBackForward = true; w.Desk.Restyle(); await Idle(); changes++; if (ShellChecks.Bar(main) is { Length: > 0 } bad) arrows.Add($"{width} with the arrows: {bad}");
                pref.ShowBackForward = false; w.Desk.Restyle(); await Idle(); changes++; if (ShellChecks.Places(main) is { Length: > 0 } gone) arrows.Add($"{width} without them: {gone}"); else if (Shape(main) != before) arrows.Add($"{width}: {Shape(main)} afterwards, {before} before");
            }
            suite.Check(arrows.Count == 0, "Back and Forward shown and hidden again at every 40 of width: the bar makes room and takes it back", Few(arrows));

            // ---- These checks do see a bar that is too full ----
            main.Width = 720; await Idle();
            foreach (var c in ShellChecks.Every) { var b = main.CommandButton(c); b.Visibility = Visibility.Visible; foreach (var part in ((StackPanel)b.Content).Children.OfType<TextBlock>()) part.Visibility = Visibility.Visible; }
            await Idle(); string full = ShellChecks.Places(main);
            w.Desk.Restyle(); await Idle();
            suite.Check(full.Contains("lies over", StringComparison.Ordinal) && ShellChecks.Bar(main).Length == 0, "a bar filled by force with every label at 720 is seen to overlap, and the next restyle fits it again", (full.Length > 240 ? full[..240] : full) + " | " + ShellChecks.Bar(main));
            Finish();
        }
        finally { FrameWindow.ForcedTextScale = null; }
    }
}
sealed class CommandBarRest() : CommandBarChecks(null);
sealed class CommandBarAt100() : CommandBarChecks(1);
sealed class CommandBarAt150() : CommandBarChecks(1.5);
sealed class CommandBarAt200() : CommandBarChecks(2);

/// <summary>Version 0.2, the sidebar: a clock for Latest mail, a magnifier where subjects are searched, one button for their order, and rows with room to breathe that never grow a horizontal scroll bar.</summary>
sealed class SidebarChecks : IChecks
{
    public string Area => "Sidebar";
    public int Minimum => 28;
    public int Order => 23;

    static TextBlock Count(SubjectRowView row) => World.All<TextBlock>(row).Last();
    static List<SubjectRowView> Shown(MainWindow main) => World.All<SubjectRowView>(main.SubjectList).Where(r => r.IsVisible && r.ActualHeight > 0).ToList();
    static double Middle(FrameworkElement e, Visual root) { var r = e.In(root); return (r.Left + r.Right) / 2; }

    /// <summary>Everything that may go wrong in the sidebar at one width. Empty when nothing does.</summary>
    static string Wrong(MainWindow main)
    {
        var bad = new List<string>(); var pane = main.SidePane; var scroll = World.All<ScrollViewer>(main.SubjectList).First(); double inset = Metric.Compact ? 6 : 8, edge = pane.ActualWidth - inset;
        if (scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible || scroll.ExtentWidth > scroll.ViewportWidth + .5) bad.Add($"the subjects scroll sideways: {scroll.ExtentWidth:0} in {scroll.ViewportWidth:0}");
        var rows = Shown(main); if (rows.Count == 0) bad.Add("no subject is shown");
        foreach (var row in rows)
        {
            var count = Count(row); var at = count.In(pane);
            if (Frames.Cut(count) || at.Right > edge + .5 || at.Left < 0) { bad.Add($"the count {count.Text} is cut: {at.Left:0}–{at.Right:0} in {pane.ActualWidth:0}"); break; }
            if (World.All<TextBlock>(row).ElementAt(1).ActualWidth < 24) { bad.Add("a subject has no room for its name"); break; }
        }
        foreach (var link in World.All<Button>(pane).Where(b => b.IsVisible && Frames.IdOf(b).StartsWith("Go.", StringComparison.Ordinal)))
            foreach (var text in World.All<TextBlock>(link).Where(x => x.IsVisible && x.Text.Length > 0 && x.Text.All(char.IsDigit))) if (Frames.Cut(text) || text.In(pane).Right > edge + .5) bad.Add($"the count of {AutomationProperties.GetName(link)} is cut");
        foreach (var e in new FrameworkElement[] { main.OrderButton, main.SubjectFrame }) { var at = e.In(pane); if (at.Left < inset - .5 || at.Right > edge + .5 || at.Width < 60) bad.Add($"{Frames.IdOf(e)} {at.Left:0}–{at.Right:0} in {pane.ActualWidth:0}"); }
        var order = main.OrderButton; if (World.All<TextBlock>(order).Any(Frames.Cut)) bad.Add("the order button is cut");
        return string.Join("; ", bad);
    }

    public async Task RunAsync(Suite suite)
    {
        string profile;
        var w = await World.OpenAsync(suite, "sidebar", prefs: p => p.Theme = "Light");
        await using (w)
        {
            var main = w.Main; var root = main.Root(); profile = w.Profile; await w.IndexedAsync();
            try
            {
                await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas")); main.SubjectQuery.Text = ""; await World.SettleAsync(250);
                var pane = main.SidePane; Button Link(string id) => World.ById<Button>(main, "Go." + id);
                var links = new[] { "Latest", "Unread", "Sent", "Drafts", "Flagged" }.Select(Link).ToList(); var folders = Link("Folders"); var order = main.OrderButton; var search = main.SubjectFrame;

                // ---- Icons ----
                suite.Check(Frames.Glyph(links[0], Icons.Clock) && !Frames.Glyph(links[0], Icons.Mail), "Latest mail carries a clock");
                suite.Check(Frames.Glyph(search, Icons.Search) && !Frames.Glyph(search, Icons.Filter) && main.Shows("Search subjects"), "the field that searches subjects carries a magnifier, not a funnel");
                suite.Check(World.All<System.Windows.Shapes.Path>(main.CommandButton(MailCommand.New)).Count() == 1 && !Frames.Glyph(main.CommandButton(MailCommand.New), Icons.Edit), "New mail is an envelope with a plus, not a pencil");

                // ---- The place on show ----
                TextBlock Sign(Button b) => World.All<TextBlock>(b).First(); bool Lit(TextBlock t) => t.Foreground is SolidColorBrush s && s.Color == Palette.Of("Accent"); var chosen = World.All<SubjectRowView>(pane).Where(s => UI.Ancestor<ListBoxItem>(s)!.IsSelected).ToList();
                suite.Check(chosen.Count == 1 && Lit(chosen[0].Sign) && World.All<SubjectRowView>(pane).Except(chosen).All(s => !Lit(s.Sign)) && !links.Any(l => Lit(Sign(l))), "the folder of the subject on show has the accent, and nothing else in the pane has it");
                World.Click(links[1]); await World.SettleAsync(200); suite.Check(Lit(Sign(links[1])) && links.Count(l => Lit(Sign(l))) == 1 && World.All<TextBlock>(links[1]).Last().FontWeight == FontWeights.SemiBold && World.All<SubjectRowView>(pane).All(s => !Lit(s.Sign)), "so does the icon of Unread once that is on show"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "side-here.png"));
                await main.SubjectAsync("route 03", Mail.Route); main.SubjectQuery.Text = ""; await World.SettleAsync(250);

                // ---- The order of subjects ----
                async Task<bool> OrderedAsync(SubjectOrder by)
                {
                    var truth = SubjectItem.Group(await w.Desk.Work.Mailbox.SubjectsAsync(by, default), by == SubjectOrder.MostMessages).Select(s => s.Folder.Id).ToList(); var shown = main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder.Id).Take(12).ToList();
                    return shown.Count > 3 && truth.Where(shown.Contains).SequenceEqual(shown);
                }
                string Says() => string.Join(' ', World.All<TextBlock>(order).Select(x => x.Text));
                suite.Check(Says() == Icons.Sort + " Latest" && await OrderedAsync(SubjectOrder.LatestActivity), "the order button shows sort arrows and Latest, and the subject with the newest mail comes first", Says());
                suite.Check(((SolidColorBrush)order.Background).Color == UI.ColorOf(Palette.Hex("Field")).Color && World.All<Border>(order).First().CornerRadius.TopLeft == 8 && AutomationProperties.GetName(order).Contains("latest", StringComparison.Ordinal) && (order.ToolTip as string)?.Contains("Click for the most active first", StringComparison.Ordinal) == true, "it is a soft button with a radius of 8 that says what a click will do", $"{World.All<Border>(order).First().CornerRadius.TopLeft} {AutomationProperties.GetName(order)}");
                World.Click(order); await World.UntilAsync(() => Says() == Icons.Sort + " Activity", "Activity"); await World.SettleAsync(300);
                var busy = main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder.Count).ToList();
                suite.Check(w.Desk.Pref.SubjectOrder == SubjectOrder.MostMessages && await OrderedAsync(SubjectOrder.MostMessages) && busy.SequenceEqual(busy.OrderByDescending(c => c)) && busy[0] > busy[^1] && AutomationProperties.GetName(order).Contains("activity", StringComparison.Ordinal), "one click switches to Activity: the subject with the most messages comes first", $"{Says()} {string.Join(' ', busy.Take(6))}");
                World.Click(order); await World.UntilAsync(() => Says() == Icons.Sort + " A–Z", "A to Z"); await World.SettleAsync(300);
                suite.Check(w.Desk.Pref.SubjectOrder == SubjectOrder.Alphabetical && await OrderedAsync(SubjectOrder.Alphabetical) && AutomationProperties.GetName(order).Contains("A to Z", StringComparison.Ordinal), "the next one switches to A–Z, and the subjects follow", Says());
                await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-a-z-light.png"));
                World.Click(order); await World.UntilAsync(() => Says() == Icons.Sort + " Latest", "Latest"); await World.SettleAsync(300);
                suite.Check(w.Desk.Pref.SubjectOrder == SubjectOrder.LatestActivity && await OrderedAsync(SubjectOrder.LatestActivity), "and one more switches back to the latest");

                // ---- Sizes ----
                suite.Check(links.Append(folders).All(l => l.ActualHeight == 36) && Math.Abs(links[1].In(pane).Top - links[0].In(pane).Top - 38) < .75, "sidebar rows are 36 high, two apart", string.Join(' ', links.Select(l => l.ActualHeight)));
                var rows = Shown(main); suite.Check(rows.Count > 3 && rows.All(r => r.ActualHeight == 38), "every subject row is 38 high and has one line", string.Join(' ', rows.Select(r => r.ActualHeight).Distinct()));

                // ---- Conversations that share a name ----
                List<SubjectItem> Items() => [.. main.SubjectList.Items.Cast<SubjectItem>()]; var every = await w.Desk.Work.Mailbox.SubjectsAsync(SubjectOrder.LatestActivity, default);
                var pair = Items().FirstOrDefault(s => s.Holds); suite.Check(pair is { Parts: >= 2, Open: false } && !Items().Any(s => s.Within) && Items().Select(s => s.Folder.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == Items().Count, "a name that several conversations share is one row, closed to begin with, and no name is there twice", pair?.Spoken);
                if (pair != null)
                {
                    var parts = every.Where(f => f.Shared == pair.Folder.Shared).ToList(); int before = Items().Count; var place = main.Place;
                    suite.Check(pair.Folder.Count == parts.Sum(p => p.Count) && pair.Folder.Unread == parts.Sum(p => p.Unread) && pair.Parts == parts.Count, "it counts the messages of all of them", $"{pair.Folder.Count}: {string.Join(" + ", parts.Select(p => p.Count))}");
                    main.SubjectList.ScrollIntoView(pair); await World.SettleAsync(200); var host = (ListBoxItem)main.SubjectList.ItemContainerGenerator.ContainerFromItem(pair);
                    void Press(ListBoxItem at) => World.All<SubjectRowView>(at).First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    Press(host); await World.SettleAsync(250); int at = Items().IndexOf(pair); var under = Items().Skip(at + 1).Take(pair.Parts).ToList();
                    suite.Check(pair.Open && Items().Count == before + pair.Parts && under.All(s => s.Within) && under.Select(s => s.Folder.Id).SequenceEqual(parts.Select(p => p.Id)) && main.Place == place, "a click opens it: the conversations come right under it, and the list of messages stays as it was", string.Join(" | ", under.Select(s => s.Title)));
                    var views = Shown(main).Where(r => under.Contains(r.DataContext)).ToList(); double Name(SubjectRowView r) => World.All<TextBlock>(r).ElementAt(1).In(pane).Left; var own = Shown(main).First(r => r.DataContext == pair);
                    suite.Check(views.Count > 0 && views.All(v => v.ActualHeight == 38 && Name(v) > Name(own) + 10 && World.All<TextBlock>(v).ElementAt(1).Text.Contains(((SubjectItem)v.DataContext).Folder.Context, StringComparison.Ordinal)) && under.Select(s => s.Title).Distinct().Count() == under.Count, "each is set in and goes by the names of its people, which tells them apart", string.Join(" | ", under.Select(s => s.Title)));
                    await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-shared-name-light.png"));
                    main.SubjectList.SelectedItem = under[1]; await World.UntilAsync(() => main.Place.Scope.Id == under[1].Folder.Id && main.Reader.Row?.SubjectId == under[1].Folder.Id, "the second conversation"); await World.SettleAsync(200);
                    suite.Check(main.Rows.All(r => r.Row.SubjectId == under[1].Folder.Id), "one of them opens like any subject, with its own messages alone");
                    Press(host); await World.SettleAsync(250); suite.Check(!pair.Open && Items().Count == before && main.SubjectList.SelectedItem == pair && main.Place.Scope.Id == under[1].Folder.Id, "closed over the open conversation, the row stands for it and nothing else changes", $"{pair.Open} {main.SubjectList.SelectedItem}");
                    await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200); main.OpenSubject(main.Rows.First(r => r.Row.SubjectId != under[1].Folder.Id && !r.Header.Draft && r.Row.SubjectId.Length > 0).Row); await World.SettleAsync(300);
                    await main.NavigateAsync(new Place(ListScope.Subject(under[0].Folder.Id))); await World.SettleAsync(300);
                    suite.Check(pair.Open && main.SubjectList.SelectedItem == Items().First(s => s.Folder.Id == under[0].Folder.Id), "opened from elsewhere, a conversation is shown in its place under the shared name");
                    Press(host); await main.SubjectAsync("route 03", Mail.Route); string person = under[1].Folder.Context.Split(',')[0].Split(' ')[0];
                    main.SubjectQuery.Text = pair.Folder.Name + " " + person; await World.SettleAsync(250);
                    suite.Check(Items().Any(s => s.Within && s.Folder.Context.Contains(person, StringComparison.OrdinalIgnoreCase)) && Items().First() is { Holds: true, Open: true }, "a search for the name and a person opens it at the conversation with them", string.Join(" | ", Items().Select(s => s.Spoken).Take(4)));
                    main.SubjectQuery.Text = ""; await World.SettleAsync(250); suite.Check(!pair.Open && Items().Count == before, "and it is closed again when the search ends");
                    await main.OpenAsync(main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"));
                }
                main.SubjectList.ScrollTo(0); await World.SettleAsync(200);
                suite.Check(search.ActualHeight == 34 && order.ActualHeight == 28, "the search field is 34 high", $"{search.ActualHeight} {order.ActualHeight}");

                // ---- One axis ----
                string Axis()
                {
                    var icons = links.Append(folders).Select(l => (FrameworkElement)World.All<TextBlock>(l).First()).Concat(Shown(main).Take(4).Select(r => (FrameworkElement)World.All<TextBlock>(r).First())).Append(World.All<TextBlock>(search).First(x => x.Text == Icons.Search)).ToList();
                    var over = main.Accounts.Cells.Select(c => (FrameworkElement)World.All<Border>(c).First(b => b.Width == 36)).Append(World.ById<Button>(main, "Nav.Accounts")).Append(World.All<Image>(root).First()).Select(i => Math.Round(Middle(i, root), 1)).ToList();
                    if (over.Max() - over.Min() > 1) return $"mark, button and accounts at {string.Join(' ', over)}";
                    var middles = icons.Select(i => Math.Round(Middle(i, root), 1)).ToList(); var names = links.Select(l => World.All<TextBlock>(l).Last(x => !x.Text.All(char.IsDigit))).Concat(Shown(main).Take(4).Select(r => World.All<TextBlock>(r).ElementAt(1))).Select(x => Math.Round(x.In(root).Left, 1)).ToList();
                    return middles.Max() - middles.Min() <= 1 && names.Max() - names.Min() <= 1 ? "" : $"icons at {string.Join(' ', middles)}, names at {string.Join(' ', names)}";
                }
                suite.Check(Axis().Length == 0, "the mark, the accounts button and the accounts stand on one axis, every icon of the sidebar on another, and every name starts on one line", Axis());
                double icon = World.All<TextBlock>(links[0]).First().In(pane).Left, name = World.All<TextBlock>(links[0]).Last().In(pane).Left;
                suite.Check(Math.Abs(icon - 16) < 1 && Math.Abs(name - icon - 32) < 1, "icons start 16 from the edge of the pane, and names 12 after them", $"{icon} {name}");

                // ---- Every width ----
                await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-300-light.png"));
                foreach (double width in new[] { 190d, 240, 300, 400, 520 })
                {
                    w.Desk.Pref.SidebarWidth = width; w.Desk.Restyle(); await World.SettleAsync(250);
                    string wrong = Wrong(main); suite.Check(wrong.Length == 0 && Math.Abs(main.Widths.Side - width) < 1, $"sidebar {width:0} wide: no horizontal scroll bar, every count whole, nothing at the edge", wrong + $" {main.Widths.Side:0}");
                    if (width is 190 or 520) await World.ShotAsync(main, Path.Combine(suite.Evidence, $"sidebar-{width:0}-light.png"));
                }
                await Frames.ThemeAsync(w, "Dark"); w.Desk.Pref.SidebarWidth = 300; w.Desk.Restyle(); await World.SettleAsync(250); await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-300-dark.png")); await Frames.ThemeAsync(w, "Light");

                // ---- Mail folders ----
                World.Click(folders); await World.SettleAsync(250); var tree = World.All<Button>(pane).Where(x => x.IsVisible && x.Tag is string).ToList();
                suite.Check(w.Desk.Pref.FoldersOpen && tree.Count > 3 && tree.All(x => x.ActualHeight == 36) && Frames.Glyph(folders, Icons.ChevronDown) && Wrong(main).Length == 0, "Mail folders opens into rows of the same height, with a chevron that turns", $"{tree.Count} {Wrong(main)}");
                await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-folders-light.png"));
                // Folders with a meaning of their own show the icon named for them. Junk and the Outbox stand at the end of the tree, which is looked at too.
                var treeView = UI.Ancestor<ScrollViewer>(tree[0])!; treeView.ScrollToEnd(); await World.SettleAsync(200);
                string IconOf(string name, string glyph) => tree.FirstOrDefault(x => AutomationProperties.GetName(x).StartsWith(name, StringComparison.Ordinal)) is not { } folderRow ? name + " is missing" : Frames.Glyph(folderRow, glyph) ? "" : name + " has another icon";
                suite.Equal("", string.Join("; ", new[] { IconOf("Inbox", Icons.Inbox), IconOf("Junk", Icons.Junk), IconOf("Outbox", Icons.Outbox) }.Where(x => x.Length > 0)), "the Inbox, Junk and the Outbox each show the icon named for them");
                await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-folders-end-light.png"));
                await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-folders-end-dark.png")); await Frames.ThemeAsync(w, "Light"); treeView.ScrollToHome(); await World.SettleAsync(100);
                World.Click(folders); await World.SettleAsync(200); suite.Check(!w.Desk.Pref.FoldersOpen && Frames.Glyph(folders, Icons.ChevronRight) && !tree[0].IsVisible, "and closes again");

                // ---- Large text ----
                FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(300);
                foreach (double width in new[] { 190d, 300 })
                {
                    w.Desk.Pref.SidebarWidth = width; w.Desk.Restyle(); await World.SettleAsync(300);
                    string wrong = Wrong(main); suite.Check(wrong.Length == 0 && main.SidePane.IsVisible, $"150% text, sidebar {width:0} wide: still no horizontal scroll bar and every count whole", wrong);
                    await World.ShotAsync(main, Path.Combine(suite.Evidence, $"sidebar-text-150-{width:0}-light.png"));
                }
                FrameWindow.ForcedTextScale = null; main.Rescale(); w.Desk.Pref.SidebarWidth = 300; w.Desk.Restyle(); await World.SettleAsync(300);

                // ---- Compact ----
                w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(300); rows = Shown(main);
                suite.Check(links.All(l => l.ActualHeight == 28) && rows.Count > 3 && rows.All(r => r.ActualHeight == 30) && search.ActualHeight == 28, "Compact brings the earlier rows back at once: 28 and 30", $"{links[0].ActualHeight} {string.Join(' ', rows.Select(r => r.ActualHeight).Distinct())} {search.ActualHeight}");
                suite.Check(Axis().Length == 0 && Wrong(main).Length == 0, "and keeps the axis and every count", Axis() + Wrong(main));
                await World.ShotAsync(main, Path.Combine(suite.Evidence, "sidebar-compact-light.png"));
                w.Desk.Pref.Compact = false; w.Desk.Restyle(); await World.SettleAsync(300);
                suite.Check(links.All(l => l.ActualHeight == 36) && Shown(main).All(r => r.ActualHeight == 38), "leaving Compact gives every row its room back");
                await main.SetOrderAsync(SubjectOrder.Alphabetical); await World.SettleAsync(200);
            }
            finally { FrameWindow.ForcedTextScale = null; }
        }
        w = await World.OpenAsync(suite, "sidebar", profile, p => p.Theme = "Light");
        await using (w)
        {
            await World.SettleAsync(300);
            suite.Check(w.Desk.Pref.SubjectOrder == SubjectOrder.Alphabetical && string.Join(' ', World.All<TextBlock>(w.Main.OrderButton).Select(x => x.Text)) == Icons.Sort + " A–Z", "the order that was chosen is there after a restart");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
    }
}
