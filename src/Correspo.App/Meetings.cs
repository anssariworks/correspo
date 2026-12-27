namespace Correspo.Shell;

/// <summary>Meetings as the mail side sees them: the bar above an invitation and a new event made from a message.</summary>
public static class Meetings
{
    public static FrameworkElement? BarFor(Desk desk, FrameWindow window, MessageRow row, MessageContent content) => MeetingBar.For(desk, window, row, content);

    /// <summary>A new event, or a meeting with everyone in the message when there is one.</summary>
    /// <param name="online">With an online meeting from the start.</param>
    public static void New(FrameWindow window, MessageRow? source, bool online = false)
    {
        var desk = window.Desk; if (!desk.Connected) { desk.Say("The mailbox is still opening."); return; }
        var book = CalendarBook.For(desk);
        if (book.Obstacle is { } why) { desk.Say(why); return; }
        var (start, end) = book.Suggested();
        if (source == null) { if (!CalendarView.New(window, online)) book.New(window, start, end, online: online); return; }
        _ = desk.Guard(async () =>
        {
            var h = source.Header; var account = desk.Work.AccountOf(source.Key.Account) ?? desk.Work.Primary ?? throw new MailException(MailError.Offline, "No account is available yet.");
            var content = await desk.Work.Mailbox.ContentAsync(source.Key, desk.Work.Life);
            var quote = await Task.Run(() => desk.Work.Formats.Quote(h, content));
            // A calendar entry has no attached files, so pictures of the original stay in the message.
            quote = System.Text.RegularExpressions.Regex.Replace(quote, @"<img\b[^>]*\bsrc\s*=\s*[""']?cid:[^>]*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var required = Others([.. h.Outgoing ? [] : new[] { h.From }, .. h.To]); var optional = Others(h.Cc).Where(c => !required.Any(r => r.Same(c.Address)));
            List<MailAddress> Others(IEnumerable<MailAddress> people) => people.Where(p => p.Address.Length > 0 && !account.IsSelf(p.Address)).DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).ToList();
            MeetingWindow.Open(window, new CalendarEvent
            {
                Account = account.Id, Id = "", Uid = "", Title = SubjectText.Display(h.Subject), BodyHtml = "<div><br></div>" + quote, Start = CalendarTime.At(start, book.Zone), End = CalendarTime.At(end, book.Zone), TimeZone = CalendarTime.Iana(book.Zone),
                Attendees = [.. required.Select(p => new Attendee(p, false, ResponseStatus.NotResponded)), .. optional.Select(p => new Attendee(p, true, ResponseStatus.NotResponded))]
            }, SeriesScope.WholeSeries);
        }, "Could not prepare the meeting, so nothing was opened.");
    }
}

public static class Calendar
{
    public static FrameworkElement Create(Desk desk, FrameWindow window) => new CalendarView(desk, window);
}
