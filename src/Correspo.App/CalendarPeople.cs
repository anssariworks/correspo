using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>Somebody whose calendar the user wants beside their own. It is asked for through one of the user's accounts.</summary>
public sealed record Colleague(string Account, string Name, string Address)
{
    internal const string Prefix = "person:";
    internal string Id => Prefix + Address.ToLowerInvariant();
    internal MailAddress Person => new(Name, Address);
}

/// <summary>
/// Calendars of colleagues. The service says when somebody's time is taken, and what it is about where that person shares it. Nothing in it can be changed from here, and nobody is told that somebody looked.
/// </summary>
public sealed partial class CalendarBook
{
    internal IReadOnlyList<Colleague> Colleagues => State.People;
    internal Colleague? PersonOf(CalendarEvent e) => e.Account.StartsWith(Colleague.Prefix, StringComparison.Ordinal) ? State.People.FirstOrDefault(p => p.Id == e.Account) : null;
    static bool OfOthers(CalendarEvent e) => e.Account.StartsWith(Colleague.Prefix, StringComparison.Ordinal);
    /// <summary>The user's own calendars share one page, so with more than one of them each event says which one it is from.</summary>
    internal bool Several => Accounts.Count(a => Shown(a.Id)) > 1;
    internal string NameOf(string calendar) => State.People.FirstOrDefault(p => p.Id == calendar)?.Name ?? Work.AccountOf(calendar)?.Name ?? "";
    internal IEnumerable<Colleague> ShownPeople => State.People.Where(p => Shown(p.Id));

    /// <summary>Adds a colleague's calendar, if it can be seen at all.</summary>
    /// <returns>Null when it is there, otherwise why it isn't.</returns>
    internal async Task<string?> AddPersonAsync(MailAddress person, CancellationToken cancel)
    {
        if (Work.Mailbox.Accounts.Any(a => a.IsSelf(person.Address))) return "That is your own calendar.";
        if (State.People.FirstOrDefault(p => p.Address.Equals(person.Address, StringComparison.OrdinalIgnoreCase)) is { } there) { Show(there.Id, true); return null; }
        if (Provider is not { } calendar) return Obstacle ?? "This mailbox has no calendar.";
        static string Domain(string address) => address[(address.LastIndexOf('@') + 1)..]; string? problem = null; var from = CalendarTime.At(Today, Zone);
        foreach (var a in Accounts.Where(a => !a.Shared).OrderByDescending(a => Domain(a.Address.Address).Equals(Domain(person.Address), StringComparison.OrdinalIgnoreCase)))
            try
            {
                if (!(await calendar.AvailabilityAsync(a.Id, [person.Address], from, from.AddDays(7), cancel)).ContainsKey(person.Address)) continue;
                var added = new Colleague(a.Id, person.Display, person.Address); State.People.Add(added); State.Hidden.Remove(added.Id); Keep(); Changed?.Invoke(); return null;
            }
            catch (MailException ex) { if (ex.Error != MailError.NotSupported) problem = ex.Message; }
        return problem ?? $"The calendar of {person.Display} can't be seen from here. That works for people in your own organisation.";
    }
    internal void RemovePerson(Colleague person)
    {
        int at = State.People.IndexOf(person); if (at < 0) return;
        State.People.RemoveAt(at); Keep(); Changed?.Invoke();
        Desk.Say($"The calendar of {person.Name} is no longer shown", "Undo", () => { State.People.Insert(Math.Min(at, State.People.Count), person); Keep(); Changed?.Invoke(); });
    }
    static CalendarEvent Taken(Colleague person, BusySlot slot, int n) => new()
    {
        Account = person.Id, Id = $"{slot.Start.UtcTicks}-{slot.End.UtcTicks}-{n}", Uid = $"{person.Id}-{slot.Start.UtcTicks}-{slot.End.UtcTicks}-{n}", Start = slot.Start, End = slot.End, ShowAs = slot.Status, MyResponse = ResponseStatus.Accepted, Organizer = person.Person, ReminderMinutes = null, AllowProposals = false,
        Title = slot.Title.Length > 0 ? slot.Title : EventBlock.ShowAs(slot.Status), Location = slot.Place
    };
    async Task<IReadOnlyList<CalendarEvent>> PeopleAsync(ICalendar calendar, DateTimeOffset first, DateTimeOffset last, Action<IEnumerable<Colleague>, MailException> failed, CancellationToken cancel)
    {
        var parts = await Task.WhenAll(ShownPeople.GroupBy(p => p.Account).Select(async group =>
        {
            try
            {
                var found = await calendar.AvailabilityAsync(group.Key, [.. group.Select(p => p.Address)], first, last, cancel);
                return group.SelectMany(p => found.TryGetValue(p.Address, out var slots) ? slots.Select((s, n) => Taken(p, s, n)) : []).ToList();
            }
            catch (MailException ex) { failed(group, ex); return []; }
        }));
        return [.. parts.SelectMany(p => p)];
    }
}

/// <summary>Whose calendar to add.</summary>
sealed class ColleagueDialog : ToolDialog
{
    internal RecipientBox Who { get; } readonly TextBlock error = Wrapped("", "Problem", Type.Caption); internal string ErrorText => error.Text;
    bool ready, checking;
    internal ColleagueDialog(FrameWindow owner, CalendarBook book) : base(owner, "Add a colleague's calendar", 480)
    {
        Put(Wrapped("You see when they are busy, and what it is about if they share that with you. They aren't told, and nothing in their calendar can be changed from here.", "Ink", Type.Body));
        Who = new RecipientBox(owner.Desk, "Name or address") { Account = (book.Accounts.FirstOrDefault(a => !a.Shared) ?? book.Accounts[0]).Id }; Who.Id("Colleague.Who"); Who.Group = () => [Who]; Who.Changed += () => error.Text = "";
        var label = Put(Tools.FieldLabel("Name or address"), Space.X4); label.HorizontalAlignment = HorizontalAlignment.Left; Put(Who, Space.X1); Put(error, Space.X1 + 2);
        Button go = null!; go = Add("Add", 0, () => { if (ready) return true; _ = CheckAsync(); return false; }, true); go.IsDefault = false; Add("Cancel", -1); Loaded += (_, _) => Who.Focus(true);
        async Task CheckAsync()
        {
            if (checking) return; checking = true;
            try
            {
                await Who.ResolveAsync();
                if (Who.Unresolved.Length > 0) { error.Text = $"“{Who.Unresolved}” is not a person or address yet. Choose someone or enter a full address."; return; }
                if (Who.People.Count == 0) { error.Text = "Enter whose calendar you want to see."; return; }
                var wrong = new List<string>(); foreach (var p in Who.People.ToList()) if (await book.AddPersonAsync(p, book.Work.Life) is { } why) wrong.Add(why);
                error.Text = string.Join(" ", wrong.Distinct()); if (wrong.Count == 0) { ready = true; go.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, go)); }
            }
            catch (OperationCanceledException) { }
            finally { checking = false; }
        }
    }
    public static void Ask(FrameWindow owner, CalendarBook book) => MeetingForms.Hush(new ColleagueDialog(owner, book)).ShowDialog();
}
