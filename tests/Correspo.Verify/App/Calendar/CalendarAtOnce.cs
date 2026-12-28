using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;
using static Correspo.Verify.CalendarInvites;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>What the user changes shows before the service has it, and goes back with a reason when the service says no.</summary>
sealed class CalendarAtOnce : IChecks
{
    public string Area => "Calendar at once";
    public int Minimum => 32;
    public int Order => 603;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "atonce", prefs: p => p.Theme = "Light"); var view = await CalendarAsync(w); var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        await using var nadia = await Colleague.SitAsync(suite, w, Nadia); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; var monday = NextMonday(view.Book.Today).AddDays(14); await GoAsync(view, monday);
        string folder = suite.Folder("given"); string File(string name, int size) { var path = Path.Combine(folder, name); System.IO.File.WriteAllBytes(path, new byte[size]); return path; }
        try { await AtOnceAsync(suite, w, view, nadia, monday.AddDays(1), said, File, Shot); }
        finally { Dialog.Answer = null; w.Service.Faults.Clear(); }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static async Task AtOnceAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, List<string> said, Func<string, int, string> file, Func<string, string> Shot)
    {
        var book = view.Book; var faults = w.Service.Faults; const string title = "Press visit"; var slow = TimeSpan.FromSeconds(1.6);
        async Task<MeetingWindow> Fresh(string name) { var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9), day.AddHours(10))); m.TitleBox.Text = name; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.SettleAsync(60); return m; }
        var m = await Fresh(title); faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, title) != null, "the new event", 1.4);
        suite.Check(!m.IsVisible && w.Desk.Windows.Contains(m) && Mails(w, Nadia, title) == 0, "a new meeting is in the calendar before the service has answered, and its window has stepped aside"); suite.Check(Find(view, title)!.Spoken.Contains("Being saved"), "it says that it is still on its way"); await World.ShotAsync(w.Main, Shot("waiting-light"));
        faults.Latency = default; await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check(view.Pane.Shown.Count(b => b.Item.Event.Title == title) == 1 && !Block(view, title).Spoken.Contains("Being saved") && Mails(w, Nadia, title) == 1, "then it is there once, as an ordinary event, and the invitation is sent");

        // Refused after it was shown.
        said.Clear(); m = await Fresh("Never arrives"); await m.AttachAsync([file("Map.pdf", 900)]); faults.Latency = TimeSpan.FromMilliseconds(700); World.Click(m.SendButton); await World.UntilAsync(() => Find(view, "Never arrives") != null, "the event at once", 1); faults.Offline = true; await World.UntilAsync(() => m.IsVisible, "the window again");
        await World.UntilAsync(() => Find(view, "Never arrives") == null, "the calendar as it was"); suite.Check(Texts(m.Bars).Contains("sent") && m.TitleBox.Text == "Never arrives" && m.Required.People.Count == 1 && m.Files.Items.Count == 1, "refused, it leaves the calendar and its window comes back with the reason and everything in it", Texts(m.Bars)); await World.ShotAsync(m, Shot("refused-light"));
        faults.Clear(); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check(Find(view, "Never arrives") != null && Mails(w, Nadia, "Never arrives") == 1, "sending again from there works, once");

        // Moving, and going back. An event with nobody else in it goes at once.
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(11), day.AddHours(11.5))); m.TitleBox.Text = "Own errand"; World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        var item = Block(view, "Own errand").Item; faults.Latency = slow; var move = book.MoveAsync(w.Main, item, item.Start.AddHours(3), item.End.AddHours(3)); await World.UntilAsync(() => Find(view, "Own errand")?.Item.Start == item.Start.AddHours(3), "the move", 1.2); suite.Check(!move.IsCompleted && Find(view, "Own errand")!.Spoken.Contains("Being saved"), "a moved event is in its new place at once");
        faults.Offline = true; suite.Check(!await move, "a move that fails isn't done"); await World.UntilAsync(() => Find(view, "Own errand")?.Item.Start == item.Start, "the old place"); suite.Check(said.Any(t => t.StartsWith("Could not change the event.")), "the event goes back and a notice says why", string.Join(" / ", said)); faults.Clear();
        // One with other people opens first, and goes when it is sent.
        item = Block(view, title).Item; int sent = Mails(w, Nadia, title); m = await EditorAsync(w.Desk, () => _ = book.MoveAsync(w.Main, item, item.Start.AddHours(3), item.End.AddHours(3))); suite.Check(Find(view, title)?.Item.Start == item.Start && m.StartTime.Value == item.Start.AddHours(3).TimeOfDay, "a meeting that was dragged stays where it is while its window shows the new time");
        var same = m; await book.MoveAsync(w.Main, item, item.Start.AddHours(4), item.End.AddHours(4)); suite.Check(w.Desk.Windows.OfType<MeetingWindow>().Count() == 1 && same.StartTime.Value == item.Start.AddHours(4).TimeOfDay, "dragged again, the same window takes the later time");
        faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, title)?.Item.Start == item.Start.AddHours(4), "the meeting's move", 1.4); suite.Check(!m.IsVisible, "sent, it is in its new place at once"); faults.Offline = true; await World.UntilAsync(() => m.IsVisible, "the window again");
        await World.UntilAsync(() => Find(view, title)?.Item.Start == item.Start, "the meeting's old place"); suite.Check(Mails(w, Nadia, title) == sent && m.StartTime.Value == item.Start.AddHours(4).TimeOfDay, "refused, it goes back, and its window still has the new time"); faults.Clear(); m.Abandon(); await ClosedAsync(w.Desk, m); await LoadedAsync(view);

        // An answer, in the reader's bar.
        Task Ready() => World.UntilAsync(() => World.All<Button>(nadia.Stage.Bar).Any(b => b.IsEnabled && AutomationProperties.GetAutomationId(b) == "Meeting.Decline"), "a bar that has read the calendar");
        var bar = await nadia.Stage.ShowAsync(await RowAsync(nadia.Desk, Nadia, "the invitation", h => h.Subject == title)); faults.Latency = slow; await ChooseAsync(CalendarKit.Button(bar, "Accept"), "Send the response now"); await World.UntilAsync(() => nadia.Stage.Bar.Headline == "You accepted this meeting", "the answer in the bar", 1.2);
        suite.Check(!bar.Working.IsCompleted && Texts(nadia.Stage.Bar).Contains("On its way…"), "an answer shows at once in the message, as one that is on its way"); await World.ShotAsync(nadia.Stage, Shot("bar-on-its-way")); await bar.Working; faults.Latency = default; await Ready(); suite.Check(nadia.Stage.Bar.Headline == "You accepted this meeting" && !Texts(nadia.Stage.Bar).Contains("On its way…"), "and then as done");
        faults.Latency = TimeSpan.FromMilliseconds(600); await ChooseAsync(CalendarKit.Button(nadia.Stage.Bar, "Decline"), "Send the response now"); await World.UntilAsync(() => nadia.Stage.Bar.Headline == "You declined this meeting", "the other answer", 1); faults.ReadOnly = true; await World.UntilAsync(() => nadia.Stage.Bar.Headline == "You accepted this meeting", "the answer that stands"); suite.Check((await nadia.Calendar.EventByUidAsync(Nadia, item.Event.Uid, null, default))!.MyResponse == ResponseStatus.Accepted, "an answer the service refuses goes back to the one that stands"); faults.Clear(); CalendarBook.For(nadia.Desk).Refresh(); await Ready();
        await ChooseAsync(CalendarKit.Button(nadia.Stage.Bar, "Decline"), "Send the response now"); await World.SettleAsync(700); suite.Check(nadia.Stage.Bar.Headline == "You declined this meeting" && !(await nadia.Calendar.EventsAsync(Nadia, item.Event.Start.AddDays(-1), item.Event.End.AddDays(1), default)).Any(e => e.Uid == item.Event.Uid), "a declined meeting is gone from the calendar, and the message still says that it was declined", nadia.Stage.Bar.Headline);

        // A series, and deleting.
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(15), day.AddHours(15.5))); m.TitleBox.Text = "Watering"; m.Pattern = new Repeat { Kind = RepeatKind.Daily, Count = 3 }; await World.SettleAsync(60); faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, "Watering") != null, "the series", 1.2);
        suite.Equal(3, view.Pane.Shown.Count(b => b.Item.Event.Title == "Watering"), "every date of a new series shows at once"); faults.Latency = default; await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Equal(3, view.Pane.Shown.Count(b => b.Item.Event.Title == "Watering"), "and they are the same dates when the service has worked them out");
        var last = view.Pane.Shown.Last(b => b.Item.Event.Title == "Watering").Item.Event; faults.Latency = slow; var delete = book.DeleteAsync(w.Main, last); await World.UntilAsync(() => view.Pane.Shown.Count(b => b.Item.Event.Title == "Watering") == 2, "the deletion", 1.2); suite.Check(!delete.IsCompleted, "a deleted date is gone at once"); faults.Latency = default; suite.Check(await delete, "and stays gone");

        // The whole series, one of its dates, a day without hours, and a time in another city.
        var first = view.Pane.Shown.First(b => b.Item.Event.Title == "Watering").Item; faults.Latency = slow; var one = book.MoveAsync(w.Main, first, first.Start.AddHours(1), first.End.AddHours(1)); await World.UntilAsync(() => Find(view, "Watering")?.Item.Start == first.Start.AddHours(1), "one date moved", 1.2);
        suite.Equal(1, view.Pane.Shown.Count(b => b.Item.Event.Title == "Watering" && b.Item.Start.Hour == 16), "of a series only the date that was moved moves"); faults.Latency = default; suite.Check(await one, "and it is stored so"); await LoadedAsync(view);
        var plain = view.Pane.Shown.First(b => b.Item.Event.Title == "Watering" && b.Item.Start.Hour == 15).Item.Event; var whole = (await book.Provider!.EventByUidAsync(Sam, plain.Uid, null, default))!; m = await EditorAsync(w.Desk, () => MeetingWindow.Open(w.Main, whole, SeriesScope.WholeSeries)); m.TitleBox.Text = "Watering the ferns"; await World.SettleAsync(60);
        faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, "Watering the ferns") != null, "the series' new name", 1.2); suite.Check(!m.IsVisible, "a change to the whole series shows at once"); faults.Latency = default; await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check(view.Pane.Shown.Any(b => b.Item.Event.Title == "Watering the ferns" && b.Item.Start.Hour == 15), "and at the time it had");
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(12), day.AddHours(13))); m.TitleBox.Text = "Stocktaking"; m.AllDay.IsChecked = true; await World.SettleAsync(60); faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, "Stocktaking") != null, "the whole day", 1.2); var there = Find(view, "Stocktaking")!.Item;
        suite.Check(there.Banner && there.Start == day && there.End == day.AddDays(1), "an all-day event is on its day at once", $"{there.Start} {there.End}"); faults.Latency = default; await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Equal((there.Start, there.End), (Block(view, "Stocktaking").Item.Start, Block(view, "Stocktaking").Item.End), "and stays there");
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(12), day.AddHours(13))); m.TitleBox.Text = "Call London"; m.Zone = CalendarTime.Zone("Europe/London")!; When(m, day.AddHours(9), day.AddHours(10)); await World.SettleAsync(60); faults.Latency = slow; World.Click(m.SendButton); await World.UntilAsync(() => Find(view, "Call London") != null, "the call", 1.2); there = Find(view, "Call London")!.Item;
        suite.Equal(CalendarTime.In(At(day.AddHours(9), "Europe/London"), book.Zone).DateTime, there.Start, "a time in another city stands at the user's own hour at once"); faults.Latency = default; await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Equal(there.Start, Block(view, "Call London").Item.Start, "and is still there when the service has stored it in London time");

        // Correspo is closed while a window waits for its answer.
        m = await Fresh("Closing time"); faults.Latency = TimeSpan.FromSeconds(1); World.Click(m.SendButton); await World.UntilAsync(() => !m.IsVisible, "the window to step aside", 1); m.Close(); suite.Check(!w.Desk.Windows.Contains(m) && Mails(w, Nadia, "Closing time") == 1, "closing waits for an answer that is on its way"); faults.Latency = default; await World.SettleAsync(300);
        m = await Fresh("Closing too early"); faults.Latency = TimeSpan.FromMilliseconds(900); World.Click(m.SendButton); await World.UntilAsync(() => !m.IsVisible, "the window to step aside", 1); faults.Offline = true; m.Close(); await World.UntilAsync(() => m.IsVisible, "the window again"); suite.Check(w.Desk.Windows.Contains(m) && Texts(m.Bars).Contains("offline"), "and when it is refused, the window comes back and nothing closes over it", Texts(m.Bars));
        suite.Check(UnsavedEvent.All(book.Work).Any(u => u.Event.Now.Title == "Closing too early"), "what was written is on disk the whole time"); faults.Clear(); m.Abandon(); await ClosedAsync(w.Desk, m);
        await AlertsAsync(suite, w, view);
    }

    static async Task AlertsAsync(Suite suite, World w, CalendarView view)
    {
        var book = view.Book; var r = book.Reminders; var faults = w.Service.Faults; var now = book.Work.Clock.GetUtcNow();
        await book.Provider!.SaveEventAsync(new() { Account = Sam, Id = "", Uid = "", Title = "Water the lemon tree", Start = now.AddMinutes(5), End = now.AddMinutes(35), TimeZone = "Asia/Dubai", ReminderMinutes = 15 }, SeriesScope.WholeSeries, false, default); await World.SettleAsync(250); await r.CheckAsync(); await World.SettleAsync(150);
        suite.Check(r.Window != null && Texts(r.Window).Contains("Water the lemon tree"), "an event that is due has its reminder"); var e = r.Due().First(d => d.Event?.Event.Title == "Water the lemon tree").Event!.Event;
        faults.Latency = TimeSpan.FromSeconds(1.2); var gone = book.DeleteAsync(w.Main, e); await World.SettleAsync(250); suite.Check(!gone.IsCompleted && !r.Due().Any(d => d.Event?.Event.Uid == e.Uid) && (r.Window == null || !Texts(r.Window).Contains("lemon")), "deleted, it leaves the reminders before the service has answered"); faults.Offline = true; suite.Check(!await gone, "refused");
        await World.UntilAsync(() => r.Due().Any(d => d.Event?.Event.Uid == e.Uid), "the reminder again"); suite.Check(true, "it is back among them"); faults.Clear(); r.Window?.Close();
    }
}
