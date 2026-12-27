using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>
/// A turn of the wheel ends, wherever the pointer is. A part without anything to scroll once handed the turn up, a text box handed it back down, and Correspo ran out of room and was gone.
/// </summary>
sealed class WheelChecks : IChecks
{
    public string Area => "Wheel everywhere";
    public int Minimum => 19;
    public int Order => 27;

    sealed class Endless(string path) : Exception(path);
    static readonly List<string> way = []; static int told; static bool hooked;
    /// <summary>Counts how many parts hear of one turn. Thousands means that it goes round, and it is stopped here before the program is.</summary>
    static void Watch()
    {
        if (hooked) return; hooked = true;
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.MouseWheelEvent, new MouseWheelEventHandler((s, _) =>
        {
            if (++told > 1500) way.Add(Name(s)); if (told > 1540) throw new Endless(string.Join(" > ", way.Distinct()));
        }), true);
    }
    static string Name(object o) => o is FrameworkElement f ? f.GetType().Name + (System.Windows.Automation.AutomationProperties.GetAutomationId(f) is { Length: > 0 } id ? "#" + id : f.Name.Length > 0 ? "#" + f.Name : "") + (o is ScrollViewer v ? $"[{v.ScrollableHeight:0.###}]" : "") : o.GetType().Name;

    /// <summary>Turns the wheel over every part that can be seen, a little and a lot, both ways, and says where the turn didn't end.</summary>
    static (int Turns, List<string> Bad) Everywhere(DependencyObject root)
    {
        Watch(); var bad = new List<string>(); int turns = 0;
        foreach (var at in World.All<UIElement>(root).Where(e => e.IsVisible).ToList())
            foreach (int delta in new[] { -7, 7, -120, 120 })
            {
                told = 0; way.Clear(); turns++;
                try { at.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent }); }
                catch (Exception e) when (e is Endless || e.InnerException is Endless) { bad.Add($"{Name(at)} ({delta}): {(e as Endless ?? e.InnerException)!.Message}"); }
            }
        return (turns, bad.Distinct().ToList());
    }
    static void Turn(UIElement at, int delta) => at.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
    static void Ends(Suite suite, string where, DependencyObject root)
    {
        var (turns, bad) = Everywhere(root); suite.Check(bad.Count == 0 && turns > 0, $"a turn of the wheel ends everywhere in {where}", bad.Count == 0 ? $"{turns} turns" : string.Join("  |  ", bad.Take(4)));
    }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "wheel", prefs: p => { p.Theme = "Light"; p.ScrollSpeed = .9; }); var main = w.Main; await w.IndexedAsync();
        Ends(suite, "the main window", main);
        Preferences.Open(main, null); var p = Preferences.Current(w.Desk)!; await World.UntilAsync(() => p.IsLoaded, "Preferences"); await World.SettleAsync(400);
        foreach (var page in p.Pages.ToList()) { await p.PageAsync(page); await World.SettleAsync(250); Ends(suite, page, p); }

        // ---- What the turn does over a field ----
        await p.PageAsync("Appearance"); await World.SettleAsync(200); var form = World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll; Wheel.Smooth = () => false;
        var field = new TextBox { Text = "One line", Width = 160 }; ((Panel)form.Content).Children.Insert(0, field); form.ScrollToTop(); await World.SettleAsync(120);
        var inside = World.All<ScrollViewer>(field).First();
        Turn(field, -120); await World.SettleAsync(120); double edge = form.VerticalOffset; form.ScrollToTop(); await World.SettleAsync(80);
        Turn((UIElement)inside.Content, -120); await World.SettleAsync(120); double text = form.VerticalOffset; form.ScrollToTop(); await World.SettleAsync(80);
        for (int i = 0; i < 20; i++) Turn((UIElement)inside.Content, -6); await World.SettleAsync(120); double finger = form.VerticalOffset;
        double notch = 96 * w.Desk.Pref.ScrollSpeed; suite.Check(Math.Abs(text - notch) < 1.5 && Math.Abs(edge - notch) < 1.5 && Math.Abs(finger - notch) < 1.5, "over a field with one line the page behind it scrolls, by as much as anywhere else, for a wheel and for a finger on a touchpad", $"{edge:0.#} at its edge, {text:0.#} on its text, {finger:0.#} by finger");
        var many = new TextBox { Text = string.Join("\n", Enumerable.Range(1, 60)), AcceptsReturn = true, Height = 90, Width = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; ((Panel)form.Content).Children.Insert(0, many); form.ScrollToTop(); await World.SettleAsync(120);
        Turn((UIElement)World.All<ScrollViewer>(many).First().Content, -120); await World.SettleAsync(120); suite.Check(many.VerticalOffset > 20 && form.VerticalOffset < 1, "a field with many lines scrolls itself, and the page stays", $"{many.VerticalOffset:0.#} and {form.VerticalOffset:0.#}");
        Ends(suite, "a page with a field that scrolls", p);
        p.Close(); await World.SettleAsync(200); Wheel.Smooth = () => w.Desk.Pref.SmoothScrolling;

        // ---- The other places with fields ----
        main.Reader.OpenFind(); await World.SettleAsync(150); Ends(suite, "an email with its find bar", main.Reader);
        var writing = await main.WriteAsync("A letter"); await World.SettleAsync(400); Ends(suite, "an email being written", writing);
        World.Click(World.ById<ButtonBase>(main, "Tab.Calendar")); await World.SettleAsync(900); Ends(suite, "the calendar", main);
        var book = World.All<CalendarView>(main).First().Book; var meeting = await CalendarKit.EditorAsync(w.Desk, () => book.New(main, DateTime.Today.AddHours(9), DateTime.Today.AddHours(10))); await World.SettleAsync(300); Ends(suite, "a new event", meeting); meeting.Close();
        var sign = new SignInWindow(main); sign.Show(); await World.SettleAsync(300); Ends(suite, "adding an account", sign); sign.Close();
    }
}
