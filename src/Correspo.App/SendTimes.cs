using System.Globalization;
using Correspo.Outgoing;

namespace Correspo.Shell;

/// <summary>Sending later: the times that are offered, how a time is said, and what can still be done with an email that waits for one.</summary>
public static class SendTimes
{
    public sealed record Offer(string Name, DateTime At);

    /// <summary>What most people pick, in the order it comes: later today while there is a today left, both halves of tomorrow, and the morning the next working week begins.</summary>
    public static IReadOnlyList<Offer> For(DateTime now, WeekShape week)
    {
        var today = now.Date; var tomorrow = today.AddDays(1); List<Offer> all = [];
        if (now.Hour < 6) all.Add(new("This morning", today.AddHours(8)));
        else if (now.Hour < 12) all.Add(new("This afternoon", today.AddHours(13)));
        else if (now.Hour < 16) all.Add(new("End of the day", today.AddHours(17)));
        all.Add(new("Tomorrow morning", tomorrow.AddHours(8))); all.Add(new("Tomorrow afternoon", tomorrow.AddHours(13)));
        var next = week.WorkWeekOf(today); while (next <= tomorrow) next = next.AddDays(7);
        all.Add(new(next.ToString("dddd", CultureInfo.CurrentCulture) + " morning", next.AddHours(8)));
        return all;
    }
    static int Days(DateTimeOffset at, DateTimeOffset now) => (at.ToLocalTime().Date - now.ToLocalTime().Date).Days;
    /// <summary>For a sentence that begins with "Goes out": "tomorrow at 8:00 AM", "on Monday at 8:00 AM".</summary>
    /// <param name="clock">Another clock than that of Windows, for a sentence beside a field for the time.</param>
    public static string Words(DateTimeOffset at, DateTimeOffset now, Func<DateTime, string>? clock = null)
    {
        at = at.ToLocalTime();
        return Days(at, now) switch { 0 => "today", 1 => "tomorrow", > 1 and < 7 => at.ToString("'on' dddd", CultureInfo.CurrentCulture), _ => at.ToString(at.Year == now.ToLocalTime().Year ? "'on' ddd d MMM" : "'on' ddd d MMM yyyy", CultureInfo.CurrentCulture) } + " at " + (clock ?? CalendarTime.Clock)(at.DateTime);
    }
    /// <summary>The same where there is little room.</summary>
    public static string Short(DateTimeOffset at, DateTimeOffset now)
    {
        at = at.ToLocalTime();
        return Days(at, now) switch { 0 => "today ", 1 => "tomorrow ", > 1 and < 7 => at.ToString("ddd ", CultureInfo.CurrentCulture), _ => at.ToString("d MMM ", CultureInfo.CurrentCulture) } + CalendarTime.Clock(at.DateTime);
    }
    /// <summary>Who sends it at its time, because that decides whether the PC may be off.</summary>
    public static string Who(Workspace work, string account) => work.Outbox.HoldsHere(account)
        ? "Correspo sends it itself, so it has to be open then. If it isn't, the email goes out when you open Correspo again."
        : $"{work.Provider.InfoOf(account).Name} sends it, even when this PC is off.";

    // ---- With an email that waits ------------------------------------------------------------------------------------

    static readonly Dictionary<Guid, DateTimeOffset?> moving = [];
    /// <summary>It is a draft for an instant only, on its way to another time.</summary>
    internal static bool Moving(Guid id) => moving.ContainsKey(id);
    static async Task<bool> TakeAsync(Workspace work, Guid id)
    {
        // While the service is taking it over nobody can take it back. That lasts a second or two.
        for (int i = 0; i < 300 && work.Outbox.Pending.FirstOrDefault(p => p.Draft == id) is { CanCancel: false }; i++) await Task.Delay(100, work.Life);
        return await work.Outbox.CancelAsync(id, work.Life);
    }
    internal static void Tell(Desk desk, Guid id, DateTimeOffset due) => desk.Say($"Goes out {Words(due, desk.Work.Now)}.", "Undo", () => _ = EditAsync(desk, id));
    /// <summary>Takes it back and opens it again.</summary>
    public static Task EditAsync(Desk desk, Guid id) => desk.Guard(async () =>
    {
        if (await TakeAsync(desk.Work, id)) await desk.OpenDraftAsync(id); else desk.Say("Too late to change. This email is already on its way.", problem: true);
    }, "Could not take the email back.");
    /// <summary>Gives it another time, or sends it now.</summary>
    public static async Task MoveAsync(Desk desk, Guid id, DateTimeOffset? at)
    {
        // A second click on the same button is one wish. Another one waits until the first is done.
        if (moving.TryGetValue(id, out var same) && same == at) return;
        while (moving.ContainsKey(id)) await Task.Delay(30);
        var work = desk.Work; moving[id] = at;
        try
        {
            await desk.Guard(async () =>
            {
                if (!await TakeAsync(work, id)) { desk.Say("Too late to change. This email is already on its way.", problem: true); return; }
                if (await work.Drafts.GetAsync(id, work.Life) is not { } draft) return;
                await work.Drafts.SaveAsync(draft with { DeferUntil = at }, work.Life); await work.Outbox.QueueAsync(id, TimeSpan.Zero, work.Life);
                if (at is { } due) Tell(desk, id, due);
            }, "Could not change the time. The email is among your drafts.");
        }
        finally { moving.Remove(id); }
    }
    public static async Task AskAsync(FrameWindow window, Guid id)
    {
        var desk = window.Desk; var work = desk.Work; if (await work.Drafts.GetAsync(id, work.Life) is not { } draft) return;
        if (SendTimeDialog.Ask(window, draft.Account, draft.DeferUntil) is { } at && at != draft.DeferUntil) await MoveAsync(desk, id, at);
    }
}

/// <summary>A day and a time for an email to go out.</summary>
sealed class SendTimeDialog : ToolDialog
{
    internal DatePicker Day { get; } internal TimeBox Time { get; } = new TimeBox("Time").Id("SendTime.Time");
    DateTimeOffset At => new(Day.SelectedDate!.Value.Date + Time.Value);
    SendTimeDialog(FrameWindow owner, string account, DateTimeOffset? start) : base(owner, "Schedule send", 440)
    {
        var work = owner.Desk.Work; var now = work.Now.LocalDateTime;
        // An hour from now, on the half hour, unless it has a time already.
        var from = start is { } set && set > work.Now ? set.LocalDateTime : now.Date.AddMinutes(Math.Ceiling((now.TimeOfDay.TotalMinutes + 60) / 30) * 30);
        Day = MeetingForms.Date("Day", from.Date).Id("SendTime.Day"); Day.DisplayDateStart = now.Date; Time.Value = from.TimeOfDay; Day.Margin = new(0, 0, Space.X2, 0);
        Put(Line(Day, Time)); var says = Put(Wrapped("", "Ink", Type.Body), Space.X4); Put(Wrapped(SendTimes.Who(work, account), "Sub", Type.Secondary), Space.X1);
        bool Good() => Day.SelectedDate != null && Time.Valid && At > work.Now;
        void Say() { says.Text = Good() ? $"Goes out {SendTimes.Words(At, work.Now, CalendarTime.Clock24)}." : !Time.Valid ? "Enter a time such as 9:30 or 14:00." : "That time has passed. Choose a later one."; says.SetResourceReference(TextBlock.ForegroundProperty, Good() ? "Ink" : "Problem"); }
        Day.SelectedDateChanged += (_, _) => Say(); Time.Changed += Say; Time.Righted += Say; Say();
        base.Add("Schedule", 0, () => { Time.Take(); Say(); return Good(); }, true); base.Add("Cancel", -1);
        Loaded += (_, _) => Time.Focus();
    }
    public static DateTimeOffset? Ask(FrameWindow owner, string account, DateTimeOffset? start)
    {
        var d = MeetingForms.Hush(new SendTimeDialog(owner, account, start));
        return d.ShowDialog() == true ? d.At : null;
    }
}
