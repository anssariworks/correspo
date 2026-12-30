using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.CalendarKit;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>Meetings between two people, each at their own desk, through the real windows. Every result is read back from the service.</summary>
sealed class CalendarMeetings : IChecks
{
    public string Area => "CalendarMeetings";
    public int Minimum => 60;
    public int Order => 600;
    public TimeSpan Limit => TimeSpan.FromMinutes(6);

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "meetings", prefs: p => p.Theme = "Light");
        var view = await CalendarAsync(w); var book = view.Book; var mine = book.Provider!; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        await using var nadia = await Colleague.SitAsync(suite, w, Nadia);
        int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try
        {
            await SeriesAsync(suite, w, view, book, mine, nadia, said, Shot, v => answer = v);
            await InvitationsAsync(suite, w, view, book, mine, Shot);
            await ReplyWithMeetingAsync(suite, w, mine);
        }
        finally { Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    /// <summary>Acceptance scenario 13.</summary>
    static async Task SeriesAsync(Suite suite, World w, CalendarView view, CalendarBook book, ICalendar mine, Colleague nadia, List<string> said, Func<string, string> Shot, Action<int> answer)
    {
        // A London series that runs across the spring clock change, seen from the user's own zone and from Dubai.
        int year = book.Today.Month >= 3 ? book.Today.Year + 1 : book.Today.Year; var last = new DateTime(year, 3, 31); while (last.DayOfWeek != DayOfWeek.Sunday) last = last.AddDays(-1);
        DateTime first = last.AddDays(-6), second = first.AddDays(7), third = first.AddDays(14); const string title = "Colour proof review";
        DateTimeOffset Lon(DateTime day, double hour = 10) => At(day.AddHours(hour), "Europe/London"); DateTime Here(DateTimeOffset t) => CalendarTime.In(t, book.Zone).DateTime;
        await GoAsync(view, first);
        view.Press(Key.N, ModifierKeys.Control); await World.UntilAsync(() => Editing(w.Desk)?.Ready == true, "a new event"); var editor = Editing(w.Desk)!;
        suite.Equal("Save", editor.SendLabel, "a new event without people is saved, not sent");
        editor.TitleBox.Text = title; editor.PlaceBox.Text = "Studio 2"; editor.Required.Input.Text = "Nadia Khoury"; await editor.Required.ResolveAsync(); editor.Optional.Add([new("Tom Ellery", Tom)]);
        suite.Check(editor.Required.People.Count == 1 && editor.Required.People[0].Same(Nadia), "a typed colleague's name resolves in Required");
        editor.Zone = CalendarTime.Zone("Europe/London")!; When(editor, first.AddHours(10), first.AddHours(10.75)); editor.Pattern = new Repeat { Kind = RepeatKind.Weekly, Days = [DayOfWeek.Monday], Count = 4 };
        await editor.Editor!.InsertHtmlAsync("<p>Bring the calibrated swatches.</p>"); World.Click(editor.LinkButton); await World.SettleAsync(500);
        suite.Equal("Send", editor.SendLabel, "with people the button says Send");
        suite.Check(book.Zone.GetUtcOffset(Lon(first)) == TimeSpan.Zero ? editor.OtherZoneText == "" : editor.OtherZoneText.Contains(CalendarTime.Clock(Here(Lon(first)))), "the window shows the time in the user's own zone too", editor.OtherZoneText);
        suite.Check(editor.Link is { } url && new Uri(url).Host.EndsWith(".example") && World.ById<TextBlock>(editor, "Event.Link").Text.Contains("practice link"), "the online link is on a reserved domain and labelled as practice", editor.Link);
        await World.ShotAsync(editor, Shot("event-new-meeting"));
        World.Click(editor.SendButton); await ClosedAsync(w.Desk, editor);

        await LoadedAsync(view); var seen = Block(view, title).Item.Event; string uid = seen.Uid;
        Task<CalendarEvent?> Own(DateTimeOffset? at = null) => mine.EventByUidAsync(Sam, uid, at, default); Task<CalendarEvent?> Hers(DateTimeOffset? at = null) => nadia.Calendar.EventByUidAsync(Nadia, uid, at, default);
        var stored = (await Own())!;
        suite.Check(stored.TimeZone == "Europe/London" && stored.Start == Lon(first) && stored.End == Lon(first, 10.75) && stored.RecurrenceRule == "FREQ=WEEKLY;BYDAY=MO;COUNT=4", "the series is stored in London time with its pattern", $"{stored.TimeZone} {stored.Start} {stored.RecurrenceRule}");
        suite.Check(stored.BodyHtml.Contains("calibrated swatches") && stored.Location == "Studio 2" && stored.Attendees.Any(a => a.Address.Same(Tom) && a.Optional) && stored.OnlineMeetingUrl != null, "description, place, optional attendee and link are stored");
        suite.Equal(1, Mails(w, Nadia, title, "REQUEST"), "the invitation is one message in the attendee's inbox");
        suite.Equal(1, Mails(w, Tom, title, "REQUEST"), "the optional attendee is invited as well");
        var theirs = (await Hers())!; suite.Check(theirs.MyResponse == ResponseStatus.NotResponded && theirs.ShowAs == BusyStatus.Tentative, "the attendee's calendar holds it unanswered and tentative");
        var all = (await mine.EventsAsync(Sam, Lon(first).AddDays(-1), Lon(third).AddDays(8), default)).Where(e => e.Uid == uid).OrderBy(e => e.Start).ToList();
        suite.Equal("14:00, 13:00, 13:00, 13:00", string.Join(", ", all.Select(e => CalendarTime.In(e.Start, CalendarTime.Zone("Asia/Dubai")!).ToString("HH:mm"))), "in Dubai the London meeting moves an hour after the clocks change");
        await GoAsync(view, second); suite.Equal(Here(Lon(second)), Block(view, title, second).Item.Start, "the grid puts the second week at the shifted local time");

        // Nadia accepts in her own reader.
        var bar = await nadia.Stage.ShowAsync(await RowAsync(nadia.Desk, Nadia, "invitation", h => h.Subject == title));
        suite.Check(bar.Headline == "Invitation from Sam Haddad" && bar.When.Contains(CalendarTime.Clock(Here(Lon(first)))) && bar.When.Contains("Every Monday"), "the bar names the organiser, the local time and the pattern", bar.Headline + " / " + bar.When);
        suite.Check(book.Zone.GetUtcOffset(Lon(first)) == TimeSpan.Zero || bar.When.Contains("in London"), "the bar also gives the organiser's time", bar.When);
        suite.Equal("You're free", bar.Conflict, "the bar says the time is free");
        await World.ShotAsync(nadia.Stage, Shot("bar-invitation"));
        await ChooseAsync(Button(bar, "Accept"), "Send the response now"); await bar.Working; await World.SettleAsync(300);
        suite.Equal(ResponseStatus.Accepted, (await Hers())!.MyResponse, "accepting changes the attendee's calendar");
        suite.Equal(BusyStatus.Busy, (await Hers())!.ShowAs, "an accepted meeting shows as busy");
        suite.Equal(ResponseStatus.Accepted, (await Own())!.Attendees.First(a => a.Address.Same(Nadia)).Status, "the organiser's calendar records the acceptance");
        suite.Equal(1, Mails(w, Sam, "Accepted: " + title, "REPLY"), "the organiser receives one response message");
        suite.Check(nadia.Stage.Bar.Headline == "You accepted this meeting", "the attendee's bar shows the new state", nadia.Stage.Bar.Headline);
        await World.ShotAsync(nadia.Stage, Shot("bar-accepted"));
        var stage = new ReadingStage(w.Desk); var response = await stage.ShowAsync(await RowAsync(w.Desk, Sam, "response", h => h.Subject == "Accepted: " + title));
        suite.Check(response.Headline == "Nadia Khoury accepted" && World.All<TextBlock>(response).Any(t => t.Text == "1 accepted, 1 not answered"), "the organiser reads who accepted and the count so far", response.Headline);
        await World.ShotAsync(stage, Shot("bar-response"));

        // One occurrence moves by an hour, by dragging it.
        await GoAsync(view, second); view.UpdateLayout(); var block = Block(view, title, second); var at = view.Hours.PointOf(block.Item.Start.AddMinutes(20), .3);
        Dialog.Asked.Clear(); answer(1); var form = await EditorAsync(w.Desk, () => _ = DragAsync(view, block, at, new(at.X, at.Y + view.Hours.RowHeight * 2)));
        suite.Check(Dialog.Asked.Count == 0 && form.StartDay.SelectedDate == second.Date && form.StartTime.Value == TimeSpan.FromHours(11) && form.EndTime.Value == TimeSpan.FromHours(11.75), "dragging a meeting of my own opens it with the new time, and asks nothing", $"{form.StartDay.SelectedDate:d} {form.StartTime.Value} {form.EndTime.Value} {string.Join("|", Dialog.Asked)}");
        suite.Check(World.All<TextBlock>(form.SendButton).Any(t => t.Text == "Send update") && form.Required.People.Count + form.Optional.People.Count == 2 && World.All<TextBlock>(form).Any(t => t.Text == "One occurrence of a series"), "it is ready to be sent to its two people, and says that it is one occurrence"); await World.ShotAsync(form, Shot("dragged-open"));
        form.Close(); await ClosedAsync(w.Desk, form);
        suite.Check((await Own(Lon(second)))!.Start == Lon(second) && Mails(w, Nadia, "Updated: " + title) == 0, "closing it without sending leaves the meeting alone and nobody hears of it");
        suite.Check(Dialog.Asked.Count == 1 && Dialog.Asked[0].Contains("not in the calendar yet"), "closing asks first, because the new time would be lost", string.Join("|", Dialog.Asked));
        answer(0); await GoAsync(view, second); block = Block(view, title, second); form = await EditorAsync(w.Desk, () => _ = DragAsync(view, block, at, new(at.X, at.Y + view.Hours.RowHeight * 2))); World.Click(form.SendButton); await ClosedAsync(w.Desk, form); await LoadedAsync(view);
        var moved = (await Own(Lon(second)))!; suite.Check(moved.Start == Lon(second, 11) && moved.End == Lon(second, 11.75) && moved.IsException, "the dragged occurrence moves one hour in the organiser's calendar", $"{moved.Start} {moved.IsException}");
        suite.Check((await Hers(Lon(second)))!.Start == Lon(second, 11) && (await Hers(Lon(third)))!.Start == Lon(third) && (await Hers())!.Start == Lon(first), "the attendee's calendar moves that occurrence and no other");
        suite.Check((await Hers(Lon(second)))!.MyResponse == ResponseStatus.NotResponded && (await Hers(Lon(third)))!.MyResponse == ResponseStatus.Accepted, "only the moved occurrence has to be answered again");
        suite.Equal(1, Mails(w, Nadia, "Updated: " + title, "REQUEST"), "one update message arrives");

        // She proposes another time. He agrees.
        bar = await nadia.Stage.ShowAsync(await RowAsync(nadia.Desk, Nadia, "update", h => h.Subject == "Updated: " + title)); suite.Check(bar.Headline == "Sam Haddad updated one occurrence of this meeting", "the update says it concerns one occurrence", bar.Headline);
        await WithAsync<ProposeDialog>(() => World.Click(Button(bar, "Propose new time")), async form =>
        {
            var t = Here(Lon(second, 15)); form.Day.SelectedDate = t.Date; form.From.Take(t.ToString("HH:mm")); form.Comment.Text = "The press is booked until three."; await World.SettleAsync(500); await World.ShotAsync(form, Shot("dialog-propose")); CalendarKit.Press(form, "Send proposal");
        });
        await World.SettleAsync(300); suite.Equal(1, Mails(w, Sam, "New Time Proposed: " + title, "COUNTER"), "the proposal reaches the organiser");
        suite.Equal(Lon(second, 11), (await Own(Lon(second)))!.Start, "a proposal alone moves nothing");
        var counter = await stage.ShowAsync(await RowAsync(w.Desk, Sam, "proposal", h => h.Subject == "New Time Proposed: " + title));
        suite.Check(counter.Headline == "Nadia Khoury proposed a new time" && counter.When.Contains(CalendarTime.Clock(Here(Lon(second, 15)))) && Has(counter, "Accept proposal"), "the organiser sees the proposed time and can accept it", counter.Headline + " / " + counter.When);
        await World.ShotAsync(stage, Shot("bar-proposal"));
        World.Click(Button(counter, "Accept proposal")); await counter.Working; await World.SettleAsync(300);
        suite.Check((await Own(Lon(second)))!.Start == Lon(second, 15) && (await Hers(Lon(second)))!.Start == Lon(second, 15), "accepting the proposal moves the occurrence in both calendars", (await Own(Lon(second)))!.Start.ToString());
        suite.Check(!Has(stage.Bar, "Accept proposal") && World.All<TextBlock>(stage.Bar).Any(t => t.Text == "The meeting is at this time now."), "the bar then says the meeting is at that time");

        // That occurrence is cancelled, then the whole series.
        await GoAsync(view, second); view.Pane.Choose(Block(view, title, second).Item.Key, false);
        await WithAsync<CommentDialog>(() => view.Press(Key.Delete, 0), async form => { form.Comment.Text = "The proofs are late."; await World.ShotAsync(form, Shot("dialog-cancel")); CalendarKit.Press(form, "Send cancellation"); });
        await view.Working; await LoadedAsync(view);
        suite.Check(await Own(Lon(second)) == null && (await Own(Lon(third))) != null && !view.Pane.Shown.Any(b => b.Item.Event.Uid == uid), "cancelling one occurrence takes only that one from the organiser's calendar");
        suite.Check((await Hers(Lon(second)))!.Cancelled && !(await Hers(Lon(third)))!.Cancelled, "the attendee sees that occurrence as cancelled and keeps the rest");
        suite.Check(Mails(w, Nadia, "Cancelled: " + title, "CANCEL") == 1 && w.Service.Inspect(Nadia).Any(i => System.Text.Encoding.UTF8.GetString(i.Mime).Contains("The proofs are late.")), "the cancellation carries the comment");
        bar = await nadia.Stage.ShowAsync(await RowAsync(nadia.Desk, Nadia, "cancellation", h => h.Subject == "Cancelled: " + title));
        suite.Check(bar.Headline == "This occurrence was cancelled" && Has(bar, "Remove from calendar"), "the attendee's bar offers to remove the cancelled occurrence", bar.Headline); await World.ShotAsync(nadia.Stage, Shot("bar-cancelled"));
        World.Click(Button(bar, "Remove from calendar")); await bar.Working; await World.SettleAsync(200);
        suite.Check(await Hers(Lon(second)) == null && await Hers(Lon(third)) != null, "removing it takes one occurrence from the attendee's calendar");
        answer(1); await GoAsync(view, third); view.Pane.Choose(Block(view, title, third).Item.Key, false);
        await WithAsync<CommentDialog>(() => view.Press(Key.Delete, 0), form => { CalendarKit.Press(form, "Send cancellation"); return Task.CompletedTask; }); await view.Working; await World.SettleAsync(200);
        suite.Check(await Own() == null && (await Hers())!.Cancelled, "cancelling the whole series ends it for both people"); answer(0); stage.Close();
    }

    static async Task InvitationsAsync(Suite suite, World w, CalendarView view, CalendarBook book, ICalendar mine, Func<string, string> Shot)
    {
        await using var other = w.Service.Connect(Gareth); var gareth = (ICalendar)other; var day = NextMonday(book.Today.AddDays(20));
        // Arabic, long, and on top of something else.
        await mine.SaveEventAsync(new() { Account = Sam, Id = "", Uid = "", Title = "Print deadline", Start = At(day.AddHours(13), "Asia/Dubai"), End = At(day.AddHours(15), "Asia/Dubai"), TimeZone = "Asia/Dubai" }, SeriesScope.WholeSeries, false, default);
        const string arabic = "مراجعة التقرير السنوي"; var sent = await gareth.SaveEventAsync(new() { Account = Gareth, Id = "", Uid = "", Title = arabic, Location = "قاعة الاجتماعات", Start = At(day.AddHours(14), "Asia/Dubai"), End = At(day.AddHours(15), "Asia/Dubai"), TimeZone = "Europe/London", Attendees = [new(new("Sam Haddad", Sam), false, ResponseStatus.NotResponded)] }, SeriesScope.WholeSeries, true, default);
        var stage = new ReadingStage(w.Desk, 620, 560); var bar = await stage.ShowAsync(await RowAsync(w.Desk, Sam, "Arabic invitation", h => h.Subject == arabic));
        suite.Check(bar.Conflict.StartsWith("Conflicts with Print deadline"), "a clash is named with its time", bar.Conflict); await World.ShotAsync(stage, Shot("bar-conflict-narrow"));
        await WithAsync<CommentDialog>(() => _ = ChooseAsync(Button(bar, "Decline"), "Edit the response before sending…"), form => { form.Comment.Text = "أعتذر، لدي موعد آخر."; suite.Equal(FlowDirection.RightToLeft, form.Comment.FlowDirection, "an Arabic comment is typed right to left"); CalendarKit.Press(form, "Send response"); return Task.CompletedTask; });
        await bar.Working; await World.SettleAsync(300);
        suite.Check((await gareth.EventByUidAsync(Gareth, sent.Uid, null, default))!.Attendees[0].Status == ResponseStatus.Declined && Mails(w, Gareth, "") >= 0 && !(await mine.EventsAsync(Sam, sent.Start, sent.End, default)).Any(e => e.Uid == sent.Uid), "declining with a comment reaches the organiser and clears the time");
        await ChooseAsync(Button(stage.Bar, "Tentative"), "Don't send a response"); await stage.Bar.Working; await World.SettleAsync(300);
        suite.Check((await mine.EventByUidAsync(Sam, sent.Uid, null, default))!.MyResponse == ResponseStatus.Tentative && (await gareth.EventByUidAsync(Gareth, sent.Uid, null, default))!.Attendees[0].Status == ResponseStatus.Declined, "an answer kept to oneself changes only one's own calendar");
        // The event in the calendar carries the sign of that answer, in each of the three ways an event is drawn. Any other answer needs none.
        var answered = (await mine.EventByUidAsync(Sam, sent.Uid, null, default))!;
        foreach (var shape in new[] { BlockShape.Clock, BlockShape.Line, BlockShape.Row })
        {
            string Signs(ResponseStatus r) { var b = new EventBlock(book, book.Place(answered with { MyResponse = r }), shape); b.Measure(new(320, 80)); b.Arrange(new(0, 0, 320, 80)); b.UpdateLayout(); return string.Join(" ", World.All<TextBlock>(b).Where(t => t.ToolTip is string).Select(t => t.Text == Icons.Question ? "?" : t.ToolTip)); }
            suite.Equal("? |  | ",$"{Signs(ResponseStatus.Tentative)} | {Signs(ResponseStatus.Accepted)} | {Signs(ResponseStatus.NotResponded)}", $"an event answered with Tentative carries the question mark, and only that one ({shape})");
            // It is one of the signs of the calendar: the same grey and the same size as the camera beside it.
            var both = new EventBlock(book, book.Place(answered with { MyResponse = ResponseStatus.Tentative, OnlineMeetingUrl = "https://meet.example/1" }), shape); both.Measure(new(320, 80)); both.Arrange(new(0, 0, 320, 80)); both.UpdateLayout();
            var signs = World.All<TextBlock>(both).Where(t => t.Text is Icons.Question or Icons.Video).OrderBy(t => t.Text == Icons.Video).ToList(); var drawn = signs.Select(World.Ink).ToList();
            suite.Check(signs.Count == 2 && signs[0].FontSize == signs[1].FontSize && signs[0].Foreground.ToString() == signs[1].Foreground.ToString() && drawn[0].Height >= drawn[1].Height && drawn[0].Height <= signs[0].FontSize && Math.Abs(signs[0].ActualWidth + signs[0].Margin.Right - drawn[0].Right) < 1, $"and it is as grey and as tall as the signs beside it, with no more air around it ({shape})", string.Join(" / ", signs.Select((t, i) => $"{t.FontSize} {t.Foreground} {drawn[i]}")));
        }

        World.Click(Button(stage.Bar, "Show in calendar")); await LoadedAsync(view); await World.UntilAsync(() => view.Pane.ChosenItem?.Event.Uid == sent.Uid, "the tentative event to be shown"); await World.SettleAsync(200);
        suite.Check(World.All<TextBlock>(Block(view, arabic)).Any(t => t.Text == Icons.Question && t.ActualWidth > 0), "in the calendar on screen it is there too"); await World.ShotAsync(w.Main, Shot("calendar-tentative"));

        // An update makes the older message out of date.
        await gareth.SaveEventAsync(sent with { Start = sent.Start.AddDays(1), End = sent.End.AddDays(1) }, SeriesScope.WholeSeries, true, default);
        await World.UntilAsync(() => stage.Bar.Headline == "This invitation is out of date", "the old invitation to notice the update; it says " + stage.Bar.Headline); suite.Check(!Has(stage.Bar, "Accept"), "an out-of-date invitation can't be answered"); await World.ShotAsync(stage, Shot("bar-outdated"));

        // Show in calendar.
        World.Click(Button(stage.Bar, "Show in calendar")); await LoadedAsync(view); await World.UntilAsync(() => view.Pane.ChosenItem?.Event.Uid == sent.Uid, "the event to be shown");
        suite.Equal(CalendarTime.In(sent.Start.AddDays(1), book.Zone).Date, view.Pane.ChosenItem!.Start.Date, "Show in calendar opens the date and selects the event");

        // A read-only mailbox explains itself.
        w.Service.Faults.ReadOnly = true; stage.Close(); stage = new ReadingStage(w.Desk); await World.SettleAsync(100); var signoff = await RowAsync(w.Desk, Sam, "sign-off", h => h.Subject.Contains("Sign-off meeting")); bar = await stage.ShowAsync(signoff);
        suite.Check(!Button(bar, "Accept").IsEnabled && (Button(bar, "Accept").ToolTip as string) == w.Desk.Obstacle(Capability.Calendar), "in a read-only mailbox the answers are disabled with the reason", Button(bar, "Accept").ToolTip as string);
        book.Refresh(); await LoadedAsync(view); var create = w.Main.CommandButton(MailCommand.NewMeeting); suite.Check(!create.IsEnabled && (string)create.ToolTip == w.Desk.Obstacle(Capability.Calendar), "New event is disabled with the same sentence");
        w.Service.Faults.Clear(); book.Refresh(); await LoadedAsync(view); stage.Close();

        // The tolerant reader.
        var odd = Invite.Read("BEGIN:VCALENDAR\r\nMETHOD:request\r\nBEGIN:VEVENT\r\nUID:x-1\r\nDTSTART;TZID=\"/vendor/20/Europe/London\":20270601T090000\r\nDURATION:PT1H30M\r\nSUMMARY:Budget\\, part\r\n  two\\; final\r\nORGANIZER;CN=\"Weber, Jonas\":MAILTO:jonas@weberstudio.example\r\nATTENDEE;PARTSTAT=ACCEPTED;ROLE=OPT-PARTICIPANT:mailto:sam@haddad.example\r\nBEGIN:VALARM\r\nSUMMARY:Alarm\r\nTRIGGER:-PT15M\r\nEND:VALARM\r\nX-ODD\r\nEND:VEVENT\r\nEND:VCALENDAR", TimeZoneInfo.Utc);
        suite.Check(odd is { Method: "REQUEST", Title: "Budget, part two; final" } && odd.Start == At(new(2027, 6, 1, 9, 0, 0), "Europe/London") && odd.End - odd.Start == TimeSpan.FromMinutes(90) && odd.Organizer == new MailAddress("Weber, Jonas", "jonas@weberstudio.example") && odd.Attendees is [{ Optional: true, Status: ResponseStatus.Accepted }], "a folded, quoted invitation with a vendor zone and a duration is read correctly", odd?.ToString());
        suite.Check(Invite.Read("BEGIN:VCALENDAR\nMETHOD:REQUEST\nBEGIN:VEVENT\nUID:1\nDTSTART:nonsense\nEND:VEVENT", TimeZoneInfo.Utc) == null && Invite.Read("not a calendar", TimeZoneInfo.Utc) == null, "a broken invitation gives no bar instead of a wrong one");
    }

    static async Task ReplyWithMeetingAsync(Suite suite, World w, ICalendar mine)
    {
        var row = await RowAsync(w.Desk, Sam, "mail with several people", h => h is { Kind: ItemKind.Mail, Outgoing: false } && h.Cc.Count > 0 && h.To.Count > 0 && h.From.Address.EndsWith("cove.example"));
        var editor = await EditorAsync(w.Desk, () => Meetings.New(w.Main, row)); var h = row.Header; var account = w.Desk.Work.AccountOf(Sam)!;
        suite.Check(editor.Required.People.Any(p => p.Same(h.From.Address)) && h.To.Where(p => !account.IsSelf(p.Address)).All(p => editor.Required.People.Any(r => r.Same(p.Address))) && h.Cc.Where(p => !account.IsSelf(p.Address)).All(p => editor.Optional.People.Any(r => r.Same(p.Address)) || editor.Required.People.Any(r => r.Same(p.Address)))
            && !editor.Required.People.Concat(editor.Optional.People).Any(p => account.IsSelf(p.Address)), "Reply with meeting invites everyone in the message except the user");
        string html = await editor.Editor!.HtmlAsync(); suite.Check(editor.TitleBox.Text == SubjectText.Display(h.Subject) && html.Contains("From:") && html.Contains(h.From.Address), "it takes the subject as its title and quotes the message", editor.TitleBox.Text);
        suite.Check(!editor.Dirty, "an untouched prepared meeting closes without a question"); editor.Close();
    }
}
