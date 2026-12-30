namespace Correspo.Shell;

/// <summary>Above a meeting message: when and where in the user's own time, what else is on, and the actions that still make sense.</summary>
public sealed class MeetingBar : Border
{
    readonly CalendarBook book; readonly FrameWindow window; readonly MessageRow row; readonly Invite invite;
    readonly StackPanel body = new(); readonly CancellationTokenSource life = new();
    CalendarEvent? found; (CalendarEvent? Event, long Asked) said; List<CalendarItem> conflicts = []; bool looked, loading, again;
    string Account => row.Key.Account;
    internal string Headline { get; private set; } = "";
    internal string When { get; private set; } = "";
    internal string Conflict { get; private set; } = "";
    internal CalendarEvent? Event => found;
    internal bool Looked => looked;
    /// <summary>An action started from the bar, for callers that need to know when it has finished.</summary>
    internal Task Working { get; private set; } = Task.CompletedTask;

    /// <summary>What was last known about each meeting, so a bar that is rebuilt doesn't flicker through an empty state.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CalendarBook, Dictionary<string, ((CalendarEvent? Event, long Asked) Said, List<CalendarItem> Conflicts)>> recent = [];

    public static MeetingBar? For(Desk desk, FrameWindow window, MessageRow row, MessageContent content)
    {
        if (content.Calendar == null || !desk.Connected) return null;
        var book = CalendarBook.For(desk);
        return Invite.Read(content.Calendar, book.Zone) is { } invite && invite.Method is "REQUEST" or "CANCEL" or "REPLY" or "COUNTER" ? new(book, window, row, invite) : null;
    }
    MeetingBar(CalendarBook book, FrameWindow window, MessageRow row, Invite invite)
    {
        this.book = book; this.window = window; this.row = row; this.invite = invite;
        // The same place as the other information bars above a message, which ReaderView.Bar sets.
        Padding = new(Space.X4, Space.X3, Space.X4, Space.X3); Margin = new(24, 0, 20, 7); this.Tint("Notice").Id("Meeting.Bar"); SetResourceReference(CornerRadiusProperty, "ControlRadius"); Child = body;
        if (recent.TryGetValue(book, out var known) && known.TryGetValue(Key, out var last)) { (said, conflicts) = last; found = book.Over(said); looked = true; }
        Draw();
        Loaded += (_, _) => { book.Changed -= Reload; book.Changed += Reload; Reload(); }; Unloaded += (_, _) => book.Changed -= Reload;
    }
    string Key => $"{Account}|{invite.Uid}|{invite.Occurrence:O}|{invite.Method}|{invite.Start:O}";
    // What the user has just answered or changed shows before the calendar is asked again.
    void Reload() { if (looked) { found = book.Over(said); Draw(); } _ = LoadAsync(); }
    async Task LoadAsync()
    {
        if (loading) { again = true; return; }
        loading = true;
        try
        {
            do
            {
                again = false;
                if (book.Provider == null) break;
                var asked = await book.FindAsync(Account, invite.Uid, invite.Occurrence, book.Work.Life); var e = asked.Event;
                var (start, end) = Time(e);
                var clash = invite.Method == "CANCEL" || e is { Cancelled: true } || Mine(e) && invite.Method != "COUNTER" ? [] : await book.ConflictsAsync(Account, invite.Uid, start, end, book.Work.Life);
                said = asked; found = book.Over(said); conflicts = clash; looked = true;
                var known = recent.GetValue(book, _ => []); if (known.Count > 300) known.Clear(); known[Key] = (asked, clash);
                Draw();
            } while (again);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ex is not MailException) book.Desk.Record(ex); Draw("Your calendar could not be read. " + Desk.Explain(ex)); }
        finally { loading = false; }
    }
    bool Mine(CalendarEvent? e) => e != null ? CalendarBook.Mine(e) : book.Work.AccountOf(Account)?.IsSelf(invite.Organizer.Address) == true;
    bool Stale(CalendarEvent? e) => invite.Method == "REQUEST" && e != null && !e.Cancelled && e.Sequence > invite.Sequence && (e.Start != invite.Start || e.End != invite.End);
    /// <summary>A proposal shows the time proposed. Everything else shows the meeting's own time.</summary>
    (DateTimeOffset, DateTimeOffset) Time(CalendarEvent? e) => (invite.Start, invite.End);

    static string Who(MailAddress a) => a.Display;
    void Draw(string? problem = null)
    {
        body.Children.Clear(); var e = found; var h = row.Header; string glyph = Icons.Calendar, color = "Accent"; bool answer = false, propose = false, show = e != null; string? remove = null; bool accept = false; string extra = "";
        var from = h.From; bool one = invite.Occurrence != null; string meeting = one ? "This occurrence" : "This meeting";
        switch (invite.Method)
        {
            case "CANCEL":
                glyph = Icons.Close; color = "Problem"; Headline = meeting + " was cancelled";
                if (looked && e == null) extra = Mine(e) ? "" : "It is no longer in your calendar.";
                else if (e is { Cancelled: false } && !Mine(e)) extra = "It has been arranged again since, and is in your calendar.";
                if (e is { Cancelled: true }) remove = "Remove from calendar";
                break;
            case "REPLY":
                var said = invite.Attendees.FirstOrDefault(a => a.Address.Same(from.Address))?.Status ?? invite.Attendees.FirstOrDefault()?.Status ?? ResponseStatus.NotResponded;
                (glyph, color) = Look(said); Headline = h.Outgoing ? "You " + Past(said) : $"{Who(from)} {Past(said)}"; if (one) Headline += " this occurrence";
                if (e != null && Mine(e)) extra = Tally(e);
                break;
            case "COUNTER":
                glyph = Icons.Clock; Headline = h.Outgoing ? "You proposed a new time" : $"{Who(from)} proposed a new time";
                if (e != null && Mine(e) && !e.Cancelled)
                {
                    if (e.Start == invite.Start && e.End == invite.End) { extra = "The meeting is at this time now."; (glyph, color) = Look(ResponseStatus.Accepted); }
                    else { accept = true; extra = $"The meeting is on {book.When(book.Place(e))} at the moment."; }
                }
                else if (looked && e == null && !h.Outgoing) extra = "The meeting is no longer in your calendar.";
                break;
            default:
                if (Mine(e)) { Headline = "You organised " + (one ? "this occurrence" : "this meeting"); if (e != null) extra = e.Cancelled ? "" : Tally(e); else if (looked) extra = "It is no longer in your calendar."; }
                else if (looked && e == null && problem == null && book.Declined(Account, invite.Uid, invite.Occurrence)) { (glyph, color) = Look(ResponseStatus.Declined); Headline = "You declined " + (one ? "this occurrence" : "this meeting"); }
                else if (looked && e == null && problem == null && book.Provider != null) { Headline = $"Invitation from {Who(Organizer)}"; extra = "It is no longer in your calendar."; }
                else if (e is { Cancelled: true }) { glyph = Icons.Close; color = "Problem"; Headline = meeting + " was cancelled"; remove = "Remove from calendar"; }
                else if (Stale(e)) { glyph = Icons.Warning; color = "Warn"; Headline = "This invitation is out of date"; extra = $"The meeting is on {book.When(book.Place(e!))} now."; }
                else
                {
                    var mine = e?.MyResponse ?? ResponseStatus.NotResponded; answer = true; propose = e?.AllowProposals != false;
                    if (mine is ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined) { (glyph, color) = Look(mine); Headline = "You " + Past(mine) + (one ? " this occurrence" : " this meeting"); if (mine == ResponseStatus.Declined) show = false; }
                    else Headline = invite.Sequence > 0 ? $"{Who(Organizer)} updated {(one ? "one occurrence of this meeting" : "this meeting")}" : $"Invitation from {Who(Organizer)}";
                }
                break;
        }
        bool forwarded = invite.Method == "REQUEST" && !h.Outgoing && invite.Organizer.Address.Length > 0 && !from.Same(invite.Organizer.Address); if (forwarded && answer && extra.Length == 0) extra = $"{Who(from)} forwarded it to you.";
        if (answer && e is { RequestResponses: false } && e.MyResponse == ResponseStatus.NotResponded) extra = (extra.Length > 0 ? extra + " " : "") + "The organiser doesn't ask for an answer.";
        bool going = e != null && book.OnItsWay(e); if (going) extra = "On its way…";
        var icon = Symbol(glyph, color); if (going) icon.Opacity = .55; icon.VerticalAlignment = VerticalAlignment.Top; icon.Margin = new(0, 2, Space.X3, 0);
        var facts = new StackPanel(); var line = new DockPanel(); line.DockIn(icon); line.DockIn(facts); body.Children.Add(line);
        TextBlock Put(string text, string tint = "Ink", double size = Type.Secondary, bool strong = false, double top = Space.X1) { var t = Wrapped("", tint, size); t.Bidi(text); t.FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal; t.Margin = new(0, top, 0, 0); facts.Children.Add(t); return t; }
        Put(Headline, size: Type.Body, strong: true, top: 0).Id("Meeting.State");
        var shown = book.Place(e != null && invite.Method == "REQUEST" && !Stale(e) ? e : invite.As(Account)); When = book.When(shown);
        if (invite.Rule != null && !one && invite.Method != "COUNTER") When += ". " + Repeat.Read(invite.Rule, shown.Start, invite.Zone ?? book.Zone).Describe();
        if (!invite.AllDay && invite.Zone is { } zone && !CalendarTime.SameTime(zone, book.Zone, invite.Start)) When += $"  ({Other(shown.Event.Start, shown.Event.End, zone)} in {CalendarTime.City(zone)})";
        var when = Put(When).Id("Meeting.When"); if (invite.Method == "CANCEL" || e is { Cancelled: true }) when.TextDecorations = TextDecorations.Strikethrough;
        if (invite.Location.Length > 0) Put(invite.Location, "Sub");
        if (extra.Length > 0) Put(extra, "Sub").Id("Meeting.Note");
        Conflict = "";
        if (looked && e is not { Cancelled: true } && (answer || accept))
        {
            Conflict = conflicts.Count == 0 ? "You're free" : "Conflicts with " + string.Join(", ", conflicts.Take(2).Select(c => $"{(c.Event.Private && c.Event.Account != Account ? "a private event" : CalendarBook.TitleOf(c.Event))} ({(c.Banner ? "all day" : CalendarTime.Clock(c.Start) + "–" + CalendarTime.Clock(c.End))})")) + (conflicts.Count > 2 ? $" and {conflicts.Count - 2} more" : "");
            var mark = Symbol(conflicts.Count == 0 ? Icons.Tick : Icons.Warning, conflicts.Count == 0 ? "ArchiveGreen" : "Warn", Type.Caption); mark.VerticalAlignment = VerticalAlignment.Top;
            var text = Wrapped("", "Ink", Type.Secondary); text.Bidi(Conflict); text.Id("Meeting.Conflict"); var pair = new DockPanel { Margin = new(0, Space.X1, 0, 0) }; mark.Margin = new(0, 3, Space.X2, 0); pair.DockIn(mark); pair.DockIn(text); facts.Children.Add(pair);
        }
        if (problem != null) Put(problem, "Warn");

        // The first button starts under the text, past the icon. Each button brings its own gap to the left and below.
        var buttons = new WrapPanel { Margin = new(Metric.Glyph + Space.X3 - Space.X2, Space.X3, 0, -Space.X1) }; string? why = book.Obstacle ?? (problem != null || !looked ? "Your calendar is still being read." : null);
        Button Add(string name, Action run, bool blocked = false, string? id = null)
        {
            var b = Btn(name, LabelText(name, "Ink", Type.Secondary), run).Id("Meeting." + (id ?? name)); b.Tint("Paper"); b.Padding = new(Space.X3, 0, Space.X3, 0); b.Margin = new(Space.X2, 0, 0, Space.X1); b.MinHeight = Metric.IconButton; b.ToolTip = null;
            if (blocked && why != null) { b.IsEnabled = false; b.ToolTip = why; ToolTipService.SetShowOnDisabled(b, true); }
            buttons.Children.Add(b); return b;
        }
        if (answer) foreach (var b in Answers(e?.MyResponse ?? ResponseStatus.NotResponded, e?.RequestResponses != false, why, (r, mode) => Working = AnswerAsync(r, mode))) buttons.Children.Add(b);
        if (accept) Add("Accept proposal", () => Working = book.AcceptProposalAsync(window, e!, invite.Start, invite.End), true);
        if (propose) Add("Propose new time", () => Working = book.ProposeAsync(window, e!), true);
        if (remove != null) Add(remove, () => Working = book.DeleteAsync(window, e!), true);
        if (show) Add("Show in calendar", () => book.Reveal(e!));
        if (buttons.Children.Count > 0) body.Children.Add(buttons);
        this.Named($"{Headline}. {When}. {Conflict}");
    }
    MailAddress Organizer => invite.Organizer.Address.Length > 0 ? invite.Organizer : row.Header.From;
    string Other(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone)
    {
        DateTime a = CalendarTime.In(start, zone).DateTime, b = CalendarTime.In(end, zone).DateTime, mine = CalendarTime.In(start, book.Zone).DateTime;
        return (a.Date != mine.Date ? CalendarTime.Day(a) + ", " : "") + CalendarTime.Clock(a) + "–" + CalendarTime.Clock(b);
    }
    async Task AnswerAsync(ResponseStatus r, ReplyMode mode) { if (found is { } e && await book.RespondAsync(window, e, r, mode, SeriesScope.ThisOccurrence) != null) await LoadAsync(); }

    static string Past(ResponseStatus r) => r switch { ResponseStatus.Accepted => "accepted", ResponseStatus.Tentative => "tentatively accepted", ResponseStatus.Declined => "declined", _ => "answered" };
    static (string, string) Look(ResponseStatus r) => r switch { ResponseStatus.Accepted => (Icons.Tick, "ArchiveGreen"), ResponseStatus.Tentative => (Icons.Question, "Warn"), ResponseStatus.Declined => (Icons.Close, "Problem"), _ => (Icons.Calendar, "Accent") };
    internal static TextBlock Mark(ResponseStatus r, double size) { var (glyph, color) = Look(r); return Symbol(glyph, color, size); }
    internal static string Tally(CalendarEvent e)
    {
        var parts = new[] { (ResponseStatus.Accepted, "accepted"), (ResponseStatus.Tentative, "tentative"), (ResponseStatus.Declined, "declined"), (ResponseStatus.NotResponded, "not answered") }
            .Select(p => (Count: e.Attendees.Count(a => a.Status == p.Item1 || p.Item1 == ResponseStatus.NotResponded && a.Status == ResponseStatus.None), p.Item2)).Where(p => p.Count > 0).Select(p => $"{p.Count} {p.Item2}");
        return string.Join(", ", parts);
    }

    /// <summary>Accept, Tentative and Decline, each opening Outlook's three ways to answer.</summary>
    internal static IEnumerable<Button> Answers(ResponseStatus now, bool asked, string? why, Action<ResponseStatus, ReplyMode> answer)
    {
        foreach (var r in new[] { ResponseStatus.Accepted, ResponseStatus.Tentative, ResponseStatus.Declined })
        {
            Button b = null!; string verb = CalendarBook.Verb(r); var mark = Mark(r, Type.Caption); var text = LabelText(verb, "Ink", Type.Secondary, now == r); text.Margin = new(Space.X2, 0, 0, 0);
            b = Btn(verb, Line(mark, text, Tools.Drop()), () => Pop(b, Choices(r, asked, mode => answer(r, mode)))).Id("Meeting." + verb); b.Tint(now == r ? "Pick" : "Paper"); b.Padding = new(Space.X3, 0, Space.X3, 0); b.Margin = new(Space.X2, 0, 0, Space.X1); b.MinHeight = Metric.IconButton; b.ToolTip = null;
            if (r == ResponseStatus.Declined) b.Red();
            if (now == r) b.Named(verb + ", your current response");
            if (why != null) { b.IsEnabled = false; b.ToolTip = why; ToolTipService.SetShowOnDisabled(b, true); }
            yield return b;
        }
    }
    /// <param name="asked">Where the organiser asked for no answers, the quiet way comes first.</param>
    internal static IEnumerable<Control> Choices(ResponseStatus r, bool asked, Action<ReplyMode> chosen)
    {
        (string, ReplyMode)[] ways = [("Send the response now", ReplyMode.Send), ("Edit the response before sending…", ReplyMode.Comment), ("Don't send a response", ReplyMode.Silent)];
        foreach (var (name, mode) in asked ? ways : [ways[2], ways[0], ways[1]])
        {
            var item = Option(name, () => chosen(mode)); yield return r == ResponseStatus.Declined ? item.Red() : item;
        }
    }
}
