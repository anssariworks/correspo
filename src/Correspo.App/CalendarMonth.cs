using System.Globalization;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>Whole weeks of one month. Events that span days run across them, and what doesn't fit is counted.</summary>
public sealed class CalendarMonth : CalendarPane
{
    /// <summary>The strip with the date at the top of each day, and the height of one event below it.</summary>
    static double Head => Metric.Compact ? 27 : 31;
    static double Lane => Metric.Compact ? 22 : 24;
    const double Disc = Space.X6;
    readonly UniformGrid names = new() { Rows = 1 };
    readonly Canvas sheet = new() { ClipToBounds = true, Background = Brushes.Transparent };
    readonly Border slotMark = new() { IsHitTestVisible = false }, target = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    (EventBlock Block, Point From, bool Moving, DateTime Day)? drag;
    public DateTime Month { get; set; }
    int Weeks => Math.Max(1, Days / 7);
    double Wide => sheet.ActualWidth / 7;
    double Tall => sheet.ActualHeight / Weeks;

    public CalendarMonth(CalendarBook book) : base(book)
    {
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new());
        Children.Add(names); Children.Add(sheet.At(1)); slotMark.Tint("Hover"); target.Tint("AccentFill"); target.Opacity = .35; Panel.SetZIndex(target, 30);
        sheet.SizeChanged += (_, _) => Lay();
        sheet.MouseLeftButtonDown += (_, e) =>
        {
            var day = DayAt(e.GetPosition(sheet)); e.Handled = true;
            if (e.ClickCount == 2) { Create(day, day.AddDays(1), true); return; }
            ChooseSlot(day + Slot.TimeOfDay);
        };
        sheet.PreviewMouseMove += (_, e) => { if (drag != null && e.LeftButton == MouseButtonState.Pressed) { if (!sheet.IsMouseCaptured) sheet.CaptureMouse(); DragTo(e.GetPosition(sheet)); } };
        sheet.PreviewMouseLeftButtonUp += (_, e) => { if (drag is not { } d) return; sheet.ReleaseMouseCapture(); Release(); e.Handled = d.Moving; };
    }
    protected override TimeSpan Step => TimeSpan.FromDays(7);
    public override bool Held => drag is { Moving: true };
    protected override DateTime? Under() => sheet.IsMouseOver ? DayAt(Mouse.GetPosition(sheet)) + Slot.TimeOfDay : null;
    DateTime DayAt(Point p) => First.AddDays(Math.Clamp((int)(p.Y / Math.Max(1, Tall)), 0, Weeks - 1) * 7 + Math.Clamp((int)(p.X / Math.Max(1, Wide)), 0, 6));
    internal Point PointOf(DateTime day) { int n = (day.Date - First).Days; return new((n % 7 + .5) * Wide, (n / 7 + .5) * Tall); }

    protected override void Build()
    {
        names.Children.Clear(); names.Height = Metric.Command;
        for (int d = 0; d < 7; d++) { var t = LabelText(First.AddDays(d).ToString("ddd", Culture), "Sub", Type.Secondary); t.Margin = new(Space.X3, 0, 0, 0); names.Children.Add(t); }
        Lay();
    }
    void Lay()
    {
        sheet.Children.Clear(); Blocks.Clear(); drag = null; double w = Wide, h = Tall; if (w <= 0 || h <= 0 || Days == 0) return;
        void Put(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); sheet.Children.Add(e); }
        for (int n = 0; n < Days; n++)
        {
            var day = First.AddDays(n); double x = n % 7 * w, y = n / 7 * h; bool today = day == Book.Today, other = day.Month != Month.Month;
            if (other) { var shade = new Border { Width = w, Height = h, IsHitTestVisible = false }.Tint("Bar"); Put(shade, x, y); }
        }
        Put(slotMark, 0, 0); Put(target, 0, 0);
        for (int week = 0; week < Weeks; week++)
        {
            var first = First.AddDays(week * 7); double y = week * h;
            var top = Rule(); top.Width = sheet.ActualWidth; Put(top, 0, Math.Round(y));
            for (int d = 1; d < 7; d++) { var v = Rule(true); v.Height = h; Put(v, Math.Round(d * w), y); }
            int fits = Math.Max(0, (int)((h - Head - 2) / Lane));
            var spots = Lanes.Lay(Items.Where(i => i.Start < first.AddDays(7) && (i.End > first || i.End == i.Start && i.Start >= first)), first, 7);
            for (int d = 0; d < 7; d++)
            {
                var day = first.AddDays(d); bool today = day == Book.Today;
                var number = LabelText(day.Day == 1 ? day.ToString("d MMM", Culture) : day.Day.ToString(Culture), today ? "OnAccent" : day.Month == Month.Month ? "Ink" : "Sub", Type.Caption, today || day.Day == 1);
                number.HorizontalAlignment = HorizontalAlignment.Center;
                var disc = new Border { Child = number, MinWidth = Disc, Height = Disc, Padding = new(Space.X1 + 2, 0, Space.X1 + 2, 1) }; disc.SetResourceReference(Border.CornerRadiusProperty, "SegmentRadius"); if (today) disc.Tint("AccentFill");
                var open = Btn($"{day.ToString("D", Culture)}. Show this day", disc, () => GoTo(day)).Id("Calendar.Day." + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)); open.ToolTip = null; open.Padding = new(0); open.Focusable = false;
                Put(open, d * w + Space.X1, y + 3);
                var here = spots.Where(s => s.From <= d && s.To >= d).ToList(); int hidden = here.Count(s => s.Lane >= Visible(d));
                if (hidden == 0) continue;
                var more = Btn($"Show {Plural(hidden, "more event")} on {day.ToString("d MMMM", Culture)}", LabelText(fits > 1 ? $"{hidden} more" : $"+{hidden}", "Sub", Type.Caption), () => GoTo(day)).Id("Calendar.More"); more.ToolTip = null; more.Focusable = false; more.Padding = new(Space.X2, 0, Space.X2, 1); more.MinHeight = Lane - 2; more.MaxWidth = w - Space.X1;
                if (fits > 0) Put(more, d * w + 2, y + Head + (fits - 1) * Lane); else Put(more, d * w + Math.Max(Disc + Space.X2, w - 40), y + 3);
            }
            foreach (var s in spots.Where(s => Enumerable.Range(s.From, s.To - s.From + 1).All(d => s.Lane < Visible(d))))
            {
                // Where the time would leave the title no room, the title has it all. "2:00 PM" takes more than "14:00".
                var b = Add(s.Item, BlockShape.Line, s.Item.Banner || w < (DayClock.Now == Hours.Twelve ? 120 : 96) ? null : CalendarTime.Clock(s.Item.Start));
                b.Width = Math.Max(4, (s.To - s.From + 1) * w - 6); b.Height = Lane - 2; Put(b, s.From * w + 3, y + Head + s.Lane * Lane);
                if (Chosen == s.Item.Key) b.Selected = true;
                b.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (e.ClickCount == 1) Press(e.GetPosition(sheet), b); };
            }
            // The last lane of a crowded day makes room for the count.
            int Visible(int d) { var here = spots.Where(s => s.From <= d && s.To >= d).ToList(); return here.Count == 0 || here.Max(s => s.Lane) < fits ? fits : fits - 1; }
        }
        ShowSlot();
    }
    protected override void ShowSlot()
    {
        bool on = SlotUsed && Chosen == null && Wide > 0 && Slot >= First && Slot < First.AddDays(Days); slotMark.Show(on); if (!on) return;
        int n = (Slot.Date - First).Days; double x = Math.Round(n % 7 * Wide) + (n % 7 == 0 ? 0 : 1), y = Math.Round(n / 7 * Tall) + 1;
        slotMark.Width = Math.Max(0, Math.Round((n % 7 + 1) * Wide) - x); slotMark.Height = Math.Max(0, Math.Round((n / 7 + 1) * Tall) - y); Canvas.SetLeft(slotMark, x); Canvas.SetTop(slotMark, y);
    }
    public override bool Press(Key key, ModifierKeys mods)
    {
        if (key == Key.Enter && mods == 0 && ChosenItem == null) { Create(Slot.Date, Slot.Date.AddDays(1), true); return true; }
        if (key == Key.Escape && drag is { Moving: true }) { drag = null; target.Visibility = Visibility.Collapsed; sheet.ReleaseMouseCapture(); return true; }
        return base.Press(key, mods);
    }
    internal void Press(Point at, EventBlock b) => drag = (b, at, false, DayAt(at));
    internal void DragTo(Point at)
    {
        if (drag is not { } d) return;
        if (!d.Moving && (at - d.From).Length < 5) return;
        drag = d with { Moving = true }; var day = DayAt(at); int n = (day - First).Days;
        target.Show(true); target.Width = Wide; target.Height = Tall; Canvas.SetLeft(target, n % 7 * Wide); Canvas.SetTop(target, n / 7 * Tall); aim = day;
    }
    DateTime aim;
    internal void Release()
    {
        var d = drag; drag = null; target.Visibility = Visibility.Collapsed;
        if (d is not { Moving: true } done || aim == done.Day) return;
        var by = aim - done.Day; Move(done.Block.Item, done.Block.Item.Start + by, done.Block.Item.End + by);
    }
}

/// <summary>What's coming, day by day, for thirty days.</summary>
public sealed class CalendarAgenda : CalendarPane
{
    readonly StackPanel list = new() { Margin = new(Space.X4, 0, Space.X4, Space.X5) };
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    public CalendarAgenda(CalendarBook book) : base(book) { scroll.Content = list; Children.Add(scroll); }
    protected override void Build()
    {
        list.Children.Clear();
        for (int d = 0; d < Days; d++)
        {
            var day = First.AddDays(d); var here = Items.Where(i => i.Covers(day)).OrderByDescending(i => i.Banner).ThenBy(i => i.Start).ToList();
            if (here.Count == 0) continue;
            bool today = day == Book.Today;
            var name = LabelText((today ? "Today, " : day == Book.Today.AddDays(1) ? "Tomorrow, " : "") + day.ToString("dddd d MMMM", Culture), today ? "Accent" : "Ink", Type.Secondary, true); name.Margin = new(Space.X3, Space.X5, 0, Space.X2);
            System.Windows.Automation.AutomationProperties.SetHeadingLevel(name, System.Windows.Automation.AutomationHeadingLevel.Level2);
            list.Children.Add(name);
            foreach (var i in here)
            {
                string clock = i.Event.AllDay ? "All day" : i.Start.Date < day && i.End >= day.AddDays(1) ? "All day" : i.Start.Date < day ? "Until " + CalendarTime.Clock(i.End) : i.End > day.AddDays(1) ? "From " + CalendarTime.Clock(i.Start) : $"{CalendarTime.Clock(i.Start)}–{CalendarTime.Clock(i.End)}";
                list.Children.Add(Add(i, BlockShape.Row, clock));
            }
        }
        if (list.Children.Count > 0) return;
        var none = LabelText($"Nothing is scheduled between {First.ToString("d MMMM", Culture)} and {First.AddDays(Days - 1).ToString("d MMMM", Culture)}.", "Sub", Type.Body); none.HorizontalAlignment = HorizontalAlignment.Center; none.Margin = new(0, Space.X8 * 2, 0, 0); list.Children.Add(none);
    }
}

/// <summary>The small months beside the calendar: the one it is on, and the next below it where there is room. Dates with something on are bold.</summary>
public sealed class CalendarNavigator : StackPanel
{
    readonly CalendarBook book;
    readonly TextBlock title = LabelText("", "Ink", Type.Body, true), nextTitle = LabelText("", "Ink", Type.Body, true);
    readonly UniformGrid names = Row(), days = new() { Columns = 7 }, nextNames = Row(), nextDays = new() { Columns = 7 };
    readonly StackPanel next = new() { Margin = new(0, Space.X4, 0, 0), Visibility = Visibility.Collapsed };
    static UniformGrid Row() => new() { Columns = 7, Rows = 1, Height = Space.X6 };
    DateTime from; int count = 1; bool two;
    HashSet<DateTime> busy = [];
    public DateTime Month { get; private set; }
    public event Action<DateTime>? Picked;
    /// <summary>Another month came into view, so its busy dates are needed.</summary>
    public event Action? Turned;
    public DateTime First => book.Week.WeekOf(Month);
    /// <summary>The day after the last one on show.</summary>
    public DateTime Until => two ? book.Week.WeekOf(Month.AddMonths(2).AddDays(-1)).AddDays(7) : First.AddDays(42);
    public CalendarNavigator(CalendarBook book)
    {
        this.book = book; Month = new(book.Today.Year, book.Today.Month, 1);
        var head = new DockPanel { Margin = new(0, 0, 0, Space.X1) }; title.Margin = new(Space.X2, 0, 0, 0); nextTitle.Margin = new(Space.X2, 0, 0, Space.X2);
        Button Step(string name, string glyph, int by) => IconButton(name, glyph, () => Turn(Month.AddMonths(by)), "Ink", Type.Caption).Id("Navigator." + (by > 0 ? "Next" : "Previous"));
        head.DockIn(Step("Next month", Icons.ChevronDown, 1), Dock.Right); head.DockIn(Step("Previous month", Icons.ChevronUp, -1), Dock.Right); head.DockIn(title);
        Children.Add(head); Children.Add(names); Children.Add(days); next.Children.Add(nextTitle); next.Children.Add(nextNames); next.Children.Add(nextDays); Children.Add(next);
        foreach (var grid in new[] { days, nextDays }) { KeyboardNavigation.SetTabNavigation(grid, KeyboardNavigationMode.Once); KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Contained); }
        Draw();
    }
    /// <summary>Whether the following month stands below. Then neither month shows the other's days, or some dates would be there twice.</summary>
    public bool Two { get => two; set { if (two == value) return; two = value; next.Show(value); Draw(); Turned?.Invoke(); } }
    void Turn(DateTime month) { Month = month; Draw(); Turned?.Invoke(); }
    bool Has(DateTime day) => day.Year == Month.Year && day.Month == Month.Month || two && Month.AddMonths(1) is var n && day.Year == n.Year && day.Month == n.Month;
    /// <param name="anchor">The date the calendar is on. Its month comes into view unless the dates on show are partly in the present one.</param>
    public void Mark(DateTime first, int length, DateTime anchor)
    {
        from = first; count = length; var last = first.AddDays(length - 1); bool here = length <= 14 && (Has(first) || Has(last));
        if (!here && !Has(anchor)) Turn(new(anchor.Year, anchor.Month, 1)); else Draw();
    }
    public void Busy(IEnumerable<DateTime> dates) { busy = [.. dates]; Draw(); }
    void Draw()
    {
        bool focused = days.IsKeyboardFocusWithin || nextDays.IsKeyboardFocusWithin; var at = focused ? (Keyboard.FocusedElement as FrameworkElement)?.Tag as DateTime? : null;
        Sheet(Month, title, names, days, at); if (two) Sheet(Month.AddMonths(1), nextTitle, nextNames, nextDays, at); else nextDays.Children.Clear();
    }
    void Sheet(DateTime month, TextBlock title, UniformGrid names, UniformGrid days, DateTime? at)
    {
        var culture = CultureInfo.CurrentCulture; var first = book.Week.WeekOf(month); int weeks = two ? (int)Math.Ceiling((month.AddMonths(1) - first).TotalDays / 7) : 6;
        title.Text = month.ToString("MMMM yyyy", culture); names.Children.Clear(); days.Children.Clear(); days.Rows = weeks;
        for (int d = 0; d < 7; d++) { var t = LabelText(culture.DateTimeFormat.GetShortestDayName(first.AddDays(d).DayOfWeek), "Sub", Type.Caption); t.HorizontalAlignment = HorizontalAlignment.Center; names.Children.Add(t); }
        for (int n = 0; n < weeks * 7; n++)
        {
            var day = first.AddDays(n); bool today = day == book.Today, shown = day >= from && day < from.AddDays(count), has = busy.Contains(day), own = day.Month == month.Month;
            if (two && !own) { days.Children.Add(new Border { Height = Metric.IconButton }); continue; }
            var number = LabelText(day.Day.ToString(culture), today ? "OnAccent" : own ? "Ink" : "Sub", Type.Caption, has || today); number.HorizontalAlignment = HorizontalAlignment.Center;
            var b = Btn(day.ToString("D", culture) + (has ? ", has events" : ""), number, () => Picked?.Invoke(day)).Id("Navigator." + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)); b.ToolTip = null; b.Tag = day; b.Padding = new(0); b.HorizontalContentAlignment = HorizontalAlignment.Center; b.Height = Metric.IconButton - 2; b.Margin = new(0, 1, 0, 1);
            // Today is one square in the accent, whether or not it is among the days on show.
            if (today) b.Tint("AccentFill"); else if (shown && count < 28) b.Tint("Pick");
            days.Children.Add(b); if (at == day) b.Focus();
        }
    }
}
