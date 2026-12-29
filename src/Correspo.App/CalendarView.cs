using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>The Calendar tab: a month to navigate by, the calendars to show, and one of five views.</summary>
public sealed class CalendarView : Grid, IDisposable
{
    static readonly (CalendarMode Mode, string Name, string Hint)[] modes =
    [
        (CalendarMode.Day, "Day", "Day  Ctrl+Alt+1"), (CalendarMode.WorkWeek, "Work week", "Work week  Ctrl+Alt+2"), (CalendarMode.Week, "Week", "Week  Ctrl+Alt+3"),
        (CalendarMode.Month, "Month", "Month  Ctrl+Alt+4"), (CalendarMode.Agenda, "Agenda", "Agenda  Ctrl+Alt+5")
    ];
    readonly Desk desk; readonly FrameWindow window; readonly CalendarBook book;
    readonly CalendarNavigator navigator;
    readonly StackPanel calendars = new() { Margin = new(0, 0, 0, Space.X3) }, draftsPart = new() { Margin = new(0, Space.X2, 0, Space.X3), Visibility = Visibility.Collapsed }, draftRows = new();
    /// <summary>Seven days of the small month at the size of an icon button each, and the panel's own margins.</summary>
    const double SideWidth = 252;
    // An information bar brings the reading pane's side margins, 24 and 20. Here it lines up with the header instead.
    static Thickness BarInset => new(Space.X4 - 24, Space.X1, Space.X3 - 20, 0);
    readonly DockPanel side = new() { Width = SideWidth }, main = new(), head = new();
    /// <summary>Two rounded panes with the window's ground between them, as in the mail view.</summary>
    readonly Border sideFrame = new(), mainFrame = new(), bars = new(), body = new(); readonly StackPanel kept = new();
    /// <summary>To the right of the user's own page: one for each colleague. With more of them than fit, they move sideways and the user's stays.</summary>
    readonly StackPanel beside = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer along = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Visibility = Visibility.Collapsed };
    readonly TextBlock title = LabelText("", "Ink", Type.Title, true), modeText = LabelText("");
    readonly SlidingSelector selector = new(modes.Select(m => (m.Name, m.Hint)).ToArray());
    readonly Button modeButton, outside, today, previous, next, pick;
    readonly CalendarGrid grid; readonly CalendarMonth month; readonly CalendarAgenda agenda;
    readonly DispatcherTimer daybreak = new() { Interval = TimeSpan.FromSeconds(30) };
    List<CalendarItem> items = []; Fetched? fetched; long edition;
    CancellationTokenSource loading = new();
    DateTime anchor, lastToday;
    int version, dayCount = 1;
    bool disposed;

    public CalendarMode Mode => book.State.View;
    public CalendarPane Pane => Mode switch { CalendarMode.Month => month, CalendarMode.Agenda => agenda, _ => grid };
    internal CalendarBook Book => book;
    internal CalendarGrid Hours => grid;
    internal CalendarMonth Weeks => month;
    internal CalendarNavigator Navigator => navigator;
    internal SlidingSelector Selector => selector;
    internal string TitleText => title.Text;
    internal Button Outside => outside;
    internal bool SideShown => side.Visibility == Visibility.Visible;
    internal StackPanel Calendars => calendars;
    internal (Border Side, Border Main) Frames => (sideFrame, mainFrame);
    internal IReadOnlyList<CalendarBeside> Others => [.. beside.Children.OfType<CalendarBeside>()];
    bool Holding => Pane.Held || Others.Any(o => o.Pane.Held);
    /// <summary>The load in progress, or the last one.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;
    public (DateTime First, int Days) Range { get; private set; }

    static CalendarView()
    {
        // The main window gives Ctrl+N to mail. A class handler runs before it, so with the calendar open the calendar's own keys come first.
        EventManager.RegisterClassHandler(typeof(MainWindow), Keyboard.PreviewKeyDownEvent, new KeyEventHandler((sender, e) =>
        {
            if (sender is not MainWindow { CalendarShown: true } owner || Keyboard.FocusedElement is TextBoxBase or ComboBox || views.FirstOrDefault(v => v.window == owner && v.IsVisible) is not { } view) return;
            if (view.Press(e.Key == Key.System ? e.SystemKey : e.Key, FrameWindow.With(e))) e.Handled = true;
        }));
    }
    static readonly List<CalendarView> views = [];

    public CalendarView(Desk desk, FrameWindow window)
    {
        this.desk = desk; this.window = window; book = CalendarBook.For(desk); views.Add(this);
        anchor = lastToday = book.Today; navigator = new CalendarNavigator(book) { Margin = new(Space.X3) };
        grid = new CalendarGrid(book); month = new CalendarMonth(book); agenda = new CalendarAgenda(book);
        this.Named("Calendar").Id("Calendar");
        ColumnDefinitions.Add(new() { Width = GridLength.Auto }); ColumnDefinitions.Add(new()); ColumnDefinitions.Add(new() { Width = GridLength.Auto }); along.Content = beside;

        // Side
        side.DockIn(navigator, Dock.Top); navigator.Margin = new(Space.X3, Space.X3, Space.X3, Space.X5);
        static TextBlock Caption(string text) { var t = LabelText(text, "Sub", Type.Caption, true); t.Margin = new(Space.X5, 0, 0, Space.X1); return t; }
        side.DockIn(Caption("Calendars"), Dock.Top);
        draftsPart.Children.Add(Caption("Drafts")); draftsPart.Children.Add(draftRows);
        var below = new StackPanel(); below.Children.Add(calendars); below.Children.Add(draftsPart); side.DockIn(new ScrollViewer { Content = below, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });

        // Header
        Button Arrow(string hint, string glyph, int by) { var b = Btn(hint, Symbol(glyph, "Accent", Type.Body), () => Turn(by)).Id("Calendar." + (by > 0 ? "Next" : "Previous")).Tint("Field"); b.Width = 56; b.VerticalAlignment = VerticalAlignment.Center; b.HorizontalContentAlignment = HorizontalAlignment.Center; return b; }
        previous = Arrow("Previous  Ctrl+Left", Icons.ChevronLeft, -1); next = Arrow("Next  Ctrl+Right", Icons.ChevronRight, 1); next.Margin = new(Space.X1, 0, 0, 0);
        // The way back stands after the date, where its coming and going moves nothing else.
        today = Btn("Today", LabelText("Today", "Accent"), () => Go(book.Today)).Id("Calendar.Today"); today.ToolTip = null; today.VerticalAlignment = VerticalAlignment.Center; today.HorizontalAlignment = HorizontalAlignment.Left;
        pick = Btn("Go to a date  Ctrl+G", Line(title, Tools.Drop()), () => PickDate(pick!)).Id("Calendar.Title"); pick.Margin = new(Space.X2, 0, Space.X1, 0); pick.VerticalAlignment = VerticalAlignment.Center; pick.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        Button more = null!; more = IconButton("Calendar options", Icons.More, () => Pop(more, Options())).Id("Calendar.Options"); more.VerticalAlignment = VerticalAlignment.Center; more.Margin = new(Space.X1, 0, 0, 0);
        selector.Width = 440; selector.VerticalAlignment = VerticalAlignment.Center; selector.Motion = () => window.Motion; selector.Id("Calendar.Views"); selector.Chosen += i => SetMode(modes[i].Mode);
        modeButton = Btn("Change view", Line(modeText, Tools.Drop()), () => Pop(modeButton!, modes.Select(m => Option(m.Name, () => SetMode(m.Mode), m.Hint.Split("  ")[1], m.Mode == Mode)))).Id("Calendar.ViewMenu"); modeButton.VerticalAlignment = VerticalAlignment.Center; modeButton.Tint("Field");
        head.DockIn(previous); head.DockIn(next); head.DockIn(more, Dock.Right); head.DockIn(selector, Dock.Right); head.DockIn(modeButton, Dock.Right); head.DockIn(pick); head.DockIn(today);
        // Its text starts where the days start, to the right of the column of hours.
        outside = Btn("Show the whole week", LabelText("", "Accent", Type.Secondary), () => SetMode(CalendarMode.Week)).Id("Calendar.Outside"); outside.ToolTip = null; outside.HorizontalAlignment = HorizontalAlignment.Left; outside.Padding = new(Space.X2, Space.X1, Space.X2, Space.X1); outside.Margin = new(CalendarGrid.Gutter - Space.X2 - 1, 0, 0, Space.X1); outside.Visibility = Visibility.Collapsed;
        Dress();
        main.DockIn(head, Dock.Top); main.DockIn(kept, Dock.Top); main.DockIn(bars, Dock.Top); main.DockIn(outside, Dock.Top); main.DockIn(body);
        sideFrame.Child = side; mainFrame.Child = main; Children.Add(sideFrame.At(0, 0)); Children.Add(mainFrame.At(0, 1)); Children.Add(along.At(0, 2));
        // A rounded pane doesn't clip, so the shaded hours in its corners would show square ones.
        main.SizeChanged += (_, _) => Round();

        foreach (var pane in new CalendarPane[] { grid, month, agenda })
        {
            pane.Named("Events"); pane.Opened += i => _ = book.OpenAsync(window, i.Event);
            pane.CreateRequested += (a, b, all) => book.New(window, a, b, all); pane.SpanRequested += (a, b) => Pop(this, SlotMenu(a, b), PlacementMode.MousePoint);
            pane.MoveRequested += (i, a, b) => Dispatcher.InvokeAsync(() => Working = book.MoveAsync(window, i, a, b));
            pane.DayRequested += d => { dayCount = 1; anchor = d; SetMode(CalendarMode.Day); };
            pane.SlotLeft += d => Go(d);
            pane.MenuRequested += (b, at, key) => Pop(key && b != null ? b : this, b != null ? EventMenu(b.Item) : SlotMenu(at), key && b != null ? PlacementMode.Bottom : key ? PlacementMode.Center : PlacementMode.MousePoint);
        }
        navigator.Picked += d => Go(d); navigator.Turned += () => _ = MarkBusyAsync();
        main.SizeChanged += (_, _) => Fit(); SizeChanged += (_, _) => Fit(); body.SizeChanged += (_, _) => Level(); grid.Banded += Level;
        foreach (var pane in new CalendarPane[] { grid, month, agenda }) pane.ChoiceChanged += () => Alone(pane);
        book.Changed += Reload; book.Revealed += OnRevealed; desk.Restyled += Restyle;
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Dispatcher.InvokeAsync(() => { if (IsVisible && window.IsActive && !IsKeyboardFocusWithin) Pane.Focus(); }, DispatcherPriority.Input); };
        daybreak.Tick += (_, _) => { if (book.Today == lastToday) return; bool follow = anchor == lastToday; lastToday = book.Today; if (follow) anchor = lastToday; Draw(); };
        daybreak.Start();
        selector.Set(Array.FindIndex(modes, m => m.Mode == Mode)); Accounts(); Drafts(); Draw();
        if (book.Wanted != null) OnRevealed();
        Recover();
    }
    internal StackPanel Kept => kept;
    /// <summary>Events that were being written when Correspo stopped.</summary>
    void Recover()
    {
        foreach (var (id, e) in UnsavedEvent.All(book.Work))
        {
            if (desk.Windows.OfType<MeetingWindow>().Any(w => w.Id == id)) continue;
            Border bar = null!; string name = e.Now.Title.Length > 0 ? $"“{e.Now.Title}”" : "An event without a title";
            bar = ReaderView.Bar("\uE81C", $"{name} was not saved when Correspo closed.", true, ("Open", () => { kept.Children.Remove(bar); MeetingWindow.Open(window, e.Now, e.Scope, e, id); }), ("Discard", () => { kept.Children.Remove(bar); UnsavedEvent.Forget(book.Work, id); }));
            kept.Children.Add(bar);
        }
    }
    /// <summary>Sizes that follow the Compact preference, so a change shows in the open calendar.</summary>
    void Round() { double round = book.Desk.Pref.Rounded ? Metric.PanelRadius - 1 : 0; main.Clip = new RectangleGeometry(new(0, 0, main.ActualWidth, main.ActualHeight), round, round); }
    void Dress()
    {
        bool round = book.Desk.Pref.Rounded; double edge = book.Desk.Pref.PanelOutlines ? 1 : 0; sideFrame.Tint("Parent"); mainFrame.Tint("Paper"); Round();
        foreach (var f in new[] { sideFrame, mainFrame }) { f.CornerRadius = new(round ? Metric.PanelRadius : 0); f.BorderThickness = round ? new(edge) : new(0, 0, f == mainFrame ? 0 : edge, 0); f.SetResourceReference(Border.BorderBrushProperty, "Line"); }
        sideFrame.Margin = new(0, 0, round ? Space.X2 : edge > 0 ? 0 : 3, 0);
        foreach (var o in Others) o.Dress(round, edge, Metric.CommandBar + Space.X2);
        head.Height = Metric.CommandBar + Space.X2; head.Margin = new(Space.X4, 0, Space.X3, 0); bars.Margin = kept.Margin = BarInset;
        previous.Height = next.Height = today.MinHeight = pick.MinHeight = modeButton.MinHeight = selector.Height = Metric.Command;
    }
    /// <summary>A change started by the pointer, for callers that need to know when it has finished.</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;

    // ---- Dates and views ---------------------------------------------------------------------------------------------

    public void SetMode(CalendarMode mode, int days = 0)
    {
        if (mode == CalendarMode.Day) dayCount = days > 0 ? days : 1;
        bool other = mode != Mode;
        if (other) { if (Pane.Slot != default && mode is not (CalendarMode.Month or CalendarMode.Agenda) && Pane != grid) anchor = Pane.Slot.Date; book.State.View = mode; book.Keep(); }
        selector.Set(Array.FindIndex(modes, m => m.Mode == mode), true); Draw();
        // The month and the agenda have a chosen day of their own. It begins with the day somebody comes from, or the way back would lead to another week.
        if (other && Pane != grid && anchor >= Range.First && anchor < Range.First.AddDays(Range.Days)) Pane.PlaceSlot(anchor);
    }
    public void Go(DateTime day)
    {
        bool focus = Pane.IsKeyboardFocusWithin; anchor = day.Date; Draw();
        if (Pane.Slot.Date != anchor && anchor >= Range.First && anchor < Range.First.AddDays(Range.Days)) Pane.PlaceSlot(anchor);
        if (focus) Pane.Focus();
    }
    void Turn(int by) => Go(Mode switch
    {
        CalendarMode.Day => anchor.AddDays(by * dayCount), CalendarMode.Month => anchor.AddMonths(by),
        CalendarMode.Agenda => anchor.AddDays(by * 30), _ => anchor.AddDays(by * 7)
    });
    (DateTime First, int Days) RangeOf(DateTime day)
    {
        switch (Mode)
        {
            case CalendarMode.WorkWeek: return (book.Week.WorkWeekOf(day), 5);
            case CalendarMode.Week: return (book.Week.WeekOf(day), 7);
            case CalendarMode.Agenda: return (day, 30);
            case CalendarMode.Month:
                var first = new DateTime(day.Year, day.Month, 1); var from = book.Week.WeekOf(first);
                return (from, (int)Math.Ceiling((first.AddMonths(1) - from).TotalDays / 7) * 7);
            default: return (day, dayCount);
        }
    }
    void Draw()
    {
        if (disposed) return;
        Range = RangeOf(anchor); var pane = Pane; month.Month = new(anchor.Year, anchor.Month, 1);
        if (body.Child != pane) body.Child = pane;
        Title(); navigator.Mark(Range.First, Range.Days, anchor);
        // What is already known stays on screen while the rest loads.
        Spread(items.Where(i => i.Start < Range.First.AddDays(Range.Days) && i.End >= Range.First).ToList());
        Reload();
    }
    void Title()
    {
        var c = CultureInfo.CurrentCulture; var (first, days) = Range; var last = first.AddDays(days - 1); bool narrow = main.ActualWidth is > 0 and < 760; string m = narrow ? "MMM" : "MMMM";
        title.Text = Mode == CalendarMode.Month ? anchor.ToString(m + " yyyy", c) : days == 1 ? first.ToString((narrow ? "ddd " : "dddd ") + "d " + m + " yyyy", c)
            : first.Month == last.Month ? $"{first.Day}–{last.Day} {last.ToString(m + " yyyy", c)}" : first.Year == last.Year ? $"{first.ToString("d " + m, c)} – {last.ToString("d " + m + " yyyy", c)}" : $"{first.ToString("d MMM yyyy", c)} – {last.ToString("d MMM yyyy", c)}";
        modeText.Text = modes.First(x => x.Mode == Mode).Name; if (Mode == CalendarMode.Day && dayCount > 1) modeText.Text = $"{dayCount} days";
        // On a weekend the working week on screen leaves today out, and is still where Today leads.
        bool here = book.Today >= first && book.Today <= last || RangeOf(book.Today) == Range; if (here && today.IsKeyboardFocused) pick.Focus(); today.Show(!here);
    }
    void Fit()
    {
        if (ActualWidth <= 0) return;
        bool wide = ActualWidth >= 860; side.Show(wide); sideFrame.Show(wide);
        // Two months and some calendars below them.
        navigator.Two = ActualHeight >= 680;
        double area = ActualWidth - (wide ? side.Width + sideFrame.Margin.Right : 0), room = area - Share(area); bool full = room >= 960; selector.Show(full); modeButton.Show(!full); Title();
    }
    /// <summary>Gives every page the same width for a day. Returns what the colleagues take of the whole.</summary>
    double Share(double area)
    {
        var others = Others; along.Show(others.Count > 0); if (others.Count == 0) return 0;
        bool months = Mode == CalendarMode.Month; double gap = desk.Pref.Rounded ? Space.X2 : 3, hours = months ? 0 : CalendarGrid.Gutter, least = months ? 420 : Math.Max(220, Range.Days * 56), each = Math.Max(least, Math.Floor((area - hours - others.Count * gap) / (others.Count + 1)));
        foreach (var o in others) { o.Width = each; o.Margin = new(gap, 0, 0, 0); }
        double all = others.Count * (each + gap), take = Math.Min(all, Math.Max(area - least - hours, area * .45)); along.Width = Math.Max(0, take); return along.Width;
    }
    /// <summary>The same day begins at the same height on every page, whatever stands above the days on one of them.</summary>
    void Level()
    {
        var others = Others; double least = others.Count == 0 || Pane != grid ? 0 : others.Select(o => o.Hours.OwnBand).Append(grid.OwnBand).Max(); grid.LeastBand = least; if (others.Count == 0) return;
        double above = body.IsVisible ? body.TranslatePoint(new(0, 0), main).Y - head.ActualHeight : 0; foreach (var o in others) { o.Hours.LeastBand = least; o.Level(above); }
    }
    /// <summary>One event is chosen, on whichever page it is.</summary>
    void Alone(CalendarPane from)
    {
        if (from.Chosen == null) return;
        foreach (var p in Others.SelectMany(o => new CalendarPane[] { o.Hours, o.Weeks }).Append(Pane)) if (p != from && p.Chosen != null) p.Choose(null, false);
    }
    /// <summary>What belongs to a colleague goes to that person's page. The agenda is one list and says the name with each event.</summary>
    void Spread(List<CalendarItem> on)
    {
        var (first, days) = Range; bool apart = Mode != CalendarMode.Agenda && book.Provider != null; var people = apart ? book.ShownPeople.ToList() : [];
        if (!Others.Select(o => o.Person).SequenceEqual(people))
        {
            var there = Others.ToDictionary(o => o.Person); beside.Children.Clear();
            foreach (var p in people) beside.Children.Add(there.GetValueOrDefault(p) ?? Page(p));
            Dress(); Fit();
        }
        else if (people.Count > 0) Fit();
        Pane.Show(first, days, people.Count == 0 && !apart ? on : [.. on.Where(i => book.PersonOf(i.Event) == null)]);
        foreach (var o in Others) o.Show(Mode == CalendarMode.Month, month.Month, first, days, [.. on.Where(i => i.Event.Account == o.Person.Id)]);
        Level();
    }
    CalendarBeside Page(Colleague person)
    {
        var page = new CalendarBeside(book, person, grid, () => { book.Show(person.Id, false); Accounts(); }, pane =>
        {
            void Meet(DateTime a, DateTime b, bool all) => book.New(window, a, b, all, person.Account, person.Person);
            pane.Opened += i => _ = book.OpenAsync(window, i.Event); pane.CreateRequested += Meet; pane.SlotLeft += d => Go(d); pane.ChoiceChanged += () => Alone(pane);
            pane.DayRequested += d => { dayCount = 1; anchor = d; SetMode(CalendarMode.Day); };
            IEnumerable<Control> Slot(DateTime at, DateTime? to = null)
            {
                var why = book.Obstacle; var end = to ?? at.AddMinutes(30); yield return Option($"New meeting with {person.Name}", () => Meet(at, end, false), enabled: why == null, why: why);
                string? no = why ?? (book.MeetsOnline(person.Account) ? null : MeetingWindow.NoMeetings); yield return Option("New online meeting", () => book.New(window, at, end, account: person.Account, with: person.Person, online: true), enabled: no == null, why: no); yield return new Separator(); yield return Option("Hide this calendar", () => { book.Show(person.Id, false); Accounts(); });
            }
            pane.SpanRequested += (a, b) => Pop(pane, Slot(a, b), PlacementMode.MousePoint);
            pane.MenuRequested += (b, at, key) => Pop(key && b != null ? b : pane, b != null ? EventMenu(b.Item) : Slot(at), key && b != null ? PlacementMode.Bottom : key ? PlacementMode.Center : PlacementMode.MousePoint);
        });
        page.Hours.Banded += Level; return page;
    }
    void Restyle() { Dress(); Accounts(); Fit(); Draw(); }

    // ---- Loading -----------------------------------------------------------------------------------------------------

    void Reload() { if (!disposed) Loading = ReloadAsync(); }
    async Task ReloadAsync()
    {
        int mine = ++version; loading.Cancel(); loading = new(); var token = loading.Token; var (first, days) = Range;
        if (window is MainWindow { CalendarShown: true } main) main.ShowCommands();
        // A change made here shows before the calendars are asked, and goes the same way when it was refused.
        if (known != string.Join('|', book.Colleagues.Select(p => p.Id))) Accounts();
        if (fetched != null && edition != book.Edition && !Holding) { Drafts(); Lay(); }
        if (book.Provider == null)
        {
            var none = Wrapped(book.Obstacle ?? "This mailbox has no calendar that Correspo can read.", "Sub", Type.Body); none.TextAlignment = TextAlignment.Center; none.MaxWidth = 420; none.VerticalAlignment = VerticalAlignment.Center;
            body.Child = none; beside.Children.Clear(); Fit(); return;
        }
        try
        {
            // The whole week, so a work week can say what it leaves out.
            var week = book.Week.WeekOf(first); DateTime from = Mode == CalendarMode.WorkWeek && week < first ? week : first, to = Mode == CalendarMode.WorkWeek ? from.AddDays(Math.Max(7, (first.AddDays(5) - from).Days)) : first.AddDays(days);
            var found = await book.FetchAsync(from, to, book.ShownAccounts, token, true); var problem = found.Problem;
            while (Holding) await Task.Delay(60, token);
            if (mine != version || disposed) return;
            fetched = found.Or(fetched); bars.Child = problem == null ? null : ReaderView.Bar(Icons.Warning, problem, true, ("Try again", Reload));
            Lay();
            if (book.Wanted is { } wanted && items.FirstOrDefault(i => i.Key == wanted.Key) is { } item) { book.Wanted = null; if (Pane == grid && !item.Banner) grid.Reveal(item.Start); Pane.Choose(item.Key, true); }
            await MarkBusyAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { desk.Record(ex); if (mine == version && !disposed) bars.Child = ReaderView.Bar(Icons.Warning, "The calendar could not be loaded. " + Desk.Explain(ex), true, ("Try again", Reload)); }
    }
    void Lay()
    {
        var (first, days) = Range; items = book.Lay(fetched!, true); edition = book.Edition;
        Spread(items.Where(i => i.Start < first.AddDays(days) && (i.End > first || i.End == i.Start && i.Start >= first)).ToList());
        int left = Mode == CalendarMode.WorkWeek ? items.Count(i => book.PersonOf(i.Event) == null && (i.End <= first || i.Start >= first.AddDays(5))) : 0;
        outside.Show(left > 0); ((TextBlock)outside.Content).Text = $"{Plural(left, "event")} outside the working week"; outside.Named(((TextBlock)outside.Content).Text + ". Show the whole week");
    }
    async Task MarkBusyAsync()
    {
        if (book.Provider == null) return;
        var first = navigator.First; var until = navigator.Until;
        try
        {
            var (found, _) = await book.LoadAsync(first, until, book.ShownAccounts, loading.Token);
            if (!disposed && navigator.First == first && navigator.Until == until) navigator.Busy(Enumerable.Range(0, (until - first).Days).Select(n => first.AddDays(n)).Where(d => found.Any(i => !i.Event.Cancelled && book.PersonOf(i.Event) == null && i.Covers(d))));
        }
        catch (OperationCanceledException) { }
    }
    void OnRevealed()
    {
        if (book.Wanted is not { } wanted) return;
        // An event on a weekend would stay out of sight in a work week.
        if (Mode == CalendarMode.WorkWeek && !book.Week.Working(wanted.Day)) SetMode(CalendarMode.Week);
        Go(wanted.Day);
    }

    // ---- Calendars ---------------------------------------------------------------------------------------------------

    string known = "";
    void Accounts()
    {
        calendars.Children.Clear(); known = string.Join('|', book.Colleagues.Select(p => p.Id));
        foreach (var a in book.Accounts)
        {
            Tick tick = null!; tick = new Tick(a.Name, a.Address.Address, book.Shown(a.Id), on => book.Show(a.Id, on)); tick.Id("Calendar.Account." + a.Id); calendars.Children.Add(tick);
        }
        foreach (var p in book.Colleagues)
        {
            var tick = new Tick(p.Name, p.Address + "\nA colleague's calendar, only to look at", book.Shown(p.Id), on => book.Show(p.Id, on), Metric.IconButton); tick.Id("Calendar.Person." + p.Address);
            tick.ContextMenu = new ContextMenu(); tick.ContextMenuOpening += (_, a) => { a.Handled = true; Pop(tick, [Option("Remove from this list", () => book.RemovePerson(p), "Delete")]); };
            tick.PreviewKeyDown += (_, a) => { if (a.Key == Key.Delete && Keyboard.Modifiers == 0) { a.Handled = true; Dispatcher.InvokeAsync(() => book.RemovePerson(p)); } };
            var gone = IconButton($"Stop showing the calendar of {p.Name}", Icons.Close, () => book.RemovePerson(p), "Sub", Type.Caption).Id("Calendar.Person.Remove"); gone.HorizontalAlignment = HorizontalAlignment.Right; gone.VerticalAlignment = VerticalAlignment.Center; gone.Margin = new(0, 0, Space.X2, 0); gone.Opacity = 0; gone.Focusable = false;
            var row = new Grid { Background = Brushes.Transparent }; row.Children.Add(tick); row.Children.Add(gone); row.MouseEnter += (_, _) => gone.Opacity = 1; row.MouseLeave += (_, _) => gone.Opacity = 0; calendars.Children.Add(row);
        }
        if (book.Provider == null) return;
        var plus = Symbol(Icons.Add, "Sub", Type.Body); plus.Width = 18; plus.TextAlignment = TextAlignment.Center; var words = LabelText("Add a colleague", "Sub", Type.Body); words.Margin = new(Space.X3, 0, 0, 0);
        var add = Btn("Add a colleague's calendar", Line(plus, words), () => ColleagueDialog.Ask(window, book)).Id("Calendar.AddPerson"); add.HorizontalContentAlignment = HorizontalAlignment.Left; add.Padding = new(Space.X2, 0, Space.X2, 0); add.MinHeight = Metric.SidebarRow; add.Margin = new(Space.X2, 0, Space.X2, 0); calendars.Children.Add(add);
    }
    internal StackPanel DraftRows => draftRows;
    /// <summary>Every event that was written and not sent, whatever its day, so none of them is lost from sight.</summary>
    void Drafts()
    {
        draftRows.Children.Clear();
        foreach (var (id, e) in book.Drafts)
        {
            var name = LabelText("", "Ink", Type.Body); name.Bidi(CalendarBook.TitleOf(e.Now)); var when = LabelText(DayOf(e), "Sub", Type.Caption); var lines = new StackPanel(); lines.Children.Add(name); lines.Children.Add(when);
            var row = Btn($"{name.Text}, draft for {when.Text}", lines, () => book.OpenDraft(window, id)).Id("Calendar.Draft"); row.ToolTip = null; row.HorizontalContentAlignment = HorizontalAlignment.Left; row.Padding = new(Space.X3, Space.X1, Space.X2, Space.X1); row.Margin = new(Space.X2, 0, Space.X2, 0); row.MinHeight = Metric.SidebarRow; name.MaxWidth = SideWidth - Space.X2 * 2 - Space.X3 - Space.X2 - 2;
            row.ContextMenu = new ContextMenu(); row.ContextMenuOpening += (_, a) => { a.Handled = true; Pop(row, DraftMenu(id)); }; row.PreviewKeyDown += (_, a) => { if (a.Key == Key.Delete && Keyboard.Modifiers == 0) { a.Handled = true; Dispatcher.InvokeAsync(() => book.AskDiscard(window, id)); } };
            draftRows.Children.Add(row);
        }
        draftsPart.Show(book.Drafts.Count > 0);
    }
    string DayOf(UnsavedEvent e) { var i = book.Place(e.Now); return CalendarTime.Day(i.Start) + (e.Now.AllDay ? "" : ", " + CalendarTime.Clock24(i.Start)) + (e.Known ? ", not sent" : ""); }
    IEnumerable<Control> DraftMenu(Guid id) { yield return Option("Open", () => book.OpenDraft(window, id), "Enter"); yield return new Separator(); yield return Option("Discard draft…", () => book.AskDiscard(window, id), "Delete").Red(); }
    /// <summary>A calendar's name with a tick.</summary>
    internal sealed class Tick : Button
    {
        const double Box = 18;
        readonly Border box = new() { Width = Box, Height = Box, BorderThickness = new(1.5), VerticalAlignment = VerticalAlignment.Center }; readonly TextBlock mark = Symbol(Icons.Tick, "OnAccent", Type.Caption);
        public bool On { get; private set; }
        public Tick(string name, string address, bool on, Action<bool> changed, double kept = 0)
        {
            // As tall as a row of the mail sidebar, so the two side panels share a rhythm.
            Style = (Style)Application.Current.FindResource("Action"); Padding = new(Space.X2, 0, Space.X2, 0); MinHeight = Metric.SidebarRow; Margin = new(Space.X2, 0, Space.X2, 0); HorizontalContentAlignment = HorizontalAlignment.Left;
            box.CornerRadius = new(Space.X1); mark.HorizontalAlignment = HorizontalAlignment.Center; box.Child = mark;
            var label = LabelText("", "Ink", Type.Body); label.Bidi(name); label.Margin = new(Space.X3, 0, 0, 0); label.MaxWidth = SideWidth - Space.X2 * 4 - Box - Space.X3 - 2 - kept; Content = Line(box, label); ToolTip = address; this.Named(name);
            Set(on); Click += (_, _) => { Set(!On); changed(On); };
        }
        void Set(bool on) { On = on; mark.Show(on); box.SetResourceReference(Border.BorderBrushProperty, on ? "AccentFill" : "Sub"); if (on) box.Tint("AccentFill"); else box.Background = Brushes.Transparent; }
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        sealed class Peer(Tick owner) : FrameworkElementAutomationPeer(owner), IToggleProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.CheckBox;
            public override object? GetPattern(PatternInterface p) => p == PatternInterface.Toggle ? this : base.GetPattern(p);
            public ToggleState ToggleState => owner.On ? ToggleState.On : ToggleState.Off;
            public void Toggle() => owner.Dispatcher.InvokeAsync(() => owner.RaiseEvent(new RoutedEventArgs(ClickEvent, owner)));
        }
    }

    // ---- Menus -------------------------------------------------------------------------------------------------------

    /// <summary>A new event at the time the calendar is on, for the command bar of the window it is shown in. False when that window shows no calendar.</summary>
    internal static bool New(FrameWindow window, bool online = false) { if (views.FirstOrDefault(v => v.window == window && v.IsVisible) is not { } view) return false; view.New(online: online); return true; }
    void New(bool allDay = false, bool online = false)
    {
        var slot = Pane.Chosen == null && Pane == grid && Pane.IsKeyboardFocusWithin ? Pane.Slot : default;
        var (start, end) = slot != default ? (slot, slot.AddMinutes(30)) : book.Suggested(Range.First <= book.Today && book.Today < Range.First.AddDays(Range.Days) ? null : Range.First);
        if (allDay) book.New(window, start.Date, start.Date.AddDays(1), true); else book.New(window, start, end, online: online);
    }
    void PickDate(FrameworkElement at)
    {
        var popup = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var months = new CalendarNavigator(book) { Margin = new(Space.X3), Width = SideWidth - Space.X3 * 2 }; months.Mark(Range.First, Range.Days, anchor);
        months.Picked += d => { popup.IsOpen = false; Go(d); };
        var frame = new Border { Child = months, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        popup.Child = frame; popup.IsOpen = true; months.Dispatcher.InvokeAsync(() => months.MoveFocus(new(FocusNavigationDirection.First)), DispatcherPriority.Input);
    }
    internal IEnumerable<Control> Options()
    {
        var state = book.State;
        MenuItem Week(string name, WeekChoice choice) => Option(name, () => { state.Week = choice; book.Keep(); Draw(); }, check: state.Week == choice).Id("Calendar.Week." + choice);
        bool sunday = WeekShape.For(WeekChoice.Automatic, CultureInfo.CurrentCulture).Work == DayOfWeek.Sunday;
        var week = new MenuItem { Header = "Working week" }.Signed(); week.Items.Add(Week($"As in Windows ({(sunday ? "Sunday to Thursday" : "Monday to Friday")})", WeekChoice.Automatic)); week.Items.Add(Week("Sunday to Thursday", WeekChoice.SundayToThursday)); week.Items.Add(Week("Monday to Friday", WeekChoice.MondayToFriday));
        yield return week;
        var shown = new MenuItem { Header = "Calendars" }.Signed();
        foreach (var a in book.Accounts) shown.Items.Add(Option(a.Name, () => { book.Show(a.Id, !book.Shown(a.Id)); Accounts(); }, check: book.Shown(a.Id)));
        foreach (var p in book.Colleagues) shown.Items.Add(Option(p.Name, () => { book.Show(p.Id, !book.Shown(p.Id)); Accounts(); }, check: book.Shown(p.Id)));
        if (book.Provider != null) { shown.Items.Add(new Separator()); shown.Items.Add(Option("Add a colleague's calendar…", () => ColleagueDialog.Ask(window, book))); }
        yield return shown;
        if (book.Drafts.Count > 0)
        {
            var written = new MenuItem { Header = $"Drafts ({book.Drafts.Count})" }.Signed(); foreach (var (id, e) in book.Drafts) written.Items.Add(Option($"{CalendarBook.TitleOf(e.Now)}, {DayOf(e)}", () => book.OpenDraft(window, id)));
            yield return written;
        }
        yield return Option("Show reminders", () => { state.Remind = !state.Remind; book.Keep(); }, check: state.Remind);
        yield return new Separator();
        yield return Option("Go to a date…", () => PickDate(pick), "Ctrl+G");
    }
    /// <param name="to">Where a drawn time ends. Without one it is half an hour.</param>
    internal IEnumerable<Control> SlotMenu(DateTime at, DateTime? to = null)
    {
        var why = book.Obstacle; var end = to ?? at.AddMinutes(30); string? no = why ?? (book.MeetsOnline() ? null : MeetingWindow.NoMeetings);
        yield return Option("New event", () => book.New(window, at, end), to == null ? "Ctrl+N" : "", enabled: why == null, why: why);
        yield return Option("New all-day event", () => book.New(window, at.Date, (end > at.Date.AddDays(1) ? end.Date : at.Date).AddDays(1), true), enabled: why == null, why: why);
        yield return Option("New online meeting", () => book.New(window, at, end, online: true), enabled: no == null, why: no);
        yield return new Separator();
        yield return Option("Today", () => Go(book.Today)); yield return Option("Go to a date…", () => PickDate(pick), "Ctrl+G");
    }
    internal IEnumerable<Control> EventMenu(CalendarItem item)
    {
        var e = item.Event; var why = book.Obstacle;
        if (CalendarBook.DraftOf(e) is { } draft) { foreach (var o in DraftMenu(draft)) yield return o; yield break; }
        if (book.PersonOf(e) is { } person)
        {
            yield return Option($"New meeting with {person.Name}", () => book.New(window, item.Start, item.Banner ? item.Start.AddMinutes(30) : item.End, account: person.Account, with: person.Person), enabled: why == null, why: why);
            yield return new Separator(); yield return Option("Hide this calendar", () => { book.Show(person.Id, false); Accounts(); }); yield return Option("Remove from this list", () => book.RemovePerson(person)); yield break;
        }
        yield return Option("Open", () => _ = book.OpenAsync(window, e), "Enter");
        if (e.OnlineMeetingUrl is { } url) yield return Option("Join online meeting", () => Links.Open(window, url));
        if (!CalendarBook.Mine(e) && !e.Cancelled)
        {
            yield return new Separator();
            foreach (var r in new[] { ResponseStatus.Accepted, ResponseStatus.Tentative, ResponseStatus.Declined })
            {
                var group = new MenuItem { Header = CalendarBook.Verb(r), IsChecked = e.MyResponse == r, IsEnabled = why == null, ToolTip = why }.Signed(); ToolTipService.SetShowOnDisabled(group, true); if (r == ResponseStatus.Declined) group.Red();
                foreach (var o in MeetingBar.Choices(r, e.RequestResponses, mode => _ = book.RespondAsync(window, e, r, mode))) group.Items.Add(o);
                yield return group;
            }
            if (e.AllowProposals) yield return Option("Propose new time…", () => _ = book.ProposeAsync(window, e), enabled: why == null, why: why);
        }
        bool forward = book.Forwards(e), message = e.Attendees.Count > 0 && book.Work.Can(Capability.Send);
        if (forward || message) yield return new Separator();
        if (forward) yield return Option("Forward…", () => _ = book.ForwardAsync(window, e), enabled: why == null, icon: MailIcons.Forward(16), why: why);
        if (message) yield return Option(MeetingWindow.MessageLabel(e), () => _ = book.MessageAsync(window, e));
        yield return new Separator();
        if (book.Able(MeetingAbility.Categories, e.Account) && !e.Cancelled) yield return MeetingWindow.Categories(window, e.Categories, (name, on) => _ = book.CategoriseAsync(window, e, name, on), why);
        var show = new MenuItem { Header = "Show as", IsEnabled = why == null && !e.Cancelled, ToolTip = why }.Signed(); ToolTipService.SetShowOnDisabled(show, true);
        foreach (var s in Enum.GetValues<BusyStatus>()) show.Items.Add(Option(EventBlock.ShowAs(s), () => _ = book.ShowAsAsync(window, e, s), check: e.ShowAs == s));
        yield return show;
        yield return Option(e.Cancelled ? "Remove from calendar" : e.Attendees.Count > 0 && CalendarBook.Mine(e) ? "Cancel meeting…" : "Delete", () => _ = book.DeleteAsync(window, e), "Delete", enabled: why == null, why: why).Red();
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    /// <summary>Outlook's calendar shortcuts. False for everything the calendar has no use for.</summary>
    internal bool Press(Key key, ModifierKeys mods)
    {
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift, alt = ModifierKeys.Alt;
        void Do(Action run) => Dispatcher.InvokeAsync(run);
        int digit = key is >= Key.D0 and <= Key.D9 ? key - Key.D0 : key is >= Key.NumPad0 and <= Key.NumPad9 ? key - Key.NumPad0 : -1;
        switch (key, mods)
        {
            case (Key.N, ctrl): case (Key.A, ctrl | shift): case (Key.Q, ctrl | shift): Do(() => New()); return true;
            case (Key.G, ctrl): Do(() => PickDate(pick)); return true;
            case (Key.Left or Key.Right, ctrl): Turn(key == Key.Left ? -1 : 1); return true;
            case (Key.Up or Key.Down, ctrl): Go(anchor.AddDays(key == Key.Up ? -7 : 7)); return true;
            case (Key.PageUp or Key.PageDown, ctrl): Go(anchor.AddMonths(key == Key.PageUp ? -1 : 1)); return true;
            case (Key.PageUp or Key.PageDown, 0) when Mode == CalendarMode.Month: Turn(key == Key.PageUp ? -1 : 1); return true;
            case (_, ctrl | alt) when digit is >= 1 and <= 5: SetMode(modes[digit - 1].Mode); return true;
            case (_, ctrl | shift) when digit >= 0: SetMode(CalendarMode.Day, digit == 0 ? 10 : digit); return true;
            case (Key.O, ctrl) when Pane.ChosenItem is { } open: Do(() => _ = book.OpenAsync(window, open.Event)); return true;
            case (Key.Delete, 0) or (Key.D, ctrl) when Pane.ChosenItem is { } gone: Do(() => Working = book.DeleteAsync(window, gone.Event)); return true;
        }
        return false;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && Press(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        base.OnKeyDown(e);
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true; views.Remove(this); loading.Cancel(); daybreak.Stop();
        book.Changed -= Reload; book.Revealed -= OnRevealed; desk.Restyled -= Restyle;
    }
}
