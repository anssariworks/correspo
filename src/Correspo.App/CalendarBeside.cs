namespace Correspo.Shell;

/// <summary>
/// The calendar of one colleague as a page of its own, beside the user's. It has the same days at the same width and the same hours at the same height, and both scroll together, so a free hour for two shows as one straight gap.
/// Whose it is stands at the top. Nothing in it can be changed. An empty time in it starts a meeting with that person.
/// </summary>
sealed class CalendarBeside : Border
{
    public Colleague Person { get; }
    internal CalendarGrid Hours { get; }
    internal CalendarMonth Weeks { get; }
    readonly DockPanel page = new(), head = new(); readonly Border gap = new(), body = new();
    internal string NameText { get; }

    public CalendarBeside(CalendarBook book, Colleague person, CalendarGrid lead, Action hide, Action<CalendarPane> wire)
    {
        Person = person; NameText = person.Name; Hours = new CalendarGrid(book, lead); Weeks = new CalendarMonth(book); this.Named($"Calendar of {person.Name}").Id("Calendar.Beside." + person.Address);
        var name = LabelText("", "Ink", Type.Title, true); name.Bidi(person.Name); name.TextTrimming = TextTrimming.CharacterEllipsis; name.VerticalAlignment = VerticalAlignment.Center; name.ToolTip = person.Address;
        var close = IconButton($"Hide the calendar of {person.Name}", Icons.Close, hide, "Sub", Type.Body).Id("Calendar.Beside.Hide"); close.VerticalAlignment = VerticalAlignment.Center;
        head.DockIn(close, Dock.Right); head.DockIn(name); page.DockIn(head, Dock.Top); page.DockIn(gap, Dock.Top); page.DockIn(body); Child = page;
        foreach (var pane in new CalendarPane[] { Hours, Weeks }) { pane.Named($"Events of {person.Name}"); wire(pane); }
        page.SizeChanged += (_, _) => Round();
    }
    internal CalendarPane Pane => body.Child as CalendarPane ?? Hours;
    public void Show(bool month, DateTime of, DateTime first, int days, IReadOnlyList<CalendarItem> items)
    {
        CalendarPane pane = month ? Weeks : Hours; Weeks.Month = of; if (body.Child != pane) body.Child = pane; pane.Show(first, days, items);
    }
    /// <param name="above">What stands between the header and the days on the user's own page, so the days begin at the same height here.</param>
    public void Level(double above) => gap.Height = Math.Max(0, above);
    bool rounded;
    void Round() { double r = rounded ? Metric.PanelRadius - 1 : 0; page.Clip = new RectangleGeometry(new(0, 0, page.ActualWidth, page.ActualHeight), r, r); }
    public void Dress(bool round, double edge, double top)
    {
        rounded = round; this.Tint("Paper"); CornerRadius = new(round ? Metric.PanelRadius : 0); BorderThickness = new(round ? edge : 0); SetResourceReference(BorderBrushProperty, "Line"); head.Height = top; head.Margin = new(Space.X3, 0, Space.X3, 0); Round();
    }
}
