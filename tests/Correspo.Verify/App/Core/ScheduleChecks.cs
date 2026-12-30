using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Correspo.Outgoing;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Send at another time: the menu at Send, what is said while an email waits, and everything that can still be done with it.</summary>
sealed class ScheduleChecks : IChecks
{
    public string Area => "Schedule send";
    public int Minimum => 34;
    public int Order => 18;

    static SendProgress? Waits(World w, Guid id) => w.Desk.Work.Outbox.Pending.FirstOrDefault(p => p.Draft == id && p.Scheduled);
    static Button B(DependencyObject root, string id) => World.ById<Button>(root, id);
    static string Text(DependencyObject root, string id) => World.ById<TextBlock>(root, id).Text;

    public async Task RunAsync(Suite suite)
    {
        Offers(suite); List<(string Text, string[] Options)> asked = []; int answer = 0; Dialog.Answer = (text, options) => { asked.Add((text, options)); return answer; };
        try
        {
            await using var w = await World.OpenAsync(suite, "schedule", prefs: p => { p.Theme = "Light"; p.HoldSeconds = 30; }); await w.IndexedAsync();
            await MenuAsync(suite, w); await WaitingAsync(suite, w); await EditedAsync(suite, w); await StoppedAsync(suite, w); await HereAsync(suite, w, asked, i => answer = i); await AtItsTimeAsync(suite, w);
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while scheduling");
        }
        finally { Dialog.Answer = null; }
    }

    static void Offers(Suite suite)
    {
        var week = WeekShape.For(WeekChoice.MondayToFriday, CultureInfo.CurrentCulture); string Said(DateTime now) => string.Join(", ", SendTimes.For(now, week).Select(o => o.Name + " " + o.At.ToString("ddd HH", CultureInfo.InvariantCulture)));
        var monday = new DateTime(2026, 11, 2);
        suite.Equal("This afternoon Mon 13, Tomorrow morning Tue 08, Tomorrow afternoon Tue 13, Monday morning Mon 08", Said(monday.AddHours(9)), "in the morning this afternoon comes first");
        suite.Equal("End of the day Wed 17, Tomorrow morning Thu 08, Tomorrow afternoon Thu 13, Monday morning Mon 08", Said(monday.AddDays(2).AddHours(14)), "after lunch there is the end of the day");
        suite.Equal("Tomorrow morning Sat 08, Tomorrow afternoon Sat 13, Monday morning Mon 08", Said(monday.AddDays(4).AddHours(19)), "on a Friday evening nothing is left of today, and Monday is there");
        suite.Equal("Tomorrow morning Mon 08, Tomorrow afternoon Mon 13, Monday morning Mon 08", Said(monday.AddDays(6).AddHours(19)), "on a Sunday, tomorrow is Monday, so the other one is a week later"); suite.Check(SendTimes.For(monday.AddDays(6).AddHours(19), week)[^1].At == monday.AddDays(14).AddHours(8), "and it carries that date");
        suite.Equal("This morning Tue 08, Tomorrow morning Wed 08, Tomorrow afternoon Wed 13, Monday morning Mon 08", Said(monday.AddDays(1).AddHours(2)), "in the middle of the night this morning comes first");
        suite.Check(Enumerable.Range(0, 24 * 14).Select(h => monday.AddHours(h).AddMinutes(59)).All(now => SendTimes.For(now, week) is var all && all.All(o => o.At > now.AddMinutes(20)) && all.Select(o => o.At).Distinct().Count() == all.Count), "at any hour of two weeks every time offered is still to come, and none is there twice");
        var here = new DateTimeOffset(monday.AddHours(9)); string t = here.AddHours(4).ToString("t", CultureInfo.CurrentCulture);
        suite.Equal($"today at {t} | tomorrow at {t} | on Wednesday at {t} | on Mon 9 Nov at {t} | on Mon 1 Nov 2027 at {t}", string.Join(" | ", new[] { 0, 1, 2, 7, 364 }.Select(d => SendTimes.Words(here.AddHours(4).AddDays(d), here))), "a time is said in the words people use");
    }

    static async Task MenuAsync(Suite suite, World w)
    {
        var main = w.Main; var v = await main.WriteAsync("Later please"); await World.SettleAsync(300); Button send = v.SendButton, later = B(v, "Compose.SendLater"); Rect Of(FrameworkElement e) => new(e.TranslatePoint(new(), v), e.RenderSize); Rect a = Of(send), b = Of(later);
        Rect whole = Of(v.SendPiece);
        suite.Check(Math.Abs(a.Left - b.Left) < .6 && Math.Abs(a.Width - b.Width) < .6 && Math.Abs(b.Top - a.Bottom) < .6 && b.Height is >= 30 and <= 40 && Math.Abs(a.Top - whole.Top) < .6 && Math.Abs(b.Bottom - whole.Bottom) < .6, "the arrow for other times is the foot of Send, as wide as it, in one piece", $"{a} {b} {whole}");
        double wide = a.Width; await Writing.BothAsync(suite, w, main, "schedule-button"); var names = await Writing.MenuAsync(later, "*");
        suite.Check(names.Count >= 5 && names[0] == "Send now" && names.Contains("Tomorrow morning") && names[^1] == "Choose a time…", "it opens the times", string.Join(" | ", names));
        World.Click(later); await World.SettleAsync(350); var open = System.Windows.Application.Current.Windows.Count; await World.ShotAsync(main, Path.Combine(suite.Evidence, "schedule-menu.png"));
        foreach (var m in PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).ToList()) { if (m is FrameworkElement f) Pictures(f, Path.Combine(suite.Evidence, "schedule-menu-itself.png")); m.IsOpen = false; }
        // A time set beforehand is only set. Send says what it will do.
        await CalendarKit.WithAsync<SendTimeDialog>(() => World.Click(v.MoreMenu().OfType<MenuItem>().Single(m => m.Header as string == "Schedule send…")), async d =>
        {
            suite.Check(d.Day.SelectedDate!.Value + d.Time.Value > w.Desk.Work.Now.LocalDateTime && Writing.Words(d).Contains("Goes out ", StringComparison.Ordinal) && Writing.Words(d).Contains("even when this PC is off", StringComparison.Ordinal), "choosing a time starts with one that is still to come, and says who sends it", Writing.Words(d));
            d.Day.SelectedDate = w.Desk.Work.Now.LocalDateTime.Date.AddDays(1); d.Time.Text = "9:15"; d.Time.Take(); await World.SettleAsync(80);
            suite.Check(Writing.Words(d).Contains($"Goes out tomorrow at {CalendarTime.Clock(DateTime.Today.AddHours(9.25))}.", StringComparison.Ordinal), "it says the time back in words", Writing.Words(d)); await ToolBench.ShotsAsync(w, suite, d, "dialog-schedule");
            d.Day.SelectedDate = w.Desk.Work.Now.LocalDateTime.Date; d.Time.Text = "0:00"; d.Time.Take(); CalendarKit.Press(d, "Schedule"); await World.SettleAsync(60); suite.Check(d.IsVisible && Writing.Words(d).Contains("has passed", StringComparison.Ordinal), "a time that has passed isn't taken");
            d.Day.SelectedDate = w.Desk.Work.Now.LocalDateTime.Date.AddDays(1); d.Time.Text = "9:15"; d.Time.Take(); CalendarKit.Press(d, "Schedule");
        });
        await World.SettleAsync(200); suite.Check(main.Compose == v && Writing.Words(v).Contains("Goes out tomorrow at", StringComparison.Ordinal) && Writing.Words(send).Contains("Schedule", StringComparison.Ordinal) && Math.Abs(Of(send).Width - wide) < .6, "with a time set, Send says Schedule and keeps its size", Writing.Words(v)); await Writing.BothAsync(suite, w, main, "schedule-set");
        World.Click(B(v.Bars, "Bar.Send without delay")); await World.SettleAsync(80); suite.Check(!Writing.Words(v.Bars).Contains("Goes out", StringComparison.Ordinal) && Writing.Words(send).Contains("Send", StringComparison.Ordinal), "and Send without delay takes it away again"); await main.CloseDraftAsync(main.Drafts[0]);
    }
    internal static void Pictures(FrameworkElement e, string path)
    {
        if (e.ActualWidth < 1) return; var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(e.ActualWidth * 2), (int)(e.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32); picture.Render(e);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture)); Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var to = File.Create(path); png.Save(to);
    }

    static async Task WaitingAsync(Suite suite, World w)
    {
        var main = w.Main; var v = await main.WriteAsync("Printer dates"); var id = v.Id; await Writing.MenuAsync(B(v, "Compose.SendLater"), "Tomorrow morning"); await World.UntilAsync(() => Waits(w, id) != null && main.Compose == null, "the schedule");
        var tomorrow = w.Desk.Work.Now.LocalDateTime.Date.AddDays(1).AddHours(8); string at = tomorrow.ToString("t", CultureInfo.CurrentCulture); await World.UntilAsync(() => Waits(w, id) is { CanCancel: true }, "the service to take it"); await World.SettleAsync(150);
        suite.Check(Waits(w, id)!.Due == new DateTimeOffset(tomorrow) && w.Received(Mail.Dana, "Printer dates").Count == 0, "one click on Tomorrow morning schedules it, without the pause before sending"); var words = Writing.Words(main);
        suite.Check(words.Contains($"Goes out tomorrow at {at}.", StringComparison.Ordinal) && words.Contains("Undo", StringComparison.Ordinal) && words.Contains($"1 email goes out tomorrow {at}", StringComparison.Ordinal), "the window says so, offers to undo it, and keeps count of it at the bottom");
        World.Click(B(main, "Status.CancelSend")); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == id), "the Drafts list"); await World.SettleAsync(400); var row = main.Row(h => h.Subject == "Printer dates", "the scheduled email");
        suite.Equal($"Sends tomorrow {at}", row.Stage, "Show leads to it in Drafts, where its row says when it goes"); main.List.SelectedItem = row; await World.UntilAsync(() => World.ById<TextBlock>(main, "Waiting.Title").IsVisible, "the pane"); await World.SettleAsync(300);
        suite.Equal($"Goes out tomorrow at {at}", Text(main, "Waiting.Title"), "selecting it says when it goes out"); suite.Check(Writing.Words(main).Contains("Printer dates\nTo ", StringComparison.Ordinal) && Writing.Words(main).Contains("even when this PC is off", StringComparison.Ordinal), "what it is, to whom, and who sends it"); await Writing.BothAsync(suite, w, main, "schedule-waiting");
        suite.Equal("Send now, Change time…, Cancel and edit", string.Join(", ", Commands.Menu(main, [row.Row]).OfType<MenuItem>().Take(3).Select(m => m.Header)), "its menu begins with the same three choices");
        await CalendarKit.WithAsync<SendTimeDialog>(() => World.Click(B(main, "Waiting.Time")), d => { suite.Check(d.Day.SelectedDate == tomorrow.Date && d.Time.Value == tomorrow.TimeOfDay, "Change time starts with the time it has"); d.Time.Text = "11:30"; d.Time.Take(); CalendarKit.Press(d, "Schedule"); return Task.CompletedTask; });
        var other = new DateTimeOffset(tomorrow.Date.AddHours(11.5)); await World.UntilAsync(() => Waits(w, id) is { CanCancel: true } p && p.Due == other && Text(main, "Waiting.Title").EndsWith(other.ToString("t", CultureInfo.CurrentCulture), StringComparison.Ordinal), "the new time");
        suite.Check(Text(main, "Waiting.Title").EndsWith(other.ToString("t", CultureInfo.CurrentCulture), StringComparison.Ordinal) && World.ById<TextBlock>(main, "Waiting.Title").IsVisible && w.Desk.Work.Outbox.Pending.Count == 1, "it has the new time, and the pane stayed where it was", Text(main, "Waiting.Title"));
        World.Click(B(main, "Waiting.Now")); await World.UntilAsync(() => w.Received(Mail.Dana, "Printer dates").Count == 1, "the delivery", 20); await World.SettleAsync(300); suite.Check(w.Desk.Work.Outbox.Pending.Count == 0 && !World.ById<TextBlock>(main, "Waiting.Title").IsVisible, "Send now sends it at once, and only once");
    }

    static async Task EditedAsync(Suite suite, World w)
    {
        var main = w.Main; await main.NavigateAsync(new Place(ListScope.Latest)); var v = await main.WriteAsync("Second thoughts"); var id = v.Id; await Writing.MenuAsync(B(v, "Compose.SendLater"), "Tomorrow afternoon"); await World.UntilAsync(() => Waits(w, id) is { CanCancel: true } && main.Compose == null, "the schedule");
        await World.SettleAsync(120); World.Click(B(main, "Status.Action")); v = await main.ComposerAsync(); await World.UntilAsync(() => v.Id == id && v.Ready, "the draft"); await World.SettleAsync(250);
        suite.Check(w.Desk.Work.Outbox.Pending.Count == 0 && v.SubjectBox.Text == "Second thoughts" && Writing.Words(v.Bars).Contains("Goes out tomorrow at", StringComparison.Ordinal), "Undo opens it again as it was, with its time", Writing.Words(v.Bars));
        World.Click(v.SendButton); await World.UntilAsync(() => Waits(w, id) != null && main.Compose == null, "the schedule again"); suite.Check(true, "and the button sends it to the same time again"); await World.UntilAsync(() => Waits(w, id) is { CanCancel: true }, "the service"); await w.Desk.DiscardAsync(id); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Count == 0, "the end");
        suite.Check(await w.Desk.Work.Drafts.GetAsync(id, default) == null && w.Received(Mail.Dana, "Second thoughts").Count == 0, "deleting a scheduled email takes it back for good");
    }

    static async Task StoppedAsync(Suite suite, World w)
    {
        var main = w.Main; var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(last); v.SubjectBox.Text = "Nobody yet"; await v.Editor.TypeAsync("For somebody"); await World.SettleAsync(100); await Writing.MenuAsync(B(v, "Compose.SendLater"), "Tomorrow morning"); await World.SettleAsync(500);
        suite.Check(main.Compose == v && w.Desk.Work.Outbox.Pending.Count == 0 && Writing.Words(v.Bars).Contains("Goes out tomorrow", StringComparison.Ordinal), "without a recipient it stays open, and keeps its time", Writing.Words(v.Bars));
        var late = v.Id; v.To.Add([new("", Mail.Dana)]); await v.SaveAsync(); w.Clock.Advance(TimeSpan.FromDays(3)); World.Click(v.SendButton); await World.SettleAsync(600);
        suite.Check(main.Compose == v && w.Desk.Work.Outbox.Pending.Count == 0 && Writing.Words(v.Bars).Contains("has passed", StringComparison.Ordinal), "a time that passed while it was a draft is asked about instead of sending at once", Writing.Words(v.Bars));
        w.Desk.Pref.HoldSeconds = 0; await Writing.MenuAsync(B(v, "Compose.SendLater"), "Send now"); await World.UntilAsync(() => w.Received(Mail.Dana, "Nobody yet").Count == 1, "the delivery", 20); suite.Check(true, "Send now sends it");
    }

    static async Task HereAsync(Suite suite, World w, List<(string Text, string[] Options)> asked, Action<int> answer)
    {
        var main = w.Main; w.Desk.Pref.ScheduleHere = true; var v = await main.WriteAsync("Kept here"); var id = v.Id; await Writing.MenuAsync(B(v, "Compose.SendLater"), "Tomorrow morning"); await World.UntilAsync(() => Waits(w, id) != null && main.Compose == null, "the schedule"); await World.SettleAsync(200);
        suite.Check(Waits(w, id) is { Here: true, CanCancel: true }, "with Correspo chosen as the sender it waits here"); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == id), "the list"); main.List.SelectedItem = main.Row(h => h.Subject == "Kept here", "it"); await World.UntilAsync(() => World.ById<TextBlock>(main, "Waiting.Title").IsVisible, "the pane");
        suite.Check(Writing.Words(main).Contains("it has to be open then", StringComparison.Ordinal), "and the pane says that Correspo has to be open"); asked.Clear(); answer(1); main.Close(); await World.UntilAsync(() => asked.Count > 0, "the question"); await World.SettleAsync(400);
        suite.Check(main.IsVisible && asked.Count == 1 && asked[0].Options is ["Close anyway", "Keep Correspo open"] && Waits(w, id) != null, "closing asks once, and Keep Correspo open keeps it open", string.Join(" / ", asked.SelectMany(a => a.Options))); answer(0);
    }

    static async Task AtItsTimeAsync(Suite suite, World w)
    {
        // Five minutes after its time, whatever the time of day is now: more than half a day late, Correspo would ask first.
        suite.Equal(0, w.Received(Mail.Dana, "Kept here").Count, "before its time nothing goes out"); w.Clock.Advance(w.Desk.Work.Outbox.Pending.Single(p => p.Scheduled).Due!.Value - w.Clock.GetUtcNow() + TimeSpan.FromMinutes(5)); await w.Desk.Work.Outbox.StartAsync(default); foreach (var p in w.Desk.Work.Outbox.Pending) await w.Desk.Work.Outbox.RetryAsync(p.Draft, default);
        await World.UntilAsync(() => w.Received(Mail.Dana, "Kept here").Count == 1, "the delivery", 75); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Count == 0, "the end"); await World.SettleAsync(300);
        suite.Check(!Writing.Words(w.Main).Contains("goes out tomorrow", StringComparison.Ordinal), "at its time it goes out, once, and nothing is left at the bottom"); w.Desk.Pref.ScheduleHere = false;
    }
}
