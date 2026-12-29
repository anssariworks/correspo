using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>Screenshots of every calendar surface in light and dark, for the eye, and of its dialogs at the largest text, where nothing may be cut off. The other checks are in CalendarChecks.</summary>
sealed class CalendarLooks : IChecks
{
    public string Area => "CalendarLooks";
    public int Minimum => 14;
    public int Order => 610;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; Dialog.Answer = (_, _) => 1;
        string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "looks", prefs: p => p.Theme = "Light");
        w.Main.Press(System.Windows.Input.Key.D2, System.Windows.Input.ModifierKeys.Control, MainWindow.PressFrom.List);
        await World.UntilAsync(() => World.All<CalendarView>(w.Main).Any(), "the calendar");
        var view = World.All<CalendarView>(w.Main).First(); await view.Loading; await World.SettleAsync(500);
        await World.ShotAsync(w.Main, Shot("calendar-work-week"));
        foreach (var mode in Enum.GetValues<CalendarMode>()) { view.SetMode(mode); await view.Loading; await World.ShotAsync(w.Main, Shot("calendar-" + mode.ToString().ToLowerInvariant())); }
        view.SetMode(CalendarMode.WorkWeek); await view.Loading;
        var book = view.Book; var design = (await book.LoadAsync(book.Today.AddDays(-7), book.Today.AddDays(14), book.ShownAccounts, default)).Items;
        var call = design.First(i => i.Event.Title.Contains("design call")); var sign = design.First(i => i.Event.Title.Contains("Sign-off"));
        foreach (var dark in new[] { false, true })
        {
            w.Desk.Pref.Theme = dark ? "Dark" : "Light"; w.Desk.Pref.DarkMessages = dark; w.Desk.Restyle(); string tail = dark ? "-dark" : "";
            if (dark) { await view.Loading; await World.ShotAsync(w.Main, Shot("calendar-work-week-dark")); view.SetMode(CalendarMode.Month); await view.Loading; await World.ShotAsync(w.Main, Shot("calendar-month-dark")); view.SetMode(CalendarMode.WorkWeek); await view.Loading; }
            var own = MeetingWindow.Open(w.Main, (await book.Provider!.EventByUidAsync(call.Event.Account, call.Event.Uid, null, default))!, SeriesScope.WholeSeries);
            await World.UntilAsync(() => own.Ready, "the description"); await World.SettleAsync(600); await World.ShotAsync(own, Shot("event-organiser" + tail)); own.Close();
            var other = MeetingWindow.Open(w.Main, sign.Event, SeriesScope.WholeSeries);
            await World.UntilAsync(() => other.Ready, "the description"); await World.SettleAsync(600); await World.ShotAsync(other, Shot("event-attendee" + tail)); other.Close();
        }
        // The dialogs of the event window, in light and dark and at the largest text.
        var tomorrow = book.Today.AddDays(1).AddHours(10); var planned = CalendarTime.In(sign.Event.Start, book.Zone).DateTime;
        await CalendarKit.WithAsync<RepeatDialog>(() => RepeatDialog.Ask(w.Main, new Repeat { Kind = RepeatKind.Weekly, Days = [DayOfWeek.Monday, DayOfWeek.Wednesday], Count = 6 }, tomorrow, book.Week), async d =>
        {
            await ToolBench.ShotsAsync(w, suite, d, "dialog-repeat");
            // A day that is chosen and one that is not are one control: the same box, corners and border, and only the colours differ.
            Border? Box(DayOfWeek day) { var b = d.DayButton(day); return b.Template?.FindName("box", b) as Border; }
            Border? on = Box(DayOfWeek.Monday), off = Box(DayOfWeek.Tuesday);
            suite.Check(on != null && off != null && on.CornerRadius == off.CornerRadius && on.CornerRadius.TopLeft > 0 && on.BorderThickness == default && off.BorderThickness == default
                && (on.Background as System.Windows.Media.SolidColorBrush)?.Color == Palette.Of("AccentFill") && (off.Background as System.Windows.Media.SolidColorBrush)?.Color == Palette.Of("Field") && on.ActualHeight == off.ActualHeight,
                "In the Repeat dialog a chosen day and a day not chosen have the same box: the same corners and no outline, in different shades", on == null || off == null ? "the days are not drawn by the app's own box" : $"corners {on.CornerRadius} {off.CornerRadius}, border {on.BorderThickness} {off.BorderThickness}");
            CalendarKit.Press(d, "Cancel");
        });
        await CalendarKit.WithAsync<Dialog>(() => ZoneDialog.Ask(w.Main, book.Work.Clock.GetUtcNow()), async d => { await ToolBench.ShotsAsync(w, suite, d, "dialog-zone"); CalendarKit.Press(d, "Cancel"); });
        await CalendarKit.WithAsync<ProposeDialog>(() => ProposeDialog.Ask(w.Main, book, sign.Event, planned.AddHours(2), planned.AddHours(3)), async d => { await World.SettleAsync(600); await ToolBench.ShotsAsync(w, suite, d, "dialog-propose"); CalendarKit.Press(d, "Cancel"); });
        await CalendarKit.WithAsync<CommentDialog>(() => CommentDialog.Ask(w.Main, "Cancel this meeting?", $"A cancellation of “{call.Event.Title}” goes to 3 people.", "Comment (optional)", "Send cancellation", "Keep the meeting"), async d => { d.Comment.Text = "The proofs are late."; await ToolBench.ShotsAsync(w, suite, d, "dialog-comment"); CalendarKit.Press(d, "Keep the meeting"); });
        var answer = Dialog.Answer; Dialog.Answer = null; CalendarEvent Later(int minutes, string place) => call.Event with { Start = call.Event.Start.AddMinutes(minutes), End = call.Event.End.AddMinutes(minutes), Location = place };
        await CalendarKit.WithAsync<Dialog>(() => ClashDialog.Ask(w.Main, book, new EventClash(EventPart.Time | EventPart.Location | EventPart.Description, call.Event, Later(90, "Studio 1"), Later(60, "Room 9")), "Keep editing"), async d =>
        {
            await ToolBench.ShotsAsync(w, suite, d, "dialog-clash"); string said = CalendarInvites.Texts(d); suite.Check(said.Contains("now “Room 9”. Yours: “Studio 1”.") && said.Contains("Time: now ") && said.Contains("Description: different there too."), "the question about the same thing changed twice names both", said); CalendarKit.Press(d, "Keep editing");
        });
        Dialog.Answer = answer;
        var stage = new ReadingStage(w.Desk); await stage.ShowAsync(await CalendarKit.RowAsync(w.Desk, CalendarKit.Sam, "the sign-off invitation", h => h.Subject.Contains("Sign-off meeting"))); await World.ShotAsync(stage, Shot("bar-invitation-dark")); stage.Close();
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
        Dialog.Answer = null;
    }
}
