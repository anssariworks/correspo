using System.ComponentModel;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Correspo.Surface;

namespace Correspo.Shell;

public static class Preferences
{
    /// <summary>The page that holds the automatic replies.</summary>
    public const string Replies = "Automatic replies";
    public const string Accounts = "Accounts";
    /// <summary>The page that holds the mailbox's rules.</summary>
    public const string Rules = "Rules";
    /// <summary>The page for new mail, quiet hours and reminders.</summary>
    public const string Notices = "Notifications";
    /// <summary>Opens preferences, optionally at a page: Accounts, Appearance, Reading, Writing, Signatures, Notifications, Rules, Automatic replies, Keyboard, About.</summary>
    public static void Open(FrameWindow window, string? page = null)
    {
        if (Current(window.Desk) is { } open)
        {
            if (open.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(open);
            if (page != null) open.Select(page);
            if (window.IsActive) open.Activate();
            return;
        }
        new PreferencesWindow(window, page).Show();
    }
    /// <summary>Finishes saving the signature being edited. Await it before the mailbox closes or changes.</summary>
    public static Task FlushAsync(Desk desk) => Current(desk)?.FlushAsync() ?? Task.CompletedTask;
    /// <summary>The same, and asks about automatic replies that were changed and not saved. False when the person would rather stay.</summary>
    public static Task<bool> SettleAsync(Desk desk) => Current(desk)?.SettleAsync() ?? Task.FromResult(true);
    internal static PreferencesWindow? Current(Desk desk) => Application.Current.Windows.OfType<PreferencesWindow>().FirstOrDefault(w => w.Desk == desk);
}

/// <summary>One draft spans every page. Colours preview while it is open, and Cancel puts everything back.</summary>
sealed partial class PreferencesWindow : FrameWindow
{
    /// <summary>The list of pages with their names, the same list as a rail of icons, and the width below which the rail takes over.</summary>
    const double Wide = 960, High = 760, Least = 440, NavWidth = 248, Rail = 60, Slim = 780;
    /// <summary>More results than this don't fit a glance. The line above them then asks for another word.</summary>
    const int Most = 24;
    readonly Settings start, draft;
    readonly StackPanel navigation = new(), results = new();
    readonly TextBox query = new(); List<string>? labels;
    readonly Border navFrame = new(), frame = new(), field;
    readonly TextBlock heading = LabelText("", "Ink", Type.Subject, true), message = Wrapped("", "Sub", Type.Caption), found = Wrapped("", "Sub", Type.Caption);
    readonly Grid content = new();
    readonly DockPanel footer = new();
    readonly Button save, cancel, seek;
    readonly Dictionary<string, (Button Link, Func<FrameworkElement> Build, string Glyph, string Words, Find[]? Finds)> pages = [];
    readonly Dictionary<string, FrameworkElement> built = [];
    /// <summary>Fields whose text can't be used yet. Save goes to the first one instead of dropping it silently.</summary>
    readonly Dictionary<Control, (string Page, string Why)> invalid = [];
    List<(string Page, Find Find)>? index;
    Spotlight? mark;
    MainWindow? main;
    bool saved, leaving, saving, slim, expanded;

    internal Settings Draft => draft;
    internal string Page { get; private set; } = "";
    internal IEnumerable<string> Pages => pages.Keys;
    internal SignaturePage? Signatures => built.GetValueOrDefault("Signatures") as SignaturePage;
    internal AutoReplyPage? Replies => built.GetValueOrDefault(Preferences.Replies) as AutoReplyPage;
    internal RulesPage? Rules => built.GetValueOrDefault(Preferences.Rules) as RulesPage;
    internal Button SaveButton => save;
    internal string MessageText => message.Text;
    internal TextBox Query => query;
    /// <summary>What the search shows right now, in order.</summary>
    internal IReadOnlyList<Button> Hits => results.Children.OfType<Button>().ToList();
    internal string FoundText => found.Text;
    /// <summary>The setting the last chosen result marked, while the mark shows.</summary>
    internal FrameworkElement? Marked => mark is { Live: true } ? (FrameworkElement)mark.AdornedElement : null;
    /// <summary>In a narrow window the pages are a rail of icons. This is true while the list lies open over the page instead.</summary>
    internal bool Expanded => slim && expanded;
    internal bool IsSlim => slim;

    public PreferencesWindow(FrameWindow owner, string? page) : base(owner.Desk, "Preferences", Wide, High, 560, Least)
    {
        Owner = owner; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Takes the keyboard only from the window that had it, never from another program.
        ShowActivated = owner.IsActive;
        // At large text sizes the same window has room for the same content.
        var area = Area; Width = Math.Min(Wide * TextScale, area.Width); Height = Math.Min(High * TextScale, area.Height);
        start = Desk.Pref.Clone(); draft = Desk.Pref.Clone();
        Caption("Preferences", Icons.Settings); Band.Tint("Bar");

        KeyboardNavigation.SetTabNavigation(navigation, KeyboardNavigationMode.Once); KeyboardNavigation.SetDirectionalNavigation(navigation, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(results, KeyboardNavigationMode.Once); KeyboardNavigation.SetDirectionalNavigation(results, KeyboardNavigationMode.Contained);
        seek = IconButton("Search settings  Ctrl+F", Icons.Search, Seek).Id("Preferences.Seek"); seek.HorizontalAlignment = HorizontalAlignment.Center; seek.Margin = new(0, Space.X2, 0, Space.X1);
        field = Tools.SearchField(query, "Search settings", () => { query.Text = ""; query.Focus(); }); field.Margin = new(Space.X3, Space.X2, Space.X3, Space.X2); query.Id("Preferences.Search");
        Ghost.On(query, _ => labels ??= [.. pages.Keys, .. Index().Select(i => i.Find.Label).Distinct()]);
        query.TextChanged += (_, _) => Search(); query.PreviewKeyDown += OnQueryKey;
        found.Margin = new(Space.X5, 0, Space.X4, Space.X2); found.Id("Preferences.Found"); found.Show(false); AutomationProperties.SetLiveSetting(found, AutomationLiveSetting.Polite);
        navigation.Margin = results.Margin = new(Space.X2, 0, Space.X2, Space.X2); results.Show(false); results.Named("Search results").Id("Preferences.Results");
        results.PreviewKeyDown += OnResultKey; results.PreviewTextInput += Typed; navigation.PreviewTextInput += Typed;
        var lists = new Grid(); lists.Children.Add(navigation); lists.Children.Add(results);
        var pane = new DockPanel(); pane.DockIn(seek, Dock.Top); pane.DockIn(field, Dock.Top); pane.DockIn(found, Dock.Top);
        pane.DockIn(new ScrollViewer { Content = lists, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        navFrame.Child = pane; Root.DockIn(navFrame.Named("Pages"));

        cancel = Btn("Cancel", "Cancel", Close).Tint("Field").Id("Preferences.Cancel"); cancel.IsCancel = true; cancel.MinWidth = 100; cancel.ToolTip = null;
        save = Btn("Save changes", "Save changes", () => _ = SaveAsync(), "Primary").Id("Preferences.Save"); save.IsDefault = true; save.MinWidth = 132; save.ToolTip = null;
        // The same order as in every dialog: what the window is for comes first, Cancel last.
        cancel.Margin = new(Space.X3, 0, 0, 0); var buttons = Line(save, cancel); buttons.VerticalAlignment = VerticalAlignment.Center;
        message.Margin = new(0, 0, Space.X4, 0); message.Id("Preferences.Message"); AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        footer.DockIn(buttons, Dock.Right); footer.DockIn(message);
        var panel = new DockPanel();
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1); heading.Id("Preferences.Heading");
        panel.DockIn(heading, Dock.Top); panel.DockIn(footer, Dock.Bottom); panel.DockIn(Rule(), Dock.Bottom); panel.DockIn(content);
        frame.Child = panel; frame.Tint("Paper"); frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        Root.DockIn(frame);

        Add(Preferences.Accounts, Icons.Person, BuildAccounts, "account mailbox outlook connection data sign in log in login");
        Add("Appearance", "\uE790", BuildAppearance, "look colours colors design style");
        Add("Reading", Icons.Read, BuildReading, "messages emails read open");
        Add("Writing", Icons.Edit, BuildWriting, "compose new message type");
        Add("Signatures", "\uEDC6", () => new SignaturePage(this), "signature sign-off sign off footer closing", SignaturePage.Finds);
        Add(Preferences.Notices, Icons.Bell, BuildNotices, "notification notify alert popup toast banner new mail arrives quiet do not disturb silent sound");
        Add(Preferences.Rules, RulesPage.Glyph, () => new RulesPage(this), "rule filter sort file automatically move folder forward organise organize inbox", RulesPage.Finds);
        Add(Preferences.Replies, AutoReplyPage.Glyph, () => new AutoReplyPage(this), "out of office ooo away holiday vacation leave absence absent auto reply autoreply", AutoReplyPage.Finds);
        Add("Keyboard", "\uE765", BuildKeyboard, "shortcuts keys hotkeys");
        Add("Storage", "\uEDA2", BuildStorage, "cache clear free space disk room copies temporary files");
        Add("About", "\uE946", BuildAbout, "version licences licenses notices", AboutPage.Finds);
        AccentControls();
        Select(page ?? "Appearance");

        Root.SizeChanged += (_, _) => Fit();
        PreviewKeyDown += OnKey;
        Desk.Noticed += OnNotice; Desk.WorkspaceChanged += OnWorkspace;
        main = owner as MainWindow ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m.Desk == Desk);
        if (main != null) main.Closing += OnMainClosing;
        Closing += OnClosing;
        Activated += (_, _) => { if (Page == Preferences.Replies) Replies?.Check(); if (Page == Preferences.Rules) Rules?.Check(); };
        Closed += (_, _) =>
        {
            Desk.Noticed -= OnNotice; Desk.WorkspaceChanged -= OnWorkspace; if (main != null) main.Closing -= OnMainClosing;
            mark?.Remove(); Signatures?.Dispose(); Replies?.Dispose(); Rules?.Dispose();
            if (!saved) KeepPlaces(() => { Palette.Apply(Desk.Pref); DayClock.Use(Desk.Pref.Hours); });
            // Signatures are kept as they are written, without Save.
            Desk.Kept.Soon();
        };
        Loaded += (_, _) => { if (ShowActivated) pages[Page].Link.Focus(); };
    }

    // ---- Pages -------------------------------------------------------------------------------------------------------

    /// <param name="words">Other words people look for this page by. Searched, never shown.</param>
    /// <param name="finds">For a page that is costly to make: its settings, named before it exists.</param>
    void Add(string title, string glyph, Func<FrameworkElement> build, string words, Find[]? finds = null)
    {
        var link = Btn(title, Row(glyph, title), () => { Select(title); Open(false); }).Id("Page." + title);
        link.HorizontalContentAlignment = HorizontalAlignment.Left; link.Padding = new(Space.X3, 0, Space.X2, 0); link.Margin = new(0, 1, 0, 1); link.ToolTip = null;
        navigation.Children.Add(link); pages.Add(title, (link, build, glyph, words, finds));
    }
    /// <summary>Icon and name, as a page has them in the list and among the results.</summary>
    static StackPanel Row(string glyph, string title)
    {
        var icon = Symbol(glyph, "Ink", Metric.Glyph); icon.Width = Space.X6; icon.TextAlignment = TextAlignment.Center;
        var label = LabelText(title); label.Margin = new(Space.X3, 0, 0, 0);
        return Line(icon, label);
    }
    internal void Select(string title)
    {
        if (!pages.ContainsKey(title)) title = "Appearance";
        if (Page == title) return;
        Page = title; heading.Text = title; Say(""); mark?.Remove();
        foreach (var (name, entry) in pages)
        {
            bool on = name == title; var line = (StackPanel)entry.Link.Content;
            entry.Link.Tint(on ? "Pick" : "Bar"); AutomationProperties.SetItemStatus(entry.Link, on ? "Current page" : "");
            ((TextBlock)line.Children[0]).SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Ink");
            ((TextBlock)line.Children[1]).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        var body = Body(title);
        // Pages stay in the tree, so an editor keeps its text and a list its place.
        foreach (var other in built.Values) other.Show(other == body);
        if (title == Preferences.Accounts) ShowAccounts();
        if (title == Preferences.Replies) Replies?.Check();
        if (title == Preferences.Rules) Rules?.Check();
        Fit();
    }
    /// <summary>The page itself, made the first time it is asked for. Only the current one shows.</summary>
    FrameworkElement Body(string title)
    {
        if (built.TryGetValue(title, out var body)) return body;
        body = built[title] = pages[title].Build(); body.Show(title == Page); content.Children.Add(body); Dress();
        return body;
    }
    internal void Step(int by) { var names = pages.Keys.ToList(); var next = names[(names.IndexOf(Page) + by + names.Count) % names.Count]; Select(next); pages[next].Link.Focus(); }

    /// <summary>Everything that depends on the window's size, worked out in one place from the size alone.</summary>
    void Fit()
    {
        double w = Root.ActualWidth, h = Root.ActualHeight; if (w <= 0) return;
        slim = w < Slim; bool low = h < 560;
        // A search in progress keeps its results in view when the window narrows.
        if (!slim) expanded = false; else if (query.Text.Length > 0) expanded = true;
        bool rail = slim && !expanded, cover = slim && expanded;
        navFrame.Width = cover ? w : rail ? Rail : NavWidth; frame.Show(!cover);
        seek.Show(rail); field.Show(!rail); found.Show(!rail && query.Text.Trim().Length > 0);
        foreach (var (name, entry) in pages)
        {
            ((StackPanel)entry.Link.Content).Children[1].Show(!rail); entry.Link.ToolTip = rail ? name : null; entry.Link.MinHeight = Metric.SidebarRow + Space.X1;
            // On the rail an icon sits in the middle of its square.
            entry.Link.HorizontalContentAlignment = rail ? HorizontalAlignment.Center : HorizontalAlignment.Left; entry.Link.Padding = rail ? new(Space.X2, 0, Space.X2, 0) : new(Space.X3, 0, Space.X2, 0);
        }
        cancel.MinHeight = save.MinHeight = Metric.Command;
        double side = slim ? Space.X5 : Space.X8;
        heading.Margin = low ? new(side, Space.X3, side, Space.X2) : new(side, Space.X6, side, Space.X4);
        footer.Margin = low ? new(side, Space.X2, side, Space.X2) : new(side, Space.X4, side, Space.X4);
        double room = w - (cover ? Rail : navFrame.Width) - frame.Margin.Right - frame.BorderThickness.Left - frame.BorderThickness.Right;
        foreach (var page in built.Values) (page as IPreferencePage)?.Fit(side, room, h);
    }
    protected override void Restyle()
    {
        if (frame == null || draft == null) return;
        // The desk applies the saved colours and the saved clock whenever anything restyles the application. The preview goes back on top.
        if (!saved) { Palette.Apply(draft); DayClock.Use(draft.Hours); }
        AccentControls();
        MinHeight = Math.Min(Area.Height, Least * TextScale);
        double line = draft.PanelOutlines ? Hairline : 0;
        frame.CornerRadius = new(draft.Rounded ? Metric.PanelRadius : 0); frame.BorderThickness = draft.Rounded ? new(line) : new(line, line, 0, 0); frame.Margin = draft.Rounded ? new(0, 0, Space.X2, Space.X2) : new(0);
        Dress(); Fit();
    }
    void Dress() { sample?.Restyle(draft, Hairline); Signatures?.Restyle(); Replies?.Restyle(); }

    /// <summary>Shows the draft's colours, corners and clock everywhere at once.</summary>
    void Preview() { KeepPlaces(Restyle); if (waitSample is { IsVisible: true } w) w.Show(); }
    /// <summary>Switching between light and dark rebuilds the scroll viewers, which would send every open list back to its top.</summary>
    static void KeepPlaces(Action change)
    {
        var lists = Application.Current.Windows.OfType<FrameWindow>().SelectMany(Lists).Select(l => (List: l, Child<ScrollViewer>(l)?.VerticalOffset ?? 0)).Where(x => x.Item2 > 0).ToList();
        change();
        foreach (var (list, offset) in lists) { list.UpdateLayout(); if (Child<ScrollViewer>(list) is { } view && view.VerticalOffset != offset) view.ScrollToVerticalOffset(offset); }
        static IEnumerable<VirtualList> Lists(DependencyObject at)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = VisualTreeHelper.GetChild(at, i);
                if (child is VirtualList list) yield return list; else foreach (var deep in Lists(child)) yield return deep;
            }
        }
    }

    // ---- Search ------------------------------------------------------------------------------------------------------

    /// <summary>Every page, setting and shortcut the search can find. The pages built from rows tell it themselves, so they are made when the first word is typed.</summary>
    List<(string Page, Find Find)> Index()
    {
        if (index != null) return index;
        var all = new List<(string, Find)>();
        foreach (var (title, entry) in pages) all.Add((title, new("", title, entry.Words, Rank: 0)));
        foreach (var (title, entry) in pages)
        {
            if (entry.Finds != null) { all.AddRange(entry.Finds.Select(f => (title, f))); continue; }
            if (Body(title) is PreferenceForm form) all.AddRange(form.Finds.Select(f => (title, f)));
        }
        Fit();
        return index = all;
    }
    /// <summary>Puts the keyboard in the search field. In a narrow window the list opens over the page for it.</summary>
    internal void Seek() { Open(true); query.Focus(); query.SelectAll(); }
    void Open(bool open) { if (!slim || expanded == open || !open && query.Text.Length > 0) return; expanded = open; Fit(); }
    void Search()
    {
        string asked = query.Text.Trim(); bool on = asked.Length > 0;
        mark?.Remove(); results.Children.Clear(); navigation.Show(!on); results.Show(on);
        if (on)
        {
            var hits = Find.Search(Index(), asked);
            found.Text = hits.Count == 0 ? $"No setting matches {Phrases.Quote(asked)}. Try another word." : hits.Count > Most ? $"The first {Most} of {Plural(hits.Count, "result")}. Another word narrows them down." : Plural(hits.Count, "result");
            foreach (var (page, find) in hits.Take(Most)) results.Children.Add(Hit(results.Children.Count, page, find));
        }
        else found.Text = "";
        Fit();
    }
    Button Hit(int at, string page, Find find)
    {
        FrameworkElement body; string where = find.Rank == 0 ? "page" : find.Section.Length > 0 && find.Section != find.Label ? $"{page} · {find.Section}" : page;
        if (find.Rank == 0) body = Row(pages[page].Glyph, page);
        else
        {
            // Both lines wrap: a label cut short could be any of three settings.
            var place = Wrapped(where, "Sub", Type.Caption); place.Margin = new(0, 2, 0, 0);
            var two = new StackPanel { Margin = new(0, Space.X1 + 2, 0, Space.X1 + 2) }; two.Children.Add(Wrapped(find.Label, "Ink", Type.Body)); two.Children.Add(place); body = two;
        }
        var hit = Btn($"{find.Label}, {where}", body, () => Go(page, find)).Id("Find." + at);
        hit.HorizontalContentAlignment = HorizontalAlignment.Left; hit.Padding = new(Space.X3, 0, Space.X2, 0); hit.Margin = new(0, 1, 0, 1); hit.MinHeight = Metric.SidebarRow + Space.X1; hit.ToolTip = null;
        return hit;
    }
    /// <summary>Opens the page of a result, brings its setting into view, marks it for a moment and puts the keyboard on it.</summary>
    void Go(string page, Find find)
    {
        bool narrow = slim;
        Select(page); var body = Body(page);
        if (narrow) { query.Text = ""; Open(false); }
        var target = find.Element ?? (find.Id is { } id ? ById(body, id) : null);
        if (target == null) { if (narrow) pages[page].Link.Focus(); return; }
        // The page may only just have been shown. Places exist once it has been laid out.
        Dispatcher.InvokeAsync(() =>
        {
            if (Page != page || !target.IsVisible) { if (narrow) pages[page].Link.Focus(); return; }
            var form = body as PreferenceForm;
            if (form != null) form.Reveal(target); else target.BringIntoView();
            mark?.Remove(); mark = Spotlight.On(target, draft.Animations && SystemParameters.ClientAreaAnimation);
            bool there = form != null ? form.Enter(target) : PreferenceForm.Take(PreferenceForm.First(target));
            if (!there && narrow) pages[page].Link.Focus();
        }, DispatcherPriority.Loaded);
    }
    static FrameworkElement? ById(DependencyObject root, string id)
    {
        if (root is FrameworkElement e && AutomationProperties.GetAutomationId(e) == id) return e;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) if (ById(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        return null;
    }
    void OnQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down) { e.Handled = true; (results.IsVisible ? Hits.FirstOrDefault() : pages[Page].Link)?.Focus(); }
        // Enter belongs to the search while the keyboard is in it, never to Save changes.
        else if (e.Key == Key.Enter) { e.Handled = true; Hits.FirstOrDefault()?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }
    }
    void OnResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up && ReferenceEquals(e.OriginalSource, Hits.FirstOrDefault())) { e.Handled = true; query.Focus(); }
        else if (e.Key == Key.Back && query.Text.Length > 0) { e.Handled = true; query.Focus(); query.Text = query.Text[..^1]; query.CaretIndex = query.Text.Length; }
    }
    /// <summary>Typing over the list of pages or the results goes on in the search field, so nobody has to aim for it first.</summary>
    void Typed(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || !char.IsLetterOrDigit(e.Text, 0)) return;
        e.Handled = true; Open(true); query.Focus(); query.Text += e.Text; query.CaretIndex = query.Text.Length;
    }
    void OnKey(object sender, KeyEventArgs e)
    {
        var held = Keyboard.Modifiers;
        if (e.Key == Key.Tab && held.HasFlag(ModifierKeys.Control)) { e.Handled = true; Step(held.HasFlag(ModifierKeys.Shift) ? -1 : 1); }
        else if (e.Key == Key.F3 && held == 0 || e.Key is Key.F or Key.E && held == ModifierKeys.Control && !(e.Key == Key.E && MailEditorView.Wrote(e))) { e.Handled = true; Seek(); }
        // Escape first undoes the search, and only cancels the window from anywhere else.
        else if (e.Key == Key.Escape && held == 0 && e.OriginalSource is Visual from && navFrame.IsAncestorOf(from) && (query.Text.Length > 0 || Expanded))
        {
            e.Handled = true;
            if (query.Text.Length > 0) { query.Text = ""; query.Focus(); }
            else { Open(false); seek.Focus(); }
        }
    }

    // ---- Messages ----------------------------------------------------------------------------------------------------

    internal void Say(string text, bool problem = false) { message.Text = text; message.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Problem" : "Sub"); }
    /// <summary>Failures reported through the desk belong where the user is looking, not only in the window behind.</summary>
    void OnNotice(Notice n) { if (n.Problem) Say(n.Text, true); }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    internal async Task SaveAsync()
    {
        if (saved || saving) return;
        if (invalid.Count > 0)
        {
            var (field, (page, why)) = invalid.OrderBy(i => pages.Keys.ToList().IndexOf(i.Value.Page)).First();
            Select(page); Say(why, true); field.BringIntoView(); field.Focus(); (field as TextBox)?.SelectAll();
            return;
        }
        saving = true;
        try
        {
            if (!await SignatureSafeAsync()) return;
            // The mailbox comes first. If it refuses the replies, nothing else has changed yet and the window stays, on the page that says why.
            if (Replies is { } replies && !await replies.SaveAsync())
            {
                string why = MessageText; Select(Preferences.Replies); Say(why.Length > 0 ? why : "The automatic replies were not saved.", true);
                return;
            }
        }
        finally { saving = false; }
        saved = leaving = true;
        KeepPlaces(() => Desk.ApplyPreferences(Merged())); if (remind is { } r && Desk.Connected) { var book = CalendarBook.For(Desk); if (book.State.Remind != r) { book.State.Remind = r; book.Keep(); } }
        Close();
    }
    /// <summary>What changed here, on top of the current preferences. The main window may have changed others meanwhile, such as the zoom.</summary>
    Settings Merged()
    {
        static string Text(object? value) => JsonSerializer.Serialize(value);
        var next = Desk.Pref.Clone();
        foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite && p.Name is not (nameof(Settings.TrustedImages) or nameof(Settings.Signatures) or nameof(Settings.Mailbox) or nameof(Settings.Welcomed))))
            if (Text(p.GetValue(draft)) != Text(p.GetValue(start))) p.SetValue(next, p.GetValue(draft));
        var removed = start.TrustedImages.Except(draft.TrustedImages, StringComparer.OrdinalIgnoreCase).ToList();
        next.TrustedImages = next.TrustedImages.Except(removed, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (account, choice) in draft.Signatures) if (start.Signatures.GetValueOrDefault(account) != choice) next.Signatures[account] = choice;
        return next;
    }
    /// <summary>A deleted signature can't stay a default, whatever happens to the rest of the draft.</summary>
    internal void ForgetSignature(string id)
    {
        foreach (var s in new[] { Desk.Pref, start, draft })
        {
            foreach (var account in s.Signatures.Keys.ToArray()) s.Signatures[account] = s.Signatures[account].Without(id);
        }
        Desk.SavePreferences();
    }
    internal Task<bool> FlushAsync() => Signatures?.FlushAsync() ?? Task.FromResult(true);
    async Task<bool> SignatureSafeAsync() => await FlushAsync() ||
        Dialog.Ask(this, "The signature is not saved", "Correspo could not save your latest changes to this signature. Close anyway and lose them?", "Keep editing", "Close and lose changes") == 1;
    /// <summary>Before the mailbox closes or changes under this window: the signature is saved, and replies that were changed are saved or let go, as the person chooses.</summary>
    internal async Task<bool> SettleAsync()
    {
        await FlushAsync(); if (Replies is { } open) await open.CatchUpAsync();
        if (Replies is not { Dirty: true } replies) return true;
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate(); Select(Preferences.Replies);
        int answer = Dialog.Ask(this, "Save your changes?", "Your automatic replies have changes that aren't saved.", "Save", "Don't save", "Cancel");
        if (answer == 0) return await replies.SaveAsync();
        if (answer != 1) return false;
        replies.Forget(); return true;
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (leaving) return;
        if (saving || Replies is { Saving: true }) { e.Cancel = true; return; }
        if (Replies is { Dirty: true } replies)
        {
            // Everything else here is a choice that is quick to make again. A written reply is not.
            Select(Preferences.Replies);
            if (Dialog.Ask(this, "Discard your changes?", "Your automatic replies have changes that aren't saved.", "Discard", "Keep editing") != 0) { e.Cancel = true; return; }
            replies.Forget();
        }
        if (Signatures is not ({ Dirty: true } or { Saving: true })) return;
        e.Cancel = true;
        Dispatcher.InvokeAsync(async () => { if (!leaving && await SignatureSafeAsync()) { leaving = true; Close(); } });
    }
    /// <summary>The main window closes the signature store soon after this event, so the save starts now.</summary>
    void OnMainClosing(object? sender, CancelEventArgs e) => _ = FlushAsync();
    void OnWorkspace() { _ = Signatures?.ReloadAsync(); _ = Replies?.ReloadAsync(); if (Rules is { } rules) _ = rules.ReloadAsync(); if (built.ContainsKey(Preferences.Accounts)) ShowAccounts(); }
}

/// <summary>A page that lays itself out for the space it has, in units before text scaling.</summary>
interface IPreferencePage { void Fit(double side, double width, double windowHeight); }
