using System.Globalization;

namespace Correspo.Shell;

/// <summary>Days side by side on a 24-hour clock: day, work week and week.</summary>
public sealed class CalendarGrid : CalendarPane
{
    /// <summary>The column of hours at the left. Wide enough for "12:30 PM" at the caption size.</summary>
    internal const double Gutter = Space.X8 * 2;
    const int MostLanes = 4;
    /// <summary>One all-day event in the band above the hours.</summary>
    static double BandLane => Metric.Compact ? 23 : 26;
    enum Grab { Move, Top, Bottom, Create, Days }
    sealed record Drag(Grab Kind, EventBlock? Block, Point From, DateTime At) { public bool Moving; public DateTime Start, End; }

    /// <summary>The grid whose hours this one stands beside. It has no column of hours itself and goes where that one scrolls.</summary>
    readonly CalendarGrid? lead; readonly double gutter;
    readonly Surface surface;
    readonly Canvas band = new() { ClipToBounds = true };
    readonly Grid heads = new();
    readonly TextBlock bandHint = LabelText("All day", "Sub", Type.Caption);
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, PanningMode = PanningMode.VerticalFirst };
    readonly DockPanel top = new();
    /// <summary>The time it is now: a dashed line across every day on show, and on today itself a dot with a solid line.</summary>
    readonly Border now = new() { Height = 2, IsHitTestVisible = false }, nowDot = new() { Width = 10, Height = 10, CornerRadius = new(5), IsHitTestVisible = false };
    readonly System.Windows.Shapes.Line nowAll = new() { StrokeThickness = 1, StrokeDashArray = [4, 4], IsHitTestVisible = false, SnapsToDevicePixels = true };
    readonly TextBlock nowText = LabelText("", "Accent", Type.Caption, true);
    readonly Border ghost = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly TextBlock ghostText = LabelText("", "OnAccent", Type.Caption, true);
    readonly Border slotMark = new() { IsHitTestVisible = false };
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(20) };
    readonly List<(EventBlock Block, DateTime Day, double From, double To, int Column, int Columns)> placed = [];
    readonly List<(FrameworkElement Element, Lanes.Spot Spot)> banners = [];
    List<Lanes.Spot> spots = [];
    readonly TextBlock[] hours;
    Drag? drag;
    bool allLanes, positioned;
    int lanes;

    /// <summary>Half an hour. An hour is 56 high, so a half-hour meeting shows its title with air above and below.</summary>
    double Row => Book.Desk.Pref.Compact ? 22 : 28;
    double Minute => Row / 30;
    double Wide => Math.Max(0, surface.ActualWidth / Math.Max(1, Days));
    internal ScrollViewer Scroll => scroll;
    internal double NowOffset => now.IsVisible ? Canvas.GetTop(now) : -1;
    internal double RowHeight => Row;
    internal int BannerLanes => lanes;

    public CalendarGrid(CalendarBook book, CalendarGrid? lead = null) : base(book)
    {
        this.lead = lead; gutter = lead == null ? Gutter : 0; positioned = lead != null;
        surface = new Surface(this);
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new());
        top.DockIn(heads, Dock.Top); bandHint.Width = Gutter - Space.X2; bandHint.TextAlignment = TextAlignment.Right; bandHint.Margin = new(0, 0, Space.X2, 0); bandHint.VerticalAlignment = VerticalAlignment.Center;
        top.DockIn(Rule(), Dock.Bottom); top.DockIn(bandHint); top.DockIn(band); band.Background = Brushes.Transparent;
        Children.Add(top);
        var page = new Grid(); page.ColumnDefinitions.Add(new() { Width = new(gutter) }); page.ColumnDefinitions.Add(new());
        var times = new Canvas { IsHitTestVisible = false }; times.Show(lead == null); bandHint.Show(lead == null);
        hours = Enumerable.Range(0, 24).Select(h =>
        {
            var t = LabelText("", "Sub", Type.Caption); t.Width = Gutter - Space.X2; t.TextAlignment = TextAlignment.Right; times.Children.Add(t); return t;
        }).ToArray();
        nowText.Width = Gutter - Space.X2; nowText.TextAlignment = TextAlignment.Right; nowText.Tint2("Paper"); times.Children.Add(nowText);
        page.Children.Add(times); page.Children.Add(surface.At(0, 1)); scroll.Content = page; Children.Add(scroll.At(1));
        now.Tint("AccentMark"); nowDot.Tint("AccentMark"); nowAll.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentMark"); slotMark.Tint("Hover"); ghost.Tint("AccentFill"); ghost.SetResourceReference(Border.CornerRadiusProperty, "SegmentRadius");
        ghostText.Margin = new(Space.X2, 2, Space.X1, 0); ghostText.VerticalAlignment = VerticalAlignment.Top; ghostText.TextWrapping = TextWrapping.Wrap; ghost.Child = ghostText; Panel.SetZIndex(ghost, 40); Panel.SetZIndex(now, 20); Panel.SetZIndex(nowDot, 21);

        surface.SizeChanged += (_, _) => { if (Days > 0 && Narrow != stacked) Heads(); Arrange(); Bands(); if (!positioned && surface.ActualWidth > 0) Position(); if (lead != null) Dispatcher.InvokeAsync(() => scroll.ScrollToVerticalOffset(lead.scroll.VerticalOffset), DispatcherPriority.Loaded); };
        if (lead != null)
        {
            // Both scroll as one, so one bar is enough. It is the user's own.
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            void To(ScrollViewer view, double y) { if (Math.Abs(view.VerticalOffset - y) > .4) view.ScrollToVerticalOffset(y); }
            ScrollChangedEventHandler follow = (_, e) => { if (e.VerticalChange != 0) To(scroll, lead.scroll.VerticalOffset); };
            Loaded += (_, _) => { lead.scroll.ScrollChanged -= follow; lead.scroll.ScrollChanged += follow; To(scroll, lead.scroll.VerticalOffset); }; Unloaded += (_, _) => lead.scroll.ScrollChanged -= follow;
            // Only a turn over this page leads. While it is being laid out, it has nothing to say.
            scroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0 && IsMouseOver) To(lead.scroll, scroll.VerticalOffset); };
        }
        scroll.ScrollChanged += (_, _) => { double bar = Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth); if (scroll.ViewportWidth > 0 && Math.Abs(top.Margin.Right - bar) > .5) top.Margin = new(0, 0, bar, 0); };
        surface.MouseLeftButtonDown += (_, e) => { var at = e.GetPosition(surface); if (e.ClickCount == 2) { e.Handled = true; Cancel(); var slot = Snap(TimeAt(at), 30); Create(slot, slot.AddMinutes(30), false); return; } Press(at, null); surface.CaptureMouse(); e.Handled = true; };
        surface.PreviewMouseMove += (_, e) => { if (drag != null && e.LeftButton == MouseButtonState.Pressed) DragTo(e.GetPosition(surface)); };
        surface.PreviewMouseLeftButtonUp += (_, e) => { if (drag == null) return; bool moved = drag.Moving; surface.ReleaseMouseCapture(); Release(); e.Handled = moved; };
        surface.LostMouseCapture += (_, _) => { if (drag is { Moving: false }) return; if (Mouse.LeftButton == MouseButtonState.Pressed) Cancel(); };
        band.MouseLeftButtonDown += (_, e) =>
        {
            var day = DayAt(e.GetPosition(band).X); e.Handled = true;
            if (e.ClickCount == 2) { Create(day, day.AddDays(1), true); return; }
            ChooseSlot(day + Slot.TimeOfDay);
        };
        band.PreviewMouseMove += (_, e) => { if (drag is { Kind: Grab.Days } && e.LeftButton == MouseButtonState.Pressed) { if (!band.IsMouseCaptured) band.CaptureMouse(); DragTo(e.GetPosition(band)); } };
        band.PreviewMouseLeftButtonUp += (_, e) => { if (drag == null) return; bool moved = drag.Moving; band.ReleaseMouseCapture(); Release(); e.Handled = moved; };
        minute.Tick += (_, _) => Time();
        Loaded += (_, _) => { minute.Start(); Time(); }; Unloaded += (_, _) => minute.Stop();
    }

    public override bool Held => drag is { Moving: true };
    protected override DateTime? Under() => band.IsMouseOver ? DayAt(Mouse.GetPosition(band).X) + Slot.TimeOfDay : surface.IsMouseOver ? Snap(TimeAt(Mouse.GetPosition(surface)), 30) : null;
    protected override void Build()
    {
        surface.Children.Clear(); band.Children.Clear(); placed.Clear(); spans.Clear(); banners.Clear(); drag = null; surface.Height = 48 * Row;
        surface.Children.Add(slotMark); surface.Children.Add(nowAll); surface.Children.Add(now); surface.Children.Add(nowDot); surface.Children.Add(ghost); ghost.Visibility = Visibility.Collapsed;
        for (int h = 0; h < 24; h++) { hours[h].Text = h == 0 ? "" : First.Date.AddHours(h).ToString(Culture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h tt", Culture); Canvas.SetTop(hours[h], h * 2 * Row - 8); }
        Heads();
        foreach (var i in Items.Where(i => !i.Banner))
            for (int d = 0; d < Days; d++)
            {
                var day = First.AddDays(d); if (!i.Covers(day)) continue;
                double from = Math.Max(0, (i.Start - day).TotalMinutes), to = Math.Min(1440, (i.End - day).TotalMinutes);
                // Short events still get one readable line, and what follows moves aside instead of hiding under it.
                placed.Add((Add(i, BlockShape.Clock), day, from, Math.Max(to, from + 28), 0, 1));
            }
        Columns();
        foreach (var p in placed)
        {
            surface.Children.Add(p.Block); var block = p.Block; block.Cursor = Cursors.Arrow;
            block.MouseMove += (_, e) => { if (drag == null && Book.Fixed(block.Item.Event) == null) block.Cursor = Edge(block, e.GetPosition(block).Y) == Grab.Move ? Cursors.Arrow : Cursors.SizeNS; };
            block.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (e.ClickCount > 1) return; Press(e.GetPosition(surface), block); surface.CaptureMouse(); };
        }
        spots = Lanes.Lay(Items.Where(i => i.Banner), First, Days); lanes = spots.Count == 0 ? 0 : spots.Max(s => s.Lane) + 1;
        Bands(); Arrange();
    }
    /// <summary>A day too narrow for its date and its name side by side has the name above the date.</summary>
    bool Narrow => Wide is > 0 and < 92; bool stacked;
    void Heads()
    {
        stacked = Narrow; heads.Children.Clear(); heads.ColumnDefinitions.Clear(); heads.ColumnDefinitions.Add(new() { Width = new(gutter) });
        double size = Metric.IconButton; heads.Height = size + Space.X6;
        for (int d = 0; d < Days; d++)
        {
            var day = First.AddDays(d); bool today = day == Book.Today; heads.ColumnDefinitions.Add(new());
            var number = LabelText(day.Day.ToString(Culture), today ? "OnAccent" : "Ink", Type.Title, true); number.HorizontalAlignment = HorizontalAlignment.Center;
            var disc = new Border { Child = number, MinWidth = size, Height = size, Padding = new(Space.X1, 0, Space.X1, 1) }; disc.SetResourceReference(Border.CornerRadiusProperty, "SegmentRadius"); if (today) disc.Tint("AccentFill");
            var name = LabelText(day.ToString("ddd", Culture), today ? "Accent" : "Sub", Type.Secondary, today); name.Margin = new(Space.X2, 0, 0, 0);
            FrameworkElement both; if (stacked) { name.Margin = new(0, 0, 0, 1); name.FontSize = Type.Caption; name.HorizontalAlignment = disc.HorizontalAlignment = HorizontalAlignment.Center; disc.Height = disc.MinWidth = Space.X6; var pile = new StackPanel(); pile.Children.Add(name); pile.Children.Add(disc); both = pile; } else both = Line(disc, name);
            var b = Btn($"{day.ToString("D", Culture)}. Show this day", both, () => GoTo(day)).Id("Calendar.Day." + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)); b.ToolTip = null;
            b.HorizontalAlignment = HorizontalAlignment.Left; b.VerticalAlignment = VerticalAlignment.Center; b.Padding = new(Space.X1, Space.X1, Space.X2, Space.X1); b.Margin = new(Space.X1, 0, 0, 0); b.IsHitTestVisible = b.Focusable = Days > 1;
            heads.Children.Add(b.At(0, d + 1));
        }
    }
    /// <summary>Overlapping events share the width. One with free space to its right takes it.</summary>
    void Columns()
    {
        for (int d = 0; d < Days; d++)
        {
            var day = First.AddDays(d); var indices = Enumerable.Range(0, placed.Count).Where(i => placed[i].Day == day).OrderBy(i => placed[i].From).ThenByDescending(i => placed[i].To).ToList();
            var cluster = new List<int>(); double end = -1;
            void Close()
            {
                if (cluster.Count == 0) return;
                int width = cluster.Max(i => placed[i].Column) + 1;
                foreach (int i in cluster)
                {
                    var p = placed[i]; int span = 1;
                    while (p.Column + span < width && !cluster.Any(o => placed[o].Column == p.Column + span && placed[o].From < p.To && placed[o].To > p.From)) span++;
                    placed[i] = p with { Columns = width }; spans[p.Block] = span;
                }
                cluster.Clear();
            }
            foreach (int i in indices)
            {
                if (placed[i].From >= end) { Close(); end = -1; }
                int column = 0; while (cluster.Any(o => placed[o].Column == column && placed[o].To > placed[i].From)) column++;
                placed[i] = placed[i] with { Column = column }; cluster.Add(i); end = Math.Max(end, placed[i].To);
            }
            Close();
        }
    }
    readonly Dictionary<EventBlock, int> spans = [];
    void Arrange()
    {
        double wide = Wide; if (wide <= 0) return;
        // A strip at the right of each day stays free, so there is always somewhere to click for a new event.
        const double air = Space.X2 + 1;
        foreach (var (block, day, from, to, column, columns) in placed)
        {
            double left = Math.Round((day - First).Days * wide) + 3, each = Math.Max(4, wide - air - 1) / columns;
            Canvas.SetLeft(block, left + column * each); Canvas.SetTop(block, from * Minute + 1);
            block.Width = Math.Max(4, each * spans.GetValueOrDefault(block, 1) - 2); block.Height = Math.Max(20, (to - from) * Minute - 2);
        }
        Time(); ShowSlot(); surface.InvalidateVisual();
    }
    /// <summary>The all-day events of this page need this much, and the tallest page beside it that much. All get the most, so their hours stay level.</summary>
    internal double OwnBand { get; private set; }
    double leastBand; internal double LeastBand { set { if (leastBand == value) return; leastBand = value; Bands(); } }
    internal event Action? Banded;
    void Bands()
    {
        band.Children.Clear(); banners.Clear(); Blocks.RemoveAll(b => b.Item.Banner);
        double wide = band.ActualWidth > 0 ? band.ActualWidth / Days : Wide, lane = BandLane;
        int shown = allLanes || lanes <= MostLanes ? lanes : MostLanes - 1; bool more = shown < lanes;
        double own = Math.Max(1, shown + (more || allLanes && lanes > MostLanes ? 1 : 0)) * lane + 5; bool changed = own != OwnBand; OwnBand = own; band.Height = Math.Max(own, leastBand);
        if (changed) Banded?.Invoke();
        if (wide <= 0) return;
        for (int d = 1; d < Days; d++) { var line = Rule(true); line.Height = band.Height; Canvas.SetLeft(line, Math.Round(d * wide)); band.Children.Add(line); }
        foreach (var s in spots.Where(s => s.Lane < shown))
        {
            var b = Add(s.Item, BlockShape.Line); b.Width = Math.Max(4, (s.To - s.From + 1) * wide - 6); b.Height = lane - 2; Canvas.SetLeft(b, s.From * wide + 3); Canvas.SetTop(b, s.Lane * lane + 3);
            b.MouseLeftButtonDown += (_, e) => { e.Handled = true; if (e.ClickCount > 1) return; drag = new(Grab.Days, b, e.GetPosition(band), First.AddDays(s.From)); };
            banners.Add((b, s)); band.Children.Add(b); if (Chosen == s.Item.Key) b.Selected = true;
        }
        if (more || allLanes && lanes > MostLanes)
        {
            int hidden = spots.Count(s => s.Lane >= shown);
            var b = Btn(more ? $"Show {hidden} more all-day events" : "Show fewer all-day events", LabelText(more ? $"{hidden} more" : "Show fewer", "Accent", Type.Caption), () => { allLanes = !allLanes; Bands(); }).Id("Calendar.MoreAllDay"); b.Padding = new(Space.X2, 1, Space.X2, 1); b.MinHeight = lane - 2; b.ToolTip = null;
            Canvas.SetLeft(b, 2); Canvas.SetTop(b, shown * lane + 2); band.Children.Add(b);
        }
    }
    /// <summary>Opens on the working day, or an hour before now when that is what's on show.</summary>
    void Position()
    {
        positioned = true; var today = Book.Today; bool here = today >= First && today < First.AddDays(Days);
        double first = placed.Count > 0 ? placed.Min(p => p.From) : 480, wanted = Math.Min(Math.Max(first, 360), 480) - 30;
        if (here && Book.Now.TimeOfDay.TotalMinutes is var m && (m - wanted) * Minute > scroll.ActualHeight - 60) wanted = m - 90;
        Dispatcher.InvokeAsync(() => scroll.ScrollToVerticalOffset(Math.Max(0, wanted * Minute)), DispatcherPriority.Loaded);
    }
    internal void Reveal(DateTime time)
    {
        double y = time.TimeOfDay.TotalMinutes * Minute; positioned = true;
        Dispatcher.InvokeAsync(() => { if (y < scroll.VerticalOffset + 10 || y > scroll.VerticalOffset + scroll.ViewportHeight - 60) scroll.ScrollToVerticalOffset(Math.Max(0, y - 80)); }, DispatcherPriority.Loaded);
    }
    void Time()
    {
        var at = Book.Now; bool here = at.Date >= First && at.Date < First.AddDays(Days) && Wide > 0; now.Show(here); nowDot.Show(here); nowText.Show(here); nowAll.Show(here && Days > 1);
        foreach (var h in hours) h.Visibility = Visibility.Visible;
        if (!here) return;
        double y = at.TimeOfDay.TotalMinutes * Minute, x = (at.Date - First).Days * Wide;
        double line = Math.Round(y); now.Width = Math.Max(0, Wide); Canvas.SetLeft(now, x); Canvas.SetTop(now, line - 1); Canvas.SetLeft(nowDot, Math.Max(0, x - 5)); Canvas.SetTop(nowDot, line - 5);
        (nowAll.X1, nowAll.X2, nowAll.Y1, nowAll.Y2) = (0, surface.ActualWidth, line, line);
        nowText.Text = CalendarTime.Clock(at); Canvas.SetTop(nowText, y - 8);
        int close = (int)Math.Round(at.TimeOfDay.TotalHours); if (close is > 0 and < 24 && Math.Abs(at.TimeOfDay.TotalMinutes - close * 60) * Minute < 13) hours[close].Visibility = Visibility.Hidden;
    }
    protected override void ShowSlot()
    {
        bool on = SlotUsed && Chosen == null && Wide > 0 && Slot >= First && Slot < First.AddDays(Days); slotMark.Show(on); if (!on) return;
        double y = Slot.TimeOfDay.TotalMinutes * Minute; Cell(slotMark, (Slot.Date - First).Days, y, y + Row);
        if (!IsKeyboardFocusWithin) return;
        if (y < scroll.VerticalOffset) scroll.ScrollToVerticalOffset(y - Row); else if (y + Row > scroll.VerticalOffset + scroll.ViewportHeight) scroll.ScrollToVerticalOffset(y + Row * 2 - scroll.ViewportHeight);
    }
    /// <summary>Fills a stretch of a day exactly from line to line. The lines are drawn on whole pixels, so this is rounded the same way.</summary>
    void Cell(FrameworkElement e, int day, double from, double to)
    {
        double hair = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX, x = Math.Round(day * Wide) + hair, y = Math.Round(from) + hair; Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        e.Width = Math.Max(0, (day == Days - 1 ? surface.ActualWidth : Math.Round((day + 1) * Wide)) - x); e.Height = Math.Max(0, Math.Round(to) - y);
    }
    internal Rect SlotArea => new(Canvas.GetLeft(slotMark), Canvas.GetTop(slotMark), slotMark.Width, slotMark.Height);
    public override bool Press(Key key, ModifierKeys mods)
    {
        if (key == Key.Escape && drag is { Moving: true }) { Cancel(); return true; }
        if (mods == 0 && key is Key.Home or Key.End) { ChooseSlot(Slot.Date.AddHours(key == Key.Home ? 8 : 17)); return true; }
        return base.Press(key, mods);
    }

    // ---- Dragging ----------------------------------------------------------------------------------------------------

    DateTime DayAt(double x) => First.AddDays(Math.Clamp((int)(x / Math.Max(1, Wide)), 0, Days - 1));
    DateTime TimeAt(Point p) => DayAt(p.X).AddMinutes(Math.Clamp(p.Y / Minute, 0, 1439.9));
    static DateTime Snap(DateTime t, int minutes, bool up = false) => t.Date.AddMinutes((up ? Math.Ceiling(t.TimeOfDay.TotalMinutes / minutes) : Math.Floor(t.TimeOfDay.TotalMinutes / minutes)) * minutes);
    static Grab Edge(EventBlock b, double y) => b.ActualHeight < 22 ? Grab.Move : y < 5 ? Grab.Top : y > b.ActualHeight - 6 ? Grab.Bottom : Grab.Move;
    /// <summary>Where a time is on the surface. Used to drag in checks, and nowhere to position anything.</summary>
    internal Point PointOf(DateTime t, double across = .5) => new(((t.Date - First).Days + across) * Wide, t.TimeOfDay.TotalMinutes * Minute);

    internal void Press(Point at, EventBlock? block)
    {
        if (block == null) { drag = new(Grab.Create, null, at, TimeAt(at)); ChooseSlot(Snap(TimeAt(at), 30)); return; }
        drag = new(Edge(block, at.Y - Canvas.GetTop(block)), block, at, TimeAt(at));
    }
    internal void DragTo(Point at)
    {
        if (drag is not { } d) return;
        if (!d.Moving)
        {
            if ((at - d.From).Length < 5) return;
            if (d.Block is { } b && Book.Fixed(b.Item.Event) is { } why && why != CalendarBook.OrganiserOnly) { drag = null; Book.Desk.Say(why); return; }
            d.Moving = true;
        }
        var item = d.Block?.Item; string text;
        switch (d.Kind)
        {
            case Grab.Create:
                var other = new DateTime(Math.Clamp((d.At.Date + TimeAt(at with { X = d.From.X }).TimeOfDay).Ticks, d.At.Date.Ticks, d.At.Date.AddDays(1).AddTicks(-1).Ticks));
                d.Start = Snap(other < d.At ? other : d.At, 30); d.End = Snap(other < d.At ? d.At : other, 30, true); if (d.End <= d.Start) d.End = d.Start.AddMinutes(30);
                text = "New event"; break;
            case Grab.Days:
                var by = TimeSpan.FromDays((DayAt(at.X) - DayAt(d.From.X)).Days); d.Start = item!.Start + by; d.End = item.End + by; text = item.Event.Title; break;
            default:
                double minutes = Math.Round((at.Y - d.From.Y) / Minute / 15) * 15;
                (d.Start, d.End) = (item!.Start, item.End);
                if (d.Kind == Grab.Move) { var shift = Quarter(item.Start, minutes) - item.Start + (DayAt(at.X) - DayAt(d.From.X)); d.Start += shift; d.End += shift; }
                else if (d.Kind == Grab.Top) d.Start = Min(Quarter(item.Start, minutes), item.End.AddMinutes(-15)); else d.End = Max(Quarter(item.End, minutes), item.Start.AddMinutes(15));
                text = CalendarBook.TitleOf(item.Event); break;
        }
        Ghost(d, text);
        // An event at 2:32 goes to 2:45 and 3:00, the lines of the calendar. One that is only taken to another day keeps its time.
        static DateTime Quarter(DateTime t, double by) => by == 0 ? t : t.Date.AddMinutes(Math.Round((t.TimeOfDay.TotalMinutes + by) / 15) * 15);
        static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
        static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    }
    void Ghost(Drag d, string text)
    {
        ghost.Show(true); ghostText.Text = d.Kind == Grab.Days ? text : $"{CalendarTime.Clock(d.Start)}–{CalendarTime.Clock(d.End)}  {text}";
        if (d.Kind == Grab.Days)
        {
            if (ghost.Parent != band) { surface.Children.Remove(ghost); band.Children.Add(ghost); }
            var s = banners.First(b => b.Element == d.Block).Spot; int by = (d.Start - d.Block!.Item.Start).Days; double wide = band.ActualWidth / Days;
            ghost.Width = d.Block.Width; ghost.Height = d.Block.Height; Canvas.SetLeft(ghost, (s.From + by) * wide + 3); Canvas.SetTop(ghost, s.Lane * BandLane + 3); return;
        }
        if (ghost.Parent != surface) { band.Children.Remove(ghost); surface.Children.Add(ghost); }
        double from = (d.Start - d.Start.Date).TotalMinutes; int day = (d.Start.Date - First).Days;
        Cell(ghost, Math.Clamp(day, 0, Days - 1), from * Minute, from * Minute + Math.Max(20, (d.End - d.Start).TotalMinutes * Minute));
        double y = d.Kind == Grab.Bottom ? from * Minute + ghost.Height : from * Minute;
        if (y < scroll.VerticalOffset + 8) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 12); else if (y > scroll.VerticalOffset + scroll.ViewportHeight - 8) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 12);
    }
    internal void Release()
    {
        var d = drag; drag = null; ghost.Visibility = Visibility.Collapsed;
        if (d is not { Moving: true }) return;
        if (d.Kind != Grab.Create) { Move(d.Block!.Item, d.Start, d.End); return; }
        // The time that was drawn stays in sight while the menu asks what it is for.
        if (Span(d.Start, d.End) is not { IsOpen: true } menu) return;
        ghost.Visibility = Visibility.Visible; menu.Closed += (_, _) => { if (drag == null) ghost.Visibility = Visibility.Collapsed; };
    }
    void Cancel() { drag = null; ghost.Visibility = Visibility.Collapsed; if (surface.IsMouseCaptured) surface.ReleaseMouseCapture(); if (band.IsMouseCaptured) band.ReleaseMouseCapture(); }
    internal void PressCancel() => Cancel();
    internal string GhostText => ghost.Visibility == Visibility.Visible ? ghostText.Text : "";

    /// <summary>Lines and shading behind the events. Drawn in one pass, so a week costs a handful of lines and no controls.</summary>
    sealed class Surface : Canvas
    {
        readonly CalendarGrid owner;
        public Surface(CalendarGrid owner) { this.owner = owner; ClipToBounds = true; Background = Brushes.Transparent; }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight, day = owner.Wide, row = owner.Row; if (w <= 0 || owner.Days == 0) return;
            var line = Res("Line"); var soft = line.Clone(); soft.Opacity = .45; soft.Freeze(); var rest = Res("Bar"); double hair = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
            for (int d = 0; d < owner.Days; d++)
            {
                double x = d * day;
                if (!owner.Book.Week.Working(owner.First.AddDays(d))) { dc.DrawRectangle(rest, null, new(x, 0, day, h)); continue; }
                dc.DrawRectangle(rest, null, new(x, 0, day, 16 * row)); dc.DrawRectangle(rest, null, new(x, 36 * row, day, h - 36 * row));
            }
            for (int i = 1; i < 48; i++) dc.DrawRectangle(i % 2 == 0 ? line : soft, null, new(0, Math.Round(i * row), w, hair));
            for (int d = 0; d < owner.Days; d++) dc.DrawRectangle(line, null, new(Math.Round(d * day), 0, hair, h));
        }
    }
}

static class CalendarLook
{
    /// <summary>A text block's own background, so a label can cover the one behind it.</summary>
    public static void Tint2(this TextBlock t, string key) => t.SetResourceReference(TextBlock.BackgroundProperty, key);
}
