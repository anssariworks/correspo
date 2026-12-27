using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Correspo.Shell;

/// <summary>
/// Tells the parts of a window apart without a line around them, the way Foldera tells its columns apart: a part at rest lies a touch off the page colour,
/// the one under the pointer a little further, and the one in use has the page colour itself.
/// </summary>
sealed class Shades
{
    readonly Window window; readonly List<Border> parts = [];
    /// <summary>A browser inside the window takes the pointer without a word, so while the pointer is over one its place is looked up.</summary>
    readonly DispatcherTimer watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(110) };
    Border? used, under;
    /// <summary>A part took another shade. What draws its own ground, such as a page in the browser, follows.</summary>
    public event Action<Border, string>? Changed;
    public Border? Used => used;

    public Shades(Window window)
    {
        this.window = window;
        window.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => Use(Of(e.OriginalSource as DependencyObject))), true);
        window.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => Use(Of(e.NewFocus as DependencyObject))), true);
        window.AddHandler(UIElement.GotFocusEvent, new RoutedEventHandler((_, e) => Use(Of(e.OriginalSource as DependencyObject))), true);
#if CHECKS
        // The pointer on the PC a check runs on belongs to whoever works there.
        if (App.Embedded) return;
#endif
        window.PreviewMouseMove += (_, _) => { watch.Stop(); Point(Pointed()); };
        window.MouseLeave += (_, _) => { Point(Pointed()); if (under != null) watch.Start(); };
        watch.Tick += (_, _) => { Point(Pointed()); if (under == null) watch.Stop(); };
        window.Closed += (_, _) => watch.Stop();
    }
    public void Add(Border part) { if (parts.Contains(part)) return; parts.Add(part); part.Tint(Shade(part)); }
    public string Shade(Border part) => part == used ? "Paper" : part == under ? "ColumnHover" : "Parent";
    /// <summary>Marks the part in use. Something outside all of them, such as the search for all mail, leaves the last one as it is.</summary>
    public void Use(Border? part) { if (part == null || part == used || !parts.Contains(part)) return; var before = used; used = part; Paint(before); Paint(part); }
    internal void Point(Border? part) { if (part == under) return; var before = under; under = part; Paint(before); Paint(part); }
    void Paint(Border? part) { if (part == null) return; string shade = Shade(part); part.Tint(shade); Changed?.Invoke(part, shade); }
    Border? Of(DependencyObject? at)
    {
        for (; at != null; at = at is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at)) if (at is Border b && parts.Contains(b)) return b;
        return null;
    }
    Border? Pointed()
    {
        if (!GetCursorPos(out var at) || GetAncestor(WindowFromPoint(at), 2) != new WindowInteropHelper(window).Handle) return null;
        return parts.FirstOrDefault(p => p.IsVisible && PresentationSource.FromVisual(p) != null && new Rect(p.RenderSize).Contains(p.PointFromScreen(new(at.X, at.Y))));
    }
    [StructLayout(LayoutKind.Sequential)] struct Place { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Place at);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Place at);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint which);
}

/// <summary>
/// The ring that shows where the keyboard is. It is there only for somebody who moves with the keyboard: a click says well enough what was clicked, and an outline that stays behind it is noise.
/// </summary>
public static class Ring
{
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached("Shown", typeof(bool), typeof(Ring), new(false));
    public static bool GetShown(DependencyObject o) => (bool)o.GetValue(ShownProperty);
    public static void SetShown(DependencyObject o, bool shown) => o.SetValue(ShownProperty, shown);
    /// <summary>The last thing used was the keyboard. A browser keeps its keys to itself, so whoever hears of one from there sets this.</summary>
    internal static bool Keys { get; set; }
    static bool watching;
    /// <summary>What a field held when it was left.</summary>
    static readonly DependencyProperty HeldProperty = DependencyProperty.RegisterAttached("Held", typeof(string), typeof(Ring), new(null));
    internal static void Watch()
    {
        if (watching) return; watching = true;
        // Ctrl+Z takes back what was written in a field, and never what Correspo had put there itself.
        EventManager.RegisterClassHandler(typeof(TextBox), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((o, _) => { if (o is TextBox { IsUndoEnabled: true, IsReadOnly: false } box && (string?)box.GetValue(HeldProperty) != box.Text) box.Settled(); }), true);
        EventManager.RegisterClassHandler(typeof(TextBox), Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((o, _) => { if (o is TextBox box) box.SetValue(HeldProperty, box.Text); }), true);
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            if (e.StagingItem.Input is KeyEventArgs { Key: not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.System or Key.LWin or Key.RWin) } key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent) Keys = true;
            else if (e.StagingItem.Input is MouseButtonEventArgs press && press.RoutedEvent == Mouse.PreviewMouseDownEvent) { Keys = false; (Keyboard.FocusedElement as DependencyObject)?.ClearValue(ShownProperty); }
        };
        foreach (var kind in new[] { typeof(System.Windows.Controls.Primitives.ButtonBase), typeof(ListBoxItem) })
        {
            EventManager.RegisterClassHandler(kind, Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((o, e) => { if (Keys && ReferenceEquals(o, e.NewFocus)) SetShown((DependencyObject)o, true); }), true);
            EventManager.RegisterClassHandler(kind, Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((o, e) => { if (ReferenceEquals(o, e.OldFocus)) ((DependencyObject)o).ClearValue(ShownProperty); }), true);
        }
    }
}
