using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Correspo.Shell;
using CalendarMode = Correspo.Shell.CalendarMode;
using Drawing = Correspo.Shell.Drawing;

namespace Correspo.Verify;

/// <summary>
/// How evenly things move under two fingers on a touchpad. A touchpad reports at a pace of its own, about 125 times a second, and is never heard quite regularly, while the screen shows 120 pictures.
/// Here a finger of steady speed is played to the real window at such a pace, and each picture is asked how far it moved. The eye takes unequal steps for stutter, however many pictures there are.
/// </summary>
sealed class EvenChecks : IChecks
{
    public string Area => "Scrolling evenly";
    public int Minimum => 13;
    public int Order => 27;
    public bool Alone => true;

    [DllImport("user32.dll")] static extern bool PostMessage(nint window, int message, nint w, nint l);
    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
    [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
    static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <param name="Due">When it is meant to be on the screen, as WPF says.</param>
    internal sealed record Picture(double Called, double Due, double Offset, double Work);
    /// <param name="Calls">How often WPF announced a picture. More than once for each means that it lost count of the screen.</param>
    /// <param name="Rests">Milliseconds from the last report to the last movement.</param>
    internal sealed record Run(List<Picture> Seen, int Calls, double Rests);

    /// <summary>Sends each report when a touchpad would.</summary>
    /// <param name="jitter">By how many milliseconds a report can come too early or too late.</param>
    /// <param name="units">What the finger does in a second. A notch of a mouse wheel is 120.</param>
    static void Reports(double rate, double jitter, double seconds, double units, Action<int> tell)
    {
        timeBeginPeriod(1); var random = new Random(7); double sent = 0, next = 0; var run = Stopwatch.StartNew();
        while (next < seconds)
        {
            double at = next + (random.NextDouble() - .5) * 2 * jitter / 1000; while (run.Elapsed.TotalSeconds < at) if (at - run.Elapsed.TotalSeconds > .003) Thread.Sleep(1); else Thread.SpinWait(200);
            // The finger was where it was when the pad looked, which it does evenly. What varies is when the program hears of it.
            int delta = (int)Math.Round(next * units - sent); sent += delta; if (delta != 0) tell(-delta); next += 1 / rate;
        }
        timeEndPeriod(1);
    }
    /// <summary>Plays reports to the window through its own queue of messages, as Windows does, and notes every picture. The mouse of the person at this PC is not touched.</summary>
    internal static async Task<Run> PlayAsync(UIElement over, ScrollViewer view, double rate, double jitter, double seconds, double units, Action<int>? turn = null)
    {
        var source = (HwndSource)PresentationSource.FromVisual(over)!; const int Told = 0x8000 + 77; var clock = Stopwatch.StartNew(); double heard = 0, last = 0; int calls = 0; var seen = new List<Picture>(4096); TimeSpan due = TimeSpan.MinValue;
        nint Hook(nint h, int m, nint w, nint l, ref bool handled)
        {
            if (m != Told) return 0; handled = true; heard = clock.Elapsed.TotalMilliseconds; if (turn != null) { turn((int)w); return 0; }
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, (int)w) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = over }; over.RaiseEvent(args);
            if (!args.Handled) over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, (int)w) { RoutedEvent = UIElement.MouseWheelEvent, Source = over });
            return 0;
        }
        // The work of a picture ends when the thread gets to the next thing it has to do after drawing.
        void Frame(object? s, EventArgs e)
        {
            calls++; var now = ((RenderingEventArgs)e).RenderingTime; if (now == due) return; due = now; double called = clock.Elapsed.TotalMilliseconds;
            view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (seen.Count > 0 && seen[^1].Offset != view.VerticalOffset) last = called; seen.Add(new(called, now.TotalMilliseconds, view.VerticalOffset, clock.Elapsed.TotalMilliseconds - called)); });
        }
        source.AddHook(Hook); CompositionTarget.Rendering += Frame; nint handle = source.Handle;
        try { await Task.Run(() => Reports(rate, jitter, seconds, units, delta => PostMessage(handle, Told, delta, 0))); await Task.Delay(300); }
        finally { CompositionTarget.Rendering -= Frame; source.RemoveHook(Hook); }
        return new(seen, calls, last - heard);
    }
    /// <summary>The same to a window of the browser, as Windows itself would tell it.</summary>
    internal static async Task PostAsync(nint window, FrameworkElement over, double rate, double jitter, double seconds, double units)
    {
        var at = over.PointToScreen(new(over.ActualWidth / 2, over.ActualHeight / 2)); nint where = (nint)(((int)at.Y & 0xFFFF) << 16 | (int)at.X & 0xFFFF);
        await Task.Run(() => Reports(rate, jitter, seconds, units, delta => PostMessage(window, 0x020A, (nint)(delta << 16), where)));
    }

    /// <param name="Uneven">How much a step differs from the usual one, as a share of it.</param>
    /// <param name="Still">The share of pictures in which nothing moved although the finger did.</param>
    internal sealed record Evenness(double Uneven, double Still, double Step, double Rate, double Work, double WorkMost)
    {
        public static Evenness None { get; } = new(9, 1, 0, 0, 0, 0);
        public override string ToString() => $"steps of {F(Step)} px uneven by {F(Uneven * 100)} %, {F(Still * 100)} % standing, {F(Rate)} pictures a second, work for one {F(Work)} ms, 95 % under {F(WorkMost)} ms";
    }
    /// <summary>
    /// From the middle of the movement, where the finger is steady. A step is held against the time since the picture before, because a busy PC leaves pictures out,
    /// and the one after a gap has to go twice as far to stay under the finger.
    /// </summary>
    internal static Evenness Judge(List<Picture> seen, double pixel)
    {
        if (seen.Count < 60) return Evenness.None; double begin = seen[0].Offset, end = seen[^1].Offset; var moving = seen.SkipWhile(p => p.Offset <= begin).TakeWhile(p => p.Offset < end - .01).ToList(); moving = moving.Skip(moving.Count / 6).SkipLast(moving.Count / 10).ToList(); if (moving.Count < 40) return Evenness.None;
        var steps = moving.Zip(moving.Skip(1), (a, b) => (b.Offset - a.Offset) * pixel).ToList(); double mean = steps.Average(), pace = steps.Sum() / (moving[^1].Due - moving[0].Due), off = Math.Sqrt(steps.Zip(moving.Zip(moving.Skip(1), (a, b) => b.Due - a.Due), (s, t) => s - pace * t).Average(s => s * s)); var work = moving.Select(p => p.Work).Order().ToList();
        return new(off / mean, steps.Count(s => s < .01) / (double)steps.Count, mean, (moving.Count - 1) * 1000 / (moving[^1].Called - moving[0].Called), work[work.Count / 2], work[(int)(work.Count * .95)]);
    }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "even", prefs: p => { p.Theme = "Light"; p.Animations = p.SmoothScrolling = true; }, bulk: 1500, width: 1600, height: 1000); var main = w.Main; await w.IndexedAsync(); double pixel = VisualTreeHelper.GetDpi(main).DpiScaleY;
        // Whoever else works on this PC takes the processor away now and then, and then no program is even. So the best of a few rounds counts: what stutters by itself does so in every one of them.
        async Task<(Evenness Best, Run Run)> BestAsync(string where, UIElement over, ScrollViewer view, bool smooth, double units, double enough, double rate = 125)
        {
            var best = Evenness.None; Run? run = null;
            for (int round = 0; round < 5 && best.Uneven > enough; round++)
            {
                view.ScrollToVerticalOffset(0); Wheel.Smooth = () => smooth; Wheel.Speed = () => 1; await World.SettleAsync(250);
                var now = await PlayAsync(over, view, rate, 1.5, 1.6, units); var even = Judge(now.Seen, pixel); if (even.Uneven < best.Uneven) (best, run) = (even, now);
            }
            suite.Metric($"{where}, smooth scrolling {(smooth ? "on" : "off")}, {rate:0} reports a second", $"{best}, {run?.Calls} announcements for {run?.Seen.Count} pictures, at rest {F(run?.Rests ?? 0)} ms after the last report"); return (best, run!);
        }
        var list = main.List; list.Smooth = () => Wheel.Smooth(); list.Speed = () => 1; var view = list.Scroll!;
        foreach (bool smooth in new[] { true, false })
        {
            string with = smooth ? "with smooth scrolling" : "without smooth scrolling"; var (even, run) = await BestAsync("the message list", list, view, smooth, 900, .12);
            suite.Check(even.Uneven < .12 && even.Still < .02, $"under a finger the message list goes equally far in every picture, {with}", even.ToString());
            suite.Check(run.Calls < run.Seen.Count * 1.4, $"and WPF doesn't lose count of the screen between two reports, {with}", $"{run.Calls} announcements for {run.Seen.Count} pictures");
            suite.Check(run.Rests < 80, $"and nothing goes on after the finger, {with}", $"{F(run.Rests)} ms");
            // Touchpads differ, and so do screens.
            (even, _) = await BestAsync("the message list", list, view, smooth, 900, .15, rate: 95); suite.Check(even.Uneven < .15, $"and so it is with a slower touchpad, {with}", even.ToString());
        }
        double far = 1.6 * 900 * .8; view.ScrollToVerticalOffset(0); await World.SettleAsync(250); await PlayAsync(list, view, 125, 1.5, 1.6, 900); suite.Check(Math.Abs(view.VerticalOffset - far) < 9, "and all reports together go as far as they say", $"{F(view.VerticalOffset)} of {F(far)}");
        var (folders, _) = await BestAsync("the list of subjects", main.SubjectList, main.SubjectList.Scroll!, false, 700, .15); suite.Check(folders.Uneven < .15, "the list of subjects is as even", folders.ToString());
        Preferences.Open(main, "Appearance"); var pages = Preferences.Current(w.Desk)!; await World.SettleAsync(500); var form = World.All<PreferenceForm>(pages).First(f => f.IsVisible).Scroll; var (page, _) = await BestAsync("Preferences", form, form, false, 500, .2); suite.Check(page.Uneven < .2, "and so is a page of Preferences", page.ToString()); pages.Close(); await World.SettleAsync(200);
        main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List); await World.UntilAsync(() => World.All<CalendarView>(main).Any(), "the calendar"); var calendar = World.All<CalendarView>(main).First(); calendar.SetMode(CalendarMode.Week); await CalendarKit.LoadedAsync(calendar); await World.SettleAsync(400);
        // Slower, because a week is short. The steps are three pixels then, and one more or less is a third of a step.
        var (week, _) = await BestAsync("the week", calendar.Hours.Scroll, calendar.Hours.Scroll, false, 330, .22); suite.Check(week.Uneven < .22, "and the week of the calendar", week.ToString());
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
