namespace Correspo.Shell;

/// <summary>
/// Text that looks like any other text and can still be marked with the mouse and copied. It lies inside something that can be pressed:
/// a click goes on to that, and a drag marks.
/// </summary>
sealed class ReadText : TextBox
{
    Point down; bool marked;
    /// <summary>The text was clicked, not dragged over.</summary>
    public event Action? Clicked;
    /// <summary>What the menu offers to copy in one go, and what it is called there.</summary>
    public Func<(string Label, string Text)?>? Whole { get; set; }

    public ReadText(string color, double size)
    {
        IsReadOnly = true; IsReadOnlyCaretVisible = false; IsTabStop = false; IsUndoEnabled = false; BorderThickness = new(0); Padding = new(0); MinHeight = 0; MinWidth = 0; Background = Brushes.Transparent; FocusVisualStyle = null;
        Template = (ControlTemplate)Application.Current.FindResource("BareInput"); FontSize = size; SetResourceReference(ForegroundProperty, color); VerticalContentAlignment = VerticalAlignment.Top; AllowDrop = false;
        // A text box keeps two pixels free for its caret. Pulled back, the text begins and ends where a label would.
        Margin = Seat(new());
        ContextMenu = new ContextMenu(); ContextMenuOpening += (_, e) => { e.Handled = true; Menu(); };
        Loaded += (_, _) => SetResourceReference(SelectionBrushProperty, "AccentMark");
    }
    static Thickness Seat(Thickness m) => new(m.Left - 2, m.Top, m.Right - 2, m.Bottom);
    public void Place(double above) => Margin = Seat(new(0, above, 0, 0));

    internal ContextMenu Menu() => Pop(this, Items(), System.Windows.Controls.Primitives.PlacementMode.MousePoint);
    internal IEnumerable<Control> Items()
    {
        yield return Option("Copy", Copy, enabled: SelectionLength > 0, shortcut: "Ctrl+C");
        if (Whole?.Invoke() is { } all) yield return Option(all.Label, () => { try { Clipboard.SetText(all.Text); } catch (System.Runtime.InteropServices.ExternalException) { } });
        yield return Option("Select all", () => { Focus(); SelectAll(); }, shortcut: "Ctrl+A");
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e) { down = e.GetPosition(this); marked = SelectionLength > 0 || e.ClickCount > 1; base.OnPreviewMouseLeftButtonDown(e); }
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e); var moved = e.GetPosition(this) - down;
        // The first click after something was marked only takes the mark away.
        if (!marked && SelectionLength == 0 && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) Dispatcher.BeginInvoke(() => Clicked?.Invoke());
    }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); if (e.NewFocus is not (MenuItem or System.Windows.Controls.ContextMenu)) Select(0, 0); }
}
