using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.CalendarInvites;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>
/// The field for a time, wherever one is asked for: opened with a real key, chosen from with a real key and a real click. And what Ctrl+S does in a meeting.
/// Before, these checks gave the field its text and called its reading, so nobody saw what opening the list did to it.
/// </summary>
class MeetingTimeChecks : IChecks
{
    public virtual string Area => "Meeting times";
    protected virtual Hours Form => Hours.TwentyFour;
    public int Minimum => 45;
    public int Order => 602;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    static TextBox Field(TimeBox t) => (object)t as TextBox ?? World.All<TextBox>(t).First();
    /// <summary>The rows of the list that is open now, wherever Windows put it.</summary>
    static List<ListBoxItem> Rows() => [.. PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.CheckAccess() && s.RootVisual is not (null or Window)).SelectMany(s => World.All<ListBoxItem>(s.RootVisual!)).Where(i => i.IsVisible && CalendarTime.Read(Says(i)) != null)];
    static bool Half => DayClock.Now == Hours.Twelve;
    /// <summary>A time as the other clock writes it. No text may have one.</summary>
    static bool Wrong(string text) => Regex.IsMatch(text, Half ? @"\b\d\d?:\d\d\b(?!:|\s?[AP]M)" : @"\d\s?[AP]M");
    static string Says(ListBoxItem i) => i.Content as string ?? string.Concat(World.All<TextBlock>(i).Select(t => t.Text));
    static bool InSight(ListBoxItem i) { for (DependencyObject? at = i; at != null; at = System.Windows.Media.VisualTreeHelper.GetParent(at)) if (at is ScrollViewer v) { double y = i.TranslatePoint(new(), v).Y; return y > -1 && y + i.ActualHeight < v.ActualHeight + 1; } return true; }
    static string Clock(double hours) => (DateTime.Today + TimeSpan.FromHours(hours)).ToString(Half ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
    static bool Is(TimeBox t, double hours) => t.Text == Clock(hours) && t.Value == TimeSpan.FromHours(hours) && t.Valid;
    static string Now(TimeBox t) => $"“{t.Text}” {t.Value} {(t.Valid ? "" : "invalid ")}{(t.IsDropDownOpen ? "open" : "")}";

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + (Form == Hours.Twelve ? "-12" : "") + ".png"); int answer = 0;
        try
        {
            Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
            await using var w = await World.OpenAsync(suite, "times", prefs: p => { p.Theme = "Light"; p.Hours = Form; }); var view = await CalendarAsync(w); await using var nadia = await Colleague.SitAsync(suite, w, Nadia); var day = NextMonday(view.Book.Today).AddDays(14);
            await FieldsAsync(suite, w, view, nadia, day, Shot); await TypedAsync(suite, w, view, day); await TextsAsync(suite, w, view, nadia, day, Shot); await KeepAsync(suite, w, view, nadia, day, v => answer = v, Shot); await RepliesAsync(suite, w, Shot);
        }
        finally { Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    /// <summary>The same walk through the field in the three places that have it.</summary>
    static async Task FieldsAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Func<string, string> Shot)
    {
        var book = view.Book; var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9.25), day.AddHours(10)));
        await WalkAsync(suite, "Start of a meeting", m.StartTime, () => m.IsVisible);
        m.StartTime.Take(Clock(9.25)); m.EndTime.Take(Clock(10)); await World.SettleAsync(60); World.Key(Field(m.StartTime), Key.F4); await World.SettleAsync(150); await World.ShotAsync(m, Shot("time-list-window"));
        if (Rows() is { Count: > 0 } rows) { if (PresentationSource.FromVisual(rows[0])?.RootVisual is FrameworkElement root) FoundationChecks.Save(FoundationChecks.Drawn(root, 2), Shot("time-list")); Tap(rows.First(r => CalendarTime.Read(Says(r)) == new TimeOnly(11, 0))); }
        await World.SettleAsync(120); suite.Check(Is(m.StartTime, 11) && Is(m.EndTime, 11.75), "a start chosen from the list takes the end along", $"{Now(m.StartTime)} {Now(m.EndTime)}");
        await WalkAsync(suite, "End of a meeting", m.EndTime, () => m.IsVisible); m.Abandon(); await ClosedAsync(w.Desk, m);

        // Somebody else's meeting, and an email that goes out later.
        m = await EditorAsync(nadia.Desk, () => CalendarBook.For(nadia.Desk).New(nadia.Stage, day.AddHours(9.25), day.AddHours(10))); m.TitleBox.Text = "Type samples"; m.Required.Add([new("Sam Haddad", Sam)]); World.Click(m.SendButton); await ClosedAsync(nadia.Desk, m);
        await GoAsync(view, day); await World.UntilAsync(() => Find(view, "Type samples") != null, "the invitation"); var theirs = Block(view, "Type samples").Item.Event;
        await WithAsync<ProposeDialog>(() => _ = book.ProposeAsync(w.Main, theirs), async d =>
        {
            await WalkAsync(suite, "Another time for a meeting", d.From, () => d.IsVisible); if (!d.IsVisible) return;
            // The answer about the others arrives and the form grows.
            d.From.Focus(); World.Key(Field(d.From), Key.F4); await World.SettleAsync(120); d.Comment.MinHeight += 24; await World.SettleAsync(120); suite.Check(d.From.IsDropDownOpen, "Another time for a meeting: the list stays open while the form grows"); World.Key(Field(d.From), Key.Escape); await World.SettleAsync(80);
            suite.Check(!Wrong(Texts(d)), "Another time for a meeting: every time in the window is on the clock that was chosen", Texts(d)); await World.ShotAsync(d, Shot("dialog-propose-times")); d.Close();
        });
        await WithAsync<SendTimeDialog>(() => _ = SendTimeDialog.Ask(w.Main, Sam, null), async d =>
        {
            d.Day.SelectedDate = book.Today.AddDays(2); await WalkAsync(suite, "Schedule send", d.Time, () => d.IsVisible); if (!d.IsVisible) return;
            d.Time.Take(Clock(21.5)); await World.SettleAsync(60); suite.Check(Texts(d).Contains($"at {Clock(21.5)}."), "Schedule send: the sentence under the field has the same clock as the field", Texts(d)); await World.ShotAsync(d, Shot("dialog-schedule-times")); d.Close();
        });
    }

    /// <summary>The period of automatic replies has the same field.</summary>
    static async Task RepliesAsync(Suite suite, World w, Func<string, string> Shot)
    {
        var p = await ToolBench.OpenAsync<PreferencesWindow>(() => Tools.AutomaticReplies(w.Main)); await World.UntilAsync(() => p.Replies != null, "the page"); var page = p.Replies!; await page.Ready; ToolBench.Pick(page.Mode, (int)AutoReplyMode.Scheduled); await World.SettleAsync(250);
        await WalkAsync(suite, "Automatic replies", page.Start.Time, () => p.IsVisible); if (p.IsVisible) { page.End.Time.Take(Clock(21.5)); await World.SettleAsync(60); await World.ShotAsync(p, Shot("replies-times")); page.Forget(); p.Close(); } await ToolBench.ClosedAsync(p);
    }

    static async Task WalkAsync(Suite suite, string where, TimeBox t, Func<bool> open)
    {
        void Check(bool ok, string id) => suite.Check(ok, $"{where}: {id}", Now(t));
        void Press(Key key) => World.Key(Field(t), key);
        async Task Open() { Press(Key.F4); await World.SettleAsync(150); }
        async Task Set(double hours) { t.Take(Clock(hours)); await World.SettleAsync(60); }
        t.ApplyTemplate(); Window.GetWindow(t)!.Activate(); Field(t).Focus(); await Set(9.25); int told = 0; void Heard() => told++; t.Changed += Heard;
        await Open(); var rows = Rows(); Check(t.IsDropDownOpen && rows.Count > 5 && Is(t, 9.25), "opening the list leaves 9:15 as it is");
        Check(rows.FirstOrDefault(r => CalendarTime.Read(Says(r)) == new TimeOnly(9, 0)) is { } near && InSight(near) && rows.All(r => Regex.IsMatch(Says(r), Half ? @"^\d\d?:\d\d [AP]M$" : @"^\d\d:\d\d$")), "it opens at the nearest time, with every row on the clock that was chosen");
        Press(Key.Escape); await World.SettleAsync(100); Check(!t.IsDropDownOpen && Is(t, 9.25) && told == 0 && open(), "Esc closes the list and nothing else"); if (!open()) { t.Changed -= Heard; return; }
        await Open(); if (Rows().FirstOrDefault(r => CalendarTime.Read(Says(r)) == new TimeOnly(10, 30)) is { } wanted) Tap(wanted); await World.SettleAsync(100); Check(!t.IsDropDownOpen && Is(t, 10.5) && told == 1, "a click on 10:30 leaves 10:30 in the field");
        await Open(); Press(Key.Down); Press(Key.Down); await World.SettleAsync(60); Press(Key.Enter); await World.SettleAsync(100); Check(!t.IsDropDownOpen && Is(t, 11.5) && open(), "two steps down and Enter leave 11:30");
        await Open(); Press(Key.Up); await World.SettleAsync(60); Press(Key.Escape); await World.SettleAsync(100); Check(!t.IsDropDownOpen && Is(t, 11.5) && open(), "Esc after a step puts the time back"); if (!open()) { t.Changed -= Heard; return; }
        await Set(9.25); Press(Key.Down); await World.SettleAsync(60); Check(!t.IsDropDownOpen && Is(t, 9.5), "Down goes to the next half hour"); Press(Key.Up); Press(Key.Up); await World.SettleAsync(60); Check(Is(t, 8.5), "and Up to the one before");
        await Set(23.75); Press(Key.Down); await World.SettleAsync(60); Check(Is(t, 23.75), "Down doesn't go past midnight"); await Set(1 / 6d); Press(Key.Up); Press(Key.Up); await World.SettleAsync(60); Check(Is(t, 0), "nor Up"); t.Changed -= Heard;
    }

    static async Task TypedAsync(Suite suite, World w, CalendarView view, DateTime day)
    {
        var m = await EditorAsync(w.Desk, () => view.Book.New(w.Main, day.AddHours(13), day.AddHours(14))); m.Activate(); var wrong = new List<string>();
        // On the 12-hour clock a time without AM or PM stays in the half of the day the field was in. That is written out in the area "Hours".
        foreach (var (typed, hours) in new[] { ("9", 9d), ("915", 9.25), ("9:15", 9.25), ("9.15", 9.25), ("0915", 9.25), ("21:30", 21.5), ("2130", 21.5), ("9:15 pm", 21.25), ("9 PM", 21), ("12am", 0), ("٩:١٥", 9.25) })
        {
            m.StartTime.Take(Clock(Half ? 10 : 13)); m.StartTime.Focus(); await World.SettleAsync(30); await TypeAsync(Field(m.StartTime), typed); m.TitleBox.Focus(); await World.SettleAsync(60); if (!Is(m.StartTime, hours)) wrong.Add($"{typed} → {Now(m.StartTime)}");
        }
        suite.Check(wrong.Count == 0, "9, 915, 9:15, 9.15, 0915, 21:30, 2130, 9:15 pm, 9 PM, 12am and Arabic digits are all read when the field is left", string.Join("; ", wrong));
        // A few letters with the list open, then away with Tab.
        m.StartTime.Take(Clock(9.25)); m.StartTime.Focus(); World.Key(Field(m.StartTime), Key.F4); await World.SettleAsync(120); await TypeAsync(Field(m.StartTime), "16:20"); suite.Check(m.StartTime.Text == "16:20", "typing with the list open writes what is typed", Now(m.StartTime));
        m.TitleBox.Focus(); await World.SettleAsync(120); suite.Check(!m.StartTime.IsDropDownOpen && Is(m.StartTime, 16 + 1 / 3d), "and leaving the field takes it and closes the list", Now(m.StartTime));
        m.StartTime.Focus(); await TypeAsync(Field(m.StartTime), "later"); m.TitleBox.Focus(); await World.SettleAsync(60); suite.Check(m.StartTime.Text == "later" && !m.StartTime.Valid && m.StartTime.Value == new TimeSpan(16, 20, 0), "what isn't a time stays and is marked", Now(m.StartTime));
        m.StartTime.Focus(); World.Key(Field(m.StartTime), Key.Escape); await World.SettleAsync(80); suite.Check(m.IsVisible && Is(m.StartTime, 16 + 1 / 3d), "and Esc in the field brings the time back and leaves the window open", Now(m.StartTime));
        // Round midnight, and the wheel over the field.
        string Times() => $"{m.StartDay.SelectedDate:d MMM} {m.StartTime.Value:hh\\:mm} to {m.EndDay.SelectedDate:d MMM} {m.EndTime.Value:hh\\:mm}"; string On(int from, string start, int to, string end) => $"{day.AddDays(from):d MMM} {start} to {day.AddDays(to):d MMM} {end}";
        m.StartTime.Take(Clock(22.5)); m.EndTime.Take(Clock(23.5)); await World.SettleAsync(60); m.StartTime.Take(Clock(23.5)); await World.SettleAsync(60); suite.Equal(On(0, "23:30", 1, "00:30"), Times(), "an hour from 23:30 ends at 00:30 on the next day"); suite.Check(m.EndDay.IsVisible, "and the window shows that day");
        m.StartTime.Take(Clock(9)); await World.SettleAsync(60); suite.Equal(On(0, "09:00", 0, "10:00"), Times(), "moved back, it is an hour on one day again"); m.StartTime.Take(Clock(11.25)); await World.SettleAsync(60); suite.Equal(On(0, "11:15", 0, "12:15"), Times(), "a start behind the end takes the end along");
        m.EndTime.Take(Clock(11.25)); await World.SettleAsync(60); suite.Equal(On(0, "11:15", 0, "11:15"), Times(), "an end at the start isn't a meeting of 24 hours"); m.EndTime.Take(Clock(12)); await World.SettleAsync(60); suite.Equal(On(0, "11:15", 0, "12:00"), Times(), "and the next end is on the same day");
        m.StartTime.Focus(); foreach (int turn in new[] { -120, 120, 120 }) { var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, turn) { RoutedEvent = UIElement.PreviewMouseWheelEvent }; Field(m.StartTime).RaiseEvent(wheel); if (!wheel.Handled) Field(m.StartTime).RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, turn) { RoutedEvent = UIElement.MouseWheelEvent }); }
        await World.SettleAsync(60); suite.Equal(On(0, "11:15", 0, "12:00"), Times(), "the wheel over the field changes nothing");
        if (w.Desk.Windows.Contains(m)) { m.Abandon(); await ClosedAsync(w.Desk, m); }
    }

    static async Task TextsAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Func<string, string> Shot)
    {
        // Made in London, seen in Dubai, with two people whose day shows under it.
        var m = await EditorAsync(w.Desk, () => view.Book.New(w.Main, day.AddHours(15), day.AddHours(16))); m.Zone = CalendarTime.Zone("Europe/London")!; m.TitleBox.Text = "Evening call"; m.Required.Add([new("Nadia Khoury", Nadia), new("Priya Raman", Priya)]); await World.SettleAsync(700); await m.Availability.Loading; await World.SettleAsync(100);
        var said = Texts(m); suite.Check(m.OtherZoneText.Length > 0 && !Wrong(said), "every time in the window of an invitation is on the clock that was chosen", said); await World.ShotAsync(m, Shot("event-times")); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        suite.Check(view.Pane.Shown.Any(b => b.Spoken.Contains(':')) && !view.Pane.Shown.Any(b => Wrong(b.Spoken)), "and the calendar has the same clock", string.Join("; ", view.Pane.Shown.Take(3).Select(b => b.Spoken)));
        var hers = (await nadia.Calendar.EventByUidAsync(Nadia, Block(view, "Evening call").Item.Event.Uid, null, default))!; m = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, hers, SeriesScope.WholeSeries)); suite.Check(!Wrong(Texts(m)), "so has the window of somebody who is invited", Texts(m)); m.Close(); await ClosedAsync(nadia.Desk, m);
    }

    static async Task KeepAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Action<int> answer, Func<string, string> Shot)
    {
        const string title = "Binding samples"; var book = view.Book; async Task<CalendarEvent?> There() => (await book.Provider!.EventsAsync(Sam, new(day.AddDays(-1)), new(day.AddDays(3)), default)).FirstOrDefault(e => e.Title.StartsWith(title, StringComparison.Ordinal));
        int Told() => Mails(w, Nadia, title) + Mails(w, Nadia, "Updated: " + title);
        async Task Save(MeetingWindow on) { on.Press(Key.S, ModifierKeys.Control); await World.SettleAsync(700); }
        // An event nobody else is in: its button says Save, and so does Ctrl+S.
        var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddDays(1).AddHours(9), day.AddDays(1).AddHours(10))); m.TitleBox.Text = title; await World.SettleAsync(40); await Save(m); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        suite.Check(await There() is { Attendees.Count: 0 } && book.Drafts.Count == 0, "Ctrl+S puts an event nobody else is in into the calendar, as its button does");
        // With somebody in it, it is an invitation from then on.
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); m.Required.Add([new("Nadia Khoury", Nadia)]); await World.SettleAsync(40); await Save(m);
        suite.Check(w.Desk.Windows.Contains(m) && m.IsVisible && await There() is { Attendees.Count: 0 } && Told() == 0, "as soon as somebody is invited to it, Ctrl+S sends nothing", $"{Told()} sent"); if (!w.Desk.Windows.Contains(m)) return;
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check(await There() is { Attendees.Count: 1 } && Told() == 1 && book.Drafts.Count == 0, "Send sends it, and nothing is kept any more");

        // A meeting people are in already.
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); int sent = Mails(w, Nadia, "Updated: " + title); m.PlaceBox.Text = "Studio 4"; m.StartTime.Take(Clock(11)); await World.SettleAsync(40); await Save(m);
        suite.Check(w.Desk.Windows.Contains(m) && m.IsVisible && Mails(w, Nadia, "Updated: " + title) == sent && (await There())!.Location == "", "Ctrl+S in a meeting that is in the calendar sends nothing to anyone", $"{Mails(w, Nadia, "Updated: " + title) - sent} sent, {m.StateText}"); if (!w.Desk.Windows.Contains(m)) return;
        suite.Check(m.StateText == "Kept on this PC, not sent" && !m.Dirty, "it says that the changes are kept on this PC and not sent", m.StateText); await World.ShotAsync(m, Shot("event-kept"));
        m.Close(); await World.SettleAsync(200); suite.Check(!w.Desk.Windows.Contains(m), "then it closes without a question", string.Join("; ", Dialog.Asked)); await LoadedAsync(view);
        suite.Check(view.Pane.Shown.Count(b => b.Item.Event.Title == title) == 1 && Block(view, title).Item.Start == day.AddDays(1).AddHours(9), "the calendar shows the meeting once, where it is for everyone");
        suite.Check(Block(view, title) is { TitleText: "Changes not sent: " + title } marked && marked.Spoken.Contains("not sent") && UnsavedEvent.All(book.Work, true).Any(d => d.Event.Known && d.Event.Now.Title == title), "and the meeting itself says that something in it was not sent, from what lies on the disk", Block(view, title).TitleText); await World.ShotAsync(w.Main, Shot("calendar-not-sent"));
        suite.Check(Texts(view.DraftRows) is var listed && listed.Contains(Clock(11) + ", not sent") && !Wrong(listed), "the list of what was not sent has the clock of the invitations", Texts(view.DraftRows));
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); suite.Check(m.PlaceBox.Text == "Studio 4" && Is(m.StartTime, 11) && Texts(m.Bars).Contains("not sent"), "opened again, it has the changes and says that they were not sent", $"{m.PlaceBox.Text} {Now(m.StartTime)} {Texts(m.Bars)}"); await World.ShotAsync(m, Shot("event-kept-again"));
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check(Mails(w, Nadia, "Updated: " + title) == sent + 1 && (await There()) is { Location: "Studio 4" } && book.Drafts.Count == 0, "Send update sends them once, and nothing is kept any more", $"{Mails(w, Nadia, "Updated: " + title) - sent}");
        suite.Equal(title, Block(view, title).TitleText, "once it is sent, the meeting says nothing of it any more");
        // The question before a proposed time is taken over sends an update too.
        Dialog.Asked.Clear(); answer(1); await book.AcceptProposalAsync(w.Main, Block(view, title).Item.Event, new(day.AddDays(1).AddHours(14.5)), new(day.AddDays(1).AddHours(15.5))); answer(0);
        suite.Check(string.Join("; ", Dialog.Asked) is var question && question.Contains($"{Clock(14.5)}–{Clock(15.5)}") && !Wrong(question), "the question before the meeting moves to a proposed time has the clock of the invitations", string.Join("; ", Dialog.Asked));
        // The other way: thrown away.
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); m.PlaceBox.Text = "Nowhere"; await World.SettleAsync(40); await Save(m); m.Close(); await World.SettleAsync(200); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event));
        World.Click(World.ById<Button>(m.Bars, "Bar.Discard them")); await World.SettleAsync(400); m = w.Desk.Windows.OfType<MeetingWindow>().Last(); suite.Check(m.PlaceBox.Text == "Studio 4" && !m.Dirty && book.Drafts.Count == 0, "thrown away, the window shows the meeting as it is", m.PlaceBox.Text); m.Close(); await ClosedAsync(w.Desk, m);
        // An answer window has only the person's own settings, and saving those tells nobody.
        var hers = (await nadia.Calendar.EventByUidAsync(Nadia, Block(view, title).Item.Event.Uid, null, default))!; m = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, hers, SeriesScope.WholeSeries)); int mine = Mails(w, Sam, title); m.ReminderBox.SelectedIndex = 2; await World.SettleAsync(40); m.Press(Key.S, ModifierKeys.Control); await ClosedAsync(nadia.Desk, m);
        suite.Check((await nadia.Calendar.EventByUidAsync(Nadia, hers.Uid, null, default))!.ReminderMinutes == 5 && Mails(w, Sam, title) == mine, "in somebody else's meeting Ctrl+S saves one's own reminder and tells nobody");
    }
}

/// <summary>The same walk with "2:30 PM" in place of "14:30".</summary>
sealed class MeetingTimeHalfChecks : MeetingTimeChecks
{
    public override string Area => "Meeting times, 12-hour";
    protected override Hours Form => Hours.Twelve;
}
