using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>One turn of the wheel goes equally far everywhere, however many reports it comes in, and nothing trembles on the way.</summary>
sealed class ScrollChecks : IChecks
{
    public string Area => "Scrolling";
    public int Minimum => 14;
    public int Order => 26;

    static void Turn(UIElement at, int delta) => at.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
    static void Over(UIElement at, int delta) => at.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
    /// <summary>Where the view stood in every frame until it rests.</summary>
    static async Task<List<double>> WatchAsync(ScrollViewer view, Action start, Action<int>? each = null, int frames = 0)
    {
        var seen = new List<double>(); int n = 0; void Frame(object? s, EventArgs e) { each?.Invoke(n++); seen.Add(view.VerticalOffset); }
        CompositionTarget.Rendering += Frame;
        try { start(); var time = Stopwatch.StartNew(); do await World.SettleAsync(40); while (time.ElapsedMilliseconds < 2500 && (n < frames || Math.Abs(Wheel.Ends(view) - view.VerticalOffset) > .5)); await World.SettleAsync(60); }
        finally { CompositionTarget.Rendering -= Frame; }
        return seen;
    }
    static bool Forward(List<double> seen) => seen.Zip(seen.Skip(1)).All(p => p.Second >= p.First - .01);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "scrolling", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        double pixel = VisualTreeHelper.GetDpi(main).DpiScaleY; bool Whole(double y) => Math.Abs(y * pixel - Math.Round(y * pixel)) < .02;

        // Windows may have its animations off here. The glide itself is what is looked at.
        Wheel.Smooth = () => w.Desk.Pref.SmoothScrolling;

        // ---- The message list ----
        var list = main.List; var view = list.Scroll!; view.ScrollToTop(); await World.SettleAsync(100);
        var seen = await WatchAsync(view, () => Over(list, -120));
        suite.Check(Math.Abs(view.VerticalOffset - 96) < 1 && Forward(seen) && seen.Distinct().Count() > 4, "one notch over the message list glides 96 px, always forward", string.Join(" ", seen.Distinct().Select(y => y.ToString("0.#"))));
        suite.Check(seen.All(Whole), "and stands on a whole pixel of the screen in every frame");
        view.ScrollToTop(); await World.SettleAsync(80);
        // A finger on a touchpad: a report in every frame. The rows must go exactly as far as the list says, each frame.
        var row = World.All<MessageRowView>(list).Skip(6).First(); var item = row.DataContext; var off = new List<double>();
        double Place() => row.IsLoaded && ReferenceEquals(row.DataContext, item) ? row.TranslatePoint(new(), list).Y : double.NaN; double rest = Place();
        seen = await WatchAsync(view, () => { }, n => { if (n < 40) Over(list, -9); if (n is > 2 and < 45 && Place() is var y && !double.IsNaN(y)) off.Add(y + view.VerticalOffset - rest); }, 60);
        suite.Check(Math.Abs(view.VerticalOffset - 288) < 1.5 && Forward(seen), "forty small reports go as far as they say together, without a step back", $"{view.VerticalOffset:0.#}");
        suite.Check(off.Count > 10 && off.All(d => Math.Abs(d) < 1.01), "and a row keeps its place among the others in every frame", string.Join(" ", off.Select(d => d.ToString("0.##"))));
        var steps = seen.Zip(seen.Skip(1), (a, b) => b - a).Skip(8).Take(24).ToList();
        suite.Check(steps.Count > 0 && steps.Max() <= 24, "no frame leaps", string.Join(" ", steps.Select(s => s.ToString("0.#"))));
        view.ScrollToTop(); await World.SettleAsync(80); Over(list, -1200); await World.SettleAsync(50); list.ScrollTo(0); await World.SettleAsync(500);
        suite.Check(view.VerticalOffset < 1, "whatever else moves the list ends the glide", $"{view.VerticalOffset}");

        // ---- Other parts of the app, which Windows scrolled three lines for each report ----
        Preferences.Open(main, "Appearance"); var p = Preferences.Current(w.Desk)!; await World.SettleAsync(500); var form = World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll;
        form.ScrollToTop(); await World.SettleAsync(60); await WatchAsync(form, () => { for (int i = 0; i < 10; i++) Turn(form, -12); }); suite.Check(Math.Abs(form.VerticalOffset - 96) < 1.5, "ten tenths of a notch in Preferences go as far as one notch in the list", $"{form.VerticalOffset:0.#}");
        form.ScrollToTop(); await World.SettleAsync(60); await WatchAsync(form, () => Turn(form, -120)); suite.Check(Math.Abs(form.VerticalOffset - 96) < 1.5, "and so does one whole notch there", $"{form.VerticalOffset:0.#}");
        var smooth = World.ById<System.Windows.Controls.Primitives.ToggleButton>(p, "Appearance.SmoothScroll"); suite.Check(smooth.IsChecked == true, "Smooth scrolling stands under Movement and is on");
        p.Close(); await World.SettleAsync(200); Wheel.Smooth = () => w.Desk.Pref.SmoothScrolling;

        World.Click(World.ById<System.Windows.Controls.Primitives.ButtonBase>(main, "Tab.Calendar")); await World.SettleAsync(700); var grid = World.All<CalendarGrid>(main).First(g => g.IsVisible).Scroll;
        grid.ScrollToTop(); await World.SettleAsync(80); await WatchAsync(grid, () => { for (int i = 0; i < 10; i++) Turn(grid, -12); }); suite.Check(Math.Abs(grid.VerticalOffset - 96) < 1.5, "the calendar goes as far", $"{grid.VerticalOffset:0.#}");
        World.Click(World.ById<System.Windows.Controls.Primitives.ButtonBase>(main, "Tab.Mail")); await World.SettleAsync(300);

        // ---- Off, and nested parts ----
        w.Desk.Pref.SmoothScrolling = false; view.ScrollToTop(); await World.SettleAsync(80); seen = await WatchAsync(view, () => Over(list, -120));
        suite.Check(Math.Abs(view.VerticalOffset - 96) < 1 && seen.Distinct().Count() <= 2, "switched off, a notch arrives at once", string.Join(" ", seen.Distinct()));
        w.Desk.Pref.ScrollSpeed = 2; view.ScrollToTop(); await World.SettleAsync(80); Over(list, -120); await World.SettleAsync(80); suite.Check(Math.Abs(view.VerticalOffset - 192) < 1, "the chosen speed counts", $"{view.VerticalOffset}");
        var inner = new ScrollViewer { Content = new Border { Height = 40 }, Height = 60 }; var outer = new ScrollViewer { Height = 100, Content = new StackPanel { Children = { inner, new Border { Height = 900 } } } }; var host = new Window { Content = outer, Width = 200, Height = 160, ShowActivated = false, ShowInTaskbar = false }; host.Show(); await World.SettleAsync(100);
        Turn(inner, -120); await World.SettleAsync(100); suite.Check(outer.VerticalOffset > 100, "a part with nothing to scroll leaves the turn to what lies around it", $"{outer.VerticalOffset}");
        var words = new ListBox { Height = 80, ItemsSource = Enumerable.Range(1, 60).ToList() }; host.Content = words; await World.SettleAsync(100); var short1 = UI.Child<ScrollViewer>(words)!; for (int i = 0; i < 6; i++) Turn(short1, -12); await World.SettleAsync(80);
        suite.Check(short1.VerticalOffset > 0 && short1.VerticalOffset <= (short1.CanContentScroll ? 5 : 120), "a short list of whole rows doesn't fly by either", $"{short1.VerticalOffset}"); host.Close();
    }
}
