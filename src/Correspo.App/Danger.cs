namespace Correspo.Shell;

/// <summary>What can't be taken back, such as cancelling a meeting or deleting an event, turns red under the pointer, as the cross that closes a window does. At rest it looks like its neighbours.</summary>
static class Danger
{
    static readonly string[] inks = ["Ink", "Sub", "Accent", "Problem", "ForwardBlue"];
    /// <summary>The shades a menu may lay under the row the pointer is on: the theme's own and Correspo's.</summary>
    static readonly string[] grounds = ["MenuBarItemBackgroundSelected", "MenuBarItemBackgroundPointerOver", "SubtleFillColorSecondaryBrush", "SubtleFillColorTertiaryBrush", "Hover", "HoverVeil", "Pick", "PickVeil"];

    public static Button Red(this Button b)
    {
        bool filled = b.Style == Application.Current.FindResource("Primary");
        b.Resources["HoverVeil"] = Res("CloseRed"); b.Resources["PickVeil"] = Res("CloseRedDown");
        void Dress(bool on)
        {
            Write(b, on); if (!filled) return;
            if (on) { b.Background = Res("CloseRed"); b.Foreground = Brushes.White; } else { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.ForegroundProperty); }
        }
        b.MouseEnter += (_, _) => Dress(true); b.MouseLeave += (_, _) => Dress(false);
        b.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space) Dress(true); }; b.PreviewKeyUp += (_, _) => Dress(b.IsMouseOver); b.LostKeyboardFocus += (_, _) => Dress(b.IsMouseOver);
        return b;
    }
    public static MenuItem Red(this MenuItem item)
    {
        foreach (var key in grounds) item.Resources[key] = Res("CloseRed");
        void Dress() { Write(item, item.IsHighlighted); if (item.IsHighlighted) item.Foreground = Brushes.White; else item.ClearValue(Control.ForegroundProperty); }
        // The pointer and the arrow keys both light a row up. The menu is made anew each time it opens, so nothing outlives it.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(MenuItem.IsHighlightedProperty, typeof(MenuItem)).AddValueChanged(item, Changed); item.Unloaded += (_, _) => System.ComponentModel.DependencyPropertyDescriptor.FromProperty(MenuItem.IsHighlightedProperty, typeof(MenuItem)).RemoveValueChanged(item, Changed);
        return item;
        void Changed(object? sender, EventArgs e) => Dress();
    }
    static void Write(FrameworkElement on, bool red) { foreach (var key in inks) if (red) on.Resources[key] = Brushes.White; else on.Resources.Remove(key); }
}
