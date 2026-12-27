namespace Correspo.Shell;

/// <summary>
/// Names one after another, row under row. Something can stand at the end of the first row, such as the buttons of a draft: only that row leaves room for it,
/// so a line with many people uses the whole width from the second row on.
/// </summary>
sealed class NamePanel : Panel
{
    /// <summary>The room kept at the end of the first row.</summary>
    public double Kept { get; set { if (Math.Abs(field - value) < 0.5) return; field = value; InvalidateMeasure(); } }
    /// <summary>The names scroll under what stands there, so every row leaves the room.</summary>
    public bool Throughout { get; set { if (field == value) return; field = value; InvalidateMeasure(); } }
    readonly List<(int Count, double Height)> rows = [];
    /// <summary>The height of the first row, for what stands beside it.</summary>
    public double First => rows.Count > 0 ? rows[0].Height : 0;

    double Room(double width, int row) => double.IsInfinity(width) ? width : Math.Max(0, width - (row == 0 || Throughout ? Kept : 0));
    protected override Size MeasureOverride(Size given)
    {
        rows.Clear(); double x = 0, tall = 0, widest = 0, total = 0; int count = 0;
        void End() { rows.Add((count, tall)); total += tall; widest = Math.Max(widest, x + (rows.Count == 1 || Throughout ? Kept : 0)); x = tall = 0; count = 0; }
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new(given.Width, double.PositiveInfinity)); double room = Room(given.Width, rows.Count);
            if (count > 0 && x + child.DesiredSize.Width > room + 0.01) { End(); room = Room(given.Width, rows.Count); }
            // A name longer than its row is cut there, not under the buttons.
            if (count == 0 && child.DesiredSize.Width > room) child.Measure(new(room, double.PositiveInfinity));
            x += child.DesiredSize.Width; tall = Math.Max(tall, child.DesiredSize.Height); count++;
        }
        if (count > 0) End();
        return new(double.IsInfinity(given.Width) ? widest : Math.Min(widest, given.Width), total);
    }
    protected override Size ArrangeOverride(Size size)
    {
        int at = 0; double y = 0;
        foreach (var (count, height) in rows)
        {
            double x = 0;
            for (int i = 0; i < count && at < InternalChildren.Count; i++, at++) { var child = InternalChildren[at]; child.Arrange(new(x, y, child.DesiredSize.Width, height)); x += child.DesiredSize.Width; }
            y += height;
        }
        return size;
    }
}
