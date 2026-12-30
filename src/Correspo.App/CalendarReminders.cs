using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Correspo.Shell;

/// <summary>One line in the reminder window: an event, or a message the user asked to be reminded of.</summary>
sealed record Reminder(string Key, DateTimeOffset Start, CalendarItem? Event, MessageRow? Mail);

/// <summary>Watches the desk clock and keeps one small window with everything that is due.</summary>
sealed class CalendarReminders
{
    readonly CalendarBook book;
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(10) };
    Fetched? upcoming; List<MessageRow> flagged = []; DateTimeOffset loaded; bool stale = true, mailStale = true, stopped, checking;
    ReminderWindow? window;
#if CHECKS
    /// <summary>Checks of other parts shouldn't meet reminder windows they never asked for.</summary>
    internal static bool Automatic;
#endif
    internal ReminderWindow? Window => window;

    public CalendarReminders(CalendarBook book)
    {
        this.book = book; watch.Tick += (_, _) => _ = CheckAsync();
    }
    public void Start()
    {
        book.Changed += () => { stale = true; if (window == null) return; var due = Due(); if (due.Count > 0) window.Fill(due); else window.Close(); _ = CheckAsync(); };
        var ui = Dispatcher.CurrentDispatcher;
        book.Work.Mailbox.Changed += change => { if ((change.Aspects & MailboxAspect.Messages) != 0) ui.InvokeAsync(() => { mailStale = true; if (window != null) _ = CheckAsync(); }); };
        if (book.State.Checked == default) { book.State.Checked = book.Work.Clock.GetUtcNow(); book.Keep(); }
#if CHECKS
        if (!Automatic) return;
#endif
        watch.Start(); _ = CheckAsync();
    }
    public void Stop() { stopped = true; watch.Stop(); window?.Close(); }

    static string Key(CalendarEvent e) => $"{e.Uid}|{(e.Occurrence ?? e.Start).UtcDateTime:O}";
    static string Key(MessageRow m) => $"mail|{m.Key}";
    DateTimeOffset StartOf(CalendarItem i) => i.Event.AllDay ? CalendarTime.At(i.Start, book.Zone) : i.Event.Start;
    DateTimeOffset EndOf(CalendarItem i) => i.Event.AllDay ? CalendarTime.At(i.End, book.Zone) : i.Event.End;

    /// <summary>Everything due now, soonest first. An event that is over still counts when its reminder came while Correspo was closed.</summary>
    internal List<Reminder> Due()
    {
        var now = book.Work.Clock.GetUtcNow(); var state = book.State;
        // A reminder answered for another time of the same event or message no longer counts.
        bool Open(string key, DateTimeOffset start) => !state.Reminders.TryGetValue(key, out var mark) || mark.Start != start || mark.Until <= now;
        var events = !state.Remind || upcoming == null ? [] : book.Lay(upcoming).Where(i =>
        {
            if (i.Event is not { Cancelled: false, ReminderMinutes: { } minutes } || i.Event.MyResponse == ResponseStatus.Declined) return false;
            var at = StartOf(i).AddMinutes(-minutes);
            if (at > now || EndOf(i) <= now && at < state.Checked) return false;
            return Open(Key(i.Event), StartOf(i));
        }).DistinctBy(i => Key(i.Event)).Select(i => new Reminder(Key(i.Event), StartOf(i), i, null));
        // The user asked for these one by one, so they come even when the calendar's reminders are off. While Correspo only reads Outlook, Outlook reminds.
        var mail = !book.Work.Can(Capability.ChangeState) ? [] : flagged.Where(m => m.Header.Flag.Reminder is { } at && at <= now && Open(Key(m), at)).Select(m => new Reminder(Key(m), m.Header.Flag.Reminder!.Value, null, m));
        return events.Concat(mail).OrderBy(r => r.Start).ToList();
    }
    /// <summary>Days. What somebody missed while Correspo was closed is waiting at the next start, after a holiday too.</summary>
    const int Longest = 30;
    /// <summary>Whether the user is in a meeting: something in one of their own calendars that others see as busy, and that lasts less than a day.</summary>
    internal bool Meeting(DateTimeOffset now) => upcoming != null && book.Lay(upcoming).Any(i => i.Event is { Cancelled: false, AllDay: false, ShowAs: BusyStatus.Busy or BusyStatus.OutOfOffice } && i.Event.MyResponse != ResponseStatus.Declined && StartOf(i) <= now && EndOf(i) > now);
    internal async Task CheckAsync()
    {
        if (stopped || checking) return;
        checking = true;
        try
        {
            var now = book.Work.Clock.GetUtcNow();
            if (mailStale)
            {
                mailStale = false;
                flagged = (await book.Work.Mailbox.ListAsync(new ListScope(ScopeKind.Flagged), BoxFilter.All, book.Work.Life)).Rows.Where(m => m.Header.Flag is { State: FlagState.Flagged, Reminder: not null }).ToList();
            }
            if ((book.State.Remind || book.Desk.Pref.QuietMeetings) && (stale || (now - loaded).Duration() > TimeSpan.FromMinutes(30)))
            {
                // Shared calendars belong to a team, so their events don't call for the user's attention.
                var own = book.Accounts.Where(a => a.Own).Select(a => a.Id).ToList(); stale = false;
                var from = book.Today.AddDays(-Math.Clamp((int)Math.Ceiling((now - book.State.Checked).TotalDays) + 1, 2, Longest));
                var found = await book.FetchAsync(from, book.Today.AddDays(16), own, book.Work.Life);
                upcoming = found.Or(upcoming, true); loaded = now; if (found.Problem != null) stale = true;
            }
            if (stopped) return;
            var due = Due();
            // Everything until now has been looked at, or nobody wants to hear of it. So the next look back doesn't have to go further than this.
            if ((!book.State.Remind || due.Count == 0 && upcoming != null && !stale) && now - book.State.Checked > TimeSpan.FromHours(12)) { book.State.Checked = now; book.Keep(); }
            if (due.Count == 0) { window?.Close(); }
            else
            {
                if (window == null) { window = new ReminderWindow(book, this); var mine = window; mine.Closed += (_, _) => { if (window == mine) window = null; }; mine.Fill(due); mine.Show(); }
                else window.Fill(due);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { stale = mailStale = true; book.Desk.Record(ex); }
        finally { checking = false; }
    }
    /// <param name="wait">Null dismisses the reminder for good.</param>
    internal void Settle(IEnumerable<Reminder> items, TimeSpan? wait)
    {
        var now = book.Work.Clock.GetUtcNow(); var state = book.State;
        foreach (var i in items) state.Reminders[i.Key] = new(i.Start, wait is { } w ? now + w : DateTimeOffset.MaxValue);
        // A message can stay flagged for months, and its dismissed reminder must not come back.
        foreach (var old in state.Reminders.Where(r => r.Value.Start < now.AddDays(-30) && !flagged.Any(m => Key(m) == r.Key)).Select(r => r.Key).ToList()) state.Reminders.Remove(old);
        state.Checked = now; book.Keep(); _ = CheckAsync();
    }
    /// <summary>The window is closing on its own, so nothing may try to close it again.</summary>
    internal void Leave(List<Reminder> left) { window = null; Settle(left, TimeSpan.FromMinutes(5)); }
    internal string Title(Reminder r) => r.Event is { } i ? CalendarBook.TitleOf(i.Event) : SubjectText.Display(r.Mail!.Header.Subject) is { Length: > 0 } s ? s : "(No subject)";
    internal string Detail(Reminder r) => r.Event is { } i ? book.When(i) + (i.Event.Location.Length > 0 ? "  ·  " + i.Event.Location : "") : $"{(r.Mail!.Header.Outgoing ? "To " + (r.Mail.Header.To.FirstOrDefault()?.Display ?? "nobody") : "From " + r.Mail.Header.From.Display)}  ·  Follow up";
    internal string Until(Reminder r)
    {
        if (r.Event is { } i) return Until(i);
        return r.Mail!.Header.Flag.Due is not { } due ? "" : (due.ToLocalTime().Date - book.Work.Now.Date).Days switch { < 0 => "Overdue", 0 => "Due today", 1 => "Due tomorrow", var n => $"Due in {n} days" };
    }
    string Until(CalendarItem i)
    {
        var now = book.Work.Clock.GetUtcNow(); var wait = StartOf(i) - now;
        if (EndOf(i) <= now) return "Ended " + Span(now - EndOf(i), true) + " ago";
        if (i.Event.AllDay) return i.Start == book.Today ? "Today" : i.Start < book.Today ? "Now" : i.Start == book.Today.AddDays(1) ? "Tomorrow" : "In " + Span(wait);
        return wait.TotalMinutes is > -1 and < 1 ? "Now" : wait > TimeSpan.Zero ? "In " + Span(wait) : "Started " + Span(-wait, true) + " ago";
        static string Span(TimeSpan t, bool past = false) => t.TotalMinutes < 1 ? "1 min" : t.TotalMinutes < 60 ? $"{(past ? Math.Floor(t.TotalMinutes) : Math.Ceiling(t.TotalMinutes)):0} min" : t.TotalHours < 24 ? Plural((int)Math.Round(t.TotalHours), "hour") : Plural((int)Math.Round(t.TotalDays), "day");
    }
}

/// <summary>Due events and follow-ups, one line each, without ever taking the keyboard from what the user is typing.</summary>
sealed class ReminderWindow : FrameWindow
{
    static readonly (string Name, TimeSpan Wait)[] waits =
        [("5 minutes", TimeSpan.FromMinutes(5)), ("10 minutes", TimeSpan.FromMinutes(10)), ("15 minutes", TimeSpan.FromMinutes(15)), ("30 minutes", TimeSpan.FromMinutes(30)), ("1 hour", TimeSpan.FromHours(1)), ("2 hours", TimeSpan.FromHours(2)), ("4 hours", TimeSpan.FromHours(4)), ("1 day", TimeSpan.FromDays(1)), ("1 week", TimeSpan.FromDays(7))];
    readonly CalendarBook book; readonly CalendarReminders owner; readonly TextBlock caption;
    readonly ListBox list; readonly Button snooze, dismiss, all, join; readonly ComboBox wait = new ComboBox { Width = 124 }.Named("Snooze for").Id("Reminder.Wait");
    /// <summary>From the corner of the screen. The new-mail notice keeps the same distance.</summary>
    const double Edge = Space.X4;
    List<Reminder> items = []; bool placed;
    internal IReadOnlyList<Reminder> Items => items; internal ListBox List => list; internal Button Snooze => snooze; internal Button Dismiss => dismiss; internal Button DismissAll => all; internal ComboBox Wait => wait;

    public ReminderWindow(CalendarBook book, CalendarReminders owner) : base(book.Desk, "Reminders", Wide, High, 360, 220)
    {
        this.book = book; this.owner = owner; ShowActivated = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.Manual; ShowInTaskbar = true;
        caption = Caption("Reminders", Icons.Bell);
        list = new ListBox { BorderThickness = new(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Extended, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion"), Margin = new(Space.X2) }.Named("What is due").Id("Reminder.List");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        Button Add(string name, Action run, string style = "Action") { var b = Btn(name, name, run, style).Id("Reminder." + name); b.ToolTip = null; b.MinHeight = Metric.Command; b.MinWidth = 72; if (style == "Action") b.Tint("Paper"); return b; }
        snooze = Add("Snooze", () => owner.Settle(Chosen, waits[Math.Max(0, wait.SelectedIndex)].Wait)); dismiss = Add("Dismiss", () => owner.Settle(Chosen, null), "Primary"); all = Add("Dismiss all", () => owner.Settle(items, null));
        join = Add("Join", () => { if (Chosen.FirstOrDefault()?.Event?.Event.OnlineMeetingUrl is { } url) Links.Open(this, url); });
        foreach (var w in waits) wait.Items.Add(w.Name); wait.SelectedIndex = 0; wait.Height = Metric.Command;
        // The window is wide enough for all five on one line. Each brings its own left and top gap, so a second line of them at a narrow width or large text keeps the same spacing.
        var foot = new WrapPanel { Margin = new(Space.X1, Space.X1, Space.X3, Space.X3) }; foreach (var c in new FrameworkElement[] { dismiss, join, wait, snooze, all }) { c.Margin = new(Space.X2, Space.X2, 0, 0); foot.Children.Add(c); }
        Root.DockIn(foot, Dock.Bottom); var paper = new Border { Child = list, Margin = new(Space.X3, Space.X1, Space.X3, 0), BorderThickness = new(1) }.Tint("Paper"); paper.SetResourceReference(Border.BorderBrushProperty, "Line"); paper.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); Root.DockIn(paper);
        list.SelectionChanged += (_, _) => Fit(); list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && Chosen is [var one]) Open(one); };
        PreviewKeyDown += (_, e) => { if (e.OriginalSource is not ListBoxItem) return; if (e.Key == Key.Enter) { e.Handled = true; if (Chosen is [var one]) Open(one); } else if (e.Key == Key.Delete) { e.Handled = true; Raise(dismiss); } };
        Loaded += (_, _) => { if (placed) return; placed = true; Corner(ActualWidth, ActualHeight); }; FitText();
        // Closing the window puts everything off for a while instead of losing it.
        Closing += (_, _) => { if (items.Count > 0 && !book.Work.Life.IsCancellationRequested && owner.Due() is { Count: > 0 } left) owner.Leave(left); };
    }
    const double Wide = 592, High = 300; double fitted;
    void Corner(double width, double height) { var area = SystemParameters.WorkArea; Left = area.Right - width - Edge; Top = area.Bottom - height - Edge; }
    /// <summary>Larger text needs a larger window, as in every dialog, or there is room for one reminder only. It stays in its corner.</summary>
    void FitText()
    {
        if (fitted == TextScale) return; fitted = TextScale; var area = SystemParameters.WorkArea;
        Width = Math.Min(Wide * TextScale, area.Width - Edge * 2); Height = Math.Min(High * TextScale, area.Height - Edge * 2); if (placed) Corner(Width, Height);
    }
    // The text size can change while it is open.
    protected override void Restyle() => FitText();
    /// <summary>Everything but an event's name leaves the user where they are: the main window stays as it is, and when this one closes the program they came from is in front again.</summary>
    protected override bool Returns => false;
    IntPtr came;
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e); came = GetForegroundWindow();
        // The press that activates this window arrives before it does, so the window in front is still the one the user was in.
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook((IntPtr own, int message, IntPtr _, IntPtr _, ref bool _) => { if (message == 0x0021 && GetForegroundWindow() is var front && front != own) came = front; return IntPtr.Zero; });
    }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && GetForegroundWindow() == new WindowInteropHelper(this).Handle) SetForegroundWindow(IsWindowVisible(came) && !IsIconic(came) ? came : GetShellWindow());
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    void Open(Reminder r)
    {
        if (r.Event is not { } i) { book.Main?.Bring(r.Mail!.Key); return; }
        var host = (FrameWindow?)book.Main ?? this; if (host is MainWindow { WindowState: WindowState.Minimized }) SystemCommands.RestoreWindow(host);
        _ = book.OpenAsync(host, i.Event);
    }
    static void Raise(Button b) { if (b.IsEnabled) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b)); }
    List<Reminder> Chosen => list.SelectedItems.OfType<ListBoxItem>().Select(i => (Reminder)i.Tag).ToList();
    public void Fill(List<Reminder> due)
    {
        var kept = Chosen.Select(i => i.Key).ToHashSet(); bool focus = list.IsKeyboardFocusWithin; items = due; list.Items.Clear();
        foreach (var i in due)
        {
            var name = LabelText("", "Ink", Type.Body, true); name.Bidi(owner.Title(i));
            var title = new Button { Style = (Style)Application.Current.FindResource("Link"), Content = name, Focusable = false, HorizontalAlignment = HorizontalAlignment.Left, Tag = i }.Named("Open " + owner.Title(i)).Id("Reminder.Open"); title.Click += (_, _) => Open(i);
            title.MouseEnter += (_, _) => name.TextDecorations = TextDecorations.Underline; title.MouseLeave += (_, _) => name.TextDecorations = null; var left = LabelText(owner.Until(i), "Accent", Type.Secondary); left.Margin = new(Space.X3, 0, 0, 0);
            var detail = LabelText("", "Sub", Type.Secondary); detail.Bidi(owner.Detail(i)); detail.Margin = new(0, 2, 0, 0); detail.TextWrapping = TextWrapping.Wrap; detail.TextTrimming = TextTrimming.None; // Where a meeting is has to be readable whole.
            var text = new StackPanel(); text.Children.Add(title); text.Children.Add(detail);
            var row = new DockPanel { Margin = new(Space.X2, Space.X2, Space.X3, Space.X2) }; row.DockIn(left, Dock.Right); if (i.Mail != null) { var flag = FlagOf(FlagShape.Filled, 16); flag.Margin = new(0, 0, Space.X3, 0); row.DockIn(flag); } row.DockIn(text);
            list.Items.Add(new ListBoxItem { Content = row, Tag = i, IsSelected = kept.Contains(i.Key), Focusable = true, FocusVisualStyle = null, HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(string.Join(", ", new[] { owner.Title(i), owner.Until(i), owner.Detail(i) }.Where(t => t.Length > 0))));
        }
        if (list.SelectedItems.Count == 0 && list.Items.Count > 0) list.SelectedIndex = 0;
        // The rows are new, and the keys belong to the one that is selected.
        if (focus) { list.UpdateLayout(); (list.SelectedItem as ListBoxItem)?.Focus(); }
        caption.Text = Title = Plural(due.Count, "reminder"); all.Show(due.Count > 1); Fit();
    }
    void Fit() { int n = list.SelectedItems.Count; snooze.IsEnabled = dismiss.IsEnabled = n > 0; join.Show(n == 1 && Chosen[0].Event?.Event.OnlineMeetingUrl != null); }
}
