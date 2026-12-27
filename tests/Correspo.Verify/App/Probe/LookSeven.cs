using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing 1.1.0: the event window with Send and the online meeting at the top, the calendar's menus, and events nobody has answered.</summary>
sealed class LookSeven : IChecks
{
    public string Area => "Look seven";
    public int Minimum => 1;
    public int Order => 904;
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "seven-" + theme.ToLowerInvariant(), prefs: p => p.Theme = theme);
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"seven-{theme.ToLowerInvariant()}-{n}.png");
            World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(1800); var view = World.All<CalendarView>(main).First(); view.SetMode(Correspo.Shell.CalendarMode.Week); await World.SettleAsync(900);
            var day = view.Book.Today.AddDays(1); view.Hours.Press(view.Hours.PointOf(day.AddHours(14)), null); view.Hours.DragTo(view.Hours.PointOf(day.AddHours(15.5))); view.Hours.Release(); await World.SettleAsync(300);
            await World.ShotAsync(main, Shot("calendar")); foreach (var m in Menus()) m.IsOpen = false; await World.SettleAsync(200);
            var hours = World.All<ScrollViewer>(view).OrderByDescending(s => s.ScrollableHeight).First(); double stood = hours.VerticalOffset; hours.ScrollToVerticalOffset(stood - 260); await World.SettleAsync(500); await World.ShotAsync(main, Shot("stripes")); hours.ScrollToVerticalOffset(stood); await World.SettleAsync(300);
            await LookSix.MenuAsync(main, view.SlotMenu(day.AddHours(14), day.AddHours(15.5)), Shot("menu-slot"), 2);
            if (view.Hours.Shown.FirstOrDefault(b => b.Item.Event.MyResponse == ResponseStatus.NotResponded) is { } open) await LookSix.MenuAsync(main, view.EventMenu(open.Item), Shot("menu-event"), 0);
            view.Book.New(main, day.AddHours(14), day.AddHours(15), online: true); await World.SettleAsync(1200);
            var meeting = w.Desk.Windows.OfType<MeetingWindow>().Single(); await World.ShotAsync(meeting, Shot("event-new"));
            meeting.TitleBox.Text = "Cover review"; meeting.Required.Add([new("Priya Raman", "priya@northline.example"), new("Jonas Weber", "jonas@weberstudio.example")]); await World.SettleAsync(900); await World.ShotAsync(meeting, Shot("event-people"));
            meeting.Width = 560; meeting.Height = 560; await World.SettleAsync(500); await World.ShotAsync(meeting, Shot("event-small"));
            meeting.Required.Add([new("Marcus Bell", "marcus@cove.example"), new("Nadia Karim", "nadia@northline.example")]); await World.SettleAsync(700); await World.ShotAsync(meeting, Shot("event-rows"));
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
        static IEnumerable<ContextMenu> Menus() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().SelectMany(r => World.All<ContextMenu>(r));
    }
}
