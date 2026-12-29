namespace Correspo.Shell;

/// <summary>A change the user made, shown on top of what the calendar says until the calendar says it too.</summary>
sealed class Waiting(string account, string uid, DateTimeOffset? occurrence)
{
    public string Account => account;
    public string Uid => uid;
    /// <summary>The one date it is about, or null for the event or the whole series.</summary>
    public DateTimeOffset? Occurrence => occurrence;
    /// <summary>The event as it will be, in the place of what is there. Null when it only changes, or goes.</summary>
    public CalendarEvent? Next { get; init; }
    /// <summary>What becomes of each event it is about. Null means that it goes.</summary>
    public Func<CalendarEvent, CalendarEvent?>? Change { get; init; }
    public bool New { get; init; }
    /// <summary>The draft it is made from, which steps aside for it.</summary>
    public Guid? Draft { get; init; }
    /// <summary>When the service accepted it, in the count of <see cref="CalendarBook"/>. Whatever was asked for before that may not know of it yet.</summary>
    public long? Settled { get; set; }
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Meant(CalendarEvent e) => e.Account == account && e.Uid == uid && (occurrence == null || e.Occurrence == occurrence);
}

/// <summary>What the calendars said about some days, and when they were asked.</summary>
sealed record Fetched(List<CalendarEvent> Events, DateTime From, DateTime To, HashSet<string> Accounts, string? Problem, long Asked)
{
    public HashSet<string> Failed { get; init; } = [];
    /// <summary>For a calendar that shows what it said earlier, when that was.</summary>
    Dictionary<string, long> Earlier { get; init; } = [];
    public long AskedOf(string account) => Earlier.GetValueOrDefault(account, Asked);
    /// <summary>A calendar that can't be reached keeps showing what it last said about these days, so losing the connection doesn't look like an empty week.</summary>
    /// <param name="part">Also when it was asked about only some of these days.</param>
    public Fetched Or(Fetched? before, bool part = false)
    {
        if (Failed.Count == 0 || before == null || !part && (before.From > From || before.To < To) || !before.Accounts.Overlaps(Failed)) return this;
        return this with { Events = [.. Events, .. before.Events.Where(e => Failed.Contains(e.Account))], Earlier = Failed.Where(before.Accounts.Contains).ToDictionary(a => a, before.AskedOf) };
    }
}

public sealed partial class CalendarBook
{
    readonly List<Waiting> waiting = [];
    long count;
    /// <summary>Goes up with every change that shows before the calendar has it, so a view knows when to draw what it has again.</summary>
    internal long Edition { get; private set; }

    /// <summary>Whether a change to this event is still on its way.</summary>
    internal bool OnItsWay(CalendarEvent e) => waiting.Any(w => w.Settled == null && w.Meant(e));

    /// <summary>Shows a change everywhere at once. <see cref="End"/> follows when the service has answered.</summary>
    internal Waiting Begin(Waiting w) { waiting.Add(w); Edition++; Changed?.Invoke(); return w; }
    /// <summary>Accepted, a change stays on screen until the calendars were asked again. Refused, it is gone at once.</summary>
    internal void End(Waiting w, bool accepted)
    {
        if (accepted) w.Settled = ++count; else waiting.Remove(w);
        waiting.RemoveAll(o => o.Settled < count - 200); Edition++; w.Done.TrySetResult(); Changed?.Invoke();
    }
    /// <summary>An event that isn't in the calendar yet has no place to open or delete. This waits for the service to give it one.</summary>
    async Task<CalendarEvent> SettledAsync(CalendarEvent e)
    {
        foreach (var w in waiting.Where(w => w.Settled == null && w.Meant(e)).ToList()) await w.Done.Task;
        return e.Id.Length > 0 || Provider == null ? e : await Provider.EventByUidAsync(e.Account, e.Uid, e.Occurrence, Work.Life) ?? throw new MailException(MailError.NotFound, "It is no longer in the calendar.");
    }

    internal async Task<Fetched> FetchAsync(DateTime from, DateTime to, IEnumerable<string> accounts, CancellationToken cancel, bool people = false)
    {
        long asked = ++count; var all = accounts.ToHashSet(); if (Provider is not { } calendar) return new([], from, to, all, null, asked);
        // A day either side, because all-day events are stored in their own zone.
        DateTimeOffset first = CalendarTime.At(from.AddDays(-1), Zone), last = CalendarTime.At(to.AddDays(1), Zone);
        string? problem = null; HashSet<string> failed = [];
        async Task<IReadOnlyList<CalendarEvent>> One(string account)
        {
            try { return await calendar.EventsAsync(account, first, last, cancel); }
            catch (MailException ex) { problem = $"{Work.AccountOf(account)?.Name ?? "One calendar"} could not be loaded. {ex.Message}"; failed.Add(account); return []; }
        }
        // Colleagues are asked together, and never for what concerns only the user: reminders, conflicts and the dates that are bold.
        void Missing(IEnumerable<Colleague> who, MailException ex) { problem ??= $"The calendar of {string.Join(", ", who.Select(p => p.Name))} could not be loaded. {ex.Message}"; foreach (var p in who) failed.Add(p.Id); }
        var others = people ? PeopleAsync(calendar, first, last, Missing, cancel) : Task.FromResult<IReadOnlyList<CalendarEvent>>([]);
        var found = await Task.WhenAll([.. all.ToList().Select(One), others]); if (people) all.UnionWith(ShownPeople.Select(p => p.Id));
        return new([.. found.SelectMany(l => l)], from, to, all, problem, asked) { Failed = failed };
    }
    /// <summary>What is on in those days: what the calendars said, with what the user has changed since.</summary>
    /// <param name="drafts">Also the events that are only written so far. They take nobody's time.</param>
    internal List<CalendarItem> Lay(Fetched f, bool drafts = false)
    {
        var all = f.Events.ToList();
        foreach (var w in waiting.Where(w => !(w.Settled < f.AskedOf(w.Account))))
            if (w.Next is { } next)
            {
                // While a new event is being made, the service may show it already, under a name of its own.
                all.RemoveAll(e => w.Meant(e) || w.New && Mine(e) && (e.Account, e.Title, e.Start, e.End) == (next.Account, next.Title, next.Start, next.End));
                if (f.Accounts.Contains(next.Account)) all.AddRange(Dates(next, f.From, f.To));
            }
            else all = [.. all.Select(e => w.Meant(e) ? w.Change?.Invoke(e) : e).OfType<CalendarEvent>().Where(e => !(w.Meant(e) && e.MyResponse == ResponseStatus.Declined))];
        if (drafts) all.AddRange(Drafts.Where(d => !d.Event.Known && f.Accounts.Contains(d.Event.Now.Account) && !waiting.Any(w => w.Draft == d.Id)).SelectMany(d => Dates(Shown(d.Id, d.Event), f.From, f.To)));
        return [.. all.Select(Place).Where(i => i.Start < f.To && (i.End > f.From || i.End == i.Start && i.Start >= f.From)).OrderBy(i => i.Start).ThenByDescending(i => i.End).ThenBy(i => i.Event.Title, StringComparer.CurrentCulture)];
    }
    /// <summary>The dates of an event the service hasn't worked out yet. Of a pattern only the service understands, the first one shows.</summary>
    IEnumerable<CalendarEvent> Dates(CalendarEvent e, DateTime from, DateTime to)
    {
        if (e.RecurrenceRule == null || e.Occurrence != null || CalendarTime.Zone(e.TimeZone) is not { } zone) { yield return e; yield break; }
        DateTime start = CalendarTime.In(e.Start, zone).DateTime, end = CalendarTime.In(e.End, zone).DateTime; var pattern = Repeat.Read(e.RecurrenceRule, start, zone);
        if (pattern.Foreign != null || pattern.Kind == RepeatKind.None) { yield return e with { Occurrence = e.Start }; yield break; }
        for (var after = from.AddDays(-1) - (end - start); pattern.Next(start, after) is { } day && day <= to.AddDays(1); after = day.AddDays(1))
        {
            var at = CalendarTime.At(day + start.TimeOfDay, zone);
            yield return e with { Start = at, End = CalendarTime.At(day + start.TimeOfDay + (end - start), zone), Occurrence = at };
        }
    }

    /// <summary>One event as its calendar has it, with when that was asked.</summary>
    internal async Task<(CalendarEvent? Event, long Asked)> FindAsync(string account, string uid, DateTimeOffset? occurrence, CancellationToken cancel)
    {
        long asked = ++count; return (Provider == null ? null : await Provider.EventByUidAsync(account, uid, occurrence, cancel), asked);
    }
    /// <summary>The same event with what the user has changed since.</summary>
    internal CalendarEvent? Over((CalendarEvent? Event, long Asked) found)
    {
        var e = found.Event;
        foreach (var w in waiting.Where(w => !(w.Settled < found.Asked)))
            if (e != null && w.Meant(e)) e = w.Next is { } next ? next.Occurrence == e.Occurrence ? next with { Id = e.Id } : e : w.Change?.Invoke(e);
        return e;
    }

    // ---- Drafts ------------------------------------------------------------------------------------------------------

    List<(Guid Id, UnsavedEvent Event)>? drafts;
    /// <summary>Events that were written and not sent, the newest first.</summary>
    internal IReadOnlyList<(Guid Id, UnsavedEvent Event)> Drafts => drafts ??= [.. UnsavedEvent.All(Work, true).OrderByDescending(d => d.Event.At)];
    const string DraftUid = "draft:";
    static CalendarEvent Shown(Guid id, UnsavedEvent d) => d.Now with { Uid = DraftUid + id.ToString("N"), Id = "", Occurrence = null };
    /// <summary>The draft an event on screen stands for. Null for what is in the calendar.</summary>
    internal static Guid? DraftOf(CalendarEvent e) => e.Uid.StartsWith(DraftUid, StringComparison.Ordinal) && Guid.TryParse(e.Uid.AsSpan(DraftUid.Length), out var id) ? id : null;
    internal void KeepDraft(Guid id, UnsavedEvent e) { e.Write(Work, id, true); drafts = null; Edition++; Changed?.Invoke(); }
    internal void DropDraft(Guid id) { if (!Drafts.Any(d => d.Id == id)) return; UnsavedEvent.Discard(Work, id); drafts = null; Edition++; Changed?.Invoke(); }
    internal void OpenDraft(FrameWindow window, Guid id)
    {
        if (Drafts.FirstOrDefault(d => d.Id == id).Event is { Known: true } kept) { _ = FormAsync(window, kept.Before, kept.Scope); return; }
        if (Drafts.FirstOrDefault(d => d.Id == id) is { Event: { } e }) MeetingWindow.Open(window, e.Now, e.Scope, e, id, true); else Desk.Say("That draft is gone.");
    }
    /// <summary>The changes to an event of the calendar that were kept and not sent.</summary>
    (Guid Id, UnsavedEvent Event)? KeptOf(CalendarEvent e, SeriesScope scope) => Drafts.Where(d => d.Event.Known && d.Event.Scope == scope && EventKey.Of(d.Event.Before) == EventKey.Of(e)).Select(d => ((Guid, UnsavedEvent)?)d).FirstOrDefault();
    /// <summary>Whether something was changed in this event that the others don't know of yet. A change to a whole series is on every date of it.</summary>
    internal bool Unsent(CalendarEvent e) => Drafts.Any(d => d.Event.Known && (d.Event.Scope == SeriesScope.WholeSeries ? (d.Event.Before.Account, d.Event.Before.Uid) == (e.Account, e.Uid) : EventKey.Of(d.Event.Before) == EventKey.Of(e)));
    internal bool AskDiscard(FrameWindow window, Guid id)
    {
        if (Drafts.FirstOrDefault(d => d.Id == id) is not { Event: { } e }) return false;
        if (e.Known ? Dialog.Warn(window, "Discard your changes?", $"“{TitleOf(e.Now)}” stays in the calendar as it is. What you changed and didn't send is gone.", "Discard", "Keep the changes") != 0
            : Dialog.Warn(window, "Discard this draft?", $"“{TitleOf(e.Now)}” hasn't been sent to anyone. Its files go with it.", "Discard", "Keep the draft") != 0) return false;
        Desk.Windows.OfType<MeetingWindow>().FirstOrDefault(w => w.Id == id)?.Abandon();
        DropDraft(id); Desk.Say(e.Known ? "Changes discarded" : "Draft discarded"); return true;
    }
}
