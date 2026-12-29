using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Correspo.Shell;

public enum CalendarMode { Day, WorkWeek, Week, Month, Agenda }

/// <summary>One occurrence in one calendar.</summary>
public readonly record struct EventKey(string Account, string Uid, DateTimeOffset? Occurrence)
{
    public static EventKey Of(CalendarEvent e) => new(e.Account, e.Uid, e.Occurrence);
}

/// <summary>An event placed on the user's own wall clock. <paramref name="Color"/> is the resource key of its calendar's colour.</summary>
public sealed record CalendarItem(CalendarEvent Event, DateTime Start, DateTime End)
{
    public EventKey Key => EventKey.Of(Event);
    /// <summary>Drawn across whole days instead of on the clock.</summary>
    public bool Banner => Event.AllDay || End - Start >= TimeSpan.FromDays(1);
    public bool Covers(DateTime day) => Start < day.AddDays(1) && (End > day || End == Start && Start >= day);
}

/// <summary>Calendar choices and reminder state, kept beside the mailbox they belong to.</summary>
sealed class CalendarState
{
    public sealed record Mark(DateTimeOffset Start, DateTimeOffset Until);
    public CalendarMode View { get; set; } = CalendarMode.WorkWeek;
    public WeekChoice Week { get; set; }
    public HashSet<string> Hidden { get; set; } = [];
    /// <summary>Colleagues whose calendars are shown beside the user's own.</summary>
    public List<Colleague> People { get; set; } = [];
    public bool Remind { get; set; } = true;
    /// <summary>Reminders already dealt with: dismissed ones wait for ever, snoozed ones until their time.</summary>
    public Dictionary<string, Mark> Reminders { get; set; } = [];
    public DateTimeOffset Checked { get; set; }
    /// <summary>The file is there and couldn't be read. Nothing is written over it then.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Locked { get; private set; }

    static readonly JsonSerializerOptions json = new() { WriteIndented = true };
    public static CalendarState Load(string file)
    {
        var state = SafeFile.Read<CalendarState>(file, json, out bool held) ?? new(); state.Locked = held;
        state.Hidden ??= []; state.Reminders ??= []; state.People = [.. (state.People ?? []).Where(p => p is { Account: not null, Name: not null, Address: not null })];
        if (!Enum.IsDefined(state.View)) state.View = CalendarMode.WorkWeek;
        if (!Enum.IsDefined(state.Week)) state.Week = WeekChoice.Automatic;
        return state;
    }
    public void Save(string file)
    {
        if (Locked) throw new IOException("Another program held the file with the choices for the calendar when it was opened, so Correspo leaves it as it is.");
        SafeFile.Write(file, this, json);
    }
}

public enum ReplyMode { Send, Comment, Silent }

/// <summary>The calendars of one connected mailbox: loading, every change to an event, and what the user chose to see. UI thread only.</summary>
public sealed partial class CalendarBook
{
    static readonly ConditionalWeakTable<Workspace, CalendarBook> books = [];
    static readonly string[] colors = ["Accent", "ArchiveGreen", "ReplyPurple", "Warn", "Problem"];
    public const string OrganiserOnly = "Only the organiser can change this meeting. You can propose a new time instead.", Theirs = "Only the organiser can change this meeting.";

    public Desk Desk { get; }
    public Workspace Work { get; }
    /// <summary>Null when this mailbox has no calendar Correspo can read.</summary>
    public ICalendar? Provider => Work.Provider as ICalendar;
    /// <summary>The calendar of one account, for what differs between services.</summary>
    public ICalendar? Of(string account) => Work.Provider.ServiceOf(account) as ICalendar;
    /// <summary>The accounts that have a calendar. Where no account has one, all of them, and <see cref="Obstacle"/> says why there is nothing to see.</summary>
    public IReadOnlyList<Account> Accounts => Work.Mailbox.Accounts.Where(a => Work.Can(Capability.Calendar, a.Id)).ToList() is { Count: > 0 } able ? able : Work.Mailbox.Accounts;
    internal CalendarState State { get; }
    internal CalendarReminders Reminders { get; }
    readonly string file;
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(120) };
    /// <summary>Events may have changed, here or in the mailbox.</summary>
    public event Action? Changed;
    /// <summary>Somebody asked to see an event. The key stays in <see cref="Wanted"/> until a calendar has shown it.</summary>
    public event Action? Revealed;
    public (EventKey Key, DateTime Day)? Wanted { get; set; }

    /// <summary>The book of the connected mailbox. The first call also starts its reminders.</summary>
    public static CalendarBook For(Desk desk) => books.GetValue(desk.Work, _ => new(desk));
    CalendarBook(Desk desk)
    {
        Desk = desk; Work = desk.Work; file = Path.Combine(Work.Root, "calendar.json"); State = CalendarState.Load(file);
        settle.Tick += (_, _) => { settle.Stop(); Changed?.Invoke(); };
        Reminders = new CalendarReminders(this);
        var ui = Dispatcher.CurrentDispatcher;
        void Heard(string account) => ui.InvokeAsync(() => { if (!Work.Life.IsCancellationRequested && !settle.IsEnabled) settle.Start(); });
        Work.Provider.Changed += Heard;
        void Moved() => ui.InvokeAsync(() => { Edition++; Changed?.Invoke(); }); CalendarTime.ZoneChanged += Moved;
        Work.Life.Register(() => { CalendarTime.ZoneChanged -= Moved; Work.Provider.Changed -= Heard; ui.InvokeAsync(() => { settle.Stop(); Reminders.Stop(); }); });
        Reminders.Start();
    }

    public TimeZoneInfo Zone => Work.Clock.LocalTimeZone;
    public DateTime Now => CalendarTime.In(Work.Clock.GetUtcNow(), Zone).DateTime;
    public DateTime Today => Now.Date;
    public string? Obstacle => Desk.Obstacle(Capability.Calendar);
    public WeekShape Week => WeekShape.For(State.Week, CultureInfo.CurrentCulture);
    /// <summary>The colour of an account beside its mail. In the calendar nothing is told apart by colour.</summary>
    internal static string ColorOf(IReadOnlyList<Account> all, string account)
    {
        for (int i = 0; i < all.Count; i++) if (all[i].Id == account) return colors[i % colors.Length];
        return colors[0];
    }
    public bool Shown(string account) => !State.Hidden.Contains(account);
    public void Show(string account, bool shown) { if (shown ? State.Hidden.Remove(account) : State.Hidden.Add(account)) { Keep(); Changed?.Invoke(); } }
    internal void Keep()
    {
        try { State.Save(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Desk.Record(ex); }
    }
    public CalendarItem Place(CalendarEvent e) { var (start, end) = CalendarTime.Wall(e, Zone); return new(e, start, end); }

    // ---- Reading -----------------------------------------------------------------------------------------------------

    /// <summary>Everything between two dates. One calendar that fails doesn't hide the others: its problem comes back as text.</summary>
    public async Task<(List<CalendarItem> Items, string? Problem)> LoadAsync(DateTime from, DateTime to, IEnumerable<string> accounts, CancellationToken cancel)
    {
        var found = await FetchAsync(from, to, accounts, cancel); return (Lay(found), found.Problem);
    }
    public IEnumerable<string> ShownAccounts => Accounts.Select(a => a.Id).Where(Shown).ToList();

    /// <summary>What else is on at that time in this calendar and the others the user has ticked.</summary>
    public async Task<List<CalendarItem>> ConflictsAsync(string account, string uid, DateTimeOffset start, DateTimeOffset end, CancellationToken cancel)
    {
        var (items, _) = await LoadAsync(CalendarTime.In(start, Zone).Date, CalendarTime.In(end, Zone).Date.AddDays(1), ShownAccounts.Append(account).Distinct().ToList(), cancel);
        return items.Where(i => i.Event.Uid != uid && !i.Event.Cancelled && i.Event.ShowAs != BusyStatus.Free && Moment(i.Event, false) < end && Moment(i.Event, true) > start).DistinctBy(i => (i.Event.Uid, i.Event.Occurrence)).ToList();
        DateTimeOffset Moment(CalendarEvent e, bool last) => !e.AllDay ? last ? e.End : e.Start : CalendarTime.At(last ? CalendarTime.Wall(e, Zone).End : CalendarTime.Wall(e, Zone).Start, Zone);
    }

    public static bool Mine(CalendarEvent e) => e.MyResponse is ResponseStatus.Organizer or ResponseStatus.None;
    public static bool Repeats(CalendarEvent e) => e.RecurrenceRule != null;
    static bool One(CalendarEvent e) => e.RecurrenceRule != null && e.Occurrence != null;
    /// <summary>Null when the event itself can be changed, otherwise the reason it can't.</summary>
    public string? Fixed(CalendarEvent e) => Obstacle ?? (OfOthers(e) ? $"This is in the calendar of {e.Organizer.Display}, where nothing can be changed from here." : e.Cancelled ? "This meeting was cancelled." : Mine(e) ? null : e.AllowProposals ? OrganiserOnly : Theirs);
    /// <param name="clock">Another clock than that of Windows, for the windows of invitations.</param>
    public string When(CalendarItem i, Func<DateTime, string>? clock = null) => CalendarTime.Range(i.Start, i.End, i.Event.AllDay, Today, clock);
    /// <summary>Outlook writes "Canceled:" before the title of a meeting that was called off. Correspo says so itself, and once is enough.</summary>
    public static string TitleOf(CalendarEvent e) => (e.Cancelled ? CalledOff().Replace(e.Title.Trim(), "") : e.Title.Trim()) is { Length: > 0 } t ? t : "(No title)";
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:(?:cancell?ed|ملغى|ملغاة|تم الإلغاء)\s*:\s*)+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex CalledOff();
    static string People(CalendarEvent e) => Plural(e.Attendees.Count, "person", "people");

    // ---- Windows -----------------------------------------------------------------------------------------------------

    /// <summary>Whether a new event can have an online meeting that really opens.</summary>
    public bool MeetsOnline(string? account = null) => Work.Provider.Info is { Live: false } || Of(account ?? Home ?? "")?.Meetings != null;
    /// <summary>The account a new event goes to.</summary>
    string? Home => Accounts.FirstOrDefault(a => a.Id == Desk.Windows.OfType<MainWindow>().FirstOrDefault()?.Viewed)?.Id ?? ShownAccounts.FirstOrDefault(a => Work.AccountOf(a) is { Shared: false }) ?? Accounts.FirstOrDefault(a => !a.Shared)?.Id ?? Work.Primary?.Id;
    /// <param name="online">With an online meeting from the start.</param>
    public void New(FrameWindow window, DateTime start, DateTime end, bool allDay = false, string? account = null, MailAddress? with = null, bool online = false)
    {
        if (Obstacle is { } why) { Desk.Say(why); return; }
        account ??= Home;
        if (account == null) { Desk.Say("No account is available yet."); return; }
        if (online && !MeetsOnline(account)) { Desk.Say(MeetingWindow.NoMeetings); return; }
        var zone = CalendarTime.Iana(Zone);
        var opened = MeetingWindow.Open(window, new CalendarEvent
        {
            Account = account, Id = "", Uid = "", Start = CalendarTime.At(start, Zone), End = CalendarTime.At(end, Zone), AllDay = allDay, TimeZone = zone,
            ShowAs = allDay ? BusyStatus.Free : BusyStatus.Busy, ReminderMinutes = allDay ? null : 15, Attendees = with == null ? [] : [new(with, false, ResponseStatus.NotResponded)]
        }, SeriesScope.WholeSeries);
        if (online) opened.AddLink();
    }
    /// <summary>A start that is useful to type over: the next half hour today, or the start of the working day on another date.</summary>
    public (DateTime Start, DateTime End) Suggested(DateTime? day = null)
    {
        var now = Now; var start = day is { } d && d.Date != now.Date ? d.Date.AddHours(9) : now.Date.AddMinutes((Math.Floor(now.TimeOfDay.TotalMinutes / 30) + 1) * 30);
        return (start, start.AddMinutes(30));
    }
    public async Task OpenAsync(FrameWindow window, CalendarEvent e)
    {
        if (DraftOf(e) is { } draft) { OpenDraft(window, draft); return; }
        if (OfOthers(e)) { Desk.Say($"{TitleOf(e)}, {When(Place(e))}" + (e.Location.Length > 0 ? $", {e.Location}" : "") + $". From the calendar of {e.Organizer.Display}."); return; }
        var scope = SeriesScope.WholeSeries;
        if (One(e))
        {
            int choice = Dialog.Ask(window, "Open a repeating event", $"“{TitleOf(e)}” is one of a series. What do you want to open?", "This occurrence", "The whole series", "Cancel");
            if (choice is not (0 or 1)) return;
            if (choice == 0) scope = SeriesScope.ThisOccurrence;
        }
        await FormAsync(window, e, scope);
    }
    /// <param name="moved">Where it was dragged. The event opens with that time filled in, and nothing happens before its button is pressed.</param>
    async Task FormAsync(FrameWindow window, CalendarEvent e, SeriesScope scope, CalendarEvent? moved = null) =>
        await Desk.Guard(async () =>
        {
            e = await SettledAsync(e); var occurrence = scope == SeriesScope.WholeSeries && Repeats(e) ? null : e.Occurrence;
            var fresh = Provider == null ? null : await Provider.EventByUidAsync(e.Account, e.Uid, occurrence, Work.Life);
            if (fresh == null) throw new MailException(MailError.NotFound, "It is no longer in the calendar.");
            // Changes that were kept and not sent are still wanted.
            var form = KeptOf(fresh, scope) is { } kept && kept.Event.On(fresh) is var again ? MeetingWindow.Open(window, again.Now, scope, again, kept.Id, true) : MeetingWindow.Open(window, fresh, scope); if (moved != null) form.MoveTo(moved);
        }, "Could not open the event.");
    internal Task ReopenAsync(FrameWindow window, CalendarEvent e, SeriesScope scope) => FormAsync(window, e, scope);
    public MainWindow? Main => Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m.Desk == Desk);
    public void Reveal(CalendarEvent e)
    {
        Wanted = (EventKey.Of(e), CalendarTime.Wall(e, Zone).Start.Date);
        Show(e.Account, true);
        if (Main is not { } main) return;
        MeetingForms.Front(main);
        // The main window keeps its tabs to itself, so this takes the route of its own Ctrl+2.
        main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List);
        Revealed?.Invoke();
    }

    // ---- Changing ----------------------------------------------------------------------------------------------------

    /// <summary>Shows a change at once and then makes it. What the service refuses goes back to how it was, with the reason and a way to try again.</summary>
    /// <param name="shown">How the event looks from now on. Null when nothing on screen changes.</param>
    /// <param name="again">Makes the same change once more, without asking anything again.</param>
    async Task<bool> ActAsync(FrameWindow window, Func<ICalendar, Task> act, string failed, Waiting? shown, Func<Task> again)
    {
        if (Obstacle is { } why) { Desk.Say(why); return false; }
        if (Provider is not { } calendar) return false;
        var form = window as MeetingWindow; if (shown != null) Begin(shown); form?.Leave(); bool done = false;
        try { await act(calendar); done = true; }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ex is not MailException) Desk.Record(ex);
            string text = failed + " " + Desk.Explain(ex); if (form?.Return(text) != true) Desk.Say(text, "Try again", () => _ = again(), problem: true);
        }
        finally { if (shown != null) End(shown, done); else Changed?.Invoke(); }
        return done;
    }
    /// <summary>Stores what is different in the second, and asks when the same was changed elsewhere. Backing out counts as stopped, so what the calendar shows goes back.</summary>
    async Task StoreAsync(FrameWindow window, ICalendar calendar, CalendarEvent opened, CalendarEvent next, SeriesScope scope, bool notify)
    {
        for (;;)
            try { await calendar.SaveEventAsync(next, scope, notify, Work.Life, opened: opened); return; }
            catch (EventClash clash)
            {
                var choice = ClashDialog.Ask(window, this, clash, "Cancel"); if (choice == ClashDialog.Choice.Back) throw new OperationCanceledException();
                (next, opened) = (choice == ClashDialog.Choice.Mine ? clash.Mine : clash.Theirs, clash.Now); if (EventChanges.Between(opened, next) == EventPart.None) throw new OperationCanceledException();
            }
    }
    static SeriesScope ScopeOf(CalendarEvent e) => One(e) ? SeriesScope.ThisOccurrence : SeriesScope.WholeSeries;
    static Waiting Going(CalendarEvent e, DateTimeOffset? occurrence) => new(e.Account, e.Uid, occurrence);

    /// <summary>
    /// Moves or resizes what the user sees. Of a series, only this occurrence changes. An event with other people in it opens with its new time instead: there it can be looked over,
    /// given a line of explanation, and sent.
    /// </summary>
    public async Task<bool> MoveAsync(FrameWindow window, CalendarItem item, DateTime start, DateTime end)
    {
        var e = item.Event;
        if (start == item.Start && end == item.End || end < start) return false;
        if (DraftOf(e) is { } draft) return MoveDraft(draft, e, item, start, end);
        if (Fixed(e) is { } why)
        {
            if (why == OrganiserOnly) Desk.Say(why, "Propose new time", () => _ = ProposeAsync(window, e, start, end)); else Desk.Say(why);
            return false;
        }
        var next = Moved(e, item, start, end); var scope = ScopeOf(e);
        if (e.Attendees.Count > 0) { await FormAsync(window, e, scope, next); return false; }
        string when = CalendarTime.Range(start, end, e.AllDay, Today);
        return await Go();
        Task<bool> Go()
        {
            var ready = SettledAsync(e);
            return ActAsync(window, async calendar =>
            {
                var there = await ready; await StoreAsync(window, calendar, e with { Id = there.Id, Uid = there.Uid }, next with { Id = there.Id, Uid = there.Uid }, scope, false);
                Desk.Say((One(e) ? "Moved this occurrence to " : "Moved to ") + when, "Undo", () => { (e, next) = (e with { Id = there.Id, Uid = there.Uid }, next with { Id = there.Id, Uid = there.Uid }); _ = Back(); });
            }, "Could not change the event.", new(e.Account, e.Uid, e.Occurrence) { Next = next }, Go);
        }
        Task<bool> Back() => ActAsync(window, async c => { await StoreAsync(window, c, next, e, scope, false); Desk.Say("Moved back"); }, "Could not move the event back.", new(e.Account, e.Uid, e.Occurrence) { Next = e }, Back);
    }
    CalendarEvent Moved(CalendarEvent e, CalendarItem item, DateTime start, DateTime end)
    {
        var zone = e.AllDay ? CalendarTime.Zone(e.TimeZone) ?? Zone : Zone;
        return e with { Start = start == item.Start ? e.Start : CalendarTime.At(start, zone), End = end == item.End ? e.End : CalendarTime.At(end, zone) };
    }
    bool MoveDraft(Guid id, CalendarEvent e, CalendarItem item, DateTime start, DateTime end)
    {
        if (Drafts.FirstOrDefault(d => d.Id == id) is not { Event: { } draft } || Repeats(e)) { Desk.Say("Open the draft to change its time."); return false; }
        if (Desk.Windows.OfType<MeetingWindow>().FirstOrDefault(w => w.Id == id) is { } open) { MeetingForms.Front(open); return false; }
        var next = Moved(draft.Now, item, start, end); KeepDraft(id, draft with { Now = next, At = Work.Now }); return true;
    }

    /// <summary>Deletes, cancels or declines, whichever this event calls for. Returns true when it is gone.</summary>
    public async Task<bool> DeleteAsync(FrameWindow window, CalendarEvent e, SeriesScope? decided = null)
    {
        if (OfOthers(e)) { Desk.Say(Fixed(e)!); return false; }
        if (DraftOf(e) is { } draft) return AskDiscard(window, draft);
        if (Obstacle is { } why) { Desk.Say(why); return false; }
        string title = TitleOf(e); var scope = e.Cancelled ? ScopeOf(e) : decided ?? SeriesScope.WholeSeries; bool meeting = e.Attendees.Count > 0;
        if (!e.Cancelled && decided == null && One(e))
        {
            int choice = Dialog.Warn(window, meeting && Mine(e) ? "Cancel a repeating meeting" : "Delete a repeating event", $"“{title}” is one of a series. What should go?", "This occurrence", "The whole series", "Cancel");
            if (choice is not (0 or 1)) return false;
            scope = choice == 0 ? SeriesScope.ThisOccurrence : SeriesScope.WholeSeries;
        }
        bool one = scope == SeriesScope.ThisOccurrence; var occurrence = one ? e.Occurrence : null;
        if (e.Cancelled) return await Go(false, null, () => Desk.Say("Removed from your calendar"), "Could not remove the event.");
        if (!Mine(e))
        {
            int choice = Dialog.Warn(window, "Decline and delete?", $"“{title}” leaves your calendar. {e.Organizer.Display} organised it.", "Decline and tell the organiser", "Delete without telling", "Cancel");
            if (choice is not (0 or 1)) return false;
            return await Go(choice == 0, null, () => Desk.Say(choice == 0 ? $"Declined. Your response was sent to {e.Organizer.Display}." : "Deleted. The organiser was not told."), "Could not delete the event.");
        }
        if (meeting)
        {
            var comment = CommentDialog.Ask(window, one ? "Cancel this occurrence?" : Repeats(e) ? "Cancel the whole series?" : "Cancel this meeting?", $"A cancellation of “{title}” goes to {People(e)}.", "Comment (optional)", "Send cancellation", "Keep the meeting", true);
            if (comment == null) return false;
            return await Go(true, comment.Length > 0 ? comment : null, () => Desk.Say("Meeting cancelled. The cancellation was sent."), "Could not cancel the meeting.");
        }
        // Undo makes the event again, and can't bring its files back.
        if (e.HasFiles && !Repeats(e) && Dialog.Warn(window, "Delete this event?", $"“{title}” and the files on it go for good.", "Delete", "Cancel") != 0) return false;
        return await Go(false, null, () =>
        {
            if (Repeats(e)) Desk.Say(one ? "Deleted this occurrence" : "Deleted the series"); else if (e.HasFiles) Desk.Say("Deleted " + title);
            else Desk.Say("Deleted " + title, "Undo", () => _ = Back());
        }, "Could not delete the event.");
        Task<bool> Go(bool notify, string? comment, Action said, string failed)
        {
            var ready = SettledAsync(e);
            return ActAsync(window, async c => { var there = await ready; await c.CancelEventAsync(there.Account, there.Id, occurrence, scope, notify, comment, Work.Life); said(); }, failed, Going(e, occurrence), () => Go(notify, comment, said, failed));
        }
        Task<bool> Back()
        {
            var whole = e with { Occurrence = null };
            return ActAsync(window, async c => { await c.SaveEventAsync(whole, SeriesScope.WholeSeries, false, Work.Life); Desk.Say("Restored " + title); }, "Could not restore the event.", new(e.Account, e.Uid, null) { Next = whole, New = true }, Back);
        }
    }

    /// <summary>Answers an invitation. Null when the user backed out or the answer didn't go through.</summary>
    /// <param name="decided">What the answer is for. Without it, a date of a series is asked about.</param>
    public async Task<CalendarEvent?> RespondAsync(FrameWindow window, CalendarEvent e, ResponseStatus response, ReplyMode mode, SeriesScope? decided = null)
    {
        if (Obstacle is { } why) { Desk.Say(why); return null; }
        if (decided == null && One(e))
        {
            int choice = Dialog.Ask(window, "Answer a repeating meeting", $"“{TitleOf(e)}” is one of a series. What is your answer for?", "This occurrence", "The whole series", "Cancel");
            if (choice is not (0 or 1)) return null;
            if (choice == 1) e = e with { Occurrence = null };
        }
        string? comment = null; string verb = Verb(response);
        if (mode == ReplyMode.Comment)
        {
            comment = CommentDialog.Ask(window, verb + " with a comment", $"Your response to “{TitleOf(e)}” goes to {e.Organizer.Display}.", "Comment", "Send response", "Cancel", response == ResponseStatus.Declined);
            if (comment == null) return null;
        }
        return await AnswerAsync(window, e, response, string.IsNullOrWhiteSpace(comment) ? null : comment, mode != ReplyMode.Silent, null,
            mode == ReplyMode.Silent ? $"{Done(response)}. No response was sent." : $"{Done(response)}. Your response was sent to {e.Organizer.Display}.", "Your response was not recorded.");
    }
    async Task<CalendarEvent?> AnswerAsync(FrameWindow window, CalendarEvent e, ResponseStatus response, string? comment, bool send, (DateTimeOffset, DateTimeOffset)? proposed, string said, string failed)
    {
        CalendarEvent? result = null;
        await ActAsync(window, async c =>
        {
            result = await c.RespondAsync(e.Account, e.Uid, e.Occurrence, response, comment, send, proposed, Work.Life);
            if (response == ResponseStatus.Declined) declined.Add(EventKey.Of(e)); else declined.Remove(EventKey.Of(e)); Desk.Say(said);
        }, failed, new(e.Account, e.Uid, e.Occurrence) { Change = x => Answered(x, response) }, () => AnswerAsync(window, e, response, comment, send, proposed, said, failed));
        return result;
    }
    CalendarEvent Answered(CalendarEvent e, ResponseStatus response) => e with
    {
        MyResponse = response, ShowAs = response == ResponseStatus.Tentative ? BusyStatus.Tentative : response == ResponseStatus.Accepted && e.ShowAs == BusyStatus.Tentative ? BusyStatus.Busy : e.ShowAs,
        Attendees = [.. e.Attendees.Select(a => Work.AccountOf(e.Account)?.IsSelf(a.Address.Address) == true ? a with { Status = response } : a)]
    };
    readonly HashSet<EventKey> declined = [];
    /// <summary>Whether the user declined this meeting since Correspo started. It has left the calendar, which can't say so itself.</summary>
    internal bool Declined(string account, string uid, DateTimeOffset? occurrence) => declined.Contains(new(account, uid, occurrence)) || declined.Contains(new(account, uid, null));
    public static string Verb(ResponseStatus r) => r switch { ResponseStatus.Accepted => "Accept", ResponseStatus.Tentative => "Tentative", _ => "Decline" };
    public static string Done(ResponseStatus r) => r switch { ResponseStatus.Accepted => "Accepted", ResponseStatus.Tentative => "Tentatively accepted", ResponseStatus.Declined => "Declined", ResponseStatus.Organizer => "Organiser", ResponseStatus.NotResponded => "Not answered", _ => "" };

    public async Task<CalendarEvent?> ProposeAsync(FrameWindow window, CalendarEvent e, DateTime? start = null, DateTime? end = null)
    {
        if (Obstacle is { } why) { Desk.Say(why); return null; }
        var place = Place(e);
        if (ProposeDialog.Ask(window, this, e, start ?? place.Start, end ?? place.End) is not { } answer) return null;
        return await AnswerAsync(window, e, answer.Response, answer.Comment, true, (CalendarTime.At(answer.Start, Zone), CalendarTime.At(answer.End, Zone)),
            $"Proposed {CalendarTime.Range(answer.Start, answer.End, false, Today, CalendarTime.Clock24)}. Your response was sent to {e.Organizer.Display}.", "The new time was not proposed.");
    }
    /// <summary>The organiser agrees to somebody's proposal: the meeting moves and everyone gets the update.</summary>
    public async Task<bool> AcceptProposalAsync(FrameWindow window, CalendarEvent e, DateTimeOffset start, DateTimeOffset end)
    {
        if (Fixed(e) is { } why) { Desk.Say(why); return false; }
        string when = CalendarTime.Range(CalendarTime.In(start, Zone).DateTime, CalendarTime.In(end, Zone).DateTime, false, Today, CalendarTime.Clock24);
        if (Dialog.Ask(window, "Move the meeting?", $"“{TitleOf(e)}” moves to {when}. An update goes to {People(e)}, who will be asked to answer again.", "Send update", "Cancel") != 0) return false;
        var next = e with { Start = start, End = end }; return await Go();
        Task<bool> Go() => ActAsync(window, async c => { await StoreAsync(window, c, e, next, ScopeOf(e), true); Desk.Say($"Moved to {when}. The update was sent."); }, "Could not move the meeting.", new(e.Account, e.Uid, e.Occurrence) { Next = next }, Go);
    }
    /// <summary>What is the user's own on an event: how the time looks to others, and its categories. Nobody is told.</summary>
    Task<bool> OwnAsync(FrameWindow window, CalendarEvent e, Func<CalendarEvent, CalendarEvent> change, string said, string failed) =>
        ActAsync(window, Saving(SettledAsync(e), change, said), failed, new(e.Account, e.Uid, e.Occurrence) { Change = change }, () => OwnAsync(window, e, change, said, failed));
    Func<ICalendar, Task> Saving(Task<CalendarEvent> ready, Func<CalendarEvent, CalendarEvent> change, string said) => async c =>
    {
        var e = await ready;
        // Chosen by name a moment ago, so it holds whatever was chosen elsewhere before.
        try { await c.SaveEventAsync(change(e), ScopeOf(e), false, Work.Life, opened: e); } catch (EventClash clash) { await c.SaveEventAsync(clash.Mine, ScopeOf(e), false, Work.Life, opened: clash.Now); }
        Desk.Say(said);
    };
    public Task ShowAsAsync(FrameWindow window, CalendarEvent e, BusyStatus value) => OwnAsync(window, e, x => x with { ShowAs = value }, $"Shown as {EventBlock.ShowAs(value).ToLowerInvariant()}", "Could not change how the time is shown.");
    public Task CategoriseAsync(FrameWindow window, CalendarEvent e, string name, bool on)
    {
        IReadOnlyList<string> next = [.. e.Categories.Where(c => !c.Equals(name, StringComparison.OrdinalIgnoreCase)), .. on ? new[] { name } : []];
        return OwnAsync(window, e, x => x with { Categories = next }, on ? $"Categorised as {name}" : $"Removed {name}", "Could not change the category.");
    }

    // ---- Other people ------------------------------------------------------------------------------------------------

    internal bool Able(MeetingAbility what, string account) => ((Of(account)?.Abilities ?? 0) & what) == what;
    internal bool Forwards(CalendarEvent e) => Able(MeetingAbility.Forward, e.Account) && !e.Cancelled && DraftOf(e) == null && (e.Attendees.Count > 0 || !Mine(e));
    /// <summary>Passes the invitation on. The organiser hears of it from the service.</summary>
    public async Task<bool> ForwardAsync(FrameWindow window, CalendarEvent e, SeriesScope? decided = null)
    {
        if (Obstacle is { } why) { Desk.Say(why); return false; }
        var scope = decided ?? SeriesScope.WholeSeries;
        if (decided == null && One(e))
        {
            int choice = Dialog.Ask(window, "Forward a repeating meeting", $"“{TitleOf(e)}” is one of a series. What do you want to forward?", "This occurrence", "The whole series", "Cancel");
            if (choice is not (0 or 1)) return false;
            scope = choice == 0 ? SeriesScope.ThisOccurrence : SeriesScope.WholeSeries;
        }
        if (ForwardDialog.Ask(window, this, e) is not { } to) return false;
        return await Go();
        // The window stays: forwarding changes nothing in it that the user is waiting to see.
        Task<bool> Go() => Desk.Guard(async () =>
        {
            var there = await SettledAsync(e); await Provider!.ForwardEventAsync(there, scope, to.People, to.Comment, Work.Life); Work.Mailbox.RememberRecipients(to.People);
            Desk.Say(Mine(e) ? "Invitation sent" : $"Forwarded. {e.Organizer.Display} is told."); Refresh();
        }, "The invitation was not forwarded.");
    }
    /// <summary>An ordinary new message to everyone in a meeting. Where the list of people is hidden, the message keeps it hidden.</summary>
    public Task MessageAsync(FrameWindow window, CalendarEvent e)
    {
        var self = Work.AccountOf(e.Account); MailAddress[] all = [.. new[] { e.Organizer }.Concat(e.Attendees.Where(a => !a.Resource).Select(a => a.Address)).Where(p => p.Address.Length > 0 && self?.IsSelf(p.Address) != true).DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase)];
        return Desk.ComposeAsync(window, ComposeMode.New, null, e.Account, adjust: d => Task.FromResult(e.HideAttendees && Mine(e) ? d with { Bcc = all, Subject = TitleOf(e) } : d with { To = all, Subject = TitleOf(e) }));
    }
    /// <summary>For windows that saved an event themselves.</summary>
    internal void Refresh() => Changed?.Invoke();
}
