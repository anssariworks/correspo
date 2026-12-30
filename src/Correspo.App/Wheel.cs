using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Correspo.Shell;

/// <summary>
/// What a turn of the wheel does, the same in every part of the app. Windows' own scrolling moves three lines for every report of the wheel,
/// however small it is. A touchpad reports many small ones, so a page flew by. Here a report moves as far as it says.
/// A move happens once per frame of the screen and always by whole pixels of the screen, so text doesn't tremble on its way.
/// <para>
/// A touchpad reports at a pace of its own, about 125 times a second, and is never heard quite regularly, while the screen shows 120 pictures. Passed on as they come, one picture gets no report and the next one two, and the eye takes that for stutter, however many pictures there are.
/// So each report is spent evenly over the next few pictures. The content follows the finger by about 20 ms and rests when the finger does, with nothing added after it.
/// </para>
/// </summary>
public static class Wheel
{
    /// <summary>How far one notch goes, times the user's own speed.</summary>
    const double Reach = .8, ItemHeight = 34;
    /// <summary>In milliseconds. Five reports of a usual touchpad, so that no single one is seen, not even when a busy program hears two at once. The other is how fast a notch of a mouse wheel dies away.</summary>
    const double Spent = 40, Fades = 62;
    /// <summary>For so long after the last report WPF goes on counting pictures. Told to stop and begin again between two reports, it brought only half of the pictures to the screen, 60 a second where 120 are possible.</summary>
    const double Awaits = 150;
    /// <summary>Where the speed and the smoothness come from. A list can have its own, for the sample in Preferences.</summary>
    public static Func<double> Speed { get; set; } = () => 1;
    public static Func<bool> Smooth { get; set; } = () => true;

    /// <summary>One report on its way. What is left of it at a time says where the view stands.</summary>
    readonly record struct Push(double Way, double Since, bool Notch)
    {
        public double Left(double now)
        {
            double age = Math.Max(0, now - Since); if (!Notch) return Way * Math.Max(0, 1 - age / Spent);
            double left = Way * Math.Exp(-age / Fades); return Math.Abs(left) < .6 ? 0 : left;
        }
    }
    sealed class Glide
    {
        public readonly List<Push> Pushes = []; public double Target, Told, Rest, Heard, Since, Pace = 8; public bool Running;
        public void Rests(double at) { Pushes.Clear(); Target = Told = at; }
        /// <summary>When the touchpad made the report that is heard now. It makes them evenly, but they are heard late while a picture is being made, and then several at once. So each one counts from when it was due after the one before, drawn a little towards when it was heard.</summary>
        public double Hear()
        {
            double now = Now, gap = now - Heard; Heard = now; if (gap > 40) return Since = now;
            // Several heard at once say nothing about the pace, nor does the wait before them.
            if (gap is > 3 and < 20) Pace += (gap - Pace) * .06;
            Since += Pace; Since = Math.Min(Since + (now - Since) * .12, now + 4); if (now - Since > 25) Since = now; return Since;
        }
    }
    /// <summary>Whether something else moved it: a key, the bar, or a row that came into view.</summary>
    static bool Moved(ScrollViewer view, Glide glide) => Math.Abs(view.VerticalOffset - Math.Min(glide.Told, view.ScrollableHeight)) > 1.5;
    static double Now => Stopwatch.GetElapsedTime(0).TotalMilliseconds;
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
        // Where something else has put it counts, and what was still on its way doesn't.
        // The view stands on whole pixels. What was cut off for that still counts, or many small moves would add up wrongly.
        if (Moved(view, glide)) glide.Rests(view.VerticalOffset);
        double to = Math.Clamp(glide.Target + way, 0, view.ScrollableHeight); way = to - glide.Target; glide.Target = to;
        // A wheel with notches reports whole ones and jumps, so its way is drawn out, if that is wanted. Without it a notch arrives at once.
        bool notch = delta % 120 == 0; double since = glide.Hear(); if (way != 0 && (smooth || !notch)) glide.Pushes.Add(new(way, notch ? glide.Heard : since, notch));
        if (!glide.Running) { glide.Running = true; new Run(view, glide).Start(); }
        return true;
    }
    /// <summary>How many steps were made so far, for checks.</summary>
    internal static int Steps;
    /// <summary>Where the view will stand once it rests.</summary>
    internal static double Ends(ScrollViewer view) => glides.TryGetValue(view, out var g) && g.Pushes.Count > 0 ? g.Target : view.VerticalOffset;

    /// <summary>From WPF's time of a picture to the time of the reports. It is always the same, but only the moment of being called is known, which comes sooner or later by up to 2 ms.</summary>
    static double apart = double.NaN;

    sealed class Run(ScrollViewer view, Glide glide)
    {
        TimeSpan picture = TimeSpan.MinValue;
        public void Start() => CompositionTarget.Rendering += Frame;
        void Stop() { CompositionTarget.Rendering -= Frame; glide.Running = false; }
        void Frame(object? sender, EventArgs e)
        {
            // WPF announces one picture several times when a step has changed the layout. One step for each is enough, and more would keep it from being ready in time.
            var due = ((RenderingEventArgs)e).RenderingTime; if (due == picture) return; picture = due;
            double now = Now, between = now - due.TotalMilliseconds; apart = double.IsNaN(apart) || Math.Abs(between - apart) > 200 ? between : apart + (between - apart) * .05;
            if (!view.IsVisible || Moved(view, glide)) { glide.Rests(view.VerticalOffset); Stop(); return; }
            // The time of the picture and not of this call, or the steps would be as uneven as the calls are.
            double at = due.TotalMilliseconds + apart, left = 0; glide.Pushes.RemoveAll(p => p.Left(at) == 0); foreach (var p in glide.Pushes) left += p.Left(at);
            glide.Target = Math.Clamp(glide.Target, 0, view.ScrollableHeight);
            double pixel = VisualTreeHelper.GetDpi(view).DpiScaleY, to = Math.Clamp(Math.Round((glide.Target - left) * pixel) / pixel, 0, view.ScrollableHeight);
            if (glide.Pushes.Count > 0 || to != glide.Told) { Steps++; Drawing.Moving(); }
            if (to != glide.Told) { glide.Told = to; view.ScrollToVerticalOffset(to); }
            else if (glide.Pushes.Count == 0 && now - glide.Heard > Awaits) Stop();
        }
    }
}
