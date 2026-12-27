using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Correspo.Shell;

/// <summary>
/// What a turn of the wheel does, the same in every part of the app. Windows' own scrolling moves three lines for every report of the wheel,
/// however small it is. A touchpad reports many small ones, so a page flew by. Here a report moves as far as it says.
/// A move happens once per frame of the screen and always by whole pixels of the screen, so text doesn't tremble on its way.
/// </summary>
public static class Wheel
{
    /// <summary>How far one notch goes, times the user's own speed.</summary>
    const double Reach = .8, ItemHeight = 34;
    /// <summary>Where the speed and the smoothness come from. A list can have its own, for the sample in Preferences.</summary>
    public static Func<double> Speed { get; set; } = () => 1;
    public static Func<bool> Smooth { get; set; } = () => true;

    sealed class Glide { public double At, Target, Told, Tau, Rest; public long Last; public bool Running; }
    static readonly ConditionalWeakTable<ScrollViewer, Glide> glides = [];

    internal static void Hook() => EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler((s, e) =>
    {
        if (e.Handled) return; e.Handled = true;
        // Without anything to scroll, the turn is for what lies around this part. Left alone, Windows would let it end here.
        // The way up is walked, never told as a new event: a text box hands each turn it hears of down to its own scrolling part, so the two went on without end and Correspo was gone.
        for (DependencyObject? at = (ScrollViewer)s; at != null; at = VisualTreeHelper.GetParent(at)) if (at is ScrollViewer view && Turn(view, e.Delta, Speed(), Smooth())) return;
    }));

    /// <summary>Whether this part took the turn.</summary>
    public static bool Turn(ScrollViewer view, int delta, double speed, bool smooth)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || view.ScrollableHeight < .5 || view.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return false;
        var glide = glides.GetOrCreateValue(view); double way = -delta * Reach * speed;
        // A few short lists move by whole rows.
        if (view.CanContentScroll && view.TemplatedParent is ItemsControl rows && VirtualizingPanel.GetScrollUnit(rows) == ScrollUnit.Item)
        {
            if (Math.Sign(glide.Rest) != Math.Sign(way)) glide.Rest = 0;
            glide.Rest += way; double whole = Math.Truncate(glide.Rest / ItemHeight); glide.Rest -= whole * ItemHeight;
            if (whole != 0) view.ScrollToVerticalOffset(view.VerticalOffset + whole); return true;
        }
        // Between two reports the view rests on a whole pixel. What was cut off for that still counts, or many small moves would add up wrongly.
        if (!glide.Running) { if (Math.Abs(view.VerticalOffset - glide.Told) > 1) glide.Target = glide.Told = view.VerticalOffset; glide.At = glide.Target; glide.Last = 0; }
        glide.Target = Math.Clamp(glide.Target + way, 0, view.ScrollableHeight);
        // A wheel with notches jumps, so its way is drawn out. A touchpad is already even and must stay under the finger.
        glide.Tau = !smooth ? 0 : Math.Abs(delta) >= 100 ? 62 : 24;
        if (!glide.Running) { glide.Running = true; new Run(view, glide).Start(); }
        return true;
    }
    /// <summary>How many steps were made so far, for checks.</summary>
    internal static int Steps;
    /// <summary>Where the view will stand once it rests.</summary>
    internal static double Ends(ScrollViewer view) => glides.TryGetValue(view, out var g) && g.Running ? g.Target : view.VerticalOffset;

    sealed class Run(ScrollViewer view, Glide glide)
    {
        TimeSpan picture = TimeSpan.MinValue;
        public void Start() => CompositionTarget.Rendering += Frame;
        void Stop() { CompositionTarget.Rendering -= Frame; glide.Running = false; }
        void Frame(object? sender, EventArgs e)
        {
            // WPF announces one picture several times when a step has changed the layout. One step for each is enough, and more would keep it from being ready in time.
            if (e is RenderingEventArgs { RenderingTime: var due }) { if (due == picture) return; picture = due; }
            Steps++; Drawing.Moving();
            // Something else moved it: a key, the bar, or a row that came into view. That leads now.
            if (!view.IsVisible || Math.Abs(view.VerticalOffset - Math.Min(glide.Told, view.ScrollableHeight)) > 1.5) { Stop(); return; }
            long now = Stopwatch.GetTimestamp(); double passed = glide.Last == 0 ? 8 : Math.Min(50, Stopwatch.GetElapsedTime(glide.Last, now).TotalMilliseconds); glide.Last = now;
            glide.Target = Math.Clamp(glide.Target, 0, view.ScrollableHeight);
            glide.At = glide.Tau == 0 ? glide.Target : glide.At + (glide.Target - glide.At) * (1 - Math.Exp(-passed / glide.Tau));
            bool there = Math.Abs(glide.Target - glide.At) < .6; if (there) glide.At = glide.Target;
            double pixel = VisualTreeHelper.GetDpi(view).DpiScaleY, to = Math.Round(glide.At * pixel) / pixel;
            if (to != glide.Told) { glide.Told = Math.Min(to, view.ScrollableHeight); view.ScrollToVerticalOffset(glide.Told); }
            if (there) Stop();
        }
    }
}
