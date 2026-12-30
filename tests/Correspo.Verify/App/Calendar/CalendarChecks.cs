using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.CalendarKit;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>The calendar surface, the event window and reminders. Meetings between people are in CalendarMeetings.</summary>
sealed class CalendarChecks : IChecks
{
    public string Area => "Calendar";
    public int Minimum => 88;
    public int Order => 605;
    public TimeSpan Limit => TimeSpan.FromMinutes(6);
    const string Dubai = "Asia/Dubai";

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + ".png"); int answer = 0; string? profile = null; (string Path, string Text) copy;
        Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer; void Reply(int n) => answer = n;
        try
        {
            Rules(suite); Trouble(suite);
            await using (var w = await World.OpenAsync(suite, "calendar", prefs: p => p.Theme = "Light"))
            {
                profile = w.Profile; var view = await CalendarAsync(w);
                await ViewsAsync(suite, w, view); await PointerAsync(suite, w, view, Reply, Shot); await WindowAsync(suite, w, view, Reply, Shot); await RemindersAsync(suite, w, view, Shot); await RoomAsync(suite, w, view, Reply, Shot);
                // Something is still being written when the program ends.
                var left = await EditorAsync(w.Desk, () => view.Book.New(w.Main, view.Book.Today.AddDays(50).AddHours(9), view.Book.Today.AddDays(50).AddHours(10))); left.TitleBox.Text = "Half-written plan"; await left.Editor!.InsertHtmlAsync("<p>Ask about paper.</p>");
                await World.UntilAsync(() => UnsavedEvent.All(view.Book.Work).Any(u => u.Event.Now.BodyHtml.Contains("Ask about paper")), "the recovery copy"); Reply(2);
                suite.Check(!await w.Main.CloseAsync() && w.Desk.Windows.Contains(left), "Keep editing keeps Correspo open too");
                var file = Directory.GetFiles(Path.Combine(w.Desk.Work.Root, "events"), "*.json").Single(); copy = (file, await File.ReadAllTextAsync(file)); Reply(1);
            }
            // A crash asks nothing, so the copy is put back as it was before the question.
            await File.WriteAllTextAsync(copy.Path, copy.Text);
            Reply(0); await RestartAsync(suite, profile, Shot);
        }
        finally { Dialog.Answer = null; CalendarReminders.Automatic = false; FrameWindow.ForcedTextScale = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static void Rules(Suite suite)
    {
        var us = WeekShape.For(WeekChoice.Automatic, CultureInfo.GetCultureInfo("en-US")); var uk = WeekShape.For(WeekChoice.Automatic, CultureInfo.GetCultureInfo("en-GB")); var wednesday = new DateTime(2027, 6, 16);
        suite.Check(us.WorkWeekOf(wednesday) == new DateTime(2027, 6, 13) && !us.Working(new(2027, 6, 18)) && uk.WorkWeekOf(wednesday) == new DateTime(2027, 6, 14) && uk.Working(new(2027, 6, 18)), "the working week follows Windows: Sunday to Thursday or Monday to Friday");
        suite.Check(CalendarTime.Read("930") == new TimeOnly(9, 30) && CalendarTime.Read("2pm") == new TimeOnly(14, 0) && CalendarTime.Read("14:05") == new TimeOnly(14, 5) && CalendarTime.Read("25:00") == null && CalendarTime.Read("soon") == null, "typed times are understood in the usual ways and nonsense is refused");
        var london = CalendarTime.Zone("Europe/London")!; var until = new Repeat { Kind = RepeatKind.Weekly, Days = [DayOfWeek.Monday], Until = new(2027, 7, 26) };
        suite.Check(until.Rule(london, false)!.Contains("UNTIL=20270726T225959Z") && Repeat.Read(until.Rule(london, false), new(2027, 6, 14, 10, 0, 0), london).Until == new DateTime(2027, 7, 26), "a last date is written in UTC and read back as the same date in the meeting's zone", until.Rule(london, false));
        suite.Check(Repeat.Read("FREQ=MONTHLY;BYDAY=-1TH", new(2027, 6, 24), london).Describe() == "Every month on the last Thursday" && Repeat.Read("FREQ=HOURLY", new(2027, 6, 24), london) is { Foreign: not null }, "monthly patterns are described in words and an unknown pattern is kept as it is", Repeat.Read("FREQ=MONTHLY;BYDAY=-1TH", new(2027, 6, 24), london).Describe());
    }

    static void Trouble(Suite suite)
    {
        string Meeting(string start, string rule) => $"BEGIN:VCALENDAR\nMETHOD:REQUEST\nBEGIN:VEVENT\nUID:1\nDTSTART:{start}\nDURATION:P99999W\nRRULE:{rule}\nEND:VEVENT\nEND:VCALENDAR"; var failed = new List<string>(); var zone = CalendarTime.Zone(Dubai)!;
        foreach (var start in new[] { "00010101", "99991231T235959Z", "00010101T000000", "20270601T090000" })
            foreach (var rule in new[] { "FREQ=7", "FREQ=WEEKLY;INTERVAL=99999999999", "FREQ=DAILY;UNTIL=99991231T235959Z", "FREQ=YEARLY;BYDAY=-9MO", "FREQ=MONTHLY;BYDAY=", "FREQ=WEEKLY;BYDAY=XX", ";;==;" })
                try { if (Invite.Read(Meeting(start, rule), zone) is { } i) { var r = Repeat.Read(i.Rule, i.Start.DateTime, zone); _ = r.Describe() + r.Rule(zone, false) + r.Next(i.Start.DateTime, new(2027, 7, 1)); } }
                catch (Exception ex) { failed.Add(start + " " + rule + ": " + ex.GetType().Name); }
        suite.Check(failed.Count == 0, "hostile dates and patterns in an invitation never stop the reader", string.Join("; ", failed));
        var two = Repeat.Read("FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,MO;WKST=SU", new(2027, 6, 13, 9, 0, 0), zone);
        suite.Check(two.Rule(zone, false) == "FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,MO;WKST=SU" && two.Next(new(2027, 6, 13), new(2027, 6, 14)) == new DateTime(2027, 6, 14) && two.Next(new(2027, 6, 13), new(2027, 6, 15)) == new DateTime(2027, 6, 27), "every second week keeps Sunday and Monday together when the week begins on Sunday");
    }

    static async Task ViewsAsync(Suite suite, World w, CalendarView view)
    {
        var book = view.Book; var us = WeekShape.For(WeekChoice.Automatic, CultureInfo.CurrentCulture);
        suite.Check(view.Mode == CalendarMode.WorkWeek && view.Range == (us.WorkWeekOf(book.Today), 5), "the calendar opens on this work week", view.Range.ToString());
        var week = view.Options().OfType<MenuItem>().First(); World.Click(week.Items.OfType<MenuItem>().First(i => (string)i.Header == "Monday to Friday")); await LoadedAsync(view);
        suite.Check(view.Range.First.DayOfWeek == DayOfWeek.Monday && view.Navigator.First.DayOfWeek == DayOfWeek.Monday, "choosing Monday to Friday changes the week and the small month");
        week = view.Options().OfType<MenuItem>().First(); World.Click(week.Items.OfType<MenuItem>().First(i => (string)i.Header == "Sunday to Thursday")); await LoadedAsync(view); suite.Equal(DayOfWeek.Sunday, view.Range.First.DayOfWeek, "choosing Sunday to Thursday starts it on Sunday");
        var seen = new List<string>(); foreach (var key in new[] { Key.D1, Key.D3, Key.D4, Key.D5, Key.D2 }) { view.Press(key, ModifierKeys.Control | ModifierKeys.Alt); await LoadedAsync(view); seen.Add(view.Mode + " " + (view.Range.Days % 7 == 0 && view.Range.Days > 7 ? "weeks" : view.Range.Days)); }
        suite.Equal("Day 1, Week 7, Month weeks, Agenda 30, WorkWeek 5", string.Join(", ", seen), "Ctrl+Alt+1 to 5 choose the five views");
        view.Press(Key.D3, ModifierKeys.Control | ModifierKeys.Shift); await LoadedAsync(view); suite.Equal(3, view.Range.Days, "Ctrl+Shift+3 shows three days"); view.SetMode(CalendarMode.WorkWeek); await GoAsync(view, book.Today);
        var first = view.Range.First; view.Press(Key.Right, ModifierKeys.Control); await LoadedAsync(view); suite.Equal(first.AddDays(7), view.Range.First, "Ctrl+Right goes to the next week"); World.Click(World.ById<Button>(view, "Calendar.Previous")); await LoadedAsync(view); suite.Equal(first, view.Range.First, "Previous comes back");
        var far = book.Today.AddMonths(2); view.Press(Key.PageDown, ModifierKeys.Control); view.Press(Key.PageDown, ModifierKeys.Control); await LoadedAsync(view); suite.Check(view.Navigator.Month == new DateTime(far.Year, far.Month, 1), "the small month follows");
        var pick = view.Navigator.First.AddDays(16); World.Click(World.ById<Button>(view.Navigator, "Navigator." + pick.ToString("yyyyMMdd"))); await LoadedAsync(view); suite.Check(pick >= view.Range.First && pick < view.Range.First.AddDays(7), "a date in the small month brings its week");
        World.Click(World.ById<Button>(view, "Calendar.Today")); await LoadedAsync(view); suite.Equal(first, view.Range.First, "Today returns to this week");
        view.SetMode(CalendarMode.Day); await LoadedAsync(view); double wanted = book.Now.TimeOfDay.TotalMinutes / 30 * view.Hours.RowHeight; suite.Check(Math.Abs(view.Hours.NowOffset + 1 - wanted) < 2, "the line for now is at the present time", $"{view.Hours.NowOffset} for {wanted}"); view.SetMode(CalendarMode.WorkWeek);

        var day = book.Week.WeekOf(book.Today.AddDays(35)).AddDays(3); var own = book.Provider!;
        Task<CalendarEvent> Put(string account, string title, double from, double to, BusyStatus show = BusyStatus.Busy) => own.SaveEventAsync(new() { Account = account, Id = "", Uid = "", Title = title, Start = At(day.AddHours(from), Dubai), End = At(day.AddHours(to), Dubai), TimeZone = Dubai, ShowAs = show }, SeriesScope.WholeSeries, false, default);
        await Put(Sam, "Layout pass", 9, 11); await Put(Sam, "Caption check", 9.5, 10.5); await Put(Sam, "Call the printer", 10, 10.25, BusyStatus.Tentative); await Put("sam@haddad.example", "Index for Oak & Quill", 13, 14);
        await GoAsync(view, day); view.UpdateLayout(); var here = view.Pane.Shown.Where(b => b.Item.Start.Date == day).ToList(); Rect Box(EventBlock b) => new(Canvas.GetLeft(b), Canvas.GetTop(b), b.ActualWidth, b.ActualHeight);
        suite.Check(here.Count == 4 && !here.Any(a => here.Any(b => a != b && Rect.Intersect(Box(a), Box(b)) is { IsEmpty: false, Width: > .5, Height: > .5 })) && here.All(b => b.TitleVisible), "overlapping events stand side by side and every title can be read", string.Join("; ", here.Select(b => b.TitleText + " " + Box(b))));
        var tick = World.ById<CalendarView.Tick>(view, "Calendar.Account.sam@haddad.example"); World.Click(tick); await LoadedAsync(view); suite.Check(!view.Pane.Shown.Any(b => b.Item.Event.Title.StartsWith("Index")) && view.Pane.Shown.Any(b => b.Item.Event.Title == "Layout pass"), "unticking an account hides its events and no others");
        World.Click(World.ById<CalendarView.Tick>(view, "Calendar.Account.sam@haddad.example")); await LoadedAsync(view); suite.Check(view.Pane.Shown.Any(b => b.Item.Event.Title.StartsWith("Index")), "ticking it brings them back");
        view.Pane.Choose(Block(view, "Layout pass").Item.Key, true); view.Pane.Press(Key.Down, 0); suite.Equal("Caption check", view.Pane.ChosenItem?.Event.Title, "Down goes to the next event"); view.Pane.Press(Key.Escape, 0); view.Pane.Press(Key.Down, 0);
        suite.Check(view.Pane.Chosen == null && view.Pane.Slot == day.AddHours(10), "after Esc the arrows move the empty slot by half an hour", view.Pane.Slot.ToString());
        var open = await EditorAsync(w.Desk, () => view.Pane.Press(Key.Enter, 0)); suite.Check(open.StartDay.SelectedDate == day && open.StartTime.Value == TimeSpan.FromHours(10) && open.EndTime.Value == TimeSpan.FromHours(10.5), "Enter on an empty slot starts an event at that time"); open.Close();
        view.Pane.Choose(Block(view, "Caption check").Item.Key, true); open = await EditorAsync(w.Desk, () => view.Pane.Press(Key.Enter, 0)); suite.Equal("Caption check", open.TitleBox.Text, "Enter on an event opens it"); open.Close();
        suite.Check(Block(view, "Call the printer").Spoken.Contains("Tentative") && Block(view, "Call the printer").Spoken.Contains("10:00"), "an event's spoken name has its time and how it is shown", Block(view, "Call the printer").Spoken);
    }

    static async Task PointerAsync(Suite suite, World w, CalendarView view, Action<int> reply, Func<string, string> Shot)
    {
        var book = view.Book; var own = book.Provider!; var day = book.Week.WeekOf(book.Today.AddDays(42)).AddDays(3); await GoAsync(view, day); view.UpdateLayout(); Notice? last = null; w.Desk.Noticed += n => last = n; Dialog.Asked.Clear();
        async Task<CalendarEvent?> Stored(string title) => (await own.EventsAsync(Sam, At(day.AddDays(-7), Dubai), At(day.AddDays(14), Dubai), default)).FirstOrDefault(e => e.Title == title);
        async Task<EventBlock> Shown(string title) { await World.UntilAsync(() => view.Pane.Shown.Any(b => b.Item.Event.Title == title), "“" + title + "” on screen"); view.UpdateLayout(); return Block(view, title); }
        // Letting go of a drawn time asks what it is for, and the time stays shaded until that is answered.
        async Task<ContextMenu> DrawnAsync() { view.Hours.Press(view.Hours.PointOf(day.AddHours(14)), null); view.Hours.DragTo(view.Hours.PointOf(day.AddHours(15).AddMinutes(20))); view.Hours.Release(); await World.UntilAsync(() => World.Menus().Count == 1, "the menu of a drawn time"); return World.Menus()[0]; }
        async Task PickAsync(ContextMenu menu, string item) { World.Click(menu.Items.OfType<MenuItem>().Single(i => i.Header as string == item)); menu.IsOpen = false; await World.SettleAsync(60); }
        var asked = await DrawnAsync(); int open = w.Desk.Windows.OfType<MeetingWindow>().Count(); string offered = string.Join(" | ", asked.Items.OfType<MenuItem>().Select(i => i.Header));
        suite.Equal("New event | New all-day event | New online meeting | Today | Go to a date…", offered, "a drawn time opens a menu, with the online meeting third");
        suite.Check(asked.Items.OfType<MenuItem>().All(i => i.Icon != null), "each of its lines has an icon"); suite.Check(view.Hours.GhostText.Contains(CalendarTime.Clock(day.AddHours(15.5))) && open == 0, "the drawn time stays in sight while the menu is open, and nothing is made yet", $"{view.Hours.GhostText}; {open} windows");
        asked.IsOpen = false; await World.SettleAsync(200); suite.Check(view.Hours.GhostText == "" && !w.Desk.Windows.OfType<MeetingWindow>().Any(), "closing the menu forgets the time");
        asked = await DrawnAsync(); reply(1); var online = await EditorAsync(w.Desk, () => _ = PickAsync(asked, "New online meeting"));
        suite.Check(online.Link != null && Drawn(online), "New online meeting opens with the meeting added, at the drawn time", $"{online.Link}; {online.StartDay.SelectedDate:d} {online.StartTime.Text}–{online.EndTime.Text}"); online.Close(); await ClosedAsync(w.Desk, online);
        asked = await DrawnAsync(); var whole = await EditorAsync(w.Desk, () => _ = PickAsync(asked, "New all-day event")); suite.Check(whole.AllDay.IsChecked == true && whole.StartDay.SelectedDate == day && whole.EndDay.SelectedDate == day && whole.Link == null, "New all-day event takes the date of the drawn time", $"{whole.StartDay.SelectedDate:d}–{whole.EndDay.SelectedDate:d}"); whole.Close(); await ClosedAsync(w.Desk, whole); reply(0); Dialog.Asked.Clear();
        bool Drawn(MeetingWindow m) => m.StartDay.SelectedDate == day && m.StartTime.Text.Contains(CalendarTime.Clock(day.AddHours(14))) && m.EndTime.Text.Contains(CalendarTime.Clock(day.AddHours(15.5)));
        ContextMenu menu = null!; view.Hours.Press(view.Hours.PointOf(day.AddHours(14)), null);
        var editor = await EditorAsync(w.Desk, () => { view.Hours.Press(view.Hours.PointOf(day.AddHours(14)), null); view.Hours.DragTo(view.Hours.PointOf(day.AddHours(15).AddMinutes(20))); suite.Check(view.Hours.GhostText.Contains(CalendarTime.Clock(day.AddHours(14))) && view.Hours.GhostText.Contains(CalendarTime.Clock(day.AddHours(15.5))), "while dragging, the times are shown", view.Hours.GhostText); view.Hours.Release(); menu = World.Menus().Single(); _ = PickAsync(menu, "New event"); });
        editor.TitleBox.Text = "Paper samples"; World.Click(editor.SendButton); await ClosedAsync(w.Desk, editor); var made = await Stored("Paper samples");
        suite.Check(made != null && made.Start == At(day.AddHours(14), Dubai) && made.End == At(day.AddHours(15.5), Dubai), "dragging over empty time makes an event for that time", made?.Start + " " + made?.End);
        var block = await Shown("Paper samples"); var at = view.Hours.PointOf(day.AddHours(14.5)); var to = view.Hours.PointOf(day.AddDays(1).AddHours(16)); await DragAsync(view, block, at, to);
        made = await Stored("Paper samples"); suite.Check(made!.Start == At(day.AddDays(1).AddHours(15.5), Dubai) && made.End - made.Start == TimeSpan.FromHours(1.5) && Dialog.Asked.Count == 0, "dragging an own event moves it without a question", made.Start.ToString());
        last!.Run!(); await World.UntilAsync(() => last.Text == "Moved back", "the undo"); suite.Equal(At(day.AddHours(14), Dubai), (await Stored("Paper samples"))!.Start, "Undo puts it back"); await LoadedAsync(view);
        block = await Shown("Paper samples"); at = new(view.Hours.PointOf(day).X, Canvas.GetTop(block) + block.ActualHeight - 2); await DragAsync(view, block, at, new(at.X, at.Y + view.Hours.RowHeight)); made = await Stored("Paper samples");
        suite.Check(made!.Start == At(day.AddHours(14), Dubai) && made.End == At(day.AddHours(16), Dubai), "dragging the lower edge changes only the end", made.End.ToString());
        // An event that began at an odd minute goes to the lines of the calendar, and keeps its minute when it is only taken to another day.
        var odd = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9).AddMinutes(2), day.AddHours(9).AddMinutes(32))); odd.TitleBox.Text = "Odd minutes"; World.Click(odd.SendButton); await ClosedAsync(w.Desk, odd); block = await Shown("Odd minutes");
        at = new(view.Hours.PointOf(day).X, Canvas.GetTop(block) + block.ActualHeight / 2); await DragAsync(view, block, at, new(view.Hours.PointOf(day.AddDays(1)).X, at.Y)); made = await Stored("Odd minutes"); suite.Equal(At(day.AddDays(1).AddHours(9).AddMinutes(2), Dubai), made!.Start, "dragged to another day only, an event keeps its odd minute");
        block = await Shown("Odd minutes"); at = new(view.Hours.PointOf(day.AddDays(1)).X, Canvas.GetTop(block) + block.ActualHeight / 2); await DragAsync(view, block, at, new(at.X, at.Y + view.Hours.RowHeight * 2)); made = await Stored("Odd minutes"); suite.Check(made!.Start == At(day.AddDays(1).AddHours(10), Dubai) && made.End - made.Start == TimeSpan.FromMinutes(30), "dragged to another hour, it goes to a line of the calendar", $"{made.Start} {made.End}");
        await Shown("Paper samples"); view.Pane.Choose(Block(view, "Paper samples").Item.Key, true); view.Press(Key.Delete, 0); await World.UntilAsync(() => last.Text.StartsWith("Deleted"), "the deletion"); suite.Check(await Stored("Paper samples") == null, "Delete removes the event");
        last.Run!(); await World.UntilAsync(() => last.Text.StartsWith("Restored"), "the undo"); suite.Check((await Stored("Paper samples"))?.End == At(day.AddHours(16), Dubai), "Undo restores it as it was"); await LoadedAsync(view);

        // Somebody else's meeting stays where its organiser put it.
        var standup = book.Week.WeekOf(day).AddDays(1); block = Block(view, "Northline stand-up", standup); reply(1); at = new(view.Hours.PointOf(standup).X, Canvas.GetTop(block) + block.ActualHeight / 2); await DragAsync(view, block, at, new(at.X, at.Y + view.Hours.RowHeight * 3));
        suite.Check((await own.EventByUidAsync(Sam, block.Item.Event.Uid, block.Item.Event.Occurrence, default))!.Start == block.Item.Event.Start && last.Label == "Propose new time", "an attendee can't drag the meeting and is offered a proposal instead", last.Text); reply(0);

        view.SetMode(CalendarMode.Month); await LoadedAsync(view); view.UpdateLayout(); block = await Shown("Paper samples"); view.Weeks.Press(view.Weeks.PointOf(day), block); view.Weeks.DragTo(view.Weeks.PointOf(day.AddDays(1))); view.Weeks.Release(); await World.SettleAsync(80); await view.Working; await LoadedAsync(view);
        suite.Equal(At(day.AddDays(1).AddHours(14), Dubai), (await Stored("Paper samples"))!.Start, "dragging in the month changes the date and keeps the time");
        for (int i = 0; i < 9; i++) await own.SaveEventAsync(new() { Account = Sam, Id = "", Uid = "", Title = $"Page {i + 1} sign-off", Start = At(day.AddHours(8 + i), Dubai), End = At(day.AddHours(8.5 + i), Dubai), TimeZone = Dubai }, SeriesScope.WholeSeries, false, default);
        await own.SaveEventAsync(new() { Account = Sam, Id = "", Uid = "", Title = "Print fair", AllDay = true, Start = At(day.AddDays(-1), Dubai), End = At(day.AddDays(2), Dubai), TimeZone = Dubai, ShowAs = BusyStatus.OutOfOffice }, SeriesScope.WholeSeries, false, default);
        await World.UntilAsync(() => view.Pane.Shown.Any(b => b.Item.Event.Title == "Print fair"), "the crowded day"); await LoadedAsync(view); await World.ShotAsync(w.Main, Shot("calendar-month-crowded"));
        int drawn = view.Pane.Shown.Count(b => b.Item.Covers(day)); suite.Check(World.All<Button>(view.Weeks).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == $"Show {10 - drawn} more events on {day:d MMMM}"), "a crowded date counts exactly what it can't show", $"{drawn} drawn; " + string.Join("; ", World.All<Button>(view.Weeks).Select(System.Windows.Automation.AutomationProperties.GetName).Where(n => n.Contains("more"))));
        // Weeks away from today and from the first of the month, so that neither can stand in for the week somebody was in.
        foreach (int ahead in new[] { 70, 84 })
        {
            var stay = book.Week.WeekOf(book.Today.AddDays(ahead)).AddDays(3); view.SetMode(CalendarMode.WorkWeek); view.Go(stay); await LoadedAsync(view); var before = view.Range;
            foreach (var by in new[] { CalendarMode.Month, CalendarMode.Agenda }) { view.SetMode(by); await LoadedAsync(view); view.SetMode(CalendarMode.WorkWeek); await LoadedAsync(view); suite.Check(view.Range == before, $"the way through the {by.ToString().ToLowerInvariant()} leads back to the week it began in, {ahead} days ahead", $"{before.First:d MMM} and {view.Range.First:d MMM}"); }
        }
        view.SetMode(CalendarMode.Month); view.Go(day); await LoadedAsync(view);
        view.SetMode(CalendarMode.WorkWeek); await LoadedAsync(view); await World.ShotAsync(w.Main, Shot("calendar-crowded-week")); suite.Check(view.Hours.BannerLanes == 1 && Block(view, "Print fair").ActualWidth > Block(view, "Page 1 sign-off").ActualWidth * 2.5, "an event over three days is one bar in the all-day row");
    }

    static async Task WindowAsync(Suite suite, World w, CalendarView view, Action<int> reply, Func<string, string> Shot)
    {
        var book = view.Book; var own = book.Provider!; var day = book.Week.WeekOf(book.Today.AddDays(56)).AddDays(3); await GoAsync(view, day);
        async Task<List<CalendarEvent>> Stored(string title, int days = 30) => (await own.EventsAsync(Sam, At(day.AddDays(-7), Dubai), At(day.AddDays(days), Dubai), default)).Where(e => e.Title == title).OrderBy(e => e.Start).ToList();
        Task<MeetingWindow> Fresh() => EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(16), day.AddHours(17)));
        string Says(MeetingWindow m) => string.Join(" ", World.All<TextBlock>(m.Bars).Select(t => t.Text));

        var m = await Fresh(); m.TitleBox.Text = "Late shift"; m.StartTime.Take("22:00"); suite.Equal(TimeSpan.FromHours(23), m.EndTime.Value, "moving the start takes the end along"); m.EndTime.Take("1:30 AM"); suite.Check(m.EndDay.SelectedDate == day.AddDays(1) && m.EndDay.IsVisible, "an end before the start means the next day, and the date appears");
        m.StartTime.Text = "later"; suite.Check(!await m.SaveAsync() && Says(m).Contains("Enter times such as") && (await Stored("Late shift")).Count == 0, "a time that can't be read stops the save and says so", Says(m));
        m.StartTime.Take("22:00"); m.Required.Input.Text = "somebody unknown"; suite.Check(!await m.SaveAsync() && Says(m).Contains("somebody unknown") && (await Stored("Late shift")).Count == 0, "a name that isn't a person stops the sending and stays in the box", Says(m)); m.Required.Input.Text = "";
        reply(2); m.Close(); await World.SettleAsync(80); suite.Check(w.Desk.Windows.Contains(m) && m.TitleBox.Text == "Late shift", "closing with changes asks, and Keep editing keeps the window");
        reply(0); m.Close(); await ClosedAsync(w.Desk, m); var late = await Stored("Late shift"); suite.Check(late.Count == 1 && late[0].End - late[0].Start == TimeSpan.FromHours(3.5), "Save in that question saves and closes", late.Count.ToString());
        m = await Fresh(); m.TitleBox.Text = "Never mind"; reply(1); m.Close(); await ClosedAsync(w.Desk, m); suite.Check((await Stored("Never mind")).Count == 0 && UnsavedEvent.All(book.Work).Count == 0, "Don't save leaves nothing behind"); reply(0);
        // The same with the real question on screen, which is what once sent Correspo behind other programs.
        m = await Fresh(); m.TitleBox.Text = "Never mind either"; await World.SettleAsync(100); var stand = Dialog.Answer; Dialog.Answer = null; FrameWindow.Returned = null; bool pressed = false;
        var press = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        press.Tick += (_, _) => { var no = Application.Current.Windows.OfType<Dialog>().Where(d => d.IsLoaded).SelectMany(d => World.All<Button>(d)).FirstOrDefault(b => b.IsVisible && b.Content as string == "Don't save"); if (no == null) return; press.Stop(); pressed = true; World.Click(no); };
        press.Start(); try { m.Close(); await ClosedAsync(w.Desk, m); } finally { press.Stop(); Dialog.Answer = stand; }
        await World.SettleAsync(100); suite.Check(pressed && FrameWindow.Returned == w.Main && w.Main.IsVisible && w.Main.WindowState != WindowState.Minimized, "after Don't save, the main window comes forward and is never minimised", $"pressed {pressed}, came forward: {FrameWindow.Returned?.GetType().Name ?? "nothing"}, main {w.Main.WindowState}");

        // Availability and the next shared free time.
        await using (var other = w.Service.Connect(Nadia)) await ((ICalendar)other).SaveEventAsync(new() { Account = Nadia, Id = "", Uid = "", Title = "School visit", Private = true, Start = At(day.AddHours(16), Dubai), End = At(day.AddHours(17.5), Dubai), TimeZone = Dubai }, SeriesScope.WholeSeries, false, default);
        m = await Fresh(); m.TitleBox.Text = "Cover choice"; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.UntilAsync(() => m.Availability.Suggestion != null, "a suggestion"); await m.Availability.Loading;
        suite.Check(m.Availability.NoteText.Contains("Nadia Khoury") && !m.Availability.NoteText.Contains("School"), "a busy colleague is named and the reason stays private", m.Availability.NoteText); await World.ShotAsync(m, Shot("event-busy"));
        World.Click(m.Availability.Next); await World.SettleAsync(200); await m.Availability.Loading; var free = At(m.StartDay.SelectedDate!.Value + m.StartTime.Value, Dubai); var busy = (await own.AvailabilityAsync(Sam, [Sam, Nadia], free, free.AddHours(1), default)).SelectMany(a => a.Value).Count(b => b.Start < free.AddHours(1) && b.End > free && b.Status != BusyStatus.Free);
        suite.Check(busy == 0 && free > At(day.AddHours(16), Dubai) && m.Availability.NoteText.StartsWith("Everyone is free"), "the suggested time is free in both calendars", free + " " + m.Availability.NoteText); reply(1); m.Close(); await ClosedAsync(w.Desk, m); reply(0);

        // A pattern set in the form.
        m = await Fresh(); m.TitleBox.Text = "Archive hour";
        await WithAsync<RepeatDialog>(() => World.Click(World.ById<Button>(m, "Event.Repeat")), async d => { d.Kind.SelectedIndex = 1; d.Every.Text = "2"; d.DayButton(day.AddDays(1).DayOfWeek).IsChecked = true; d.By.IsChecked = true; d.Until.SelectedDate = day.AddDays(20); await World.ShotAsync(d, Shot("dialog-repeat"));
            suite.Check(World.All<Border>(d.DayButton(day.AddDays(1).DayOfWeek)).Any(b => (b.Background as System.Windows.Media.SolidColorBrush)?.Color == Palette.Of("AccentFill")), "a chosen day takes Correspo's accent, not the one from Windows"); CalendarKit.Press(d, "Set"); });
        await World.ShotAsync(m, Shot("event-repeating")); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); var series = await Stored("Archive hour", 60);
        suite.Equal(string.Join(", ", new[] { 0, 1, 14, 15 }.Select(n => day.AddDays(n).ToString("d MMM"))), string.Join(", ", series.Select(e => CalendarTime.In(e.Start, book.Zone).ToString("d MMM"))), "every second week on two days until a date gives exactly those dates");
        reply(0); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, series[1])); suite.Check(!World.ById<Button>(m, "Event.Repeat").IsEnabled && m.StartDay.SelectedDate == day.AddDays(1), "“This occurrence” opens that date alone"); m.PlaceBox.Text = "Basement"; World.Click(m.SendButton); await ClosedAsync(w.Desk, m);
        series = await Stored("Archive hour", 60); suite.Equal(",Basement,,", string.Join(",", series.Select(e => e.Location)), "saving it changes one occurrence");
        reply(1); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, series[2])); reply(0); suite.Check(m.StartDay.SelectedDate == day && World.ById<Button>(m, "Event.Repeat").IsEnabled, "“The whole series” opens the series at its first date"); m.TitleBox.Text = "Archive hours"; World.Click(m.SendButton); await ClosedAsync(w.Desk, m);
        series = await Stored("Archive hours", 60); var changed = await Stored("Archive hour", 60); suite.Check(series.Count == 3 && changed is [{ Location: "Basement" }] && series.Concat(changed).All(e => e.Start.ToOffset(TimeSpan.FromHours(4)).Hour == 16), "a new title reaches the series, moves nothing, and leaves the occurrence changed by hand alone", string.Join("; ", series.Select(e => e.Start + e.Location)));

        // All day, private, reminder, show as.
        m = await Fresh(); m.TitleBox.Text = "إجازة"; m.AllDay.IsChecked = true; suite.Equal(FlowDirection.RightToLeft, m.TitleBox.FlowDirection, "an Arabic title is typed right to left"); m.EndDay.SelectedDate = day.AddDays(1); m.PrivateBox.IsChecked = true; m.ShowAsBox.SelectedIndex = (int)BusyStatus.OutOfOffice; m.ReminderBox.SelectedIndex = 8;
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); var leave = (await Stored("إجازة"))[0]; suite.Check(leave is { AllDay: true, Private: true, ShowAs: BusyStatus.OutOfOffice, ReminderMinutes: 1440 } && (leave.End - leave.Start).TotalDays == 2, "all day, private, out of office and the reminder are stored", leave.ToString());
        var item = book.Place(leave); suite.Check(item.Start == day && item.End == day.AddDays(2) && item.Banner, "an all-day event covers its own dates");
        m = await Fresh(); m.TitleBox.Text = "Kept through trouble"; w.Service.Faults.Offline = true; bool saved = await m.SaveAsync(); suite.Check(!saved && Says(m).Contains("Not saved.") && w.Desk.Windows.Contains(m), "when the mailbox can't be reached the window stays open and says it isn't saved", Says(m)); w.Service.Faults.Clear();
        suite.Check(await m.SaveAsync() && (await Stored("Kept through trouble")).Count == 1, "the same window then saves it once"); await ClosedAsync(w.Desk, m);
    }

    static async Task RemindersAsync(Suite suite, World w, CalendarView view, Func<string, string> Shot)
    {
        var book = view.Book; var r = book.Reminders; var now = book.Work.Clock.GetUtcNow(); const string near = "Call Rolf about plates", next = "Deliver the Cove proof";
        CalendarEvent Plan(string title, double minutes, string? link = null) => new() { Account = Sam, Id = "", Uid = "", Title = title, Location = "Studio 2", Start = now.AddMinutes(minutes), End = now.AddMinutes(minutes + 30), TimeZone = Dubai, ReminderMinutes = 15, OnlineMeetingUrl = link };
        async Task Look() { await World.SettleAsync(60); await r.CheckAsync(); await World.SettleAsync(120); }
        // What the practice calendar has due at this hour would stand above it.
        await Look(); if (r.Window is { } early) { World.Click(early.DismissAll.IsVisible ? early.DismissAll : early.Dismiss); await Look(); }
        await book.Provider!.SaveEventAsync(Plan(near, 10), SeriesScope.WholeSeries, false, default); await book.Provider.SaveEventAsync(Plan(next, 30, "https://meet.northline.example/join/cove-proof"), SeriesScope.WholeSeries, false, default); await World.SettleAsync(250);
        bool Has(string t) => r.Window?.Items.Any(i => i.Event?.Event.Title == t) == true; ListBoxItem Line(string t) => r.Window!.List.Items.OfType<ListBoxItem>().First(i => ((Reminder)i.Tag).Event?.Event.Title == t); void Only(string t) { r.Window!.List.SelectedItems.Clear(); Line(t).IsSelected = true; }
        await Look(); suite.Check(Has(near) && !Has(next) && !r.Window!.IsActive, "a reminder appears when it is due, without taking the keyboard"); w.Clock.Advance(TimeSpan.FromMinutes(16)); await Look(); suite.Check(Has(near) && Has(next), "the next one joins the same window when its time comes");
        suite.Check(System.Windows.Automation.AutomationProperties.GetName(Line(near)).Contains("Started 6 min ago"), "it says how long ago an event started", System.Windows.Automation.AutomationProperties.GetName(Line(near))); await World.ShotAsync(r.Window!, Shot("reminders"));
        // The commands of the reminder window: one line and one height at its normal size, with Join among them.
        double Top(FrameworkElement e) => e.TransformToAncestor(r.Window!).Transform(new(0, 0)).Y; var join = World.ById<Button>(r.Window!, "Reminder.Join");
        string Line6() { var all = new FrameworkElement[] { r.Window!.Dismiss, join, r.Window.Wait, r.Window.Snooze, r.Window.DismissAll }; r.Window.UpdateLayout(); return string.Join(", ", all.Where(c => !c.IsVisible || Math.Abs(Top(c) - Top(all[0])) > .5 || Math.Abs(c.ActualHeight - Metric.Command) > .5).Select(c => $"{System.Windows.Automation.AutomationProperties.GetName(c)} {(c.IsVisible ? Top(c) : -1)} {c.ActualHeight}")); }
        suite.Check(!join.IsVisible, "a reminder without a meeting link offers no Join"); Only(next); await World.SettleAsync(80);
        suite.Check(Line6() == "", "the reminder's five commands stand on one line at one height", Line6());
        await ToolBench.ShotsAsync(w, suite, r.Window!, "reminders");
        Only(near); r.Window!.Wait.SelectedIndex = 1; World.Click(r.Window.Snooze); await Look(); suite.Check(!Has(near) && Has(next), "Snooze puts off only the chosen one"); w.Clock.Advance(TimeSpan.FromMinutes(9)); await Look(); suite.Check(!Has(near), "it stays away for the time chosen"); w.Clock.Advance(TimeSpan.FromMinutes(2)); await Look(); suite.Check(Has(near), "and comes back after ten minutes");
        Only(near); var m = await EditorAsync(w.Desk, () => World.Click(World.ById<Button>(Line(near), "Reminder.Open"))); suite.Equal(near, m.TitleBox.Text, "a click on the event's name opens the event"); m.Close();
        Only(near); World.Click(r.Window!.Dismiss); await Look(); w.Clock.Advance(TimeSpan.FromMinutes(5)); await Look(); suite.Check(!Has(near) && Has(next), "Dismiss ends one reminder for good");
        r.Window!.Close(); await World.SettleAsync(150); suite.Check(r.Window == null, "the window closes"); w.Clock.Advance(TimeSpan.FromMinutes(6)); await Look(); suite.Check(Has(next), "closing it only puts reminders off for five minutes");
        var moved = (await book.Provider.EventsAsync(Sam, now, now.AddHours(2), default)).First(e => e.Title == next); await book.Provider.CancelEventAsync(Sam, moved.Id, null, SeriesScope.WholeSeries, false, null, default); await World.SettleAsync(400); await Look(); suite.Check(!Has(next), "a deleted event takes its reminder with it"); r.Window?.Close();
    }

    static async Task RoomAsync(Suite suite, World w, CalendarView view, Action<int> reply, Func<string, string> Shot)
    {
        var book = view.Book; await GoAsync(view, book.Today);
        // Targets and heights at the normal size.
        bool Full(FrameworkElement b) => b.ActualWidth >= Metric.IconButton - .5 && b.ActualHeight >= Metric.IconButton - .5; string Sized(FrameworkElement b) => $"{System.Windows.Automation.AutomationProperties.GetName(b)} {b.ActualWidth:0.#}x{b.ActualHeight:0.#}";
        var arrows = new[] { "Calendar.Previous", "Calendar.Next", "Calendar.Options", "Navigator.Previous", "Navigator.Next" }.Select(id => World.ById<Button>(view, id)).ToList();
        suite.Check(view.SideShown && arrows.All(b => b.IsVisible && Full(b)), "the calendar's arrows and its options button are full-size icon buttons", string.Join(", ", arrows.Select(Sized)));
        var row = new FrameworkElement[] { World.ById<Button>(view, "Calendar.Previous"), World.ById<Button>(view, "Calendar.Next"), World.ById<Button>(view, "Calendar.Title"), view.Selector };
        suite.Check(row.All(c => c.IsVisible && Math.Abs(c.ActualHeight - Metric.Command) < .5), "the arrows, the date and the view choice are one height", string.Join(", ", row.Select(Sized)));
        var form = await EditorAsync(w.Desk, () => book.New(w.Main, book.Today.AddDays(1).AddHours(10), book.Today.AddDays(1).AddHours(11))); await World.SettleAsync(200);
        var fields = new FrameworkElement[] { form.StartDay, form.StartTime, form.EndTime, form.ReminderBox, form.ShowAsBox };
        suite.Check(fields.All(f => f.IsVisible && Math.Abs(f.ActualHeight - Metric.Field) < .5), "the date, the times and the lists of the event form are one height", string.Join(", ", fields.Select(Sized)));
        World.Click(form.LinkButton); await World.SettleAsync(150); var unlink = World.ById<Button>(form, "Event.RemoveLink");
        suite.Check(form.Link != null && unlink.IsVisible && Full(unlink), "the button that removes the meeting link is a full-size icon button", Sized(unlink));
        World.Click(unlink); await World.SettleAsync(100); suite.Check(form.Link == null && !unlink.IsVisible, "and it takes the link away again");
        reply(1); form.Close(); await ClosedAsync(w.Desk, form); reply(0);
        static bool Inside(FrameworkElement part, FrameworkElement whole) { if (!part.IsVisible) return true; var r = part.TransformToAncestor(whole).TransformBounds(new(0, 0, part.ActualWidth, part.ActualHeight)); return r.Left >= -1 && r.Top >= -1 && r.Right <= whole.ActualWidth + 1 && r.Bottom <= whole.ActualHeight + 1; }
        string Outside() => string.Join(", ", new[] { "Calendar.Today", "Calendar.Previous", "Calendar.Next", "Calendar.Title", "Calendar.Options", "Calendar.ViewMenu" }.Where(id => { var b = World.ById<Button>(view, id); var next = World.ById<Button>(view, "Calendar.Options"); return b.Visibility == Visibility.Visible && (!Inside(b, view) || id == "Calendar.Title" && b.TransformToAncestor(view).Transform(new(b.ActualWidth, 0)).X > next.TransformToAncestor(view).Transform(new(0, 0)).X + 1); }));
        bool Whole() { var b = World.ById<Button>(view, "Calendar.Title"); return b.ActualWidth + .5 >= ((StackPanel)b.Content).Children.OfType<FrameworkElement>().Sum(c => c.ActualWidth + c.Margin.Left + c.Margin.Right) + b.Padding.Left + b.Padding.Right; }
        double width = w.Main.Width, height = w.Main.Height; w.Main.Width = w.Main.MinWidth; w.Main.Height = w.Main.MinHeight; await LoadedAsync(view); await World.SettleAsync(200);
        suite.Check(Outside() == "" && Whole() && view.Hours.Scroll.ViewportHeight > 80, "at the smallest window every control is inside and hours are visible", Outside() + " " + view.Hours.Scroll.ViewportHeight); await World.ShotAsync(w.Main, Shot("calendar-small"));
        w.Main.Width = width; w.Main.Height = height; FrameWindow.ForcedTextScale = 2; w.Main.Rescale(); await LoadedAsync(view); await World.SettleAsync(200); suite.Check(Outside() == "" && Whole(), "at 200% text every control is inside", Outside()); await World.ShotAsync(w.Main, Shot("calendar-200"));
        var m = await EditorAsync(w.Desk, () => book.New(w.Main, book.Today.AddDays(1).AddHours(10), book.Today.AddDays(1).AddHours(11))); m.Width = 700; m.Height = 620; await World.SettleAsync(300); suite.Check(Inside(m.SendButton, (FrameworkElement)m.Content) && m.Editor!.ActualHeight >= 48, "the event window works at 200% text", m.Editor!.ActualHeight.ToString()); await World.ShotAsync(m, Shot("event-200"));
        {
            // The form above the description has to scroll here. At rest it ends between two lines of fields: the rule under it runs through no field and no label.
            var parts = World.All<Control>(m.Form).Cast<FrameworkElement>().Concat(World.All<TextBlock>(m.Form)).Where(c => c.IsVisible && c.ActualHeight > 0).Select(c => c.TransformToAncestor(m.FormView).TransformBounds(new(0, 0, c.ActualWidth, c.ActualHeight))).ToList(); double end = m.FormView.ViewportHeight;
            var through = parts.Where(r => r.Top < end - 0.5 && r.Bottom > end + 0.5).ToList();
            suite.Check(m.FormView.ScrollableHeight > 0.5 && parts.Count(r => r.Bottom <= end + 0.5) >= 4 && through.Count == 0, "and the form above it ends between two lines of fields: no field and no label is cut through at rest", $"view {end:0.#}; cut through {string.Join(", ", through.Select(r => $"{r.Top:0}-{r.Bottom:0}"))}");
        }
        var above = World.All<ScrollViewer>((DependencyObject)m.Content).First(s => s.Parent is DockPanel); var sheet = (DockPanel)above.Parent;
        suite.Check(m.Editor!.ActualHeight >= 55.5, "and the description keeps two lines of its own there", $"description {m.Editor!.ActualHeight:0.#}, form {above.ActualHeight:0.#} of at most {above.MaxHeight:0.#}, page {sheet.ActualHeight:0.#}, above the form {sheet.Children.OfType<FrameworkElement>().TakeWhile(c => c != above).Sum(c => c.ActualHeight + c.Margin.Top + c.Margin.Bottom):0.#}"); m.Close();
        FrameWindow.ForcedTextScale = null; w.Main.Rescale(); await LoadedAsync(view);
    }

    static async Task RestartAsync(Suite suite, string profile, Func<string, string> Shot)
    {
        CalendarReminders.Automatic = true; await using var w = await World.OpenAsync(suite, "calendar", profile, p => p.Theme = "Dark"); var view = await CalendarAsync(w); var book = view.Book;
        suite.Check(view.Mode == CalendarMode.WorkWeek && view.Range.First.DayOfWeek == DayOfWeek.Sunday && book.State.Week == WeekChoice.SundayToThursday, "the view and the working week are remembered");
        await World.SettleAsync(300); suite.Check(book.Reminders.Window?.Items.Any(i => i.Event?.Event.Title == "Call Rolf about plates") != true, "a dismissed reminder stays dismissed after a restart"); await World.ShotAsync(w.Main, Shot("calendar-recovery-dark"));
        var open = World.All<Button>(view.Kept).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Open"); var m = await EditorAsync(w.Desk, () => World.Click(open));
        suite.Check(m.TitleBox.Text == "Half-written plan" && (await m.Editor!.HtmlAsync()).Contains("Ask about paper"), "an unfinished event comes back after the program ended"); World.Click(m.SendButton); await ClosedAsync(w.Desk, m);
        suite.Check((await book.Provider!.EventsAsync(Sam, book.Work.Now, book.Work.Now.AddDays(80), default)).Count(e => e.Title == "Half-written plan" && e.BodyHtml.Contains("Ask about paper")) == 1 && UnsavedEvent.All(book.Work).Count == 0, "saving it puts it in the calendar once and clears the copy"); book.Reminders.Window?.Close();
    }
}
