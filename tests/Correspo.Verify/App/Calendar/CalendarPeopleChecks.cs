using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>Calendars of colleagues beside one's own, and how the calendar is drawn: grey events, two rounded panes, two small months, the time it is now and the slot that is chosen.</summary>
sealed class CalendarPeopleChecks : IChecks
{
    public string Area => "Calendar people";
    public int Minimum => 30;
    public int Order => 612;

    static Color? Fill(Border b) => (b.Background as SolidColorBrush)?.Color;

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true;
        await using var w = await World.OpenAsync(suite, "people", prefs: p => p.Rounded = true);
        w.Main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List); await World.UntilAsync(() => World.All<CalendarView>(w.Main).Any(), "the calendar");
        var view = World.All<CalendarView>(w.Main).First(); var book = view.Book; view.SetMode(CalendarMode.Week); await CalendarKit.LoadedAsync(view);

        // ---- Somebody else's calendar
        suite.Equal("That is your own calendar.", await book.AddPersonAsync(new("Sam", Mail.Sam), default), "one's own calendar isn't added a second time");
        suite.Check(await book.AddPersonAsync(new("Nina Abara", "nina@elsewhere.example"), default) is { } no && no.Contains("Nina Abara can't be seen") && book.Colleagues.Count == 0, "somebody whose calendar can't be seen isn't added, and Correspo says so");
        var monday = CalendarKit.NextMonday(book.Today); view.Go(monday); await CalendarKit.LoadedAsync(view); int mine = view.Pane.Shown.Count;
        await CalendarKit.WithAsync<ColleagueDialog>(() => ColleagueDialog.Ask(w.Main, book), async d =>
        {
            CalendarKit.Press(d, "Add"); await World.UntilAsync(() => d.ErrorText.Length > 0, "the note about an empty field"); suite.Check(d.IsVisible && d.ErrorText.StartsWith("Enter whose"), "the dialog asks for a name when there is none", d.ErrorText);
            d.Who.Add([new MailAddress("Tom Ellery", Mail.Tom)]); CalendarKit.Press(d, "Add"); await World.UntilAsync(() => !d.IsVisible, "the dialog to close");
        });
        await CalendarKit.LoadedAsync(view); await World.UntilAsync(() => view.Others is [{ Pane.Shown.Count: > 0 }], "Tom's calendar"); await World.SettleAsync(200);
        var beside = view.Others[0]; var toms = beside.Pane.Shown.ToList();
        suite.Check(book.Colleagues is [{ Name: "Tom Ellery" }] && beside.NameText == "Tom Ellery" && view.Pane.Shown.Count == mine && view.Pane.Shown.All(b => book.PersonOf(b.Item.Event) == null), "a colleague's calendar has a page of its own, and one's own stays as it was", $"{mine} then {view.Pane.Shown.Count}");
        suite.Check(toms.All(b => book.PersonOf(b.Item.Event) != null && !b.TitleText.StartsWith("Tom")), "the name stands once at the top and not in every event", string.Join(", ", toms.Select(b => b.TitleText)));
        suite.Check(toms.All(b => World.All<Border>(b).All(x => (x.Background as SolidColorBrush)?.Color is not { A: > 0 } c || Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 10)), "nothing on it is told apart by a colour");
        await LevelAsync(suite, view, beside, monday); await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "beside.png"));
        suite.Check(toms.All(b => book.Fixed(b.Item.Event)?.Contains("calendar of Tom Ellery") == true), "nothing in it can be moved or changed");
        suite.Equal(false, await book.DeleteAsync(w.Main, toms[0].Item.Event), "and nothing in it can be deleted");
        suite.Check((await book.LoadAsync(monday, monday.AddDays(5), book.ShownAccounts, default)).Items.All(i => book.PersonOf(i.Event) == null), "reminders, conflicts and busy dates never count somebody else's time");
        var tick = World.ById<Button>(view, "Calendar.Person." + Mail.Tom); World.Click(tick); await CalendarKit.LoadedAsync(view);
        suite.Check(view.Others.Count == 0 && view.Pane.Shown.Count == mine && book.Colleagues.Count == 1, "unticked, it is out of sight and stays in the list");
        World.Click(World.ById<Button>(view, "Calendar.Person." + Mail.Tom)); await CalendarKit.LoadedAsync(view); suite.Check(view.Others is [{ Pane.Shown.Count: > 0 }], "ticked, it is back");
        view.SetMode(CalendarMode.Month); await CalendarKit.LoadedAsync(view); await World.SettleAsync(200); beside = view.Others[0]; suite.Check(beside.Pane is CalendarMonth && beside.Pane.Shown.Count > 0 && Math.Abs(beside.Weeks.ActualHeight - view.Weeks.ActualHeight) < 1.5 && Math.Abs(beside.ActualWidth - view.Frames.Main.ActualWidth) < 3, "two months stand side by side at the same size", $"{beside.ActualWidth:0} and {view.Frames.Main.ActualWidth:0} wide, {beside.Weeks.ActualHeight:0} and {view.Weeks.ActualHeight:0} high"); await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "beside-month.png"));
        view.SetMode(CalendarMode.Day); await CalendarKit.LoadedAsync(view); await World.SettleAsync(200); await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "beside-day.png"));
        view.SetMode(CalendarMode.Agenda); await CalendarKit.LoadedAsync(view); suite.Check(view.Others.Count == 0 && view.Pane.Shown.Any(b => book.PersonOf(b.Item.Event) != null), "the agenda is one list and says whose each event is");
        view.SetMode(CalendarMode.Week); await CalendarKit.LoadedAsync(view);
        suite.Check(File.ReadAllText(Path.Combine(book.Work.Root, "calendar.json")).Contains(Mail.Tom), "the list is kept for the next start");

        // ---- How it is drawn
        var all = view.Pane.Shown; var greys = new[] { "EventSoft", "Pick", "Chosen" };
        suite.Check(all.All(b => greys.Append("Stripes").Contains(b.Ground)) && greys.All(g => Palette.Of(g) is var c && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 10), "events are neutral grey");
        suite.Check(all.All(b => World.All<Border>(b).All(x => x.BorderThickness == default || x.BorderBrush is null || (x.BorderBrush as SolidColorBrush)?.Color.A == 0)), "and have no outline");
        // On which day the open invitation lies depends on the weekday the checks run on, so the calendar is asked for it.
        var ahead = (await book.LoadAsync(book.Today, book.Today.AddDays(28), book.ShownAccounts, default)).Items.First(i => i.Event.MyResponse == ResponseStatus.NotResponded && !i.Event.Cancelled && book.PersonOf(i.Event) == null);
        view.Go(ahead.Start.Date); await CalendarKit.LoadedAsync(view);
        var open = view.Pane.Shown.FirstOrDefault(b => b.Item.Event.MyResponse == ResponseStatus.NotResponded && !b.Item.Event.Cancelled); suite.Check(open?.Ground == "Stripes" && !World.All<TextBlock>(open).Any(t => t.Text == "\uE897") && World.All<Border>(open).First().Background is LinearGradientBrush { SpreadMethod: GradientSpreadMethod.Repeat } woven && woven.GradientStops.All(s => Palette.Ratio(s.Color, Palette.Of("Ink")) >= 4.5), "an invitation without an answer is woven from stripes, without a sign that takes room, and its words can be read", open?.TitleText ?? "none on show");
        suite.Check(view.Pane.Shown.Where(b => b.Item.Event.MyResponse != ResponseStatus.NotResponded).All(b => b.Ground != "Stripes"), "and nothing else has them"); await Writing.BothAsync(suite, w, w.Main, "invite-stripes");
        // The agenda begins with the day the calendar is on, so that is the day of the invitation, whatever weekday it is today.
        view.Go(open!.Item.Start.Date); await CalendarKit.LoadedAsync(view);
        foreach (var (mode, name) in new[] { (CalendarMode.Agenda, "agenda"), (CalendarMode.Month, "month") })
        {
            view.SetMode(mode); await CalendarKit.LoadedAsync(view); await World.SettleAsync(200); var there = view.Pane.Shown.FirstOrDefault(b => b.Item.Event.MyResponse == ResponseStatus.NotResponded && !b.Item.Event.Cancelled);
            suite.Check(there?.Ground == "Stripes" && World.All<Border>(there).First().Background is LinearGradientBrush, $"in the {name} too"); await Writing.BothAsync(suite, w, w.Main, "invite-stripes-" + name);
        }
        view.SetMode(CalendarMode.Week); await CalendarKit.LoadedAsync(view);
        suite.Check(view.Pane.Shown.Where(b => b.ActualHeight > 40).ToList() is { Count: > 0 } tall && tall.All(b => World.All<Border>(b).First().CornerRadius.TopLeft == 10), "corners are well rounded");
        suite.Equal("Press proof", CalendarBook.TitleOf(new() { Account = "", Id = "", Uid = "", Title = "Canceled: Cancelled:  Press proof", Cancelled = true }), "a cancelled meeting isn't called cancelled twice"); suite.Equal("Cancelled: a play", CalendarBook.TitleOf(new() { Account = "", Id = "", Uid = "", Title = "Cancelled: a play" }), "and a title that only sounds like it is left alone");

        var hours = view.Hours; var dpi = VisualTreeHelper.GetDpi(hours).DpiScaleX; double line = 1 / dpi;
        for (int d = 0; d < 7; d += 3)
        {
            hours.Press(hours.PointOf(view.Range.First.AddDays(d).AddHours(7)), null); hours.Release(); await World.SettleAsync(60); var r = hours.SlotArea; double wide = hours.PointOf(view.Range.First.AddDays(1), 0).X, left = Math.Round(d * wide), right = Math.Round((d + 1) * wide);
            suite.Check(Math.Abs(r.Left - left - line) < .01 && Math.Abs(r.Right - right) <= 1.01, $"the chosen slot of day {d + 1} reaches from line to line", $"{r.Left}–{r.Right} between {left} and {right}");
        }
        var (side, main) = view.Frames; suite.Check(side.CornerRadius.TopLeft == Metric.PanelRadius && main.CornerRadius == side.CornerRadius && side.BorderThickness == default && main.BorderThickness == default, "the calendar has two rounded panes without outlines");
        double gap = main.TranslatePoint(default, view).X - side.TranslatePoint(new(side.ActualWidth, 0), view).X; suite.Check(gap is >= 7.5 and <= 8.5, "with the window between them as in the mail view", gap.ToString("0.0")); suite.Equal(Palette.Of("Paper"), Fill(main), "the main pane has the reader's shade");
        w.Desk.Pref.Rounded = false; w.Desk.Restyle(); await World.SettleAsync(150); suite.Check(side.CornerRadius == default && main.CornerRadius == default, "with straight corners the panes are straight too"); w.Desk.Pref.Rounded = true; w.Desk.Restyle(); await World.SettleAsync(150);

        view.Go(book.Today); await CalendarKit.LoadedAsync(view); var today = World.ById<Button>(view, "Navigator." + book.Today.ToString("yyyyMMdd"));
        suite.Check((today.Background as SolidColorBrush)?.Color == Palette.Of("AccentFill") && World.All<Border>(today).Count(b => Fill(b) is { A: 255 } c && c == Palette.Of("AccentFill")) == 1 && !World.All<Border>(today).Any(b => b.CornerRadius.TopLeft >= b.ActualHeight / 2 && b.ActualHeight > 0), "today is one square in the accent");
        var names = World.All<TextBlock>(view.Frames.Side).Select(t => t.Text).ToList(); var next = new DateTime(book.Today.Year, book.Today.Month, 1).AddMonths(1);
        bool room = view.ActualHeight >= 680; suite.Equal(room, names.Contains(next.ToString("MMMM yyyy")), "the month after stands below where there is room");
        w.Main.WindowState = WindowState.Normal; w.Main.Height = 940; w.Main.Width = 1440; await World.SettleAsync(500); await CalendarKit.LoadedAsync(view);
        names = [.. World.All<TextBlock>(view.Frames.Side).Select(t => t.Text)]; suite.Check(view.ActualHeight < 680 || names.Contains(next.ToString("MMMM yyyy")), "in a tall window there are two months");
        var dates = World.All<Button>(view.Frames.Side).Where(b => b.IsVisible && b.Tag is DateTime).Select(b => (DateTime)b.Tag).ToList(); suite.Check(dates.Count == dates.Distinct().Count(), "and no date is there twice", $"{dates.Count} dates");
        w.Main.Height = 660; await World.SettleAsync(500); names = [.. World.All<TextBlock>(view.Frames.Side).Where(t => t.IsVisible).Select(t => t.Text)]; suite.Check(!names.Contains(next.ToString("MMMM yyyy")), "in a low window there is one"); w.Main.Height = 940; await World.SettleAsync(400);
        var lines = World.All<System.Windows.Shapes.Line>(hours).Where(l => l.IsVisible && l.StrokeDashArray.Count > 0).ToList(); suite.Check(lines is [{ } across] && across.X2 - across.X1 > hours.PointOf(view.Range.First.AddDays(6)).X && (across.Stroke as SolidColorBrush)?.Color == Palette.Of("AccentMark"), "the time it is now runs across all days, dashed and in the accent");

        // ---- Away again
        book.RemovePerson(book.Colleagues[0]); await CalendarKit.LoadedAsync(view); suite.Check(book.Colleagues.Count == 0 && view.Others.Count == 0 && view.Pane.Shown.All(b => book.PersonOf(b.Item.Event) == null) && World.All<Button>(view).All(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) != "Calendar.Person." + Mail.Tom), "removed, it is gone from the list and the calendar");
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    /// <summary>The same day has the same width and the same hour the same height on both pages, also after scrolling either of them.</summary>
    static async Task LevelAsync(Suite suite, CalendarView view, CalendarBeside beside, DateTime monday)
    {
        CalendarGrid own = view.Hours, other = beside.Hours; double Wide(CalendarGrid g) => g.PointOf(monday.AddDays(1), 0).X - g.PointOf(monday, 0).X;
        double Y(CalendarGrid g) => g.Scroll.TranslatePoint(new(0, 0), view).Y - g.Scroll.VerticalOffset;
        suite.Check(Math.Abs(Wide(own) - Wide(other)) < 2, "a day is as wide on one page as on the other", $"{Wide(own):0.0} and {Wide(other):0.0}");
        suite.Check(Math.Abs(Y(own) - Y(other)) < 1, "and an hour at the same height", $"{Y(own):0.0} and {Y(other):0.0}");
        own.Scroll.ScrollToVerticalOffset(700); await World.SettleAsync(200); suite.Check(Math.Abs(own.Scroll.VerticalOffset - other.Scroll.VerticalOffset) < 1, "scrolled, both go together", $"{own.Scroll.VerticalOffset:0} and {other.Scroll.VerticalOffset:0}");
        own.Scroll.ScrollToVerticalOffset(420); await World.SettleAsync(200);
        var mine = view.Pane.Shown.First(); view.Pane.Choose(mine.Item.Key, false); var theirs = other.Shown[0]; other.Choose(theirs.Item.Key, false);
        suite.Check(theirs.Selected && view.Pane.Chosen == null, "only one event is chosen at a time"); other.Choose(null, false);
    }
}
