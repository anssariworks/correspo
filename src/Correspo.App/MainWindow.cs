using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Shell;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>Subjects, a flat message list and a generous right pane, all visible at once.</summary>
public sealed partial class MainWindow : FrameWindow
{
    const double LeastSide = 190, LeastList = 280, LeastRead = 400;
    readonly Grid panes = new();
    readonly Border sideFrame = new(), listFrame = new(), readFrame = new(), calendarFrame = new() { Visibility = Visibility.Collapsed };
    readonly Shades shades;
    readonly Thumb sideGrip, listGrip;
    readonly Grid stage = new();
    readonly ReaderView reader;
    readonly TabStrip tabs = new(); readonly TabRest rests = new();
    readonly Image logo = new() { Width = Space.X5, Height = Space.X5, VerticalAlignment = VerticalAlignment.Center };
    readonly TitleRow titleRow;
    readonly Button mailTab, calendarTab;
    Button back = null!, forward = null!, more = null!, everyDraft = null!;
    readonly TextBox query = new(); readonly TextBlock queryHint = LabelText("Search all mail", "Sub"); Border queryFrame = null!; Button clearQuery = null!;
    readonly BarRow commandBar = new() { ClipToBounds = true };
    readonly StackPanel bar = Line(), barEnd = Line();
    readonly List<(Button Button, TextBlock Caption, int Rank, MailCommand Command)> commands = [];
    /// <summary>For each command its group in the bar, and its turn to leave the bar once every label has gone. Zero never leaves.</summary>
    readonly Dictionary<MailCommand, (int Group, int Leaves)> places = [];
    readonly List<(Border Rule, int Group)> dividers = [];
    double[] full = [], labels = []; double fixedWidth, ruleWidth; bool recorded;
    readonly TextBlock status = LabelText("", "Sub", 12), outgoing = LabelText("", "Sub", 12), sync = LabelText("", "Sub", 12), mailbox = LabelText("", "Sub", 12);
    readonly Button statusAction, outgoingAction, signAgain;
    readonly DispatcherTimer statusClear = new() { Interval = TimeSpan.FromSeconds(9) }, countdown = new() { Interval = TimeSpan.FromMilliseconds(250) };
    FrameworkElement? calendar;
    bool forceSide, closing;

    internal ReaderView Reader => reader;
    internal VirtualList List => list;
    internal VirtualList SubjectList => subjects;
#if CHECKS
    internal TextBox Query => query;
    internal TextBox SubjectQuery => subjectQuery;
    internal SlidingSelector Filter => filter;
    internal string StatusText => status.Text;
    internal Button StatusAction => statusAction;
    internal string SyncText => sync.Text;
    internal Button BackButton => back;
    internal Button ForwardButton => forward;
    internal Border SearchFrame => queryFrame;
    internal TabStrip Tabs => tabs;
    internal bool TabsIconsOnly => titleRow.IconsOnly;
    internal Button OrderButton => orderLink;
    /// <summary>Commands the bar has no room for, in the bar's order.</summary>
    internal MailCommand[] Moved => [.. commands.Where(c => !OfCalendar(c.Command) && c.Button.Visibility != Visibility.Visible).Select(c => c.Command)];
    internal IEnumerable<Control> More() => MoreMenu();
    internal IEnumerable<Control> Refine() => RefineMenu();
    internal Grid CommandBar => commandBar;
    internal Grid Panes => panes;
    internal Border SubjectFrame => subjectFrame;
    internal override FrameworkElement Corner => calendarFrame.IsVisible ? calendarFrame : readFrame.IsVisible ? readFrame : panes;
    internal Border SidePane => sideFrame;
    internal Border ListPane => listFrame;
    internal Border ReadPane => readFrame;
    internal Shades Shades => shades;
    internal IEnumerable<Control> EveryDraft() => DraftMenu();
    internal (double Side, double List, double Read) Widths => (sideFrame.IsVisible ? panes.ColumnDefinitions[0].ActualWidth : 0, panes.ColumnDefinitions[2].ActualWidth, panes.ColumnDefinitions[4].ActualWidth);
    internal Button CommandButton(MailCommand c) => commands.First(x => x.Command == c).Button;
    internal bool CaptionShown(MailCommand c) => commands.First(x => x.Command == c).Caption.IsVisible;
#endif

    public MainWindow(Desk desk) : base(desk, "Correspo", desk.Pref.W, desk.Pref.H, 720, 460)
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Pref.Maximized) WindowState = WindowState.Maximized;
        reader = new ReaderView(desk, this) { Searched = Searched }; Root.Timed(Rewrite);
        reader.WholeSubject += OpenSubject; reader.OpenAnswer += r => Follow(r.Key); desk.Keep = KeepOpenAsync;
        reader.Displayed += OnDisplayed;
        reader.SurfaceKey += (_, e) => { if (Press(e.Key, e.Modifiers, PressFrom.Reader, e.Repeat)) e.Handled = true; };

        // Title band: the mark, Mail, Calendar, every open draft, and the search for all mail. What is left empty moves the window.
        ShowMark(); System.Windows.Media.RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        mailTab = TabButton("Mail", Icons.Mail, () => { ShowCalendar(false); ReturnToReader(); }).Id("Tab.Mail"); calendarTab = TabButton("Calendar", Icons.Calendar, () => ShowCalendar(true)).Id("Tab.Calendar");
        rests.On(mailTab, () => { ShowCalendar(false); ReturnToReader(); }); rests.On(calendarTab, () => ShowCalendar(true));
        // Tabs that find no room go out of sight. This button lists every draft and every email in a tab, so none of them is out of reach.
        everyDraft = Live(IconButton("All open tabs", Icons.ChevronDown, () => Pop(everyDraft, DraftMenu()), "Sub", 12)).Id("Tab.All"); everyDraft.Visibility = Visibility.Collapsed;
        Band.DockIn(titleRow = new TitleRow(Line(logo, mailTab, calendarTab), tabs, everyDraft, BuildSearch(), [mailTab, calendarTab], () => ButtonsWidth));

        Root.DockIn(BuildCommands(), Dock.Top); Root.DockIn(Rule(), Dock.Top);
        // A message that was not sent is said across the window, above the mail and the calendar alike. The status line repeats it; it is not the only place.
        standInBar.Id("StandIn"); Root.DockIn(standInBar, Dock.Top); unsentBar.Id("Unsent"); Root.DockIn(unsentBar, Dock.Top);

        signAgain = Btn("Sign in again", LabelText("Sign in again", "Accent", Type.Caption, true), () => { if (Desk.Work?.Asking is { } a) SignInWindow.Open(this, a); }).Id("Status.SignIn"); signAgain.Padding = new(Space.X2, 1, Space.X2, 1); signAgain.ToolTip = null; signAgain.Show(false);
        Button Offered(string name, string id) { var b = Btn(name, LabelText(name, "Accent", Type.Caption, true), () => { }).Id(id); b.Padding = new(Space.X2, 1, Space.X2, 1); b.Visibility = Visibility.Collapsed; b.Margin = new(Space.X2, 0, 0, 0); return b; }
        statusAction = Offered("Undo", "Status.Action");
        outgoingAction = Btn("Cancel sending", LabelText("Cancel", "Accent", Type.Caption, true), () => _ = OutgoingAsync()).Id("Status.CancelSend"); outgoingAction.Padding = new(Space.X2, 1, Space.X2, 1); outgoingAction.Visibility = Visibility.Collapsed;
        Root.DockIn(BuildStatus(), Dock.Bottom); Root.DockIn(Rule(), Dock.Bottom);

        // The list is where the work starts, so it is the part in use until something else is.
        shades = new(this); foreach (var part in new[] { sideFrame, listFrame, readFrame }) shades.Add(part); shades.Use(listFrame); Ring.Watch();
        shades.Changed += (part, _) => { if (part == readFrame) Ground(); };
        for (int i = 0; i < 5; i++) panes.ColumnDefinitions.Add(new() { Width = i switch { 1 or 3 => new(0), 4 => new(1, GridUnitType.Star), _ => new(0) } });
        BuildSidebar(); BuildList();
        stage.Children.Add(reader); stage.Children.Add(BuildSummary()); stage.Children.Add(BuildWaiting());
        readFrame.Child = stage;
        sideGrip = Grip("Resize sidebar", w => Pref.SidebarWidth = Math.Clamp(w, LeastSide, 520), () => Pref.SidebarWidth, () => { Pref.SidebarWidth = 300; });
        listGrip = Grip("Resize message list", w => Pref.ListWidth = Math.Clamp(w, LeastList, 720), () => Pref.ListWidth, () => { Pref.ListWidth = 376; });
        panes.Children.Add(sideFrame.At(0, 0)); panes.Children.Add(listFrame.At(0, 2)); panes.Children.Add(readFrame.At(0, 4));
        panes.Children.Add(sideGrip.At(0, 0, 3)); panes.Children.Add(listGrip.At(0, 2, 3));
        panes.Children.Add(fetching.At(0, 0, 5));
        panes.SizeChanged += (_, _) => { fetching.End(); Arrange(); };
        // Whoever goes on working has seen enough of it.
        PreviewMouseDown += (_, _) => fetching.End(); PreviewMouseWheel += (_, _) => fetching.End(); PreviewKeyDown += (_, _) => fetching.End();
        Root.DockIn(strip);
        var body = new Grid(); body.Children.Add(panes); body.Children.Add(calendarFrame);
        Root.DockIn(body);

        desk.Noticed += Show; desk.Unsaid += Unsay; desk.Sending += OnSending; desk.UndoChanged += ShowCommands; desk.WorkspaceChanged += OnWorkspace; desk.Removing += OnRemoving; desk.KeptUnread += OnKeptUnread;
        desk.ShowInline = id => { if (closing) return false; Restore(); ShowDraft(id, true); return true; };
        desk.Inline = id => drafts.FirstOrDefault(d => d.Id == id)?.View; desk.Discarded += id => { if (drafts.FirstOrDefault(d => d.Id == id) is { } d) Remove(d, true); };
        desk.Leave = () => EndAsync(() => SettleAsync(false));
        statusClear.Tick += (_, _) => { statusClear.Stop(); Summarise(); };
        countdown.Tick += (_, _) => ShowOutgoing();
        refresh.Tick += (_, _) => Renew(); tomorrow.Tick += (_, _) => { tomorrow.Stop(); Turned(); }; Activated += (_, _) => Turned();
        list.PreviewMouseMove += (_, e) => { var at = e.GetPosition(this); if (at != aim) (aim, aimed) = (at, Environment.TickCount64); };
        filling.Tick += (_, _) => { filling.Stop(); _ = RefreshAsync(); };
        typing.Tick += (_, _) => { typing.Stop(); _ = SearchAsync(); };
        opening.Tick += (_, _) => { opening.Stop(); if (list.SelectedItem is MessageItem i && list.SelectedItems.Count == 1) _ = OpenAsync(i); };
        reading.Tick += (_, _) => { reading.Stop(); if (displayed is { } d && reader.Row?.Key == d.Key && d.Header.Unread) _ = desk.SetUnreadAsync([d], false, true); };

        // A saved email dropped anywhere opens. The composer takes files itself, as attachments.
        AllowDrop = true;
        DragOver += (_, e) => { if (e.Handled) return; e.Handled = true; e.Effects = Messages(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; };
        Drop += async (_, e) => { if (e.Handled) return; e.Handled = true; foreach (var path in Messages(e)) await new AttachedMessage(desk, this).OpenAsync(path); };
        PreviewKeyDown += OnKey;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; _ = TravelAsync(false); } else if (e.ChangedButton == MouseButton.XButton2) { e.Handled = true; _ = TravelAsync(true); } };
        Activated += (_, _) => { if (TaskbarItemInfo != null && badge <= 0) TaskbarItemInfo.Overlay = null; MailNotice.Current(desk)?.Leave(); missed.Clear(); };
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSession; Closed += (_, _) => Microsoft.Win32.SystemEvents.SessionSwitch -= OnSession;
        Leisure.Follow(this, TimeSpan.FromMinutes(1));
        Closing += OnClosing;
        Mark();
    }

    // ---- Start and close ---------------------------------------------------------------------------------------------

    /// <summary>Opens the last used mailbox and restores the last position and open drafts.</summary>
    readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Done when there is something to see: the first list, the introduction, or why there is neither.</summary>
    public Task Opened => opened.Task;
    public async Task StartAsync(string? mailTo = null, string? file = null) { try { await BeginAsync(mailTo, file); } finally { opened.TrySetResult(); } }
    /// <summary>What the start is doing, for the launch window.</summary>
    internal Action<string> Told = static _ => { };
    async Task BeginAsync(string? mailTo, string? file)
    {
        sync.Text = "Opening the mailbox…";
        var warm = Desk.Surface.WarmAsync(); bool newcomer = !Pref.Welcomed;
        if (!Desk.Connected && !Pref.Welcomed)
        {
            var kept = await Desk.Kept.FoundAsync(); if (kept != null) opened.TrySetResult();
            if (kept == null || !await Desk.Kept.OfferAsync(this, kept))
            {
                var introduction = WelcomeAsync(); opened.TrySetResult(); if (await introduction is not { } first) return;
                Pref.Mailbox = first; Pref.Welcomed = true; Desk.SavePreferences();
            }
            else Pref.Mailbox = Desk.Accounts.All is { Count: 1 } one ? Workspace.KindOf(one[0].Id) : Workspace.Together;
        }
        string meant = Pref.Mailbox; bool lost = Desk.Accounts.All.Count == 0 && Desk.Accounts.Damaged;
        if (!Desk.Connected && !await Desk.Guard(() => PatientlyAsync(meant), "The mailbox could not be opened."))
        {
            // A broken Outlook connection must not keep the practice mailbox and its drafts out of reach.
            if (meant == Workspace.Practice || !await Desk.Guard(() => Desk.ConnectAsync(Workspace.Practice), "The practice mailbox could not be opened.")) return;
            // It stands in for the real one and doesn't take its place: the next start opens that again.
            Pref.Mailbox = meant; StandIn("Your mailbox could not be opened, so this is the practice mailbox. Its mail is made up.", "Open my mailbox", () => _ = SwitchAsync(meant));
        }
        else if (lost && Desk.Work.Kind == Workspace.Practice)
        {
            // Most people keep no settings file. Without one, the way on is adding the account again.
            Pref.Mailbox = meant; bool kept = await Desk.Kept.FoundAsync() != null; StandIn("Correspo can't read its list of accounts, so this is the practice mailbox. Your own mail is safe with your mail service.", kept ? "Bring my settings back" : null, () => _ = BringBackAsync());
        }
        Told("Reading your subjects"); await Ready; Told($"{Plural(allSubjects.Count, "subject")} ready"); if (newcomer || mailTo == null && file == null) TellNews(newcomer); opened.TrySetResult();
        await warm;
        if (Desk.Surface.Problem is { } problem) Show(new(problem, Problem: true));
        if (mailTo != null) await MailTo.ComposeAsync(this, mailTo);
        else if (file != null) await new AttachedMessage(Desk, this).OpenAsync(file);
    }
    /// <summary>A file that is in use for a moment, or a stop while two accounts are being put together, is over in a second or two.</summary>
    async Task PatientlyAsync(string kind)
    {
        for (int i = 0; ; i++) try { await Desk.ConnectAsync(kind); return; } catch (Exception ex) when (i < 2 && ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or MailException { Error: MailError.Conflict }) { await Task.Delay(700 * (i + 1)); }
    }
    readonly Decorator standInBar = new() { Visibility = Visibility.Collapsed };
    /// <summary>Says for as long as it is true that the practice mailbox is open in place of the real one.</summary>
    void StandIn(string text, string? label, Action run)
    {
        (string, Action) accounts = ("Accounts", () => Preferences.Open(this, Preferences.Accounts)); var bar = label == null ? ReaderView.Bar(Icons.Warning, text, true, accounts) : ReaderView.Bar(Icons.Warning, text, true, (label, run), accounts); bar.Margin = new(Space.X2, Space.X2, Space.X2, 0); standInBar.Child = bar; standInBar.Show(true);
    }
    /// <summary>The settings file in the documents knows the accounts too.</summary>
    async Task BringBackAsync()
    {
        if (await Desk.Kept.FoundAsync() is not { } kept) { Desk.Say("There is no settings file on this PC. Add your account again under Accounts.", problem: true); Preferences.Open(this, Preferences.Accounts); return; }
        if (Dialog.Ask(this, "Bring your settings back?", "Correspo found its settings file on this PC: " + KeptSettings.Describe(kept), "Bring them back", "Cancel") != 0) return;
        string? kind = null; if (await Desk.Guard(async () => kind = await Desk.Kept.BringAsync(kept), "The settings could not be brought back.") && kind != null) await SwitchAsync(kind);
    }
    /// <summary>The introduction and the sign-in page take the whole window. Null when the window closes before a mailbox was chosen.</summary>
    internal async Task<string?> WelcomeAsync(int step = 0)
    {
        if (Welcome != null) return null;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously); var hidden = Root.Children.OfType<UIElement>().Where(e => e != Band && e.Visibility == Visibility.Visible).ToList();
        var view = Welcome = new(this) { Leave = Desk.Connected ? () => done.TrySetResult(null) : null }; if (step > 0) view.Go(step);
        view.Chosen += kind => { if (kind != Workspace.Outlook || Desk.Holds(kind) || AllowOutlook()) done.TrySetResult(kind); };
        void Gone(object? sender, EventArgs e) => done.TrySetResult(null);
        Closed += Gone; foreach (var e in hidden) e.Show(false); titleRow.Visibility = Visibility.Hidden; Band.Tint("Bar"); Root.DockIn(view); view.Next.Focus();
        try { return await done.Task; }
        finally { Closed -= Gone; Root.Children.Remove(view); Welcome = null; Band.Tint("Tabs"); titleRow.Visibility = Visibility.Visible; foreach (var e in hidden) e.Show(true); }
    }
    internal WelcomeView? Welcome { get; private set; }
    /// <summary>Shows the introduction again, over the mailbox that is open.</summary>
    internal async Task IntroduceAsync() { if (await WelcomeAsync() is { } kind) await SwitchAsync(kind, true); }
    public Task Ready { get; private set; } = Task.CompletedTask;
    void OnWorkspace() => Ready = RestoreAsync();
    async Task RestoreAsync()
    {
        if (previous is { } p) { p.Changed -= OnMailboxChanged; p.StatusChanged -= OnSyncStatus; }
        if (Desk.Work.Kind != Workspace.Practice) { standInBar.Show(false); standInBar.Child = null; }
        previous = Desk.Work.Mailbox; previous.Changed += OnMailboxChanged; previous.StatusChanged += OnSyncStatus; arrivals = new(previous.Status.LastSync ?? Desk.Work.Now); missed.Clear();
        // One account of several can lose its sign-in while the mailbox as a whole stays online, and then its status says nothing new.
        if (service != null) service.ConnectionChanged -= OnConnection; service = Desk.Work.Provider; service.ConnectionChanged += OnConnection;
        // An offer about the mailbox that was just left would have nothing to act on.
        if (action != null) { statusClear.Stop(); action = null; Summarise(); }
        rowsByKey.Clear(); subjectsById.Clear(); history.Clear(); future.Clear(); reader.Clear(); displayed = null; ClearDrafts();
        (calendar as IDisposable)?.Dispose(); calendar = null; calendarFrame.Child = null; ShowCalendar(false);
        mailbox.Text = Desk.Work.Title; mailbox.ToolTip = Desk.Work.Own ? string.Join('\n', Desk.Work.Owners.Select(o => o.Address)) : Desk.Work.Provider.Info.Limitation ?? "A fictional mail service on this PC. Nothing sent here reaches a real person.";
        // Correspo starts with what came in, unless the settings say to go on where it was closed. A mailbox that is changed to later is always as it was left.
        var left = Pref.Places.GetValueOrDefault(Desk.Work.Kind);
        place = left == null || !begun && Pref.StartWith == StartWith.Inbox ? Start with { Account = left?.Account } : left; begun = true;
        // The account that was shown may be gone, or be the only one left.
        if (AccountFace.Of(Desk.Work.Mailbox.Accounts, Pref) is var known && (known.Count < 2 || known.All(f => f.Id != place.Account))) place = place with { Account = null };
        if (place.Account is { } last && Desk.Work.AccountOf(last) is not { Shared: false }) place = new Place(ListScope.Latest);
        listedAccount = place.Account; ShowAccounts(); ShowSync(Desk.Work.Mailbox.Status); ShowFolders();
        if ((place.Scope.Within ?? place.Scope) is { Kind: ScopeKind.Subject, Id: { } id })
        {
            // Subjects can merge, and then an old id leads to the one that is left.
            var there = await Desk.Work.Mailbox.SubjectAsync(id, CancellationToken.None) is { } folder ? ListScope.Subject(folder.Id) : null;
            // A subject that is gone leaves the email that was open in it, and that is shown among the latest mail.
            place = there == null ? new Place(ListScope.Latest, Selected: place.Selected, ReaderOffset: place.ReaderOffset, Apart: true, Account: place.Account) : place with { Scope = place.Scope.Within != null ? place.Scope with { Within = there } : there };
        }
        // 0.1.0 could keep a search to one list. The field searches all mail now, and leaving the search still returns to that list.
        if (place.Scope is { Kind: ScopeKind.Search, Within: { } began }) { history.Push(new Place(began, Account: place.Account)); place = place with { Scope = place.Scope with { Within = null }, QueryScope = "All" }; }
        await Task.WhenAll(LoadSubjectsAsync(), LoadAsync(true));
        foreach (var draft in Pref.OpenDrafts.GetValueOrDefault(Desk.Work.Kind) ?? [])
            if (await Desk.Work.Drafts.GetAsync(draft, CancellationToken.None) is { State: DraftState.Editing or DraftState.Failed } d) AddDraft(d.Id, d.Subject);
        if (list.SelectedItem is MessageItem { Key.IsLocalDraft: true } writing && active == null) await OpenAsync(writing);
        ShowCommands(); ShowOutgoing(); Summarise();
        // Reminders run from the start, not from the first visit to the calendar.
        CalendarBook.For(Desk);
    }
    bool begun;
    IMailbox? previous; IMailProvider? service;
    void OnConnection(Connection c) => Dispatcher.InvokeAsync(() => { if (!closing && Desk.Connected) ShowSync(Desk.Work.Mailbox.Status); });
    /// <summary>A second launch, perhaps with a mailto link or a saved email.</summary>
    internal void Receive(StartOptions options) => Dispatcher.InvokeAsync(() => { if (closing) { Next = options; Desk.Work?.Online.Hurry(); return; } Restore(); if (options.MailTo is { } link) _ = MailTo.ComposeAsync(this, link); else if (options.File is { } file) _ = new AttachedMessage(Desk, this).OpenAsync(file); else if (options.EmailOf is { } of) _ = FileMenu.ShowEmailAsync(this, of); });
    /// <summary>Correspo was started again while it was still closing, so it opens again right after.</summary>
    internal StartOptions? Next { get; private set; }
    static string[] Messages(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] paths ? [.. paths.Where(AttachedMessage.IsFile).Take(10)] : [];
    internal void Restore() { if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this); Activate(); }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        if (await CloseAsync()) Close();
    }
    /// <summary>Windows is shutting down or signing out. It waits a few seconds, and then ends Correspo whatever it is doing. So the drafts and the settings are saved now, and nothing is asked.</summary>
    internal void Hasten()
    {
        if (closing || !Desk.Connected) return;
        async Task KeepAllAsync()
        {
            await KeepOpenAsync(); await RememberAsync(); Pref.Places[Desk.Work.Kind] = place; Pref.OpenDrafts[Desk.Work.Kind] = drafts.Select(d => d.Id).ToList();
        }
        var frame = new DispatcherFrame(); _ = Task.WhenAny(Desk.Guard(KeepAllAsync, "Not everything could be saved."), Task.Delay(3500)).ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame); Desk.Remember();
    }
    /// <summary>Saves every open draft and the current position. False keeps the window open because something isn't safe yet.</summary>
    internal Task<bool> CloseAsync() => EndAsync(CloseNowAsync);
    async Task<bool> CloseNowAsync()
    {
        if (!await SettleAsync(true)) return false;
        Pref.Maximized = WindowState == WindowState.Maximized;
        if (RestoreBounds.Width > 0 && !double.IsInfinity(RestoreBounds.Width)) { Pref.W = RestoreBounds.Width; Pref.H = RestoreBounds.Height; }
        closing = true;
        ClearDrafts(); reader.Dispose(); (calendar as IDisposable)?.Dispose();
        foreach (var t in new[] { refresh, filling, typing, opening, reading, statusClear, countdown, tomorrow }) t.Stop();
        // The last words are still on their way to the mailbox. Nobody has to watch that.
        if (Desk.Work?.Online.Waiting == true) Hide();
        await Desk.CloseAsync();
        return true;
    }

    // ---- Bars --------------------------------------------------------------------------------------------------------

    static Button TabButton(string text, string glyph, Action run)
    {
        var label = LabelText(text, "Ink", Type.Secondary); label.SetResourceReference(MarginProperty, "IconLabelGap"); label.MaxWidth = 172;
        var b = Live(Btn(text, new TabLine(Symbol(glyph, "Sub", Metric.Glyph), label), run)); b.SetResourceReference(StyleProperty, "Tab"); b.Height = Metric.Command + Metric.TabFoot; b.Margin = new(Space.X1 / 2, 0, Space.X1 / 2, 0); b.ToolTip = null;
        // A title that is cut short, or left out for lack of room, can still be read.
        b.MouseEnter += (_, _) => b.ToolTip = Short(label) ? AutomationProperties.GetName(b) : null;
        return b;
    }
    /// <summary>The cross at the end of a tab: the small icon button of the search field, as large as a finger needs and with the same air to the tab's top, bottom and end.</summary>
    static Button TabClose(string hint, Action run)
    {
        var b = SearchBox.Inside(hint, Icons.Close, run).Id("Tab.Close"); b.Width = b.Height = Space.X6; b.Margin = CloseInset; b.Focusable = false;
        return b;
    }
    /// <remarks>A tab's own padding and edge are taken back, so the cross keeps its size in a tab that is lower than the cross and its padding together.</remarks>
    static Thickness CloseInset
    {
        get
        {
            var pad = (Thickness)Application.Current.FindResource("ButtonPadding"); double air = (Metric.Command - Space.X6) / 2;
            return new(Space.X1, air - pad.Top - 1, air - pad.Right - 1, air - pad.Bottom - 1);
        }
    }
    /// <summary>The mark, from the picture the program's icon holds for the size it is shown at. The icon's smallest picture enlarged would be blurred.</summary>
    void ShowMark()
    {
        double need = logo.Width * VisualTreeHelper.GetDpi(this).DpiScaleX * TextScale; if (need == marked) return;
        marks ??= System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/Correspo;component/correspo.ico"), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
        marked = need; logo.Source = marks.OrderBy(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).FirstOrDefault(f => f.PixelWidth >= need - .5) ?? marks.MaxBy(f => f.PixelWidth);
    }
    IReadOnlyList<System.Windows.Media.Imaging.BitmapFrame>? marks; double marked;
    IEnumerable<Control> DraftMenu() => drafts.Select(d => (Control)Option(d.Title, () => ShowDraft(d.Id, true), check: d == active && !InCalendar)).Concat(mails.Select(m => Option(NameOf(m.Row), () => _ = ShowTabAsync(m), check: m == aside && !InCalendar))).Concat(news != null ? [Option("New in Correspo", () => { }, check: true)] : []);
    static bool Short(TextBlock label)
    {
        if (!label.IsVisible) return true;
        var whole = new TextBlock { Text = label.Text, FontSize = label.FontSize, FontFamily = label.FontFamily, FontWeight = label.FontWeight }; whole.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return whole.DesiredSize.Width > label.ActualWidth + 1;
    }
    /// <summary>The search for all mail. Each list has a field of its own for what it shows.</summary>
    FrameworkElement BuildSearch()
    {
        query.Named("Search all mail").Id("Search");
        clearQuery = SearchBox.Inside("Clear search  Esc", Icons.Close, () => _ = LeaveSearchAsync()).Id("Search.Clear"); clearQuery.Visibility = Visibility.Collapsed;
        Button refine = null!; refine = SearchBox.Inside("Add a filter to the search of all mail", Icons.Filter, () => Pop(refine, RefineMenu())).Id("Search.Refine");
        queryFrame = SearchBox.Ground(Live(SearchBox.Frame(query, queryHint, clearQuery, refine)), query, "Top");
        suggest = new(query, queryFrame, OffersAsync, o => { settingQuery = true; bool open = ListSearch.Put(query, o); settingQuery = false; OnQueryTyped(); if (open) _ = suggest.AskAsync(); else suggest.Hide(); }, () => Desk.Connected && Desk.Work.Primary is { } a ? (Desk.Work, a.Id) : null);
        query.TextChanged += (_, _) => OnQueryTyped(); query.PreviewKeyDown += OnQueryKey;
        return queryFrame;
    }
    FrameworkElement BuildCommands()
    {
        // The sidebar's button stands first, above the sidebar. Back and Forward follow it for those who ask for them.
        back = IconButton("Go back  Alt+Left", Icons.Back, () => _ = TravelAsync(false)).Id("Nav.Back"); forward = IconButton("Go forward  Alt+Right", Icons.Forward, () => _ = TravelAsync(true)).Id("Nav.Forward");
        BuildAccounts(); bar.Children.Add(accountsButton);
        bar.Children.Add(IconButton("Show or hide the sidebar", Icons.Menu, ToggleSidebar).Id("Nav.Sidebar")); bar.Children.Add(IconButton("Get new mail  F9", Icons.Sync, () => _ = SyncAsync()).Id("Nav.Sync")); bar.Children.Add(back); bar.Children.Add(forward);
        int group = 0;
        void Divider() { var d = Rule(true); d.Height = Space.X5; dividers.Add((d, ++group)); bar.Children.Add(d); }
        void Add(string name, string keys, UIElement icon, MailCommand c, int rank, int leaves, bool flyout = false)
        {
            var caption = LabelText(name); caption.SetResourceReference(MarginProperty, "IconLabelGap");
            var content = Line(icon, caption); if (flyout) { var v = Symbol(Icons.ChevronDown, "Sub", 10); v.Margin = new(Space.X2, 1, 0, 0); content.Children.Add(v); }
            Button b = null!; b = Btn(keys.Length > 0 ? $"{name}  {keys}" : name, content, () => { if (Once(c, b.IsMouseOver)) _ = Commands.RunAsync(this, c, Chosen, b); Return(b); }).Id("Command." + c);
            ToolTipService.SetShowOnDisabled(b, true);
            if (c == MailCommand.Delete) b.Red();
            commands.Add((b, caption, rank, c)); places[c] = (group, leaves); bar.Children.Add(b);
        }
        Divider(); Add("New mail", "Ctrl+N", MailIcons.NewMail(brush: "Accent"), MailCommand.New, 0, 0); Add("New event", "Ctrl+N", MailIcons.NewEvent(brush: "Accent"), MailCommand.NewMeeting, 0, 0); Add("New online meeting", "", Symbol(Icons.Video, "Accent"), MailCommand.NewOnline, 0, 0);
        Divider(); Add("Reply", "Ctrl+R", MailIcons.Reply(), MailCommand.Reply, 2, 10); Add("Reply All", "Ctrl+Shift+R", MailIcons.ReplyAll(), MailCommand.ReplyAll, 1, 8); Add("Forward", "Ctrl+Shift+F", MailIcons.Forward(), MailCommand.Forward, 3, 7);
        Divider(); Add("Delete", "Delete", Symbol(Icons.Delete), MailCommand.Delete, 5, 9); Add("Archive", "Backspace", Symbol(Icons.Archive, "ArchiveGreen"), MailCommand.Archive, 6, 5); Add("Move", "Ctrl+Shift+V", Symbol(Icons.MoveTo, "ForwardBlue"), MailCommand.Move, 7, 2);
        Divider(); Add("Flag", "Insert", FlagOf(FlagShape.Drawn), MailCommand.Flag, 8, 4, true); Add("Read / Unread", "", Symbol(Icons.Read), MailCommand.ToggleRead, 9, 3); Add("Categorise", "", Symbol(Icons.Tag), MailCommand.Categorise, 10, 1, true);
        Divider(); Add("Undo", "Ctrl+Z", Symbol(Icons.Undo), MailCommand.Undo, 11, 6);
        more = IconButton("More", Icons.More, () => Pop(more, MoreMenu())).Id("Command.More");
        barEnd.Children.Add(more); barEnd.Children.Add(IconButton("Settings  Ctrl+,", Icons.Settings, () => Preferences.Open(this)).Id("Command.Settings"));
        barEnd.HorizontalAlignment = HorizontalAlignment.Right;
        commandBar.Children.Add(bar); commandBar.Children.Add(barEnd);
        // Sizes are taken when a layout has settled with everything showing. Asked for in the middle of a change, a button answers with the size it had.
        commandBar.SizeChanged += (_, _) => FitCommands(); commandBar.LayoutUpdated += (_, _) => { if (!recorded) FitCommands(); };
        return commandBar;
    }
    (MailCommand Command, long At) clicked;
    /// <summary>The second click of a double-click isn't a second command. By then the next email may stand where the first one was.</summary>
    internal bool Once(MailCommand c, bool mouse)
    {
        if (!mouse) return true;
        long now = Environment.TickCount64; bool twice = c != MailCommand.Undo && clicked.Command == c && now - clicked.At <= GetDoubleClickTime(); clicked = (c, now); return !twice;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    /// <summary>A click on a command doesn't keep the keyboard from the list, or the keys that act on mail would do nothing afterwards.</summary>
    void Return(Button b)
    {
        if (b.IsKeyboardFocused && b.IsMouseOver && !Covered && !InCalendar && list.SelectedItem is { } at) list.FocusRow(at);
    }
    /// <summary>Labels leave group by group from the right as the window narrows, so icons never move without a reason. When the icons alone are too many, the last ones move into More.
    /// All of it is worked out from widths taken once, with everything showing.</summary>
    void FitCommands()
    {
        double room = commandBar.ActualWidth; if (room <= 0) return;
        if (!recorded)
        {
            if (!bar.IsMeasureValid || !barEnd.IsMeasureValid || commands.Any(c => !c.Button.IsMeasureValid || !c.Caption.IsMeasureValid || c.Button.Visibility != Visibility.Visible || c.Caption.Visibility != Visibility.Visible)) return;
            full = [.. commands.Select(c => c.Button.DesiredSize.Width)]; labels = [.. commands.Select(c => c.Caption.DesiredSize.Width)]; ruleWidth = dividers[0].Rule.DesiredSize.Width;
            // The bar itself can't be asked for its width: it never wants more than the room it was given.
            fixedWidth = bar.Margin.Left + bar.Children.OfType<Button>().Except(commands.Select(c => c.Button)).Sum(b => b.DesiredSize.Width) + barEnd.DesiredSize.Width + Metric.Group;
            recorded = true;
        }
        room -= fixedWidth;
        // Over the calendar the bar holds what works there. Commands for an email that is out of sight are not shown greyed out: they are not there.
        bool calendar = InCalendar;
        bool[] named = [.. commands.Select(_ => true)], kept = [.. commands.Select(c => calendar == OfCalendar(c.Command))]; var all = Enumerable.Range(0, kept.Length);
        bool Group(int g) => all.Any(i => kept[i] && places[commands[i].Command].Group == g);
        double Need() => all.Sum(i => !kept[i] ? 0 : named[i] ? full[i] : full[i] - labels[i]) + ruleWidth * dividers.Count(d => Group(d.Group));
        // A group keeps its labels or loses them together: one label left among icons reads as a mistake.
        foreach (var group in all.GroupBy(i => places[commands[i].Command].Group).OrderByDescending(g => g.Key)) { if (Need() <= room) break; foreach (int i in group) named[i] = false; }
        foreach (int i in all.Where(i => kept[i] && places[commands[i].Command].Leaves > 0).OrderBy(i => places[commands[i].Command].Leaves)) { if (Need() <= room) break; kept[i] = false; }
        // A button that comes back is measured anew from the inside: hidden, it kept the size it had without its label.
        foreach (int i in all) if (Set(commands[i].Caption, named[i]) | Set(commands[i].Button, kept[i])) Panels.Stale(commands[i].Button);
        foreach (var d in dividers) Set(d.Rule, Group(d.Group));
        static bool Set(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility == v) return false; e.Visibility = v; return true; }
    }
    /// <summary>Sizes that follow the Compact preference, and the parts that a preference shows or hides.</summary>
    /// <param name="edge">Where the sidebar's pane begins.</param>
    void Dress(double edge)
    {
        double gap = Metric.ButtonGap / 2, air = (Metric.Group - Metric.ButtonGap - 1) / 2;
        // The mark, the first button of the bar and what is under it stand on one axis: the squares of the accounts, or else the sidebar's icons.
        double axis = edge + Metric.Pane + Space.X5 / 2;
        logo.Margin = new(axis - logo.Width / 2, 0, Space.X3, 0); ShowMark(); strip.Width = 2 * axis;
        commandBar.Height = Metric.CommandBar; bar.Margin = new(axis - Metric.IconButton / 2 - gap, 0, 0, 0); barEnd.Margin = new(0, 0, Space.X3 - gap, 0);
        foreach (var b in bar.Children.OfType<Button>().Concat(barEnd.Children.OfType<Button>())) b.Margin = new(gap, 0, gap, 0);
        foreach (var c in commands) c.Button.Height = Metric.Command;
        foreach (var d in dividers) d.Rule.Margin = new(Math.Floor(air), 0, Math.Ceiling(air), 0);
        back.Show(Pref.ShowBackForward); forward.Show(Pref.ShowBackForward);
        foreach (var t in new[] { mailTab, calendarTab }.Concat(drafts.Select(d => d.Tab))) { t.Height = Metric.Command + Metric.TabFoot; foreach (var close in ((Panel)t.Content).Children.OfType<Button>()) close.Margin = CloseInset; }
        SearchBox.Fit(queryFrame, Metric.IconButton);
        Refit();
    }
    /// <summary>Shows every command with its label again, to be fitted anew once that has been laid out.</summary>
    void Refit()
    {
        recorded = false;
        foreach (var c in commands) c.Caption.Visibility = c.Button.Visibility = Visibility.Visible;
        foreach (var d in dividers) d.Rule.Visibility = Visibility.Visible;
        // A button that was hidden keeps the size it had with its label gone, and says that this size is still true.
        Panels.Stale(bar);
    }
    /// <summary>What the bar holds over the calendar, in place of everything that acts on an email.</summary>
    static bool OfCalendar(MailCommand c) => c is MailCommand.NewMeeting or MailCommand.NewOnline;
    IEnumerable<Control> MoreMenu()
    {
        // Over the calendar no email is in sight, so nothing that acts on one is offered: what is left are the places to go.
        var items = InCalendar ? [] : Commands.Menu(this, Chosen).ToList(); var first = new List<Control>();
        // What the bar has no room for comes first, in the bar's order, and is not said twice.
        foreach (var (b, _, _, c) in commands.Where(x => !InCalendar && !OfCalendar(x.Command) && x.Button.Visibility != Visibility.Visible))
        {
            string id = "Menu." + (c == MailCommand.ToggleRead ? Chosen.Any(r => r.Header.Unread) ? MailCommand.MarkRead : MailCommand.MarkUnread : c);
            if (items.FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == id) is { } known) { items.Remove(known); first.Add(known); }
            else first.Add(Option(c == MailCommand.Undo && Desk.UndoTitle is { } title ? "Undo " + title.ToLowerInvariant() : AutomationProperties.GetName(b), () => _ = Commands.RunAsync(this, c, Chosen), c == MailCommand.Undo && DraftShown == null ? "Ctrl+Z" : "", enabled: b.IsEnabled, why: b.ToolTip as string).Id(id));
        }
        for (int i = items.Count - 1; i >= 0; i--) if (items[i] is Separator && (i == 0 || i == items.Count - 1 || items[i - 1] is Separator)) items.RemoveAt(i);
        foreach (var i in first) yield return i;
        if (first.Count > 0) yield return new Separator();
        foreach (var i in items) yield return i;
        if (items.Count > 0) yield return new Separator();
        yield return Option("Open message file…", () => _ = AttachedMessage.ChooseAsync(this)).Id("Menu.OpenFile");
        foreach (var i in Tools.Menu(this)) yield return i;
        yield return new Separator();
        var box = new MenuItem { Header = "Mailbox" }.Signed();
        foreach (var i in Mailboxes()) box.Items.Add(i);
        yield return box;
    }
    /// <summary>The user's own accounts first, then what needs none, then the way to add one.</summary>
    internal IEnumerable<Control> Mailboxes()
    {
        var own = Desk.Accounts.All;
        bool here = Desk.Work is { Own: true };
        if (own.Count > 1) yield return Option("All accounts", () => _ = SwitchAsync(Workspace.Together), check: here && Viewed == null).Id("Mailbox.All");
        foreach (var a in own) yield return Option(a.Address, () => _ = SwitchAsync(Workspace.KindOf(a.Id)), check: here && (own.Count == 1 || Viewed == a.Id)).Id("Mailbox." + a.Id);
        if (own.Count > 0) yield return new Separator();
        yield return Option("Practice mailbox", () => _ = SwitchAsync(Workspace.Practice), check: Desk.Work?.Kind == Workspace.Practice);
        yield return Option("Outlook, read-only", () => _ = SwitchAsync(Workspace.Outlook), check: Desk.Work?.Kind == Workspace.Outlook);
        yield return new Separator();
        yield return Option("Add account…", () => SignInWindow.Open(this)).Id("Mailbox.Add");
        yield return Option("Manage accounts…", () => Preferences.Open(this, Preferences.Accounts)).Id("Mailbox.Manage");
    }
    DockPanel BuildStatus()
    {
        var bottom = new DockPanel { Height = Space.X8, Margin = new(Space.X4, 0, Space.X2, 0) };
        var chip = Btn("Change mailbox", mailbox, () => { }).Id("Status.Mailbox"); chip.Padding = new(Space.X2, 2, Space.X2, 2); chip.VerticalAlignment = VerticalAlignment.Center;
        chip.Click += (_, _) => Pop(chip, Mailboxes(), PlacementMode.Top);
        bottom.DockIn(chip, Dock.Right); bottom.DockIn(Tools.Indicator(this), Dock.Right); sync.Margin = new(18, 0, 8, 0); sync.Id("Status.Sync"); bottom.DockIn(signAgain, Dock.Right); bottom.DockIn(sync, Dock.Right);
        outgoing.Margin = new(18, 0, 0, 0); outgoing.MaxWidth = 380; var sending = Line(outgoing, outgoingAction); bottom.DockIn(sending, Dock.Right);
        status.Id("Status"); System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        var left = new DockPanel { LastChildFill = false }; left.DockIn(status); left.DockIn(statusAction); bottom.DockIn(left);
        return bottom;
    }
    /// <summary>Whether classic Outlook is there to be read, and the user agrees to it.</summary>
    bool AllowOutlook()
    {
        var check = Correspo.Live.OutlookProvider.Check();
        if (!check.Installed || !check.Running) { Dialog.Tell(this, "Outlook isn't available", check.Message); return false; }
        return Dialog.Ask(this, "Connect to Outlook, read-only?", "Correspo reads the mail in your open classic Outlook and builds a private search index on this PC. It never sends, moves, marks or deletes anything there.", "Connect", "Cancel") == 0;
    }
    /// <param name="agreed">The user already agreed to have Outlook read.</param>
    internal async Task SwitchAsync(string kind, bool agreed = false)
    {
        if (Reconsider()) return;
        if (!Desk.Holds(kind))
        {
            if (kind == Workspace.Outlook && !agreed && !AllowOutlook()) return;
            sync.Text = "Opening the mailbox…";
            await Desk.Guard(() => Desk.SwitchAsync(kind), "The mailbox could not be opened.");
            if (!closing && Desk.Connected) ShowSync(Desk.Work!.Mailbox.Status);
            if (!Desk.Holds(kind)) return; await Ready;
        }
        // Where all accounts are open together, choosing one shows that one.
        if (kind == Workspace.Together || Workspace.AccountIn(kind) != null && faces.Count > 1) await ChooseAccountAsync(Workspace.AccountIn(kind));
    }

    // ---- Status ------------------------------------------------------------------------------------------------------

    void Show(Notice n)
    {
        problem = n.Problem; status.Text = n.Text; status.SetResourceReference(TextBlock.ForegroundProperty, n.Problem ? "Problem" : "Ink"); status.ToolTip = n.Text;
        statusAction.Show(n.Run != null); action = n.Run;
        if (n.Label != null) { ((TextBlock)statusAction.Content).Text = n.Label; statusAction.Named(n.Label).ToolTip = null; }
        statusClear.Stop(); statusClear.Interval = TimeSpan.FromSeconds(n.Problem ? 20 : 9); statusClear.Start();
        statusAction.Click -= RunAction; statusAction.Click += RunAction;
    }
    void Unsay(string text) { if (status.Text != text) return; statusClear.Stop(); Summarise(); }
    Action? action; bool problem;
    /// <summary>Something stands in the line that has to be read, or can still be answered. News of mail waits behind it, and the list shows the mail anyway.</summary>
    bool Pending => statusClear.IsEnabled && (problem || action != null);
    void RunAction(object sender, RoutedEventArgs e) { var run = action; statusClear.Stop(); Summarise(); run?.Invoke(); }
    void Summarise()
    {
        if (statusClear.IsEnabled) return;
        statusAction.Visibility = Visibility.Collapsed; action = null; status.ToolTip = null; status.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
        if (InCalendar) { status.Text = ""; return; }
        int selected = list.SelectedItems.Count;
        status.Text = selected > 1 ? $"{selected} selected of {Plural(rows.Count, "message")}" : Plural(rows.Count, "message");
    }
    void OnSyncStatus(SyncStatus s) => Dispatcher.InvokeAsync(() => ShowSync(s));
    void ShowSync(SyncStatus s)
    {
        if (!Desk.Connected || Desk.Work.Mailbox.Status is not { } now) return;
        s = now; if (!s.Busy) arrivals.Settle();
        // A list that couldn't be complete fills in as mail arrives and its text is read, without being asked again.
        if (partial && s is { IndexComplete: true, Busy: false }) { filling.Stop(); if (!refresh.IsEnabled) refresh.Start(); } else if (partial && !filling.IsEnabled) filling.Start();
        sync.SetResourceReference(TextBlock.ForegroundProperty, s.Problem != null || s.Connection is Connection.Failed or Connection.SignInRequired ? "Warn" : "Sub");
        var wanting = Desk.Work.Asking; bool ask = wanting != null;
        if (ask != asking) { asking = ask; signAgain.Show(ask); if (partial && !refresh.IsEnabled) refresh.Start(); Preferences.Current(Desk)?.AccountMoved(); }
        sync.Text = ask ? Desk.Work.Owners.Count > 1 ? $"{wanting!.Address} wants you to sign in" : "Your mail service wants you to sign in" : s.Problem != null ? s.Problem.Length > 70 ? "Sync needs attention" : s.Problem : s.Connection switch
        {
            Connection.Offline => "Working offline", Connection.SignInRequired => "Sign in needed", Connection.Failed => "Connection failed", Connection.Connecting => "Connecting…",
            _ => s.Busy && s.Total > 0 && s.Done < s.Total ? $"Updating {s.Done:N0} of {s.Total:N0}" : !s.IndexComplete ? "Indexing message text…" : s.LastSync is { } t ? "Up to date " + t.ToLocalTime().ToString("t") : "Up to date"
        };
        sync.ToolTip = s.Problem ?? (s.LastSync is { } last ? "Last checked " + When.Long(last) : null);
    }
    /// <summary>What this window has written with a time in it, once more on the other clock. The calendar hears of it by itself.</summary>
    void Rewrite()
    {
        if (!Desk.Connected || closing) return;
        foreach (var row in rows) row.Refresh(); ShowSync(Desk.Work.Mailbox.Status); ShowOutgoing(); if (waitingFor is { } id && OnItsWay(Desk.Work).FirstOrDefault(p => p.Draft == id) is { } moving) ShowWaiting(moving);
        foreach (var view in new[] { reader, second }) if (view?.Row is { } open) view.Update(open);
    }
    bool asking;
    async Task SyncAsync()
    {
        PlayRefresh();
        try { await Desk.Guard(async () => { await Desk.Work.Mailbox.SyncAsync(Desk.Work.Life); await RefreshAsync(); }, "Could not check for mail."); } finally { fetching.Finish(); }
    }
    readonly RefreshView fetching = new(); internal RefreshView Fetching => fetching;
    /// <summary>Somebody asked for new mail. A draft that is being written is never covered, and neither is a list with nothing in it.</summary>
    void PlayRefresh()
    {
        if (!Scrolling.Motion || !Desk.Connected || InCalendar || Welcome != null || rows.Count == 0 || !panes.IsVisible || !list.IsLoaded) return;
        Rect In(FrameworkElement e) => e.TransformToAncestor(panes).TransformBounds(new(e.RenderSize));
        var pane = In(listFrame); var at = In(list); var part = new Rect(pane.X, at.Y, pane.Width, Math.Max(0, pane.Bottom - at.Y)); var inset = (Thickness)Application.Current.Resources["RowInset"]; var seen = new List<Rect>();
        for (int i = list.IndexAt(list.Offset); i < rows.Count && list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row; i++)
        {
            var r = In(row); double head = list.HeadOf(i); r = new(r.X, r.Y + head, r.Width, Math.Max(0, r.Height - head)); if (r.Top >= part.Bottom) break; if (r.Bottom <= part.Top + 8) continue;
            seen.Add(new(r.X + inset.Left, Math.Max(part.Top, r.Y), Math.Max(0, r.Width - inset.Left - inset.Right), r.Bottom - Math.Max(part.Top, r.Y)));
        }
        bool mail = active == null && reader.IsVisible && reader.Row != null; var other = In(readFrame);
        if (mail) reader.Veil(true);
        fetching.Begin(Pref.Waiting, Pref.Rounded ? Metric.PanelRadius : 0, new(pane, part, seen, shades.Shade(listFrame)), mail ? new(other, other, [], shades.Shade(readFrame)) : null, () => { if (mail) reader.Veil(false); });
    }

    // ---- Shape and size ----------------------------------------------------------------------------------------------

    Thumb Grip(string name, Action<double> set, Func<double> get, Action reset)
    {
        var t = new Thumb { Width = 8, Cursor = Cursors.SizeWE, Template = (ControlTemplate)Application.Current.FindResource("SideGrip"), HorizontalAlignment = HorizontalAlignment.Left, Focusable = true }.Named(name);
        double start = 0;
        t.DragStarted += (_, _) => start = get();
        t.DragDelta += (_, e) => { set(start + (Mouse.GetPosition(panes).X - origin)); Arrange(); };
        t.PreviewMouseLeftButtonDown += (_, e) => origin = e.GetPosition(panes).X;
        t.DragCompleted += (_, _) => Desk.SavePreferences();
        t.MouseDoubleClick += (_, _) => { reset(); Arrange(); Desk.SavePreferences(); };
        t.KeyDown += (_, e) => { if (e.Key is Key.Left or Key.Right) { set(get() + (e.Key == Key.Left ? -16 : 16)); Arrange(); e.Handled = true; } };
        return t;
    }
    double origin;
    void ToggleSidebar()
    {
        if (sideFrame.IsVisible) { Pref.Collapse = true; forceSide = false; }
        else { Pref.Collapse = false; forceSide = true; }
        Arrange(); Desk.SavePreferences();
    }
    /// <summary>Works out all three widths at once from the window width and the remembered choices. Nothing here depends on the previous result, so widths can't oscillate.</summary>
    void Arrange()
    {
        double all = panes.ActualWidth; if (all <= 0) return;
        double side = Pref.Collapse ? 0 : Math.Min(Pref.SidebarWidth, all - LeastList - LeastRead);
        if (side < LeastSide) side = !Pref.Collapse && forceSide && all >= LeastSide + LeastList + 220 ? LeastSide : 0;
        double middle = Math.Clamp(Pref.ListWidth, LeastList, Math.Max(LeastList, all - side - LeastRead));
        panes.ColumnDefinitions[0].Width = new(Math.Round(side)); panes.ColumnDefinitions[2].Width = new(Math.Round(middle));
        sideFrame.Show(side > 0); sideGrip.Show(side > 0);
        sideGrip.Margin = new(Math.Round(side) - 4, 0, 0, 0); listGrip.Margin = new(Math.Round(middle) - 4, 0, 0, 0);
        if (all > Pref.SidebarWidth + LeastList + LeastRead) forceSide = false;
    }
    protected override void Restyle()
    {
        if (panes == null || reader == null) return;
        bool round = Pref.Rounded; double line = Pref.PanelOutlines ? Hairline : 0;
        void Panel(Border b, Thickness margin)
        {
            // With square corners the panes touch. A line stands between them where lines are wanted, and a narrow gap where they are not.
            bool last = b == readFrame || b == calendarFrame;
            b.CornerRadius = new(round ? Metric.PanelRadius : 0); b.Margin = round ? margin : new(0, 0, last || line > 0 ? 0 : 3, 0);
            b.BorderThickness = round ? new(line) : new(0, 0, last ? 0 : line, 0); b.SetResourceReference(Border.BorderBrushProperty, "Line");
        }
        Ground();
        Panel(sideFrame, new(8, 8, 4, 8)); Panel(listFrame, new(4, 8, 4, 8)); Panel(readFrame, new(4, 8, 8, 8)); Panel(calendarFrame, new(8));
        // The calendar has two panes of its own, which take their look from it.
        calendarFrame.BorderThickness = new(0);
        Dress(round ? Space.X2 + line : 0); DressSidebar();
        reader.Restyle(); second?.Restyle(); foreach (var d in drafts) d.View?.Restyle();
        // The accounts get their new colours first, because every row shows the one it belongs to.
        int top = list.IndexAt(list.Offset); Mark(); ShowAccounts(); list.SetValue(MessageRowView.LookProperty, Look()); Arrange();
        // Rows already on screen use brushes by reference, but their height depends on density.
        if (list.IsLoaded && dense != Pref.Compact) { dense = Pref.Compact; Dispatcher.InvokeAsync(() => list.ScrollToRow(top), DispatcherPriority.Loaded); }
    }
    bool? dense;
    /// <summary>The email and the draft on screen are drawn by a browser, which knows nothing of the pane around it. They take the pane's shade, so no edge shows between them.</summary>
    void Ground() { string shade = shades.Shade(readFrame); reader.Ground = shade; if (second != null) second.Ground = shade; foreach (var d in drafts) if (d.View is { } view) view.Ground = shade; }

    void ShowCalendar(bool on)
    {
        if (on && !Desk.Connected) return; if (on) CloseNews();
        if (on && calendar == null) calendarFrame.Child = calendar = Calendar.Create(Desk, this);
        calendarFrame.Show(on); panes.Visibility = on ? Visibility.Hidden : Visibility.Visible; commandBar.Visibility = Visibility.Visible;
        // Browser windows ignore their parent's opacity, so the hidden pane is taken out of the tree's visibility.
        stage.Show(!on); Mark();
        // A toolbar above the calendar must never act on an email that is out of sight, and the status bar must not count it.
        ShowAccounts(); ShowCommands(); FitCommands(); Summarise();
    }
    internal bool CalendarShown => calendarFrame.IsVisible;
    bool InCalendar => calendarFrame.Visibility == Visibility.Visible;
    void Mark()
    {
        void Set(Button b, bool on) { TabShape.SetChosen(b, on); ((TextBlock)((StackPanel)b.Content).Children[1]).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
        bool cal = calendarFrame.IsVisible || calendarFrame.Visibility == Visibility.Visible;
        Set(mailTab, !cal && !Covered); Set(calendarTab, cal);
        foreach (var d in drafts) Set(d.Tab, !cal && d == active);
        foreach (var m in mails) Set(m.Tab, !cal && m == aside); if (newsTab != null) Set(newsTab, true);
    }
}
