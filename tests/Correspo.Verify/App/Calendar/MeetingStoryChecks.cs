using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.CalendarInvites;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>What a person expects of the times and the people of a meeting, and no other check asks for yet.</summary>
sealed class MeetingStoryChecks : IChecks
{
    public string Area => "Meeting stories";
    public int Minimum => 24;
    public int Order => 605;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    const string title = "Tide tables";
    static TimeSpan At(int hour, int minute) => new(hour, minute, 0);
    static string Now(TimeBox t) => $"“{t.Text}” {t.Value:hh\\:mm}{(t.Valid ? "" : " marked")}{(t.IsDropDownOpen ? " open" : "")}";
    static List<ListBoxItem> Rows() => [.. PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.CheckAccess() && s.RootVisual is not (null or Window)).SelectMany(s => World.All<ListBoxItem>(s.RootVisual!)).Where(i => i.IsVisible && Read(i) != null)];
    static TimeOnly? Read(ListBoxItem i) => CalendarTime.Read(string.Concat(World.All<TextBlock>(i).Select(t => t.Text)));

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; var culture = CultureInfo.CurrentCulture; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; string profile; DateTime day; int errors = World.Unhandled.Count;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            await using (var w = await World.OpenAsync(suite, "meeting-stories", prefs: p => p.Theme = "Light"))
            {
                profile = w.Profile; var view = await CalendarAsync(w); await using var nadia = await Colleague.SitAsync(suite, w, Nadia); day = NextMonday(view.Book.Today).AddDays(14); await GoAsync(view, day);
                await StaysAsync(suite, w, view, nadia, day); await NonsenseAsync(suite, w, view, nadia, day.AddDays(1)); await MidnightAsync(suite, w, view, nadia, day.AddDays(1)); await OnceAsync(suite, w, view, nadia, day.AddDays(3)); await KeptAsync(suite, w, view, day.AddDays(2));
            }
            await AgainAsync(suite, profile, day.AddDays(2));
        }
        finally { Dialog.Answer = null; CultureInfo.CurrentCulture = culture; }
        suite.Check(World.Unhandled.Count == errors, "no unhandled errors", string.Join("\n", World.Unhandled.Skip(errors).Take(3)));
    }

    /// <summary>A time that is on no row of the list is looked at and left, in every way there is, and then sent.</summary>
    static async Task StaysAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day)
    {
        const string name = "Ferry times"; var m = await EditorAsync(w.Desk, () => view.Book.New(w.Main, day.AddHours(9.75), day.AddHours(10).AddMinutes(10))); m.TitleBox.Text = name; m.Required.Add([new("Nadia Khoury", Nadia)]); m.Activate(); await World.SettleAsync(100); var wrong = new List<string>();
        foreach (var (field, time) in new[] { (m.StartTime, At(9, 45)), (m.EndTime, At(10, 10)) })
            foreach (var (how, leave) in new (string, Action)[]
            {
                ("a click beside it", () => Tap(m.TitleBox)), ("Tab", () => field.MoveFocus(new(FocusNavigationDirection.Next))), ("the arrow again", () => World.Click(World.All<Button>(field).First()))
            })
            {
                field.Focus(); World.Click(World.All<Button>(field).First()); await World.SettleAsync(120); bool opened = field.IsDropDownOpen; leave(); await World.SettleAsync(120);
                if (!opened || field.IsDropDownOpen || field.Value != time || field.Text != time.ToString(@"hh\:mm", CultureInfo.InvariantCulture)) wrong.Add($"{time:hh\\:mm}, {how}: {(opened ? "" : "didn't open ")}{Now(field)}"); field.Value = time;
            }
        suite.Check(wrong.Count == 0, "9:45 and 10:10 stay when the list is opened with the arrow and left by a click beside it, with Tab or with the arrow again", string.Join("; ", wrong));
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); var sent = Block(view, name).Item; suite.Equal("09:45 to 10:10", $"{sent.Start:HH:mm} to {sent.End:HH:mm}", "and these are the times that are sent");
        // Chosen with the mouse, again and again: never empty, and the length stays.
        m = await EditorAsync(w.Desk, () => view.Book.New(w.Main, day.AddHours(13), day.AddHours(13.75))); m.Activate(); wrong.Clear();
        foreach (var hour in new[] { 8d, 15.5, 9, 9, 12, 7.5, 16 })
        {
            m.StartTime.Focus(); World.Click(World.All<Button>(m.StartTime).First()); await World.SettleAsync(120); var wanted = TimeSpan.FromHours(hour); if (Rows() is [var any, ..] && ItemsControl.ItemsControlFromItemContainer(any) is ListBox list) { list.ScrollIntoView(list.Items[(int)(hour * 2)]); list.UpdateLayout(); } if (Rows().FirstOrDefault(r => Read(r) is { } t && t.ToTimeSpan() == wanted) is { } row) Tap(row); await World.SettleAsync(100);
            if (m.StartTime.Text != wanted.ToString(@"hh\:mm", CultureInfo.InvariantCulture) || m.StartTime.Value != wanted || m.EndTime.Value != wanted + TimeSpan.FromMinutes(45)) wrong.Add($"{wanted:hh\\:mm}: {Now(m.StartTime)} to {Now(m.EndTime)}");
        }
        suite.Check(wrong.Count == 0, "Seven times chosen one after the other with the mouse, the field always has the one that was clicked, and the end goes along", string.Join("; ", wrong)); m.Abandon(); await ClosedAsync(w.Desk, m);
        // An email that goes out later.
        DateTimeOffset? at = null; await WithAsync<SendTimeDialog>(() => at = SendTimeDialog.Ask(w.Main, Sam, null), async d =>
        {
            d.Day.SelectedDate = view.Book.Today.AddDays(2); d.Time.Take("10:10"); d.Time.Focus(); World.Click(World.All<Button>(d.Time).First()); await World.SettleAsync(120); d.Day.Focus(); await World.SettleAsync(120); suite.Check(d.Time.Value == At(10, 10) && d.Time.Text == "10:10" && !d.Time.IsDropDownOpen, "10:10 stays in Schedule send as well", Now(d.Time)); Press(d, "Schedule");
        });
        suite.Equal(At(10, 10), at?.TimeOfDay, "and is the time the email gets");
    }

    /// <summary>25:00 stays where it was typed, marked, and nothing goes out with it.</summary>
    static async Task NonsenseAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day)
    {
        const string name = "Late ferry"; var m = await EditorAsync(w.Desk, () => view.Book.New(w.Main, day.AddHours(9), day.AddHours(10))); m.TitleBox.Text = name; m.Required.Add([new("Nadia Khoury", Nadia)]); m.Activate(); await World.SettleAsync(100);
        foreach (string typed in new[] { "25:00", "9:75", "noon-ish" })
        {
            m.StartTime.Focus(); await TypeAsync(m.StartTime, typed); World.Click(m.SendButton); await World.SettleAsync(700);
            suite.Check(w.Desk.Windows.Contains(m) && m.StartTime.Text == typed && !m.StartTime.Valid && Mails(w, Nadia, name) == 0 && Texts(m).Contains("Enter times such as 9:30 or 14:00."), $"With {typed} in the field Send sends nothing, says why, and leaves it there", $"{Now(m.StartTime)}, {Mails(w, Nadia, name)} sent, {Texts(m)}"); if (!w.Desk.Windows.Contains(m)) return;
        }
        await World.ShotAsync(m, Path.Combine(suite.Evidence, "meeting-nonsense.png")); m.StartTime.Focus(); World.Key(m.StartTime, Key.Escape); await World.SettleAsync(100); suite.Check(m.IsVisible && m.StartTime.Value == At(9, 0) && m.StartTime.Text == "09:00", "Escape brings the time back", Now(m.StartTime));
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await World.SettleAsync(300); suite.Equal(1, Mails(w, Nadia, name), "and then it goes out, once");
        await WithAsync<SendTimeDialog>(() => _ = SendTimeDialog.Ask(w.Main, Sam, null), async d => { d.Day.SelectedDate = view.Book.Today.AddDays(2); d.Time.Focus(); await TypeAsync(d.Time, "25:00"); Press(d, "Schedule"); await World.SettleAsync(200); suite.Check(d.IsVisible && d.Time.Text == "25:00" && !d.Time.Valid, "Schedule send doesn't take it either", $"{d.IsVisible} {Now(d.Time)} {Texts(d)}"); d.Time.Focus(); World.Key(d.Time, Key.Escape); suite.Check(Texts(d).Contains("Goes out"), "and says when it goes out again as soon as the time is right", Texts(d)); if (d.IsVisible) d.Close(); });
    }

    /// <summary>Somebody else's meeting, proposed for half past eleven at night.</summary>
    static async Task MidnightAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day)
    {
        const string name = "Night tide"; var m = await EditorAsync(nadia.Desk, () => CalendarBook.For(nadia.Desk).New(nadia.Stage, day.AddHours(16), day.AddHours(17))); m.TitleBox.Text = name; m.Required.Add([new("Sam Haddad", Sam)]); World.Click(m.SendButton); await ClosedAsync(nadia.Desk, m);
        await GoAsync(view, day); await World.UntilAsync(() => Find(view, name) != null, "the invitation"); var theirs = Block(view, name).Item.Event; bool closed = false; string said = "";
        await WithAsync<ProposeDialog>(() => _ = view.Book.ProposeAsync(w.Main, theirs), async d =>
        {
            d.From.Focus(); await TypeAsync(d.From, "25:00"); Press(d, "Send proposal"); await World.SettleAsync(200); suite.Check(d.IsVisible && d.From.Text == "25:00" && !d.From.Valid, "Propose a new time doesn't take 25:00", $"{d.IsVisible} {Now(d.From)} {Texts(d)}"); if (!d.IsVisible) return;
            d.From.Focus(); World.Key(d.From, Key.Escape); suite.Check(!Texts(d).Contains("Enter times"), "Escape takes back the red line together with the wrong time", Texts(d)); d.From.Take("23:30"); await World.SettleAsync(200); said = $"{Now(d.From)} to {Now(d.To)}"; await World.ShotAsync(d, Path.Combine(suite.Evidence, "propose-midnight.png")); Press(d, "Send proposal"); await World.SettleAsync(300); closed = !d.IsVisible; if (!closed) { said += " " + Texts(d); d.Close(); }
        });
        await World.SettleAsync(500); suite.Check(closed, "An hour from 23:30 can be proposed: it ends at 00:30 on the next day", said);
        if (closed) suite.Equal(1, Mails(w, Nadia, "New Time Proposed: " + name), "and the organiser gets the proposal");
        // The end is on the next day, and the form says so before it is sent. Set to the start, it is refused.
        ProposeDialog.Proposal? made = null; bool same = true, later = false; TextBlock Next(ProposeDialog d) => World.ById<TextBlock>(d, "Propose.NextDay");
        await WithAsync<ProposeDialog>(() => made = ProposeDialog.Ask(w.Main, view.Book, theirs, day.AddHours(16), day.AddHours(17)), async d =>
        {
            bool before = Next(d).IsVisible; d.From.Take("23:30"); d.To.Take("23:30"); await World.SettleAsync(100); Press(d, "Send proposal"); await World.SettleAsync(200); same = !d.IsVisible; if (same) return;
            d.To.Take("00:45"); await World.SettleAsync(100); later = !before && Next(d).IsVisible; Press(d, "Send proposal");
        });
        suite.Check(!same && later, "An end at the start is refused, and one after midnight is marked as the next day", $"refused {!same}, marked {later}");
        suite.Check(made is { } p && p.Start == day.AddHours(23.5) && p.End == day.AddHours(24.75), "and it goes out as the next day", $"{made?.Start:g} to {made?.End:g}");
    }

    /// <summary>One answer is one email to the organiser.</summary>
    static async Task OnceAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day)
    {
        const string name = "Harbour walk"; await nadia.Calendar.SaveEventAsync(new() { Account = Nadia, Id = "", Uid = "", Title = name, Start = CalendarTime.At(day.AddHours(11), view.Book.Zone), End = CalendarTime.At(day.AddHours(12), view.Book.Zone), TimeZone = CalendarTime.Iana(view.Book.Zone), RecurrenceRule = "FREQ=WEEKLY;COUNT=4", Attendees = [new(new("Sam Haddad", Sam), false, ResponseStatus.NotResponded)] }, SeriesScope.WholeSeries, true, default);
        await LoadedAsync(view); await World.UntilAsync(() => Find(view, name) != null, "the invitation"); Dialog.Asked.Clear();
        var accept = view.EventMenu(Block(view, name).Item).OfType<MenuItem>().Single(i => i.Header as string == "Accept"); var menu = UI.Pop(view, [accept]); await World.SettleAsync(120); World.Click(accept.Items.OfType<MenuItem>().First()); menu.IsOpen = false; await World.SettleAsync(900); await LoadedAsync(view);
        suite.Check(Dialog.Asked.Count == 1 && Mails(w, Nadia, "Accepted: " + name) == 1, "One date of a series accepted from the calendar: one question, and the organiser gets one answer", $"{string.Join("; ", Dialog.Asked)}, {Mails(w, Nadia, "Accepted: " + name)} answers");
    }

    /// <summary>Changes kept with Ctrl+S, and the window closed.</summary>
    static async Task KeptAsync(Suite suite, World w, CalendarView view, DateTime day)
    {
        var book = view.Book; var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9), day.AddHours(10))); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.SettleAsync(60); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); var told = new List<string>(); void Hear(Notice n) { lock (told) told.Add(n.Text); } w.Desk.Noticed += Hear;
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); m.PlaceBox.Text = "Boathouse"; m.StartTime.Take("11:10"); await World.SettleAsync(60); m.Press(Key.S, ModifierKeys.Control); await World.SettleAsync(700); Dialog.Asked.Clear(); m.Close(); await World.SettleAsync(400); w.Desk.Noticed -= Hear;
        lock (told) suite.Check(!w.Desk.Windows.Contains(m) && Dialog.Asked.Count == 0 && told.Any(t => t.Contains("not sent", StringComparison.Ordinal)), "Changes that were kept with Ctrl+S: the window closes without a question and says that they were not sent", $"{string.Join(" / ", told)}; asked {string.Join("; ", Dialog.Asked)}");
    }

    /// <summary>The next morning.</summary>
    static async Task AgainAsync(Suite suite, string profile, DateTime day)
    {
        await using var w = await World.OpenAsync(suite, "meeting-stories", profile); var view = await CalendarAsync(w); await GoAsync(view, day); await World.SoonAsync(() => view.Pane.Shown.Any(b => b.Item.Event.Title == title), 10); int Updates() => Mails(w, Nadia, "Updated: " + title);
        var block = view.Pane.Shown.FirstOrDefault(b => b.Item.Event.Title == title); suite.Check(block?.TitleText == "Not sent: " + title && block.Item.Start == day.AddHours(9) && view.Pane.Shown.Count(b => b.Item.Event.Title == title) == 1, "After a new start the meeting still says that something in it was not sent, once, at the time the others have", $"{block?.TitleText} {block?.Item.Start}"); suite.Equal(0, Updates(), "and nobody was told"); if (block == null) return;
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "meeting-not-sent-next-day.png")); var m = await EditorAsync(w.Desk, () => _ = view.Book.OpenAsync(w.Main, block.Item.Event)); suite.Check(m.PlaceBox.Text == "Boathouse" && m.StartTime.Value == At(11, 10) && Texts(m.Bars).Contains("not sent"), "opened, it has the changes", $"{m.PlaceBox.Text} {Now(m.StartTime)} {Texts(m.Bars)}");
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await World.SettleAsync(400); await LoadedAsync(view); suite.Check(Updates() == 1 && Block(view, title) is { TitleText: title } now && now.Item.Start == day.AddHours(11).AddMinutes(10), "Send update sends them once, and then the meeting says nothing of it any more", $"{Updates()} updates, {Block(view, title).TitleText} {Block(view, title).Item.Start}");
    }
}
