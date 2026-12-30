using System.Globalization;
using System.Windows.Automation;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// Automatic replies for one mailbox, as a page of the preferences. The sentence at the top always describes what the mailbox itself has stored,
/// never what is being edited here, so nobody leaves believing a reply is on when it isn't. Changes reach the mailbox with the window's Save.
/// </summary>
sealed class AutoReplyPage : DockPanel, IPreferencePage, IDisposable
{
    internal const string Glyph = "\uE8F2";
    const string Paused = "\uE738", Info = "\uE946", Redo = "\uE7A6";
    /// <summary>What the search finds here before the page exists.</summary>
    internal static readonly Find[] Finds =
    [
        new("", "Turn automatic replies on or off", "out of office ooo away holiday vacation leave absence absent auto reply autoreply respond", Id: "Replies.Mode"),
        new("", "Schedule automatic replies", "out of office away holiday start end date time period from until", Id: "Replies.Mode"),
        new("", "Replies inside and outside your organisation", "out of office colleagues external internal contacts everyone nobody audience text", Id: "Replies.Side")
    ];
    /// <summary>The least height the text keeps. What is above it scrolls before the text gets smaller than this.</summary>
    internal const double LeastText = 120;
    readonly PreferencesWindow window; readonly Desk desk;
    readonly SlidingSelector mode = new(("Off", "No automatic replies"), ("On", "Reply until you turn it off"), ("Scheduled", "Reply only between two times")) { HorizontalAlignment = HorizontalAlignment.Left };
    readonly SlidingSelector side = new(("Inside your organisation", "The text for colleagues"), ("Outside your organisation", "The text for everyone else")) { HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock statement = Wrapped("", "Ink", Type.Body), reach = Wrapped("", "Sub", Type.Secondary), pending = Wrapped("Your changes reach the mailbox when you choose Save changes.", "Sub", Type.Caption);
    readonly TextBlock note = Wrapped("", "Sub", Type.Secondary), reason = Wrapped("", "Ink", Type.Body), state = Symbol(Icons.Tick, "Sub", Metric.Glyph);
    readonly WrapPanel schedule = new(), tools = new();
    readonly DatePicker startDay = new(), endDay = new(); readonly TimeBox startTime = new("Start time"), endTime = new("End time");
    readonly ComboBox audience = new() { MinWidth = 180 }, accounts = new() { MinWidth = 180 };
    readonly DockPanel accountLine = new(), open = new(); readonly StackPanel audienceLine, closed = new(), upper = new();
    readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, PanningMode = PanningMode.VerticalOnly };
    readonly Border sheet = new();
    readonly Grid stage = new(); readonly MailEditorView?[] editors = new MailEditorView?[2];
    readonly (AutomaticReplies Of, Task Done)?[] opening = new (AutomaticReplies, Task)?[2]; readonly bool[] loaded = new bool[2], edited = new bool[2];
    readonly Dictionary<string, Button> toggles = [];
    // A schedule starts and ends without any event, so the sentence follows the clock as well.
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(30) };
    /// <summary>A page that ends brings back only what was last read from it, so it is read a second after each change.</summary>
    readonly DispatcherTimer keep = new() { Interval = TimeSpan.FromSeconds(1) };
    Workspace? work; IMailProvider? watched; Account? account; AutomaticReplies? stored, opened;
    bool filling, dirty, saving, disposed; string problem = "", paper = "";

    Workspace Work => work!;
    IAutomaticReplies Service => (IAutomaticReplies)Work.Provider;
    Settings Draft => window.Draft;
    internal SlidingSelector Mode => mode;
    internal SlidingSelector Side => side;
    internal ComboBox Audience => audience;
    internal ComboBox AccountBox => accounts;
    internal (DatePicker Day, TimeBox Time) Start => (startDay, startTime);
    internal (DatePicker Day, TimeBox Time) End => (endDay, endTime);
    internal string StatementText => statement.Text;
    internal string ReachText => reach.Text;
    /// <summary>What kept the last save from happening, as the window's footer shows it.</summary>
    internal string ProblemText => problem;
    /// <summary>Why this mailbox has no automatic replies to change, or nothing when it has.</summary>
    internal string WhyText => closed.IsVisible ? reason.Text : "";
    internal bool Dirty => dirty;
    internal bool Saving => saving;
    internal MailEditorView? EditorOf(int which) => editors[which];
    internal bool EditorReady(int which) => loaded[which] && editors[which]?.Ready == true;
    /// <summary>The loading in progress. Completes when the page shows what the mailbox has.</summary>
    internal Task Ready { get; private set; }
    static DateTime Local(DateTimeOffset t) => t.LocalDateTime;

    public AutoReplyPage(PreferencesWindow window)
    {
        this.window = window; desk = window.Desk;
        mode.Motion = side.Motion = () => Draft.Animations && SystemParameters.ClientAreaAnimation;
        mode.Named("Automatic replies").Id("Replies.Mode"); side.Named("Which text").Id("Replies.Side");
        foreach (var (selector, kind, names) in new[] { (mode, "Mode", new[] { "Off", "On", "Scheduled" }), (side, "Side", new[] { "Inside", "Outside" }) })
            for (int i = 0; i < names.Length; i++) selector.Part(i).Id($"Replies.{kind}.{names[i]}");
        mode.Chosen += _ => { if (mode.Selected == (int)AutoReplyMode.Scheduled && !(Stamp(endDay, endTime) > Work.Now)) Suggest(); Touch(); Layout(); };

        accounts.Named("Account these replies are for").Id("Replies.Account");
        accounts.SelectionChanged += (_, _) =>
        {
            if (filling || accounts.SelectedItem is not ComboBoxItem { Tag: Account next } || next.Id == account?.Id) return;
            if (saving || dirty && Dialog.Ask(window, "Discard your changes?", "The automatic replies for this account haven't been saved.", "Discard", "Keep editing") != 0)
            {
                filling = true; accounts.SelectedItem = accounts.Items.Cast<ComboBoxItem>().First(i => ((Account)i.Tag).Id == account?.Id); filling = false; return;
            }
            account = next; Ready = LoadAsync(false);
        };
        accountLine.DockIn(LabelText("Account", "Sub", Type.Secondary)); accounts.Margin = new(Space.X3, 0, 0, 0); accounts.HorizontalAlignment = HorizontalAlignment.Left; accountLine.DockIn(accounts);

        state.Margin = new(0, 2, Space.X3, 0); state.VerticalAlignment = VerticalAlignment.Top; statement.FontWeight = FontWeights.SemiBold; statement.Id("Replies.Statement");
        reach.Margin = new(0, Space.X1, 0, 0); reach.Id("Replies.Reach"); pending.Margin = new(0, Space.X1, 0, 0); pending.Id("Replies.Pending"); pending.Show(false);
        AutomationProperties.SetLiveSetting(statement, AutomationLiveSetting.Polite);
        words.Children.Add(statement); words.Children.Add(reach); words.Children.Add(pending);
        var top = new DockPanel(); top.DockIn(state); top.DockIn(words);

        FrameworkElement Moment(string label, DatePicker day, TimeBox time)
        {
            var l = LabelText(label, "Sub", Type.Secondary); l.MinWidth = 40; day.Width = 148; day.Weeks(CalendarBook.For(desk).Week); time.Width = 116; time.Margin = new(Space.X2, 0, Space.X5, 0);
            day.Named(label + " date").Id($"Replies.{label}.Date"); time.Id($"Replies.{label}.Time");
            // The box inside reports the time the page put there as a change of its own, as late as when it is first shown. Only another text is somebody's change.
            day.SelectedDateChanged += (_, _) => Touch(); time.Changed += Touch; time.TextChanged += (_, _) => { if (!time.IsDropDownOpen && time.Typed != Whole(time.Value)) Touch(); };
            var line = Line(l, day, time); line.Margin = new(0, Space.X3, 0, 0); return line;
        }
        schedule.Children.Add(Moment("Start", startDay, startTime)); schedule.Children.Add(Moment("End", endDay, endTime));

        foreach (var (text, value) in new[] { ("Everyone", ExternalAudience.Everyone), ("My contacts only", ExternalAudience.Contacts), ("Nobody", ExternalAudience.None) }) audience.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        audience.Named("Reply outside to").Id("Replies.Audience"); audience.SelectionChanged += (_, _) => { Touch(); Layout(); };
        var to = LabelText("Reply to", "Sub", Type.Secondary); to.Margin = new(0, 0, Space.X3, 0); audienceLine = Line(to, audience); audienceLine.VerticalAlignment = VerticalAlignment.Center; audienceLine.Margin = new(0, Space.X2, 0, 0);
        side.Margin = new(0, Space.X2, Space.X5, 0); side.VerticalAlignment = VerticalAlignment.Center; side.Chosen += part => { Layout(); _ = OpenEditorAsync(true); };
        var which = new WrapPanel(); which.Children.Add(side); which.Children.Add(audienceLine);

        var rule = Rule(); rule.Margin = new(0, Space.X4, 0, Space.X2);
        foreach (var part in new FrameworkElement[] { accountLine, top, mode, schedule, rule, which }) upper.Children.Add(part);
        // Focus rings at the left edge need a little room inside the scrolling part.
        upper.Margin = new(2, 0, 2, 2); scroller.Margin = new(-2, 0, -2, 0); scroller.Content = upper;

        // The first glyph stands in the middle of its square, so the row moves left until it lines up with the text above.
        BuildTools(); tools.Margin = new(-(Metric.IconButton - Metric.Glyph) / 2, Space.X2, 0, Space.X1);
        note.TextAlignment = TextAlignment.Center; note.VerticalAlignment = VerticalAlignment.Center; note.HorizontalAlignment = HorizontalAlignment.Center; note.MaxWidth = 380; note.Margin = new(Space.X5); stage.Children.Add(note);
        sheet.Child = stage; sheet.SetResourceReference(Border.BorderBrushProperty, "Line"); sheet.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        // A line under the settings says that more of them is beneath, where they have to scroll.
        cut.Show(false); cut.Id("Replies.Cut"); whole = [accountLine, top, mode, pending, schedule, which];
        open.DockIn(scroller, Dock.Top); open.DockIn(cut, Dock.Top); open.DockIn(tools, Dock.Top); open.DockIn(sheet);

        var icon = Symbol(Info, "Accent", Metric.Glyph); icon.Margin = new(0, 2, Space.X3, 0); icon.VerticalAlignment = VerticalAlignment.Top;
        reason.Id("Replies.Why"); AutomationProperties.SetLiveSetting(reason, AutomationLiveSetting.Polite);
        var why = new DockPanel(); why.DockIn(icon); why.DockIn(reason);
        var what = Wrapped("Where a mailbox allows it, this page turns automatic replies on and off, sets the days they run, and keeps one text for colleagues and one for everyone else."); what.Margin = new(Metric.Glyph + Space.X3, Space.X2, 0, 0);
        closed.Children.Add(why); closed.Children.Add(what); closed.MaxWidth = 640; closed.HorizontalAlignment = HorizontalAlignment.Left; closed.Show(false);

        var both = new Grid(); both.Children.Add(open); both.Children.Add(closed); this.DockIn(both);
        open.SizeChanged += (_, _) => Share(); tools.SizeChanged += (_, _) => Share(); upper.SizeChanged += (_, _) => Share();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; _ = SaveAsync(); } };
        minute.Tick += (_, _) => ShowStored(); minute.Start(); this.Timed(ShowStored); keep.Tick += (_, _) => { keep.Stop(); _ = ReadAheadAsync(); };
        Layout();
        Ready = LoadAsync(true);
    }
    // ---- Shape -------------------------------------------------------------------------------------------------------

    public void Fit(double side, double width, double windowHeight)
    {
        double room = Math.Max(0, width - side * 2); bool narrow = room < 420, low = windowHeight < 560;
        Margin = new(side, 0, side, low ? Space.X2 : Space.X4);
        // What scrolls shows no bar until it moves. So a low window keeps the sentence and its switch in sight together, and leaves the line between them out.
        lowWindow = low; Airs();
        mode.Width = Math.Min(300, room); this.side.Width = Math.Min(narrow ? 240 : 400, room);
        // The full names tell the two texts apart. Where they would be cut off, the short ones still do.
        this.side.Part(0).Content = narrow ? "Inside" : "Inside your organisation"; this.side.Part(1).Content = narrow ? "Outside" : "Outside your organisation";
    }
    /// <summary>The text is a browser, which can't lie inside a scrolling area. So in a low window the settings above it scroll and the text keeps a height worth typing in.</summary>
    void Share()
    {
        double free = open.ActualHeight - tools.ActualHeight - tools.Margin.Top - tools.Margin.Bottom, room = Math.Max(Metric.Field * 2, free - LeastText);
        if (!upper.IsLoaded || upper.ActualHeight <= 0) { scroller.MaxHeight = room; return; }
        double End(FrameworkElement part) => part.TranslatePoint(new(0, part.ActualHeight), upper).Y + upper.Margin.Top;
        // The switch is what the page is for. Where the room above the text would end before it, the settings close up as they do in a low window.
        if (!lowRoom) atEase = End(mode);
        bool tight = atEase + Space.X1 > room;
        if (tight != lowRoom) { lowRoom = tight; Airs(); return; }
        // Settings that have to scroll end with a whole one: none is cut through at rest. The text gives a few lines for the switch, where that brings it into sight.
        double all = upper.ActualHeight + upper.Margin.Top + upper.Margin.Bottom, fit = room, key = End(mode) + Space.X1;
        if (all > room + 0.5)
        {
            if (whole.Where(p => p.IsVisible).Select(End).Where(e => e + Space.X1 <= room).ToList() is { Count: > 0 } ends) fit = ends[^1] + Space.X1;
            if (fit < key && key <= free - TextFloor) fit = key;
        }
        scroller.MaxHeight = fit; cut.Show(all > fit + 0.5);
    }
    void Airs()
    {
        bool low = lowWindow || lowRoom;
        reach.Show(!low); accountLine.Margin = new(0, 0, 0, low ? Space.X2 : Space.X4); mode.Margin = new(0, low ? Space.X3 : Space.X4, 0, 0);
        // Closed up, nothing stands between the sentence and its switch: the note about saving follows the switch.
        if (low == (pending.Parent == upper)) return;
        ((Panel)pending.Parent).Children.Remove(pending); pending.Margin = new(0, low ? Space.X2 : Space.X1, 0, 0);
        if (low) upper.Children.Insert(upper.Children.IndexOf(mode) + 1, pending); else words.Children.Add(pending);
    }
    /// <summary>The least the text keeps when it gives some of its height for the switch.</summary>
    const double TextFloor = 104;
    readonly Border cut = Rule(); FrameworkElement[] whole = []; readonly StackPanel words = new();
    /// <summary>The settings close up in a low window, and wherever the room above the text is too short for them at their ease. That is judged by where the switch ends at ease, so it can't go back and forth.</summary>
    bool lowWindow, lowRoom; double atEase;
    internal ScrollViewer Settings => scroller;
    (string Back, string Text) Sheet => Draft.DarkMessages && Palette.IsDark ? (Palette.Hex("Paper"), Palette.Hex("Ink")) : ("#FFFFFF", "#1B1B1B");
    void Dress(MailEditorView e) { e.Zoom = Draft.ReaderZoom * window.TextScale; e.Surround = ColorOf(Sheet.Back).Color; }
    public void Restyle()
    {
        if (disposed) return;
        var (back, text) = Sheet;
        sheet.Background = ColorOf(back); sheet.BorderThickness = new(window.Hairline); sheet.Padding = new(Draft.Rounded ? 5 : 1);
        foreach (var e in editors) if (e != null) Dress(e);
        // A theme chosen while the text is open changes the page the text is written on.
        if (paper.Length > 0 && paper != back + text) { paper = back + text; foreach (var e in editors) if (e is { Ready: true }) _ = desk.Guard(() => e.PaperAsync(back, text), "Could not restyle the text."); }
    }

    // ---- State -------------------------------------------------------------------------------------------------------

    /// <summary>Starts over with the mailbox as it is now.</summary>
    public Task ReloadAsync() => Ready = LoadAsync(true);
    /// <summary>The mailbox may have become changeable, or stopped being so, while the page was out of sight.</summary>
    public void Check() { if (!disposed && !dirty && !saving && (Obstacle() != null) != closed.IsVisible) Ready = LoadAsync(true); }
    string? Obstacle() => desk.Obstacle(Capability.AutomaticReplies, account?.Id) ?? (desk.Work.Provider is IAutomaticReplies ? null : $"{desk.Work.Provider.Info.Name} has no automatic replies.");
    void Attach()
    {
        if (watched != null) watched.Changed -= OnChanged;
        watched = null; work = desk.Connected ? desk.Work : null; var able = work?.Mailbox.Accounts.Where(a => !a.Part && work.Can(Capability.AutomaticReplies, a.Id)).ToList() ?? []; if (able.Count == 0 && work != null) able = [.. work.Mailbox.Accounts]; account = able.FirstOrDefault(a => a.Id == (window.Owner as MainWindow)?.Viewed) ?? able.FirstOrDefault(a => !a.Shared) ?? able.FirstOrDefault();
        filling = true; accounts.Items.Clear();
        if (work != null)
        {
            watched = work.Provider; watched.Changed += OnChanged;
            foreach (var a in able) accounts.Items.Add(new ComboBoxItem { Content = a.Name, Tag = a, ToolTip = a.Address.Address, IsSelected = a.Id == account?.Id }.Named(a.Name));
        }
        filling = false; accountLine.Show(accounts.Items.Count > 1);
    }
    async Task LoadAsync(bool fresh)
    {
        if (disposed) return;
        if (fresh) Attach();
        stored = opened = null; dirty = false; Tell("");
        var why = Obstacle(); reason.Text = why ?? ""; closed.Show(why != null); open.Show(why == null); Layout();
        if (why != null || account is not { } of) return;
        var from = Work;
        await desk.Guard(async () =>
        {
            var value = await Service.AutomaticRepliesAsync(of.Id, from.Life);
            if (!disposed && ReferenceEquals(from, work) && account?.Id == of.Id) await FillAsync(value);
        }, "Could not read the automatic replies.");
    }
    async Task FillAsync(AutomaticReplies value)
    {
        filling = true;
        try
        {
            stored = value; opened = value = value.At(Work.Now); loaded[0] = loaded[1] = edited[0] = edited[1] = false; Tell("");
            mode.Set((int)value.Mode);
            audience.SelectedIndex = value.Audience switch { ExternalAudience.Everyone => 0, ExternalAudience.Contacts => 1, _ => 2 };
            if (value.Start is { } start && value.End is { } end && end > Work.Now) { Put(startDay, startTime, Local(start)); Put(endDay, endTime, Local(end)); } else Suggest();
            dirty = false;
        }
        finally { filling = false; }
        ShowStored(); Layout();
        await OpenEditorAsync(false);
    }
    static TimeSpan Whole(TimeSpan time) => TimeSpan.FromMinutes(Math.Floor(time.TotalMinutes));
    static void Put(DatePicker day, TimeBox time, DateTime value) { day.SelectedDate = value.Date; time.Value = Whole(value.TimeOfDay); }
    void Suggest()
    {
        bool outer = filling; filling = true;
        var now = Local(Work.Now); var start = now.Date.AddMinutes(Math.Floor(now.TimeOfDay.TotalMinutes / 30) * 30);
        Put(startDay, startTime, start); Put(endDay, endTime, start.AddDays(1)); filling = outer;
    }
    static DateTimeOffset? Stamp(DatePicker day, TimeBox time) => day.SelectedDate is { } d && time.Take() ? new DateTimeOffset(DateTime.SpecifyKind(d.Date + time.Value, DateTimeKind.Local)) : null;
    /// <summary>The boxes show whole minutes. An untouched moment keeps its exact stored value, so saving new wording can't start a new period.</summary>
    static DateTimeOffset? Exact(DateTimeOffset? shown, DateTimeOffset? kept) => shown is { } s && kept is { } k && s <= k && k - s < TimeSpan.FromMinutes(1) ? k : shown;

    /// <summary>What keeps the replies from being saved goes where the window reports every problem. Only a problem of this page is taken back again.</summary>
    void Tell(string text)
    {
        if (text.Length > 0) window.Say(text, true); else if (problem.Length > 0 && window.MessageText == problem) window.Say("");
        problem = text;
    }
    void Touch() { if (filling || stored == null) return; dirty = true; Tell(""); pending.Show(true); }
    void ShowStored()
    {
        if (stored is not { } s || work == null) return;
        bool active = AutoReply.End(s, Work.Now).Active;
        statement.Text = AutoReply.Statement(s, Work.Now); reach.Text = AutoReply.Reach(s, Empty(s.InternalHtml), Empty(s.ExternalHtml));
        state.Text = active ? Icons.Tick : s.Mode == AutoReplyMode.Scheduled && Work.Now < s.Start ? Icons.Clock : Paused;
        state.SetResourceReference(TextBlock.ForegroundProperty, active ? "ArchiveGreen" : "Sub");
    }
    bool Empty(string html) => string.IsNullOrWhiteSpace(Work.Formats.PlainText(html));
    bool Nobody => audience.SelectedItem is ComboBoxItem { Tag: ExternalAudience.None };
    void Layout()
    {
        bool outside = side.Selected == 1, silent = outside && Nobody, ready = stored != null;
        schedule.Show(mode.Selected == (int)AutoReplyMode.Scheduled); audienceLine.Show(outside);
        tools.IsEnabled = !silent && ready; tools.Opacity = tools.IsEnabled ? 1 : .4;
        note.Text = ready ? "People outside your organisation get no automatic reply. Choose Everyone or My contacts only to write one." : ""; note.Show(silent);
        for (int i = 0; i < 2; i++) if (editors[i] is { } e) e.Visibility = i == side.Selected && !silent && ready ? Visibility.Visible : Visibility.Hidden;
        if (!silent && outside) _ = OpenEditorAsync(false);
        pending.Show(dirty);
    }
    void OnChanged(string changed) => Dispatcher.InvokeAsync(async () =>
    {
        if (disposed || changed != account?.Id || stored == null || saving) return;
        var from = Work;
        try
        {
            var now = await Service.AutomaticRepliesAsync(changed, from.Life);
            if (disposed || !ReferenceEquals(from, work) || changed != account?.Id || now == stored || saving) return;
            // Someone's unsaved words are worth more than a refresh, so only the sentence above follows the mailbox.
            if (dirty) { stored = now; opened = opened! with { InternalHtml = edited[0] ? opened.InternalHtml : now.InternalHtml, ExternalHtml = edited[1] ? opened.ExternalHtml : now.ExternalHtml }; ShowStored(); await OpenEditorAsync(false); } else await FillAsync(now);
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { /* The next change asks again. */ }
    }, DispatcherPriority.Background);

    // ---- Texts -------------------------------------------------------------------------------------------------------

    /// <summary>The second editor is made when its tab is first opened, because each one is a browser of its own.</summary>
    async Task OpenEditorAsync(bool focus)
    {
        int which = side.Selected;
        if (disposed || stored is not { } value || which == 1 && Nobody) return;
        var from = Work;
        await desk.Guard(async () =>
        {
            if (editors[which] is not { } editor)
            {
                editor = editors[which] = new MailEditorView(desk.Surface).Named(which == 0 ? "Reply inside your organisation" : "Reply outside your organisation").Id(which == 0 ? "Replies.Inside" : "Replies.Outside"); editor.WebPicture = MessagePictures.Written(desk.Work, () => Task.FromResult(desk.Pref.AutoPictures));
                editor.CleanPaste = html => desk.Work.Formats.CleanPaste(html, desk.Pref.Paste);
                editor.Changed += () => { if (filling || !loaded[which]) return; edited[which] = true; Touch(); if (!keep.IsEnabled) keep.Start(); };
                editor.Returned += back => { if (!disposed && edited[which]) Tell(back ? MailEditorView.Torn : MailEditorView.Stuck); };
                editor.StateChanged += s => { if (side.Selected == which) Reflect(s); };
                editor.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(window, uri));
                editor.SurfaceKey += OnKey; WritingTools.Equip(editor, desk, window);
                stage.Children.Add(editor); Dress(editor);
            }
            if (!loaded[which])
            {
                // Two callers can ask at once. A second load would wipe what was typed after the first.
                if (opening[which] is not { } o || !ReferenceEquals(o.Of, value)) opening[which] = o = (value, FillEditorAsync());
                await o.Done;
                if (ReferenceEquals(stored, value)) loaded[which] = true;
            }
            if (focus && editor.Ready && side.Selected == which) await editor.FocusAsync(false);

            async Task FillEditorAsync()
            {
                string html = from.Formats.Sanitise(which == 0 ? value.InternalHtml : value.ExternalHtml); var (back, text) = Sheet; paper = back + text;
                await editor.LoadAsync(new EditorDocument(html, Direction.IsRightToLeft(from.Formats.PlainText(html)), Draft.Font + ", Calibri, Segoe UI", Draft.FontSize, back, text), (_, _) => Task.FromResult<(byte[], string)?>(null));
            }
        }, "Could not open the text.");
    }
    /// <summary>Calls into the browser fail inside its own key callback, so everything here is queued.</summary>
    void OnKey(object? sender, SurfaceKeyEventArgs e)
    {
        switch (e.Key, e.Modifiers)
        {
            case (Key.S, ModifierKeys.Control): e.Handled = true; Dispatcher.InvokeAsync(SaveAsync); break;
            // Escape would cancel the whole window. In the text it only leaves the text.
            case (Key.Escape, 0): e.Handled = true; Dispatcher.InvokeAsync(() => side.Part(side.Selected).Focus()); break;
            case (Key.Tab, ModifierKeys.Control) or (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift): e.Handled = true; Dispatcher.InvokeAsync(() => window.Step(e.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1)); break;
        }
    }

    void Exec(EditorCommand command, string? value = null) { if (editors[side.Selected] is { Ready: true } e) _ = desk.Guard(() => e.ExecAsync(command, value), "Could not apply the formatting."); }
    void BuildTools()
    {
        void Gap() { var d = Rule(true); d.Margin = new(Space.X1, 0, Space.X1, 0); d.Height = Metric.Glyph; tools.Children.Add(d); }
        void Add(string hint, object icon, Action run, string id, string? toggle = null)
        {
            // The text keeps the keyboard while a format is clicked, so these are for the pointer. Each has its key in the text.
            var b = (icon is string glyph ? IconButton(hint, glyph, run) : IconButton(hint, (UIElement)icon, run)).Id("Replies.Format." + id); b.Focusable = false; tools.Children.Add(b); if (toggle != null) toggles[toggle] = b;
        }
        Add("Bold  Ctrl+B", Icons.Bold, () => Exec(EditorCommand.Bold), "Bold", "bold"); Add("Italic  Ctrl+I", Icons.Italic, () => Exec(EditorCommand.Italic), "Italic", "italic"); Add("Underline  Ctrl+U", Icons.Underline, () => Exec(EditorCommand.Underline), "Underline", "underline"); Gap();
        Add("Bullets", Icons.Bullets, () => Exec(EditorCommand.Bullets), "Bullets", "bullets"); Gap();
        // Drawn as in the window a message is written in, so one paragraph direction has one picture.
        Add("Left-to-right paragraph", ToolSigns.DirectionIcon(false), () => Exec(EditorCommand.LeftToRight), "LeftToRight", "ltr"); Add("Right-to-left paragraph", ToolSigns.DirectionIcon(true), () => Exec(EditorCommand.RightToLeft), "RightToLeft", "rtl"); Gap();
        Add("Link", Icons.Link, Link, "Link"); Add("Undo  Ctrl+Z", Icons.Undo, () => Exec(EditorCommand.Undo), "Undo"); Add("Redo  Ctrl+Y", Redo, () => Exec(EditorCommand.Redo), "Redo");
    }
    void Link()
    {
        if (Dialog.Prompt(window, "Link", "Web or email address", editors[side.Selected]?.State.Link ?? "", "Add link", t => SignaturePage.Address(t) == null ? "Enter a full web or email address." : null) is { } url) Exec(EditorCommand.Link, SignaturePage.Address(url));
    }
    void Reflect(EditorState s)
    {
        foreach (var (key, on) in new[] { ("bold", s.Bold), ("italic", s.Italic), ("underline", s.Underline), ("bullets", s.Bullets), ("rtl", s.RightToLeft), ("ltr", !s.RightToLeft) })
        {
            if (on) toggles[key].Tint("Pick"); else toggles[key].ClearValue(BackgroundProperty);
            AutomationProperties.SetItemStatus(toggles[key], on ? "On" : "");
        }
    }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    async Task<AutomaticReplies?> ReadAsync(AutomaticReplies kept)
    {
        void Fail(string text) => Tell(text);
        var next = kept with { Mode = (AutoReplyMode)mode.Selected, Audience = (audience.SelectedItem as ComboBoxItem)?.Tag as ExternalAudience? ?? ExternalAudience.None };
        if (next.Mode == AutoReplyMode.Scheduled)
        {
            if (Stamp(startDay, startTime) is not { } start) { Fail($"Enter a start date and a time such as {DayClock.Example}."); return null; }
            if (Stamp(endDay, endTime) is not { } end) { Fail($"Enter an end date and a time such as {DayClock.Example}."); return null; }
            if (end <= start) { Fail("The end must be later than the start."); return null; }
            if (end <= Work.Now) { Fail("The end has already passed. Choose a later one."); return null; }
            next = next with { Start = Exact(start, kept.Start), End = Exact(end, kept.End) };
        }
        else if (next.Mode != kept.Mode) next = next with { Start = null, End = null };
        // A text nobody touched is stored back exactly as it was.
        if (edited[0] && editors[0] is { } a) next = next with { InternalHtml = await a.HtmlAsync() };
        if (edited[1] && editors[1] is { } b) next = next with { ExternalHtml = await b.HtmlAsync() };
        if (next.Mode != AutoReplyMode.Off && Empty(next.InternalHtml) && (next.Audience == ExternalAudience.None || Empty(next.ExternalHtml))) { Fail("Write a reply first. An empty one is never sent."); return null; }
        return next;
    }
    async Task ReadAheadAsync()
    {
        for (int i = 0; i < 2; i++) if (edited[i] && editors[i] is { Ready: true } e) try { await e.HtmlAsync(); } catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
    }
    /// <summary>Words typed in this very moment count as a change too.</summary>
    internal async Task CatchUpAsync() { foreach (var e in editors.ToArray()) if (e != null) await e.CatchUpAsync(); }
    /// <summary>Stores what was changed here. True when the mailbox holds what the page shows, which it also does when nothing was changed.</summary>
    internal async Task<bool> SaveAsync()
    {
        await CatchUpAsync();
        if (!dirty) return true;
        // The words on the page may be older than the ones that were typed. So they are looked at before they are saved.
        for (int i = 0; i < 2; i++) if (edited[i] && editors[i] is { Ready: false } ended) { Tell(await ended.BackAsync() ? MailEditorView.Torn : MailEditorView.Stuck); return false; }
        if (saving || opened is not { } kept || account is not { } of) return false;
        if (desk.Obstacle(Capability.AutomaticReplies, of.Id) is { } why) { Tell(why); return false; }
        saving = true; Tell(""); bool done = false; var from = Work;
        try
        {
            await desk.Guard(async () =>
            {
                if (await ReadAsync(kept) is not { } next) return;
                // Typing may go on while the mailbox answers. Only what was sent counts as saved.
                bool[] before = [edited[0], edited[1]]; dirty = false; edited[0] = edited[1] = false;
                AutomaticReplies sent = next; void Back() { dirty = true; edited[0] |= before[0]; edited[1] |= before[1]; }
                try { if (!await ClashDialog.StoreAsync(window, "The automatic replies were", next, kept, async (value, was) => sent = await Service.SetAutomaticRepliesAsync(of.Id, value, from.Life, was))) { Back(); return; } }
                catch { Back(); throw; }
                done = true; stored = sent; desk.Say("Automatic replies saved");
                // Where something nobody touched here was changed elsewhere, the page still shows it as it was. It is brought up to date, unless somebody has begun to type again.
                var now = sent.At(Work.Now); var other = FieldChanges.Replies.Where(f => Equals(f.Of(next), f.Of(kept)) && !Equals(f.Of(now), f.Of(kept))).ToList(); opened = other.Aggregate(now, (all, f) => f.Take(all, next));
                if (other.Count > 0 && !dirty) { await FillAsync(sent); return; }
                ShowStored();
            }, "The automatic replies were not saved.");
        }
        finally { saving = false; pending.Show(dirty); }
        return done;
    }
    /// <summary>Lets the changes go, when the person said so.</summary>
    internal void Forget() { dirty = false; edited[0] = edited[1] = false; pending.Show(false); Tell(""); }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; minute.Stop(); keep.Stop(); if (watched != null) watched.Changed -= OnChanged;
        foreach (var e in editors) e?.Dispose();
    }
}
