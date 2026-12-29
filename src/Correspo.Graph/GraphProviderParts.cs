using System.Text.Json;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Everything beside mail that the same sign-in reaches: calendar, people, automatic replies, rules, and who the owner is.</summary>
public sealed partial class GraphProvider : ICalendar, IDirectory, IAutomaticReplies, IMailRules, IProfile, IRecall
{
    GraphPlanner planner = null!; GraphPeople people = null!; GraphReplies answers = null!; GraphRules rules = null!; GraphCalendarWatch meetings = null!;
    void Complete(Account account, TimeProvider clock, TimeSpan interval)
    {
        (planner, people, answers, rules) = (new(Client, account, clock), new(Client, account, clock), new(Client, account, clock), new(Client, account, clock));
        meetings = new(Client, clock, interval * 10, () => Client.Raise(() => Changed?.Invoke(account.Id)));
    }

    /// <summary>The organisation decides about copies that were read, and the request has no place for a wish.</summary>
    public bool RecallsReadByChoice => false;
    public bool RecallReportsByMail => true;
    public Task<string?> RecallObstacleAsync(MessageKey sent, CancellationToken cancel) => RunAsync(sent.Account, () => recall.ObstacleAsync(sent, cancel), cancel);
    public Task<RecallStatus> RecallAsync(MessageKey sent, bool deleteReadCopies, CancellationToken cancel) => RunAsync(sent.Account, () => recall.RequestAsync(sent, cancel), cancel);
    public Task<RecallStatus?> RecallStatusAsync(MessageKey sent, CancellationToken cancel) => RunAsync(sent.Account, () => Task.FromResult(recall.Status(sent)), cancel);
    public Task<Uri?> RecallPageAsync(MessageKey sent, CancellationToken cancel) => RunAsync(sent.Account, () => recall.PageAsync(sent, cancel), cancel);

    public string? Meetings => planner.Meetings;
    public MeetingAbility Abilities => planner.Abilities;
    public long LargestFile => planner.LargestFile;
    public Task<IReadOnlyList<EventFile>> EventFilesAsync(CalendarEvent value, CancellationToken cancel) => planner.EventFilesAsync(value, cancel);
    public Task<byte[]> EventFileAsync(CalendarEvent value, EventFile file, CancellationToken cancel) => planner.EventFileAsync(value, file, cancel);
    public Task ForwardEventAsync(CalendarEvent value, SeriesScope scope, IReadOnlyList<MailAddress> to, string? comment, CancellationToken cancel) => planner.ForwardEventAsync(value, scope, to, comment, cancel);
    public Task<IReadOnlyList<CalendarEvent>> EventsAsync(string account, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) { meetings.Begin(); return planner.EventsAsync(account, from, to, cancel); }
    public Task<CalendarEvent?> EventByUidAsync(string account, string uid, DateTimeOffset? occurrence, CancellationToken cancel) => planner.EventByUidAsync(account, uid, occurrence, cancel);
    public Task<CalendarEvent> SaveEventAsync(CalendarEvent value, SeriesScope scope, bool notify, CancellationToken cancel, bool onlyChanged = false, CalendarEvent? opened = null) => planner.SaveEventAsync(value, scope, notify, cancel, onlyChanged, opened);
    public Task<SeriesApart> ApartAsync(CalendarEvent series, CancellationToken cancel) => planner.ApartAsync(series, cancel);
    public Task CancelEventAsync(string account, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment, CancellationToken cancel) => planner.CancelEventAsync(account, id, occurrence, scope, notify, comment, cancel);
    public Task<CalendarEvent> RespondAsync(string account, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment, bool sendResponse, (DateTimeOffset Start, DateTimeOffset End)? proposed, CancellationToken cancel) =>
        planner.RespondAsync(account, uid, occurrence, response, comment, sendResponse, proposed, cancel);
    public Task<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>> AvailabilityAsync(string account, IReadOnlyList<string> addresses, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => planner.AvailabilityAsync(account, addresses, from, to, cancel);

    public Task<IReadOnlyList<Person>> FindPeopleAsync(string account, string text, int limit, CancellationToken cancel) => people.FindPeopleAsync(account, text, limit, cancel);
    public Task<IReadOnlyList<Person>> ContactsAsync(string account, CancellationToken cancel) => people.ContactsAsync(account, cancel);
    public Task<Person> SaveContactAsync(string account, Person person, CancellationToken cancel, Person? opened = null) => people.SaveContactAsync(account, person, cancel, opened);
    public Task DeleteContactAsync(string account, string id, CancellationToken cancel) => people.DeleteContactAsync(account, id, cancel);
    public Task<byte[]?> PictureAsync(string account, string address, CancellationToken cancel) => people.PictureAsync(account, address, cancel);

    public Task<AutomaticReplies> AutomaticRepliesAsync(string account, CancellationToken cancel) => answers.AutomaticRepliesAsync(account, cancel);
    public Task<AutomaticReplies> SetAutomaticRepliesAsync(string account, AutomaticReplies value, CancellationToken cancel, AutomaticReplies? opened = null) => answers.SetAutomaticRepliesAsync(account, value, cancel, opened);

    public Task<IReadOnlyList<MailRule>> RulesAsync(string account, CancellationToken cancel) => rules.RulesAsync(account, cancel);
    public Task<MailRule> SaveRuleAsync(string account, MailRule rule, CancellationToken cancel, MailRule? opened = null) => rules.SaveRuleAsync(account, rule, cancel, opened);
    public Task DeleteRuleAsync(string account, string id, CancellationToken cancel) => rules.DeleteRuleAsync(account, id, cancel);
    public bool Flags => rules.Flags;
    public bool SeesNoFiles => rules.SeesNoFiles;

    public Task<PersonDetails> ProfileAsync(string account, CancellationToken cancel) => Told(async () =>
    {
        Meant(Owner.Id, account);
        var me = await GraphProfile.ReadAsync(Client, cancel).ConfigureAwait(false); return new PersonDetails(me.Name, me.Title, me.Mobile, me.Address);
    });
}

/// <summary>
/// Notices meetings that somebody else, or another program, put into the calendar, moved or took out. It asks for the marks of the coming weeks only, and only once somebody has looked at the calendar.
/// </summary>
internal sealed class GraphCalendarWatch(GraphClient client, TimeProvider clock, TimeSpan interval, Action changed) : IAsyncDisposable
{
    const int Back = 7, Ahead = 35;
    readonly Lock gate = new(); readonly CancellationTokenSource closing = new();
    ITimer? timer; Task looking = Task.CompletedTask; HashSet<string>? known; DateTimeOffset day; bool closed;

    public void Begin() { lock (gate) if (timer == null && !closed) { timer = clock.CreateTimer(_ => Look(), null, interval, interval); Look(); } }
    void Look() { lock (gate) if (!closed && looking.IsCompleted) looking = Task.Run(LookAsync); }

    async Task LookAsync()
    {
        try
        {
            DateTimeOffset today = new(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero); HashSet<string> now = [];
            await foreach (var page in client.PagesAsync($"me/calendarView?startDateTime={EventTimes.Address(today.AddDays(-Back))}&endDateTime={EventTimes.Address(today.AddDays(Ahead))}&$select=id,changeKey&$top=200", closing.Token, "outlook.timezone=\"UTC\"").ConfigureAwait(false))
                foreach (var e in List(page, "value")) now.Add(Text(e, "id") + " " + Text(e, "changeKey"));
            // On another day the weeks are others, and a difference says nothing about the calendar.
            bool moved = known != null && day == today && !known.SetEquals(now); (known, day) = (now, today);
            if (moved) changed();
        }
        catch (Exception ex) when (ex is GraphException or MailException or OperationCanceledException or InvalidOperationException or JsonException) { } // the calendar itself says when it can't be reached
    }

    public async ValueTask DisposeAsync()
    {
        Task open; lock (gate) { if (closed) return; (closed, open) = (true, looking); }
        if (timer != null) await timer.DisposeAsync().ConfigureAwait(false);
        await closing.CancelAsync().ConfigureAwait(false); await open.ConfigureAwait(false); closing.Dispose();
    }
}
