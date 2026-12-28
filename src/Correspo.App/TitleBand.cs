using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>The title band of the main window: the mark with Mail and Calendar, the tabs of open drafts, and the search for all mail.
/// The field is up to 520 wide and stands in the middle of the window while the tabs leave that free. As room runs out it moves aside, then narrows to 240,
/// then the draft tabs narrow, and those that still don't fit go out of sight behind a button that lists every draft. Then Mail and Calendar keep only
/// their icons, and at the very last the tabs give way to that button alone and the field gives up a little more.
/// A strip at the right always stays empty, so there is something to take the window by.</summary>
sealed class TitleRow : Panel
{
    public const double Widest = 520, Least = 240, Tight = 160;
    /// <summary>Between the tabs and the field, and the empty strip before the window buttons.</summary>
    const double Gap = Space.X3, Grip = Space.X8;
    readonly FrameworkElement lead, field; readonly TabStrip strip; readonly Button[] places; readonly Button every; readonly Func<double> trailing;
    double names, at, width;
    /// <summary>Mail and Calendar show only their icons.</summary>
    public bool IconsOnly { get; private set; }

    /// <param name="places">Mail and Calendar, whose names go when nothing else can give way.</param>
    /// <param name="every">The button that lists every draft, shown while some tabs are out of sight.</param>
    /// <param name="trailing">Width of the window buttons beside this row, so the middle is the window's and not the row's.</param>
    public TitleRow(FrameworkElement lead, TabStrip strip, Button every, FrameworkElement field, Button[] places, Func<double> trailing)
    {
        this.lead = lead; this.strip = strip; this.every = every; this.field = field; this.places = places; this.trailing = trailing;
        Children.Add(lead); Children.Add(strip); Children.Add(every); Children.Add(field);
    }
    static TextBlock Caption(Button tab) => (TextBlock)((Panel)tab.Content).Children[1];

    protected override Size MeasureOverride(Size available)
    {
        double all = double.IsInfinity(available.Width) ? 1200 : available.Width; var open = new Size(double.PositiveInfinity, available.Height);
        lead.Measure(open); strip.Measure(open);
        if (!IconsOnly) names = places.Sum(p => Caption(p).DesiredSize.Width);
        // Decided from widths that don't depend on the decision, so it can't flip back and forth.
        double named = lead.DesiredSize.Width + (IconsOnly ? names : 0), drafts = strip.DesiredSize.Width, one = Math.Min(drafts, TabStrip.Least);
        bool icons = all - Gap - Grip - Least - named < one;
        if (icons != IconsOnly)
        {
            IconsOnly = icons;
            foreach (var p in places) { var name = Caption(p); name.Visibility = icons ? Visibility.Collapsed : Visibility.Visible; Panels.Dirty(name, lead); }
            lead.Measure(open);
        }
        double head = lead.DesiredSize.Width, room = all - Gap - Grip - head, given = Math.Clamp(Math.Max(room - Least, Math.Min(one, room - Tight)), 0, drafts);
        strip.Measure(new(given, available.Height));
        bool over = strip.Overflows; double list = 0;
        if (over != (every.Visibility == Visibility.Visible)) every.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
        every.Measure(open);
        if (over)
        {
            // The button takes its room from the tabs. A strip too short for one whole tab shows none: the list has them all.
            // One whole tab is worth more than the last of the field's 240, down to the least a field can be typed in.
            list = every.DesiredSize.Width; given = Math.Max(given - list, Math.Min(one, room - Tight - list)); if (given < one) given = 0;
            strip.Measure(new(given, available.Height));
        }
        double start = head + strip.DesiredSize.Width + list + Gap, end = all - Grip;
        width = Math.Clamp(end - start, 0, Widest);
        field.Measure(new(width, available.Height));
        at = Math.Max(start, Math.Min((all + trailing() - width) / 2, end - width));
        return new(all, Math.Max(lead.DesiredSize.Height, Math.Max(strip.DesiredSize.Height, field.DesiredSize.Height)));
    }
    protected override Size ArrangeOverride(Size final)
    {
        double head = lead.DesiredSize.Width, tabs = strip.DesiredSize.Width;
        lead.Arrange(new(0, 0, head, final.Height));
        strip.Arrange(new(head, 0, tabs, final.Height));
        every.Arrange(new(head + tabs, 0, every.DesiredSize.Width, final.Height));
        field.Arrange(new(at, 0, width, final.Height));
        return final;
    }
}

/// <summary>The outline of the chosen tab: round at its top, and at its foot curved outwards into the bar it belongs to. The two curves lie outside the tab, beside it.</summary>
public sealed class TabShape : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(TabShape), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(CornerRadius), typeof(TabShape), new FrameworkPropertyMetadata(new CornerRadius(10), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ChosenProperty = DependencyProperty.RegisterAttached("Chosen", typeof(bool), typeof(TabShape), new(false));
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public CornerRadius Radius { get => (CornerRadius)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public static bool GetChosen(DependencyObject o) => (bool)o.GetValue(ChosenProperty);
    public static void SetChosen(DependencyObject o, bool chosen) => o.SetValue(ChosenProperty, chosen);
    /// <summary>How far a curve at the foot reaches past the tab's side.</summary>
    public const double Reach = 10;
    protected override void OnRender(DrawingContext draw)
    {
        double w = ActualWidth, h = ActualHeight, r = Math.Min(Radius.TopLeft, h / 2); if (w < 2 * r || h <= 0) return;
        var shape = new StreamGeometry(); var round = new Size(r, r);
        using (var pen = shape.Open())
        {
            pen.BeginFigure(new(-r, h), true, true); pen.ArcTo(new(0, h - r), round, 0, false, SweepDirection.Counterclockwise, false, false);
            pen.LineTo(new(0, r), false, false); pen.ArcTo(new(r, 0), round, 0, false, SweepDirection.Clockwise, false, false);
            pen.LineTo(new(w - r, 0), false, false); pen.ArcTo(new(w, r), round, 0, false, SweepDirection.Clockwise, false, false);
            pen.LineTo(new(w, h - r), false, false); pen.ArcTo(new(w + r, h), round, 0, false, SweepDirection.Counterclockwise, false, false);
        }
        shape.Freeze(); draw.DrawGeometry(Fill, null, shape);
    }
}

/// <summary>
/// Something carried with the mouse brings up the tab it rests on, so it can be dropped into what lies behind that tab. Passing over tabs on the way changes nothing.
/// What it is and where it comes from doesn't matter here: a file of Foldera, an attachment of an email, an email of the list. The page behind the tab knows what it can take.
/// </summary>
sealed class TabRest
{
    internal static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(450);
    /// <summary>Drawn like a tab under the pointer. Windows doesn't tell where the pointer is while something is carried.</summary>
    public static readonly DependencyProperty HeldProperty = DependencyProperty.RegisterAttached("Held", typeof(bool), typeof(TabRest));
    public static bool GetHeld(DependencyObject of) => (bool)of.GetValue(HeldProperty);
    public static void SetHeld(DependencyObject of, bool value) => of.SetValue(HeldProperty, value);

    readonly DispatcherTimer rest = new() { Interval = Pause }; Button? over; Action? bring; bool left;
    public TabRest() => rest.Tick += (_, _) => { rest.Stop(); if (over != null && !TabShape.GetChosen(over)) bring?.Invoke(); };
    /// <param name="show">Brings the tab up.</param>
    /// <param name="takes">Whether what is carried can be let go right on the tab, and then <paramref name="take"/> gets it.</param>
    public void On(Button tab, Action show, Func<IDataObject, bool>? takes = null, Action<IDataObject>? take = null)
    {
        tab.AllowDrop = true;
        void Over(object _, DragEventArgs e)
        {
            e.Handled = true; e.Effects = takes?.Invoke(e.Data) == true ? DragDropEffects.Copy & e.AllowedEffects : DragDropEffects.None; left = false;
            if (over == tab) return; Leave(); (over, bring) = (tab, show); SetHeld(tab, true); rest.Start();
        }
        tab.DragEnter += Over; tab.DragOver += Over;
        // Going from the icon to the words of the same tab is told as leaving and coming. Only when nothing comes was it left, or let go with Esc.
        tab.DragLeave += (_, _) => { if (over != tab) return; left = true; tab.Dispatcher.BeginInvoke(() => { if (left && over == tab) Leave(); }); };
        tab.Drop += (_, e) => { e.Handled = true; Leave(); if (takes?.Invoke(e.Data) == true) take?.Invoke(e.Data); };
    }
    void Leave() { rest.Stop(); if (over != null) SetHeld(over, false); over = null; bring = null; left = false; }
}

/// <summary>The tabs of open drafts. Each keeps its natural width while all fit. Then the widest give way first, down to a least width,
/// and only then does the strip scroll: with the wheel, or when a tab is brought into view.</summary>
sealed class TabStrip : Panel
{
    /// <summary>Under this a tab has no room left for a title worth reading.</summary>
    public const double Least = 144;
    double[] widths = []; double offset, total; (double, double) shown; UIElement? wanted, kept;
    /// <summary>The tabs are too many for the room they were given, even at their least width.</summary>
    public bool Overflows { get; private set; }

    public TabStrip()
    {
        PreviewMouseWheel += (_, e) => { offset -= e.Delta; e.Handled = true; InvalidateArrange(); };
        // A tab may be asked for before it has been laid out, so the strip moves at its next arrangement.
        AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) => { if (e.TargetObject is UIElement tab && Children.Contains(tab)) { e.Handled = true; wanted = kept = tab; InvalidateArrange(); } }));
    }
    /// <summary>The strip is given the room its tabs asked for, so a title that grows has to reach the row: measured alone,
    /// the strip would squeeze the longer title into the room of the shorter one and never ask for more.</summary>
    protected override void OnChildDesiredSizeChanged(UIElement child) { base.OnChildDesiredSizeChanged(child); (VisualParent as UIElement)?.InvalidateMeasure(); }
    /// <summary>The widest a tab may be so that all fit into the room, never under the least width.</summary>
    static double Cap(double[] natural, double room)
    {
        var rising = natural.Order().ToArray();
        for (int i = 0; i < rising.Length; i++)
        {
            double share = room / (rising.Length - i);
            if (rising[i] > share) return Math.Max(Least, share);
            room -= rising[i];
        }
        return double.PositiveInfinity;
    }
    protected override Size MeasureOverride(Size available)
    {
        int n = InternalChildren.Count; double height = 0; if (widths.Length != n) widths = new double[n];
        for (int i = 0; i < n; i++) { var tab = InternalChildren[i]; tab.Measure(new(double.PositiveInfinity, available.Height)); widths[i] = tab.DesiredSize.Width; height = Math.Max(height, tab.DesiredSize.Height); }
        if (widths.Sum() > available.Width)
        {
            double cap = Cap(widths, available.Width);
            for (int i = 0; i < n; i++) if (widths[i] > cap) { InternalChildren[i].Measure(new(cap, available.Height)); widths[i] = InternalChildren[i].DesiredSize.Width; }
        }
        total = widths.Sum(); Overflows = total > available.Width + .5;
        return new(Math.Min(total, available.Width), height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        // The tab that was last asked for stays in view when the window changes its width, or a title its length.
        wanted ??= (final.Width, total) != shown ? kept : null; shown = (final.Width, total);
        if (wanted != null && InternalChildren.IndexOf(wanted) is >= 0 and var i)
        {
            double left = widths.Take(i).Sum();
            offset = Math.Min(left, Math.Max(offset, left + widths[i] - final.Width));
        }
        wanted = null; offset = Math.Clamp(offset, 0, Math.Max(0, total - final.Width));
        double x = -offset;
        for (int k = 0; k < InternalChildren.Count; k++) { InternalChildren[k].Arrange(new(x, 0, widths[k], final.Height)); x += widths[k]; }
        Fade(offset > .5, total - offset > final.Width + .5, final.Width);
        // Tabs out of sight end at the strip's ends. The curve at the foot of the first or last one may reach past them.
        Clip = new RectangleGeometry(new(-TabShape.Reach, 0, final.Width + 2 * TabShape.Reach, final.Height));
        return final;
    }
    (bool, bool, double) faded;
    /// <summary>Tabs that go on out of sight fade out at that end, so the strip never looks complete when it isn't.</summary>
    void Fade(bool before, bool after, double width)
    {
        if (faded == (before, after, width)) return;
        faded = (before, after, width);
        if (!before && !after || width <= 0) { OpacityMask = null; return; }
        double edge = Math.Min(Space.X6 / width, .5);
        var mask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, 0), EndPoint = new(width, 0) };
        foreach (var (color, at) in new[] { (before ? Colors.Transparent : Colors.Black, 0d), (Colors.Black, edge), (Colors.Black, 1 - edge), (after ? Colors.Transparent : Colors.Black, 1d) }) mask.GradientStops.Add(new(color, at));
        OpacityMask = mask;
    }
    /// <summary>More tabs lie out of sight before the first one shown, or after the last.</summary>
    internal (bool Before, bool After) Hidden => (faded.Item1, faded.Item2);
}

/// <summary>What a tab shows: an icon, its title, and for a draft the button that closes it. A stack panel never narrows its children,
/// so this one hands the title whatever width is left, and a long title ends in an ellipsis.</summary>
sealed class TabLine : StackPanel
{
    public TabLine(params UIElement[] parts) { Orientation = Orientation.Horizontal; foreach (var p in parts) Children.Add(p); }
    UIElement? Title => Children.Count > 1 ? Children[1] : null;
    protected override Size MeasureOverride(Size available)
    {
        double used = 0, height = 0; var title = Title;
        foreach (UIElement part in Children)
        {
            if (part == title) continue;
            part.Measure(new(double.PositiveInfinity, available.Height)); used += part.DesiredSize.Width; height = Math.Max(height, part.DesiredSize.Height);
        }
        if (title != null) { title.Measure(new(Math.Max(0, available.Width - used), available.Height)); used += title.DesiredSize.Width; height = Math.Max(height, title.DesiredSize.Height); }
        return new(used, height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        foreach (UIElement part in Children) { part.Arrange(new(x, 0, part.DesiredSize.Width, final.Height)); x += part.DesiredSize.Width; }
        return final;
    }
}

/// <summary>The one look of a search field: a magnifier, the text over its hint, and small buttons inside its right end.
/// The frame takes the accent while the text has the keyboard.</summary>
static class SearchBox
{
    /// <summary>A search field has no outline. Its shade says where it is, a stronger one that the pointer is on it, and the strongest that it is being written in.</summary>
    /// <param name="ground">"Search" on a page, "Top" in the title band.</param>
    public static Border Ground(Border frame, TextBox box, string ground = "Search")
    {
        void Shade() => frame.Tint(ground + (box.IsKeyboardFocusWithin ? "On" : frame.IsMouseOver ? "Over" : ""));
        frame.BorderBrush = Brushes.Transparent;
        box.GotKeyboardFocus += (_, _) => Shade(); box.LostKeyboardFocus += (_, _) => Shade(); frame.MouseEnter += (_, _) => Shade(); frame.MouseLeave += (_, _) => Shade();
        Shade(); return frame;
    }
    public static Border Frame(TextBox box, TextBlock hint, params Button[] inside)
    {
        box.Bare(); box.FontSize = Type.Body;
        box.SetResourceReference(Control.ForegroundProperty, "Ink"); box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        // The text of a bare box starts two pixels in. The hint lies exactly on it.
        hint.IsHitTestVisible = false; hint.Margin = new(2, 0, 0, 0);
        var icon = Symbol(Icons.Search, "Sub", 14); icon.Width = Space.X5; icon.TextAlignment = TextAlignment.Center;
        var row = new DockPanel(); row.DockIn(icon);
        foreach (var b in inside.Reverse()) row.DockIn(b, Dock.Right);
        var input = new Grid(); input.Children.Add(hint); input.Children.Add(box); row.DockIn(input);
        var frame = new Border { Child = row, BorderThickness = new(1), Padding = new(Space.X2 - 1, 0, 3, 0), Cursor = Cursors.IBeam };
        frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        box.TextChanged += (_, _) => { hint.Show(box.Text.Length == 0); box.FlowDirection = Direction.IsRightToLeft(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; };
        frame.MouseLeftButtonDown += (_, _) => box.Focus();
        return frame;
    }
    /// <summary>A button inside the field. Smaller than a button that stands alone, because the field around it is the larger target.</summary>
    public static Button Inside(string hint, string glyph, Action action)
    {
        var b = IconButton(hint, glyph, action, "Sub", 12);
        return b;
    }
    /// <summary>Sizes that follow the Compact preference.</summary>
    public static void Fit(Border frame, double height)
    {
        frame.Height = height; var row = (DockPanel)frame.Child;
        foreach (var b in row.Children.OfType<Button>()) b.Width = b.Height = height - Space.X2;
        // With the two pixels inside the box, the text starts where a label beside an icon starts.
        row.Children.OfType<Grid>().First().Margin = new(Metric.IconLabel - 2, 0, 0, 0);
    }
}

/// <summary>A bar that takes the width it is given and never asks for more. Its buttons may be too many for a moment,
/// and a bar that grew with them could never find out how much room there really is.</summary>
sealed class BarRow : Grid
{
    protected override Size MeasureOverride(Size constraint) => new(0, base.MeasureOverride(constraint).Height);
}

static class Panels
{
    /// <summary>Has an element and everything in it measured anew at the next layout, whatever each part believes about itself.</summary>
    public static void Stale(DependencyObject root)
    {
        (root as UIElement)?.InvalidateMeasure();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) Stale(VisualTreeHelper.GetChild(root, i));
    }
    /// <summary>Marks an element and everything between it and <paramref name="top"/> for measuring. A panel that changes something deep inside a child
    /// while it measures would otherwise get the child's old size back, because only the element itself knows that it changed.</summary>
    public static void Dirty(DependencyObject from, UIElement top)
    {
        for (var v = from; v != null; v = VisualTreeHelper.GetParent(v)) { (v as UIElement)?.InvalidateMeasure(); if (v == top) return; }
    }
}
