using System.IO;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using static Correspo.Verify.CalendarInvites;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>
/// A meeting that somebody changes elsewhere while it is open here. The phone is the same mailbox on another device, on the same service.
/// What is sent is what the person changed, whoever hears of it is said before, and nothing that was changed elsewhere is lost without a question.
/// </summary>
sealed class MeetingChangesChecks : IChecks
{
    public string Area => "Meeting changes";
    public int Minimum => 33;
    public int Order => 604;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try
        {
            await using var w = await World.OpenAsync(suite, "changes", prefs: p => p.Theme = "Light"); var view = await CalendarAsync(w); await using var nadia = await Colleague.SitAsync(suite, w, Nadia); await using var phone = await Colleague.SitAsync(suite, w, Sam);
            var day = NextMonday(view.Book.Today).AddDays(14); await GoAsync(view, day);
            await WindowAsync(suite, w, view, phone.Calendar, day, v => answer = v); await PeopleAsync(suite, w, view, phone.Calendar, day.AddDays(1), v => answer = v); await OwnAsync(suite, w, view, phone.Calendar, day.AddDays(2)); await SeriesAsync(suite, w, view, phone.Calendar, nadia.Calendar, day.AddDays(3), v => answer = v); Zone(suite, w);
        }
        finally { Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static CalendarEvent Plan(CalendarView view, string title, DateTime start, params string[] who) => new()
    {
        Account = Sam, Id = "", Uid = "", Title = title, Start = CalendarTime.At(start, view.Book.Zone), End = CalendarTime.At(start.AddHours(1), view.Book.Zone), TimeZone = CalendarTime.Iana(view.Book.Zone), Attendees = [.. who.Select(p => new Attendee(new(p.Split('@')[0], p), false, ResponseStatus.NotResponded))]
    };
    static int Told(World w, string who, string title) => Mails(w, who, title) + Mails(w, who, "Updated: " + title) + Mails(w, who, "Cancelled: " + title);
    static async Task<CalendarEvent> Now(ICalendar c, CalendarEvent e, DateTimeOffset? at = null) => await c.EventByUidAsync(e.Account, e.Uid, at, default) ?? throw new InvalidOperationException("It's gone: " + e.Title);
    static string Asked() => string.Join("; ", Dialog.Asked);
    static async Task SendAsync(MeetingWindow m) { Dialog.Asked.Clear(); await World.SettleAsync(60); World.Click(m.SendButton); await World.SettleAsync(700); }

    /// <summary>The window is open here while the phone changes the meeting.</summary>
    static async Task WindowAsync(Suite suite, World w, CalendarView view, ICalendar phone, DateTime day, Action<int> answer)
    {
        var book = view.Book; const string title = "Cover review", better = "Cover review with samples"; var e = await phone.SaveEventAsync(Plan(view, title, day.AddHours(10), Nadia, Priya), SeriesScope.WholeSeries, true, default); await LoadedAsync(view);
        Task<MeetingWindow> Open() => EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, e)); async Task<CalendarEvent> Phone(Func<CalendarEvent, CalendarEvent> change, bool few = false) => await phone.SaveEventAsync(change(await Now(phone, e)), SeriesScope.WholeSeries, true, default, few);
        DateTimeOffset At(double hour) => CalendarTime.At(day.AddHours(hour), book.Zone); int Everyone() => Told(w, Nadia, title);

        // Different things on both sides.
        var m = await Open(); await Phone(x => x with { Attendees = [.. x.Attendees, new(new("Tom Ellery", Tom), true, ResponseStatus.NotResponded)] }, true); await Phone(x => x with { Location = "Room 9" });
        m.TitleBox.Text = better; await SendAsync(m); var now = await Now(phone, e);
        suite.Check(now.Title == better && Asked() == "", "a new title is sent without a question when something else was changed elsewhere", $"{now.Title} {Asked()}");
        suite.Check(now.Attendees.Any(a => a.Address.Same(Tom) && a.Optional) && now.Attendees.Count == 3, "whoever was invited elsewhere in the meantime stays invited", string.Join(", ", now.Attendees.Select(a => a.Address.Address)));
        suite.Check(Mails(w, Tom, "Cancelled: ") == 0, "and gets no cancellation"); suite.Equal("Room 9", now.Location, "the room that was changed elsewhere stays"); await LoadedAsync(view);

        // The same thing on both sides.
        m = await Open(); await Phone(x => x with { Start = At(14), End = At(15) }); int sent = Everyone(); m.StartTime.Take("15:00"); answer(2); await SendAsync(m); now = await Now(phone, e);
        suite.Check(Asked().Contains("14:00") && Asked().Contains("15:00"), "a time that was changed elsewhere too is asked about first, with both times", Asked());
        suite.Check(now.Start == At(14) && Everyone() == sent && w.Desk.Windows.Contains(m) && m.IsVisible && m.StartTime.Text == "15:00", "backing out sends nothing and leaves everything in the window", $"{now.Start} {Everyone() - sent} sent"); if (!w.Desk.Windows.Contains(m)) m = await Open();
        answer(1); await SendAsync(m); now = await Now(phone, e); suite.Check(now.Start == At(14) && Everyone() == sent && !w.Desk.Windows.Contains(m), "keeping the other time sends nothing when nothing else was changed", $"{now.Start} {Everyone() - sent} sent {Asked()}"); await LoadedAsync(view);
        m = w.Desk.Windows.Contains(m) ? m : await Open(); await Phone(x => x with { Start = At(16), End = At(17), Location = "Room 2" }); sent = Everyone(); m.StartTime.Take("11:00"); m.PlaceBox.Text = "Room 9"; answer(0); await SendAsync(m); now = await Now(phone, e);
        suite.Check(now.Start == At(11) && now.End == At(12) && Everyone() == sent + 1, "using one's own sends it, once", $"{now.Start} {Everyone() - sent} sent {Asked()}"); suite.Equal("Room 2", now.Location, "a field that was not changed here is not written back"); await LoadedAsync(view);
        m = await Open(); await Phone(x => x with { Location = "Studio 5" }); m.PlaceBox.Text = "Studio 5"; await SendAsync(m); suite.Check(Asked() == "" && !w.Desk.Windows.Contains(m), "the same change on both sides is no question", Asked()); await LoadedAsync(view);

        // Taken off elsewhere, and seen here still.
        m = await Open(); await Phone(x => x with { Attendees = [.. x.Attendees.Where(a => !a.Address.Same(Tom))] }, true); int tom = Told(w, Tom, title); m.TitleBox.Text = title; await SendAsync(m); now = await Now(phone, e); suite.Check(now.Attendees.Count == 2 && Told(w, Tom, title) == tom, "somebody taken off elsewhere isn't invited again", string.Join(", ", now.Attendees.Select(a => a.Address.Address)));
    }

    /// <summary>Who hears of it.</summary>
    static async Task PeopleAsync(Suite suite, World w, CalendarView view, ICalendar phone, DateTime day, Action<int> answer)
    {
        var book = view.Book; const string title = "Paper samples"; var e = await phone.SaveEventAsync(Plan(view, title, day.AddHours(10), Nadia, Priya), SeriesScope.WholeSeries, true, default); await LoadedAsync(view); int Others() => Told(w, Nadia, title) + Told(w, Priya, title);
        Task<MeetingWindow> Open() => EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, e));
        var m = await Open(); int before = Others(); m.Required.Add([new("Tom Ellery", Tom)]); m.ReminderBox.SelectedIndex = 2; m.PrivateBox.IsChecked = true; answer(0); await SendAsync(m); var now = await Now(phone, e);
        suite.Check(Asked().Contains("Who gets the update?"), "somebody added together with a new reminder: Correspo still asks who gets the update", Asked());
        suite.Check(Told(w, Tom, title) == 1 && Others() == before, "only the person added hears of it", $"{Told(w, Tom, title)} and {Others() - before}"); suite.Check(now is { ReminderMinutes: 5, Private: true } && now.Attendees.Count == 3, "and the reminder and the private mark are saved", $"{now.ReminderMinutes} {now.Private}"); await LoadedAsync(view);
        // Required becomes optional: that isn't about somebody who came or went.
        m = await Open(); before = Others(); m.Required.Set([.. m.Required.People.Where(p => !p.Same(Priya))], ""); m.Optional.Add([new("Priya Raman", Priya)]); answer(1); await SendAsync(m);
        suite.Check(Asked().Contains("everyone", StringComparison.OrdinalIgnoreCase) && Others() == before && w.Desk.Windows.Contains(m), "making somebody optional says first that everyone hears of it", $"{Asked()} {Others() - before} sent"); if (!w.Desk.Windows.Contains(m)) m = await Open();
        answer(0); await SendAsync(m); now = await Now(phone, e); suite.Check(now.Attendees.Single(a => a.Address.Same(Priya)).Optional && Others() == before + 2, "and then it goes to everyone", $"{Others() - before} sent"); if (w.Desk.Windows.Contains(m)) m.Abandon(); await LoadedAsync(view);
    }

    /// <summary>One's own settings and an event nobody else is in, changed from the calendar itself, which still shows how it was.</summary>
    static async Task OwnAsync(Suite suite, World w, CalendarView view, ICalendar phone, DateTime day)
    {
        var book = view.Book; const string title = "Ink order"; var e = await phone.SaveEventAsync(Plan(view, title, day.AddHours(10), Nadia), SeriesScope.WholeSeries, true, default); await LoadedAsync(view);
        var item = Block(view, title).Item; int told = Told(w, Nadia, title); await phone.SaveEventAsync((await Now(phone, e)) with { ReminderMinutes = 60, Categories = ["Proofs"] }, SeriesScope.WholeSeries, false, default);
        Dialog.Asked.Clear(); await book.ShowAsAsync(w.Main, item.Event, BusyStatus.Free); var now = await Now(phone, e); suite.Check(now is { ShowAs: BusyStatus.Free, ReminderMinutes: 60 }, "“Show as” from the calendar changes only that", $"{now.ShowAs} {now.ReminderMinutes}");
        await book.CategoriseAsync(w.Main, item.Event, "Print", true); now = await Now(phone, e); suite.Equal("Print, Proofs", string.Join(", ", now.Categories.Order()), "a category from the calendar joins one that was given elsewhere"); suite.Check(Asked() == "" && Told(w, Nadia, title) == told, "nothing is asked, and nobody hears of it", Asked());
        var m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, e)); await phone.SaveEventAsync((await Now(phone, e)) with { Title = title + " for spring" }, SeriesScope.WholeSeries, true, default); told = Told(w, Nadia, title); m.ReminderBox.SelectedIndex = 2; await SendAsync(m); now = await Now(phone, e);
        suite.Check(now.ReminderMinutes == 5 && now.Title == title + " for spring" && Told(w, Nadia, title) == told && Asked() == "", "a reminder set in the window doesn't bring back an old title, and nobody hears of it", $"{now.Title} {now.ReminderMinutes} {Told(w, Nadia, title) - told} sent {Asked()}"); if (w.Desk.Windows.Contains(m)) m.Abandon();

        const string alone = "Dentist"; e = await phone.SaveEventAsync(Plan(view, alone, day.AddHours(15)), SeriesScope.WholeSeries, false, default); await LoadedAsync(view); item = Block(view, alone).Item; await phone.SaveEventAsync((await Now(phone, e)) with { Location = "Second floor" }, SeriesScope.WholeSeries, false, default);
        await book.MoveAsync(w.Main, item, day.AddHours(16), day.AddHours(17)); now = await Now(phone, e); suite.Check(now.Location == "Second floor" && now.Start == CalendarTime.At(day.AddHours(16), book.Zone), "moving an event in the calendar changes only its time", $"{now.Location} {now.Start}");
        await phone.SaveEventAsync((await Now(phone, e)) with { Title = alone + ", bring the card" }, SeriesScope.WholeSeries, false, default); World.Click(World.All<Button>(w.Main).Last(b => b.IsVisible && World.All<TextBlock>(b).Any(t => t.Text == "Undo"))); await World.SettleAsync(700); now = await Now(phone, e);
        suite.Check(now.Title == alone + ", bring the card" && now.Start == CalendarTime.At(day.AddHours(15), book.Zone) && now.Location == "Second floor", "and Undo takes back only the time", $"{now.Title} {now.Start} {now.Location}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint SendMessage(nint window, int message, nint a, nint b);
    /// <summary>Windows tells every window when its clock or its time zone was changed. No check may change either, so only the asking can be seen.</summary>
    static void Zone(Suite suite, World w)
    {
        var before = TimeZoneInfo.Local; SendMessage(new System.Windows.Interop.WindowInteropHelper(w.Main).Handle, 0x1e, 0, 0);
        suite.Check(!ReferenceEquals(before, TimeZoneInfo.Local) && before.Id == TimeZoneInfo.Local.Id, "when Windows says that its clock or zone was changed, Correspo asks which zone it is now");
    }

    /// <summary>A series whose dates were touched one by one, and an answer to one of somebody else's.</summary>
    static async Task SeriesAsync(Suite suite, World w, CalendarView view, ICalendar phone, ICalendar nadia, DateTime day, Action<int> answer)
    {
        var book = view.Book; const string title = "Weekly proofs"; DateTimeOffset At(int week, double hour) => CalendarTime.At(day.AddDays(7 * week).AddHours(hour), book.Zone);
        var e = await phone.SaveEventAsync(Plan(view, title, day.AddHours(10), Nadia) with { RecurrenceRule = "FREQ=WEEKLY;COUNT=6" }, SeriesScope.WholeSeries, true, default);
        await phone.CancelEventAsync(Sam, (await Now(phone, e, At(1, 10))).Id, At(1, 10), SeriesScope.ThisOccurrence, true, null, default); await LoadedAsync(view); int told = Told(w, Nadia, title);
        async Task<MeetingWindow> Retime() { var m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, e)); m.StartTime.Take("12:00"); return m; }
        var m = await Retime(); answer(1); await SendAsync(m); suite.Check(Asked().Contains("1 date was cancelled") && Asked().Contains("come back"), "a new time for a series says first that a cancelled date may come back", Asked());
        suite.Check(Told(w, Nadia, title) == told && (await Now(phone, e)).Start == At(0, 10) && w.Desk.Windows.Contains(m), "and backing out changes nothing", $"{Told(w, Nadia, title) - told} sent"); if (w.Desk.Windows.Contains(m)) m.Abandon();
        if ((await Now(phone, e)).Start == At(0, 10)) { var third = await Now(phone, e, At(2, 10)); await phone.SaveEventAsync(third with { Start = At(2, 14), End = At(2, 15) }, SeriesScope.ThisOccurrence, true, default); }
        await LoadedAsync(view); m = await Retime(); await SendAsync(m); suite.Check(Asked().Contains("1 date was changed") && Asked().Contains("1 was cancelled"), "it counts the moved dates and the cancelled ones", Asked()); if (w.Desk.Windows.Contains(m)) m.Abandon();
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, e)); m.PlaceBox.Text = "Studio 1"; await SendAsync(m); suite.Check(Asked() == "" && !w.Desk.Windows.Contains(m), "a new room for the series asks nothing", Asked()); if (w.Desk.Windows.Contains(m)) m.Abandon();

        // The fields stay open while the calendar is asked about the dates. What is entered in that moment goes along.
        m = await Retime(); answer(0); w.Service.Faults.Latency = TimeSpan.FromSeconds(1); Dialog.Asked.Clear(); World.Click(m.SendButton); await World.SettleAsync(350); bool open = m.IsVisible && Asked() == ""; m.TitleBox.Text = "Weekly proofs, upstairs"; await World.UntilAsync(() => !w.Desk.Windows.Contains(m), "the series to be sent", 20); w.Service.Faults.Latency = TimeSpan.Zero;
        var sent = await Now(phone, e); suite.Check(open && sent.Title == "Weekly proofs, upstairs" && sent.Start == At(0, 12), "a title typed while the series is looked up goes out with it", $"typed in time {open}, “{sent.Title}” at {sent.Start:t}"); suite.Equal(1, Dialog.Asked.Count, "and the same question isn't asked twice"); await LoadedAsync(view);

        // Somebody else's series, answered with a right-click on one of its dates.
        const string hers = "Studio tour"; var series = await nadia.SaveEventAsync(Plan(view, hers, day.AddHours(16), Sam) with { Account = Nadia, RecurrenceRule = "FREQ=WEEKLY;COUNT=4" }, SeriesScope.WholeSeries, true, default); await LoadedAsync(view); await World.UntilAsync(() => view.Pane.Shown.Any(b => b.Item.Event.Title == hers), "the invitation in the calendar");
        async Task Accept(int choose)
        {
            answer(choose); Dialog.Asked.Clear(); var accept = view.EventMenu(Block(view, hers).Item).OfType<MenuItem>().Single(i => i.Header as string == "Accept"); var menu = UI.Pop(view, [accept]); await World.SettleAsync(120); World.Click(accept.Items.OfType<MenuItem>().First()); menu.IsOpen = false; await World.SettleAsync(700); await LoadedAsync(view);
        }
        async Task<ResponseStatus> Said(int? week) => (await Now(nadia, series, week is { } n ? At(n, 16) : null)).Attendees.Single(a => a.Address.Same(Sam)).Status;
        await Accept(2); suite.Check(Asked().Contains("one of a series") && await Said(0) == ResponseStatus.NotResponded, "an answer from the calendar asks whether it is for this date or the series, and Cancel answers nothing", $"{Asked()} {await Said(0)}");
        await Accept(0); suite.Check(await Said(0) == ResponseStatus.Accepted && await Said(1) == ResponseStatus.NotResponded, "“This occurrence” answers for one date", $"{await Said(0)} {await Said(1)}");
        await Accept(1); suite.Check(await Said(null) == ResponseStatus.Accepted && await Said(2) == ResponseStatus.Accepted && Texts(view).Length > 0, "“The whole series” answers for all of them", $"{await Said(null)} {await Said(2)}");
    }
}
