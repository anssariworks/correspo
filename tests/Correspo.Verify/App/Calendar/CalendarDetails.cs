using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Correspo.Shell;
using static Correspo.Verify.CalendarKit;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>The small things of the calendar: its date boxes, the row above it, what turns red, and a reminder that leaves the user where they are.</summary>
sealed class CalendarDetails : IChecks
{
    public string Area => "Calendar details";
    public int Minimum => 38;
    public int Order => 601;
    public TimeSpan Limit => TimeSpan.FromMinutes(3);

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static void Save(FrameworkElement e, string file) => FoundationChecks.Save(FoundationChecks.Drawn(e, 2), file);
    static Color? Ground(DependencyObject from, string part) => World.All<Border>(from).Where(b => b.Name == part).Select(b => (b.Background as SolidColorBrush)?.Color).FirstOrDefault();

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "details", prefs: p => p.Theme = "Light");
        var view = await CalendarAsync(w); int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try { await HeaderAsync(suite, w, view, Shot); await DatesAsync(suite, w, view, Shot); await LinesAsync(suite, w, view, Shot, v => answer = v); await RedAsync(suite, w, view, Shot); await RemindersAsync(suite, w, view); }
        finally { Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static async Task HeaderAsync(Suite suite, World w, CalendarView view, Func<string, string> Shot)
    {
        Button By(string id) => World.ById<Button>(view, "Calendar." + id); var previous = By("Previous"); var next = By("Next"); var today = By("Today"); var title = By("Title");
        await GoAsync(view, view.Book.Today); suite.Check(!today.IsVisible, "while today is on screen, or its week is, there is no way back to it"); await World.ShotAsync(w.Main, Shot("header-today-light"));
        suite.Check(new[] { previous, next }.All(b => b.ActualWidth >= 52 && (b.Background as SolidColorBrush)?.Color == Palette.Of("Field") && World.All<TextBlock>(b).Any(t => (t.Foreground as SolidColorBrush)?.Color == Palette.Of("Accent"))), "the two arrows are wide, shaded and carry the accent", $"{previous.ActualWidth} {previous.Background}");
        double Left(FrameworkElement e) => e.TransformToAncestor(view).Transform(new(0, 0)).X; var still = new[] { previous, next, title }; var before = still.Select(Left).ToList(); double selector = Left(view.Selector); var home = view.Range.First;
        World.Click(next); await LoadedAsync(view); suite.Check(today.IsVisible && still.Select(Left).SequenceEqual(before) && Left(view.Selector) == selector && Left(today) > Left(title), "when it isn't, Today appears after the date and nothing else moves"); await World.ShotAsync(w.Main, Shot("header-away-light"));
        World.Click(today); await LoadedAsync(view); suite.Check(!today.IsVisible && view.Range.First == home, "it leads back and is gone again");

        var create = w.Main.CommandButton(MailCommand.NewMeeting); suite.Check(create.IsVisible && !w.Main.CommandButton(MailCommand.New).IsVisible && World.All<TextBlock>(create).Any(t => t.Text == "New event" && t.IsVisible), "over the calendar the command bar says New event where it said New mail");
        await GoAsync(view, view.Book.Today.AddDays(14)); var m = await EditorAsync(w.Desk, () => World.Click(create)); suite.Check(m.StartDay.SelectedDate == view.Range.First, "and it starts an event in the week on screen", $"{m.StartDay.SelectedDate} {view.Range.First}"); m.Close(); await ClosedAsync(w.Desk, m);
        w.Main.Press(Key.D1, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(200); suite.Check(w.Main.CommandButton(MailCommand.New).IsVisible && !create.IsVisible, "over the mail it is New mail again"); view = await CalendarAsync(w);
    }

    static async Task DatesAsync(Suite suite, World w, CalendarView view, Func<string, string> Shot)
    {
        var book = view.Book; var usual = book.State.Week; book.State.Week = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Monday ? WeekChoice.SundayToThursday : WeekChoice.MondayToFriday; view.Go(book.Today); await World.SettleAsync(150); var day = book.Today.AddDays(9); var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(10), day.AddHours(11)));
        // The plain box shows how the start came to be empty: text deleted, or the chosen day pressed again with Ctrl.
        var plain = new DatePicker { SelectedDate = day }; plain.SelectedDate = null; suite.Check(plain.SelectedDate == null, "a plain date box lets go of its date");
        m.StartDay.SelectedDate = null; suite.Check(m.StartDay.SelectedDate == day, "a date of an event can't be taken away");
        m.StartDay.ApplyTemplate(); var text = World.All<DatePickerTextBox>(m.StartDay).First(); m.Activate(); text.Focus(); text.Text = ""; m.TitleBox.Focus(); await World.SettleAsync(80);
        suite.Check(m.StartDay.SelectedDate == day && text.Text == day.ToString("d", CultureInfo.CurrentCulture) && !m.EndDay.IsVisible, "deleting its text and leaving the field brings the date back", $"“{text.Text}” {m.StartDay.SelectedDate}");
        text.Focus(); text.Text = day.AddDays(1).ToString("d", CultureInfo.CurrentCulture); m.TitleBox.Focus(); await World.SettleAsync(80); suite.Check(m.StartDay.SelectedDate == day.AddDays(1) && m.EndDay.SelectedDate == day.AddDays(1), "a typed date is taken, and the end follows");

        foreach (var theme in new[] { "Light", "Dark" })
        {
            await Frames.ThemeAsync(w, theme); m.StartDay.IsDropDownOpen = true; await World.SettleAsync(200);
            var popup = (Popup)m.StartDay.Template.FindName("PART_Popup", m.StartDay); var month = (System.Windows.Controls.Calendar)popup.Child; var days = World.All<CalendarDayButton>(month).ToList(); var chosen = days.First(d => d.IsSelected); var now = days.FirstOrDefault(d => d.IsToday);
            suite.Check(Ground(chosen, "box") == Palette.Of("AccentFill") && (chosen.Foreground as SolidColorBrush)?.Color == Palette.Of("OnAccent") && popup.AllowsTransparency && !World.All<FrameworkElement>(month).Any(e => e.Effect != null), theme + ": the chosen day is Correspo's accent, and the month has no shadow", $"{Ground(chosen, "box")} {Palette.Of("AccentFill")}");
            // "make today's date in those date pickers gray, and the one you select turns blue." Of the same shape as those beside the calendar, in the same order of days.
            var square = World.All<Border>(chosen).First(b => b.Name == "box"); var beside = World.All<Button>(view).First(b => b.IsVisible && (AutomationProperties.GetAutomationId(b) ?? "").StartsWith("Navigator.20", StringComparison.Ordinal)); var like = World.All<Border>(beside).First(b => b.Name == "box");
            suite.Check(square.CornerRadius == like.CornerRadius && Math.Abs(square.ActualHeight - like.ActualHeight) <= 1 && Math.Abs(square.ActualWidth - like.ActualWidth) <= 1 && now != null && now != chosen && Ground(now, "box") == Palette.Of("PickVeil") && (now.Foreground as SolidColorBrush)?.Color == Palette.Of("Ink") && days.Where(d => d != chosen && d != now).All(d => Ground(d, "box") is not { A: > 0 }), theme + ": it is a square like those beside the calendar, today is a grey one, and no other day has one", $"today {(now == null ? "not on show" : Ground(now, "box"))}, {square.ActualWidth:0.#}×{square.ActualHeight:0.#} round {square.CornerRadius.TopLeft}, there {like.ActualWidth:0.#}×{like.ActualHeight:0.#} round {like.CornerRadius.TopLeft}");
            suite.Equal(book.Week.First, ((DateTime)days[0].DataContext).DayOfWeek, theme + ": its weeks begin on the same day as the calendar's"); Save(month, Shot("date-month-" + theme.ToLowerInvariant()));
            if (theme == "Light")
            {
                w.Desk.Pref.Palette = "Forest"; w.Desk.Restyle(); await World.SettleAsync(120);
                suite.Check(Ground(chosen, "box") == Palette.Of("AccentFill"), "another accent reaches a month that is open"); w.Desk.Pref.Palette = "Ocean"; w.Desk.Restyle(); await World.SettleAsync(60);
                month.DisplayMode = System.Windows.Controls.CalendarMode.Year; await World.SettleAsync(120); Save(month, Shot("date-year-light")); month.DisplayMode = System.Windows.Controls.CalendarMode.Month;
            }
            var before = m.StartDay.SelectedDate; m.StartDay.SelectedDate = book.Today; await World.SettleAsync(80); now = World.All<CalendarDayButton>(month).First(d => d.IsToday); suite.Check(now.IsSelected && Ground(now, "box") == Palette.Of("AccentFill") && (now.Foreground as SolidColorBrush)?.Color == Palette.Of("OnAccent"), theme + ": where today is the chosen day, it is only blue"); m.StartDay.SelectedDate = before;
            m.StartDay.IsDropDownOpen = false; await World.SettleAsync(80); await World.ShotAsync(m, Shot("event-dates-" + theme.ToLowerInvariant()));
        }
        await Frames.ThemeAsync(w, "Light"); m.Close(); await ClosedAsync(w.Desk, m); book.State.Week = usual; view.Go(book.Today); await World.SettleAsync(150);
    }

    /// <summary>The lines of the availability box, held and let go as the mouse does it.</summary>
    static async Task LinesAsync(Suite suite, World w, CalendarView view, Func<string, string> Shot, Action<int> answer)
    {
        var book = view.Book; var day = NextMonday(book.Today.AddDays(21)); var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(10).AddMinutes(10), day.AddHours(11).AddMinutes(10)));
        m.TitleBox.Text = "Paper choice"; m.Required.Add([new("Nadia Khoury", Nadia)]); m.Optional.Add([new("Tom Ellery", Tom)]); var box = m.Availability; await World.UntilAsync(() => box.NoteText.Length > 0 && box.Lines.IsVisible, "the availability box"); await World.SettleAsync(250); await box.Loading;
        DateTime Start() => m.StartDay.SelectedDate!.Value + m.StartTime.Value; DateTime End() => m.EndDay.SelectedDate!.Value + m.EndTime.Value; string Times() => $"{Start():d HH:mm}–{End():d HH:mm}, box {box.Chosen.Start:d HH:mm}–{box.Chosen.End:d HH:mm}"; bool Is(double from, double to) => Start() == day.AddMinutes(Math.Round(from * 60)) && End() == day.AddMinutes(Math.Round(to * 60)) && box.Chosen == (Start(), End());
        double At(double hour) => box.PointOf(day.AddHours(hour)); void Drag(MeetingAvailability.Part part, double from, params double[] to) { box.Hold(part, At(from)); foreach (var x in to) box.DragTo(At(x)); }
        var start = box.Lines[MeetingAvailability.Part.Start]; var end = box.Lines[MeetingAvailability.Part.End]; var whole = box.Lines[MeetingAvailability.Part.Whole];
        suite.Check(start is { ActualWidth: >= 12, IsVisible: true } && start.Cursor == Cursors.SizeWE && end.Cursor == Cursors.SizeWE && start.ActualHeight >= 3 * 24, "both lines run through every row and are wide enough to catch, with a cursor that says so", $"{start.ActualWidth}×{start.ActualHeight}");
        Drag(MeetingAvailability.Part.Start, 10.2, 10.2); box.Release(); suite.Check(Is(10 + 10 / 60d, 11 + 10 / 60d), "a time such as 10:10 stays as it is until a line is moved", Times());
        Drag(MeetingAvailability.Part.End, 11.17, 11.6); suite.Check(End() == day.AddHours(11.5) && m.EndTime.Value == TimeSpan.FromHours(11.5), "the end line snaps to the half hour and the field follows while it is held", Times()); box.DragTo(At(12.1)); box.Release(); suite.Check(Is(10 + 10 / 60d, 12), "and where it is let go it stays", Times());
        Drag(MeetingAvailability.Part.Start, 10.17, 9.4); box.Release(); suite.Check(Is(9.5, 12), "the start line changes the start alone", Times());
        Drag(MeetingAvailability.Part.Start, 9.5, 13); box.Release(); suite.Check(Is(11.5, 12), "a meeting keeps at least half an hour", Times());
        Drag(MeetingAvailability.Part.Whole, 11.7, 14.2); box.Release(); suite.Check(Is(14, 14.5), "the band between them moves the meeting and keeps its length", Times());
        m.StartTime.Take("15:00"); await World.SettleAsync(250); suite.Check(box.Chosen == (day.AddHours(15), day.AddHours(15.5)) && Math.Abs(start.Place - At(15)) < .5, "typed times move the lines", Times());
        box.Hold(MeetingAvailability.Part.End, At(15.5)); box.DragTo(At(17)); box.Release(true); suite.Check(Is(15, 15.5), "Esc lets go and puts the time back", Times());
        var first = box.FirstHour; box.Hold(MeetingAvailability.Part.End, At(15.5)); box.DragTo(box.Lines.ActualWidth + 30); await World.UntilAsync(() => box.FirstHour >= first.AddHours(3), "the hours to move"); box.DragTo(box.Lines.ActualWidth - 2); box.Release(); await World.SettleAsync(80);
        suite.Check(End() > day.AddHours(19) && Start() == day.AddHours(15), "past the edge the hours move along", $"{Times()}, from {box.FirstHour:HH:mm}"); await World.SettleAsync(300); await box.Loading; suite.Check(box.Chosen == (Start(), End()) && box.FirstHour > first, "and they stay where they were let go", Times()); await World.ShotAsync(m, Shot("availability-moved-light"));
        void Arrow(MeetingAvailability.Handle on, Key key) { on.Focus(); on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(on)!, 0, key) { RoutedEvent = UIElement.KeyDownEvent }); }
        m.EndTime.Take("15:40"); m.StartTime.Take("10:10"); m.EndTime.Take("11:00"); await World.SettleAsync(250); suite.Check(box.FirstHour <= day.AddHours(10) && start.IsVisible, "a time out of sight brings its hours back"); m.Activate();
        Arrow(start, Key.Right); suite.Check(Is(10.5, 11), "with the arrow keys the start goes to the next half hour", Times()); Arrow(end, Key.Right); Arrow(end, Key.Right); Arrow(whole, Key.Left); suite.Check(Is(10, 11.5), "and so do the end and the meeting as a whole", Times());
        suite.Check(AutomationProperties.GetName(start).Contains(CalendarTime.Clock(day.AddHours(10))) && AutomationProperties.GetName(end).Contains(CalendarTime.Clock(day.AddHours(11.5))), "each line says what it is and where it stands", AutomationProperties.GetName(start));
        await World.SettleAsync(300); await box.Loading; await World.ShotAsync(m, Shot("availability-light")); await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(m, Shot("availability-dark")); await Frames.ThemeAsync(w, "Light");
        w.Desk.Pref.Animations = true; await World.SettleAsync(60); double was = start.Place; var glide = (TranslateTransform)start.RenderTransform; var way = new List<double>(); void Watch(object? _, EventArgs __) => way.Add(glide.X + MeetingAvailability.Handle.Reach); CompositionTarget.Rendering += Watch; box.Hold(MeetingAvailability.Part.Start, At(10)); box.DragTo(At(11)); box.Release(); await World.SettleAsync(250); CompositionTarget.Rendering -= Watch;
        suite.Check(!m.Motion || Math.Abs(start.Place - At(11)) < .5 && way.Any(x => x > was + 1 && x < start.Place - 1), "a line glides to its place instead of jumping", $"{was:0} {start.Place:0}: " + string.Join(" ", way.Select(x => x.ToString("0")))); w.Desk.Pref.Animations = false;

        // A weekly meeting that began long ago is judged by its next date. A drag there changes the hour and not the day the series began.
        answer(1); m.Close(); await ClosedAsync(w.Desk, m); answer(0);
        var began = book.Today.AddDays(-21); m = await EditorAsync(w.Desk, () => book.New(w.Main, began.AddHours(10), began.AddHours(11))); m.Pattern = new Repeat { Kind = RepeatKind.Weekly, Days = [began.DayOfWeek] }; m.Required.Add([new("Nadia Khoury", Nadia)]); box = m.Availability; await World.UntilAsync(() => box.NoteText.Length > 0, "the box"); await World.SettleAsync(250); await box.Loading;
        suite.Check(box.Chosen.Start.Date >= book.Today, "a series that runs is judged by its next date", box.Chosen.Start.ToString()); box.Hold(MeetingAvailability.Part.Whole, box.PointOf(box.Chosen.Start)); box.DragTo(box.PointOf(box.Chosen.Start.AddHours(2))); box.Release();
        suite.Check(Start() == began.AddHours(12) && End() == began.AddHours(13), "dragging there moves its hour and leaves its first date alone", Times()); answer(1); m.Close(); await ClosedAsync(w.Desk, m); answer(0);
    }

    static async Task RedAsync(Suite suite, World w, CalendarView view, Func<string, string> Shot)
    {
        var red = Palette.Of("CloseRed"); var item = view.EventMenu(view.Pane.Shown.First().Item).OfType<MenuItem>().Last(); var menu = UI.Pop(view, [item]); await World.SettleAsync(150);
        suite.Check((item.Foreground as SolidColorBrush)?.Color != Colors.White, "a destructive choice looks like the others at rest"); typeof(MenuItem).GetProperty("IsHighlighted")!.GetSetMethod(true)!.Invoke(item, [true]); await World.SettleAsync(120);
        suite.Check(item.IsHighlighted && (item.Foreground as SolidColorBrush)?.Color == Colors.White && World.All<Border>(item).Any(b => (b.Background as SolidColorBrush)?.Color == red), "under the pointer or the arrow keys it turns red", $"lit {item.IsHighlighted}, {item.Foreground}, " + string.Join(" ", World.All<Border>(item).Select(b => b.Background?.ToString() ?? "–"))); Save(menu, Shot("menu-red-light")); menu.IsOpen = false;
        var b = UI.Btn("Decline", UI.LabelText("Decline"), () => { }).Red(); suite.Check((b.Resources["HoverVeil"] as SolidColorBrush)?.Color == red && (b.Resources["PickVeil"] as SolidColorBrush)?.Color == Palette.Of("CloseRedDown"), "a button does the same, darker when pressed");
    }

    static async Task RemindersAsync(Suite suite, World w, CalendarView view)
    {
        var book = view.Book; var r = book.Reminders; var now = book.Work.Clock.GetUtcNow();
        async Task Plan(string title, double minutes, string? link = null) => await book.Provider!.SaveEventAsync(new() { Account = Sam, Id = "", Uid = "", Title = title, Start = now.AddMinutes(minutes), End = now.AddMinutes(minutes + 30), TimeZone = "Asia/Dubai", ReminderMinutes = 15, OnlineMeetingUrl = link }, SeriesScope.WholeSeries, false, default);
        async Task Look() { await World.SettleAsync(80); await r.CheckAsync(); await World.SettleAsync(150); }
        // What the practice calendar has due at this hour would lie above it.
        await Look(); if (r.Window is { } early) { World.Click(early.DismissAll.IsVisible ? early.DismissAll : early.Dismiss); await Look(); }
        await Plan("Fold the sample sheets", 5, "https://meet.northline.example/join/fold"); await World.SettleAsync(250);
        // Another program, as far as Correspo's own windows can tell.
        var other = new Window { Title = "Another program", Width = 420, Height = 260, Left = 60, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual }; other.Show(); other.Activate(); await World.SettleAsync(150);
        int raised = 0; w.Main.Activated += (_, _) => raised++; bool front = GetForegroundWindow() == new WindowInteropHelper(other).Handle;
        try
        {
            await Look(); var window = r.Window!; suite.Check(window is { IsActive: false } && raised == 0, "a reminder comes without taking the keyboard");
            window.Activate(); await World.SettleAsync(80); FrameWindow.Returned = w.Main; World.Click(World.ById<Button>(window, "Reminder.Join")); await World.SettleAsync(200); suite.Check(raised == 0 && !w.Main.IsActive, "Join leaves the main window where it is");
            World.Click(window.Snooze); await Look(); suite.Check(r.Window == null && FrameWindow.Returned == null && raised == 0 && !w.Main.IsActive && (!front || other.IsActive), "Snooze closes the reminder and the program before it is in front again", $"raised {raised}, other {other.IsActive}, could take the front {front}");
            w.Clock.Advance(TimeSpan.FromMinutes(6)); await Look(); window = r.Window!; window.Activate(); await World.SettleAsync(80); World.Click(window.Dismiss); await Look();
            suite.Check(r.Window == null && raised == 0 && !w.Main.IsActive && (!front || other.IsActive), "and so does Dismiss", $"raised {raised}, other {other.IsActive}");
            now = book.Work.Clock.GetUtcNow(); await Plan("Weigh the parcels", 5); await World.SettleAsync(250); await Look(); w.Main.WindowState = WindowState.Minimized; await World.SettleAsync(150);
            r.Window!.Activate(); World.Click(r.Window.Dismiss); await Look(); suite.Check(w.Main.WindowState == WindowState.Minimized, "a minimised main window stays minimised");
            now = book.Work.Clock.GetUtcNow(); await Plan("Label the boxes", 5); await World.SettleAsync(250); await Look(); var m = await EditorAsync(w.Desk, () => World.Click(World.ById<Button>(r.Window!, "Reminder.Open")));
            suite.Check(m.TitleBox.Text == "Label the boxes" && w.Main.WindowState != WindowState.Minimized, "a click on the event's name opens it and brings Correspo back"); m.Close(); await ClosedAsync(w.Desk, m); r.Window?.Close();
        }
        finally { other.Close(); }
    }
}
