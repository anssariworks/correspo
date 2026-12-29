using System.Globalization;
using MimeKit;

namespace Correspo.Controlled;

/// <summary>One mailbox's copy of a meeting or appointment, with everything that differs from the plain pattern.</summary>
/// <param name="Intended">How the organiser wants the time shown. An attendee's copy shows it only after accepting.</param>
/// <param name="Overrides">Occurrences with their own details or their own responses. Each has Occurrence set.</param>
sealed record Series(CalendarEvent Master, BusyStatus Intended, IReadOnlyList<DateTimeOffset> Excluded, IReadOnlyList<CalendarEvent> Overrides)
{
    public bool Mine => Master.MyResponse is ResponseStatus.Organizer or ResponseStatus.None;
    public CalendarEvent? At(DateTimeOffset original) =>
        Overrides.FirstOrDefault(o => o.Occurrence == original) ?? (Master.Occurrence == original ? Master
            : Master.RecurrenceRule != null && !Excluded.Contains(original) && Itip.Starts(Master).TakeWhile(s => s <= original).Contains(original) ? On(original) : null);
    public CalendarEvent On(DateTimeOffset original) => Master with { Start = original, End = original + (Master.End - Master.Start), Occurrence = original };
    public Series With(CalendarEvent occurrence) => this with { Overrides = [.. Overrides.Where(o => o.Occurrence != occurrence.Occurrence), occurrence] };
    public int NextSequence => Overrides.Select(o => o.Sequence).Append(Master.Sequence).Max() + 1;
}

/// <summary>Calendars. Every change that concerns other people reaches them as an ordinary message carrying text/calendar.</summary>
static class Calendars
{
    const string Missing = "That event is no longer in the calendar.";

    static List<Series> All(Work w, string mailbox) => w.Rows("SELECT series FROM event WHERE mailbox=$1", r => Work.Unpack<Series>(r.GetString(0)), mailbox);
    static Series? Find(Work w, string mailbox, string uid) => w.Text("SELECT series FROM event WHERE mailbox=$1 AND uid=$2", mailbox, uid) is { } json ? Work.Unpack<Series>(json) : null;
    static void Store(Work w, Series series)
    {
        var m = series.Master;
        w.Run("INSERT INTO event VALUES($1, $2, $3, $4) ON CONFLICT(mailbox, uid) DO UPDATE SET series=excluded.series", m.Account, m.Uid, m.Id, Work.Pack(series));
        w.Run("DELETE FROM eventfile WHERE mailbox=$1 AND uid=$2 AND id NOT IN (SELECT value FROM json_each($3))", m.Account, m.Uid, Work.Pack(series.Overrides.Append(m).SelectMany(e => e.Files ?? []).Select(f => f.Id).ToArray()));
        w.Touched.Add(m.Account);
    }
    static void Drop(Work w, Series series)
    {
        w.Run("DELETE FROM event WHERE mailbox=$1 AND uid=$2", series.Master.Account, series.Master.Uid);
        w.Run("DELETE FROM eventfile WHERE mailbox=$1 AND uid=$2", series.Master.Account, series.Master.Uid);
        w.Touched.Add(series.Master.Account);
    }

    // Files. The list of them is part of the event, their content lies beside it.

    public static byte[] File(Work w, string mailbox, string uid, string id) =>
        w.First("SELECT content FROM eventfile WHERE mailbox=$1 AND uid=$2 AND id=$3", r => (byte[])r.GetValue(0), mailbox, uid, id) ?? throw new MailException(MailError.NotFound, "That file is no longer on the event.");
    static EventFile Put(Work w, string mailbox, string uid, EventFile file, byte[] content)
    {
        var id = Guid.NewGuid().ToString("N"); w.Run("INSERT INTO eventfile VALUES($1, $2, $3, $4)", mailbox, uid, id, content);
        return new(id, file.Name, file.ContentType, content.Length);
    }
    /// <summary>The event with the files it is to have: those named that are there, and the new ones. A save that says nothing about files leaves them as they are.</summary>
    static CalendarEvent WithFiles(Work w, CalendarEvent value, IReadOnlyList<EventFile>? there)
    {
        IReadOnlyList<EventFile>? files = value.Files == null ? there : [.. value.Files.Select(f => f.Id.Length > 0 ? there?.FirstOrDefault(t => t.Id == f.Id) ?? throw new MailException(MailError.NotFound, $"“{f.Name}” is no longer on the event.") : Put(w, value.Account, value.Uid, f, Content(f)))];
        return value with { Files = files, HasFiles = files is { Count: > 0 } };
        static byte[] Content(EventFile f) { using var from = f.Open?.Invoke() ?? throw new MailException(MailError.Invalid, $"“{f.Name}” has no content."); using var all = new MemoryStream(); from.CopyTo(all); return all.ToArray(); }
    }
    static Parsed.Part[] Attached(MimeMessage message) => [.. Parsed.Parts(message.Body).Where(p => !p.Inline && p.Name.Length > 0 && !p.Entity.ContentType.IsMimeType("text", "calendar"))];

    // Reading

    public static List<CalendarEvent> Between(Work w, string mailbox, DateTimeOffset from, DateTimeOffset to) =>
        to <= from ? [] : [.. All(w, mailbox).SelectMany(s => Expand(s, from, to)).Where(e => e.MyResponse != ResponseStatus.Declined).OrderBy(e => e.Start).ThenBy(e => e.Title, StringComparer.CurrentCulture)];

    static IEnumerable<CalendarEvent> Expand(Series series, DateTimeOffset from, DateTimeOffset to)
    {
        bool Overlaps(CalendarEvent e) => e.Start < to && (e.End > from || (e.End == e.Start && e.Start >= from));
        var plain = series.Master.RecurrenceRule == null ? [series.Master]
            : Itip.Starts(series.Master).TakeWhile(s => s < to).Where(s => !series.Excluded.Contains(s) && series.Overrides.All(o => o.Occurrence != s)).Select(series.On);
        return plain.Concat(series.Overrides).Where(Overlaps);
    }

    public static CalendarEvent? ByUid(Work w, string mailbox, string uid, DateTimeOffset? occurrence) =>
        Find(w, mailbox, uid) is { } series ? occurrence is { } original ? series.At(original) : series.Master : null;

    public static List<BusySlot> Busy(Work w, string mailbox, DateTimeOffset from, DateTimeOffset to) =>
        [.. Between(w, mailbox, from, to).Where(e => !e.Cancelled && e.ShowAs != BusyStatus.Free).Select(e => new BusySlot(e.Start, e.End, e.ShowAs))];

    public static bool ReminderDue(Work w, string mailbox, DateTimeOffset after, DateTimeOffset upTo) =>
        Between(w, mailbox, after, upTo.AddDays(14)).Any(e => e is { Cancelled: false, ReminderMinutes: { } minutes } && e.Start.AddMinutes(-minutes) is var at && at > after && at <= upTo);

    // The owner's own changes

    public static CalendarEvent Save(Work w, CalendarEvent value, SeriesScope scope, bool notify, bool onlyChanged = false, CalendarEvent? opened = null)
    {
        if (value.End < value.Start) throw new MailException(MailError.Invalid, "The end is before the start.");
        if (Itip.Zone(value.TimeZone) == null) throw new MailException(MailError.Invalid, "That time zone isn't known.");
        static CalendarEvent Plain(CalendarEvent e) => e with { TimeZone = Itip.Iana(e.TimeZone), Start = e.Start.In(e.TimeZone), End = e.End.In(e.TimeZone) };
        value = Plain(value);
        if (Itip.Problem(value with { Start = value.Occurrence ?? value.Start }) is { } problem) throw new MailException(MailError.Invalid, problem);
        if (value.Attendees.Any(a => !Reserved.Allows(a.Address.Address))) throw new MailException(MailError.Rejected, Reserved.Refusal);

        var existing = value.Uid.Length > 0 ? Find(w, value.Account, value.Uid) : value.Id.Length > 0 && w.Text("SELECT uid FROM event WHERE mailbox=$1 AND id=$2", value.Account, value.Id) is { } uid ? Find(w, value.Account, uid) : null;
        if (existing == null) return Create(w, value, notify);
        if (opened != null)
        {
            bool one = value.Occurrence != null && existing.Master.RecurrenceRule != null && (scope == SeriesScope.ThisOccurrence || !existing.Mine); opened = Plain(opened);
            var now = Plain((one ? existing.At(value.Occurrence!.Value) : existing.Master) ?? throw new MailException(MailError.NotFound, Missing));
            if (!one && existing.Master.RecurrenceRule != null) (opened, value) = opened is { IsException: true, Occurrence: not null } ? (now, EventChanges.Across(opened, value, now, wall => Itip.AtWall(wall, value.TimeZone))) : (First(existing.Master, opened), First(existing.Master, value));
            if (EventChanges.Clash(opened, value, now) is not EventPart.None and var clash) throw new EventClash(clash, opened, value, now);
            value = EventChanges.Onto(opened, value, now) with { Id = value.Id, Occurrence = value.Occurrence };
        }
        if (!existing.Mine) return KeepPrivateSettings(w, existing, value);
        // The same new event again: its first answer was lost. It is there, and everyone has been told.
        if (value.Id.Length == 0 && value.Occurrence == null && Alike(existing.Master, value)) return existing.Master;
        return scope == SeriesScope.ThisOccurrence && value.Occurrence is { } original && existing.Master.RecurrenceRule != null
            ? ChangeOccurrence(w, existing, value, original, notify, onlyChanged) : ChangeSeries(w, existing, value, notify, onlyChanged);
    }

    public static SeriesApart Apart(Work w, CalendarEvent value) => Find(w, value.Account, value.Uid) is { } s ? new(s.Overrides.Count(o => o.IsException), s.Excluded.Count) : throw new MailException(MailError.NotFound, Missing);

    /// <summary>What the caller edited was one occurrence. This carries the difference over to the first one, on the wall clock.</summary>
    static CalendarEvent First(CalendarEvent master, CalendarEvent value)
    {
        if (value.Occurrence is not { } original) return value;
        var seen = original.In(master.TimeZone).DateTime;
        var start = Itip.AtWall(master.Start.In(master.TimeZone).DateTime.Date + (value.Start.DateTime.Date - seen.Date) + value.Start.DateTime.TimeOfDay, value.TimeZone);
        return value with { Start = start, End = (start + (value.End - value.Start)).In(value.TimeZone), Occurrence = null };
    }

    static Attendee[] Invited(CalendarEvent value, MailAddress organiser, IReadOnlyList<Attendee> before, bool askAgain) =>
        [.. value.Attendees.Where(a => !a.Address.Same(organiser.Address)).DistinctBy(a => a.Address.Address, StringComparer.OrdinalIgnoreCase)
            .Select(a => a with { Status = !askAgain && before.FirstOrDefault(b => b.Address.Same(a.Address.Address)) is { } known ? known.Status : ResponseStatus.NotResponded, Answered = askAgain ? null : a.Answered, Proposed = askAgain ? null : a.Proposed })];

    static bool Alike(CalendarEvent a, CalendarEvent b)
    {
        static string People(CalendarEvent e) => string.Join("\n", e.Attendees.Where(x => !x.Address.Same(e.Organizer.Address)).Select(x => $"{x.Address.Address.ToLowerInvariant()} {x.Optional}").Distinct().Order(StringComparer.Ordinal));
        return (a.Title, a.Location, a.BodyHtml, a.Start, a.End, a.AllDay, a.TimeZone) == (b.Title, b.Location, b.BodyHtml, b.Start, b.End, b.AllDay, b.TimeZone)
            && a.RecurrenceRule == b.RecurrenceRule && a.OnlineMeetingUrl == b.OnlineMeetingUrl && People(a) == People(b with { Organizer = a.Organizer })
            && (a.HideAttendees, a.RequestResponses, a.AllowProposals) == (b.HideAttendees, b.RequestResponses, b.AllowProposals) && (b.Files == null || (a.Files ?? []).Select(f => (f.Name, f.Size)).SequenceEqual(b.Files.Select(f => (f.Name, f.Size))));
    }

    static CalendarEvent Create(Work w, CalendarEvent value, bool notify)
    {
        var self = Mailboxes.AddressOf(w, value.Account);
        if (value.Occurrence != null) throw new MailException(MailError.NotFound, Missing);
        if (value.Organizer.Address.Length > 0 && Mailboxes.Find(w, value.Organizer.Address) != value.Account) throw new MailException(MailError.AccessDenied, "You can only organise meetings from your own calendar.");
        var organiser = value.Organizer.Address.Length > 0 ? value.Organizer : self;
        var attendees = Invited(value, organiser, [], true);
        var created = value with
        {
            Id = w.NewId("e", value.Account), Uid = value.Uid.Length > 0 ? value.Uid : $"{Guid.NewGuid():N}@{Mailboxes.Organisation(value.Account)}",
            Organizer = organiser, Attendees = attendees, MyResponse = attendees.Length > 0 ? ResponseStatus.Organizer : ResponseStatus.None, IsException = false, Cancelled = false, Sequence = 0
        };
        created = WithFiles(w, created, null);
        var series = new Series(created, created.ShowAs, [], []);
        Store(w, series);
        if (notify) Invite(w, series, created, attendees, false);
        return created;
    }

    static CalendarEvent ChangeSeries(Work w, Series series, CalendarEvent value, bool notify, bool onlyChanged)
    {
        var old = series.Master;
        if (old.RecurrenceRule != null) value = First(old, value);
        bool retimed = (old.Start, old.End, old.AllDay, old.TimeZone, old.RecurrenceRule) != (value.Start, value.End, value.AllDay, value.TimeZone, value.RecurrenceRule);
        var attendees = Invited(value, old.Organizer, old.Attendees, retimed);
        var changed = value with
        {
            Id = old.Id, Uid = old.Uid, Organizer = old.Organizer, Attendees = attendees, Occurrence = null, IsException = false, Cancelled = false,
            MyResponse = attendees.Length > 0 ? ResponseStatus.Organizer : ResponseStatus.None, Sequence = notify && !onlyChanged ? series.NextSequence : old.Sequence // those who hear nothing keep the version they have, and their answers still count
        };
        changed = WithFiles(w, changed, old.Files);
        // A new pattern has new occurrences, so changes made to the old ones no longer mean anything. Outlook drops them too.
        var updated = retimed ? new Series(changed, changed.ShowAs, [], [])
            : new Series(changed, changed.ShowAs, series.Excluded, [.. series.Overrides.Select(o => o.IsException ? o with { Sequence = changed.Sequence } : Rebased(changed, o))]);
        Store(w, updated);
        if (notify)
        {
            Uninvite(w, old with { Sequence = changed.Sequence }, [.. old.Attendees.Where(a => !attendees.Any(b => b.Address.Same(a.Address.Address)))], null);
            Invite(w, updated, changed, onlyChanged ? Added(old, attendees) : attendees, !onlyChanged);
        }
        return changed;
    }

    /// <summary>An occurrence that only has its own responses follows the series in everything else.</summary>
    static CalendarEvent Rebased(CalendarEvent master, CalendarEvent o) => master with
    {
        Start = o.Occurrence!.Value, End = o.Occurrence.Value + (master.End - master.Start), Occurrence = o.Occurrence, MyResponse = o.MyResponse, ShowAs = o.ShowAs, Cancelled = o.Cancelled,
        Attendees = [.. master.Attendees.Select(a => o.Attendees.FirstOrDefault(b => b.Address.Same(a.Address.Address)) is { } own ? a with { Status = own.Status, Answered = own.Answered, Proposed = own.Proposed } : a)]
    };

    static CalendarEvent ChangeOccurrence(Work w, Series series, CalendarEvent value, DateTimeOffset original, bool notify, bool onlyChanged)
    {
        var before = series.At(original) ?? throw new MailException(MailError.NotFound, Missing);
        bool retimed = (before.Start, before.End) != (value.Start, value.End);
        var attendees = Invited(value, before.Organizer, before.Attendees, retimed);
        var changed = value with
        {
            Id = before.Id, Uid = before.Uid, Organizer = before.Organizer, Attendees = attendees, Occurrence = original, IsException = true, Cancelled = false, MyResponse = before.MyResponse,
            RecurrenceRule = series.Master.RecurrenceRule, Sequence = notify && !onlyChanged ? series.NextSequence : before.Sequence
        };
        changed = WithFiles(w, changed, before.Files);
        var updated = series.With(changed);
        Store(w, updated);
        if (notify)
        {
            Uninvite(w, before with { Sequence = changed.Sequence }, [.. before.Attendees.Where(a => !attendees.Any(b => b.Address.Same(a.Address.Address)))], null);
            Invite(w, updated, changed, onlyChanged ? Added(before, attendees) : attendees, !onlyChanged);
        }
        return changed;
    }

    /// <summary>An attendee may change how a meeting looks in their own calendar, and nothing else about it.</summary>
    static CalendarEvent KeepPrivateSettings(Work w, Series series, CalendarEvent value)
    {
        var current = (value.Occurrence is { } original ? series.At(original) : series.Master) ?? throw new MailException(MailError.NotFound, Missing);
        if ((value.Title, value.Location, value.BodyHtml, value.Start, value.End, value.AllDay, value.RecurrenceRule, value.OnlineMeetingUrl)
            != (current.Title, current.Location, current.BodyHtml, current.Start, current.End, current.AllDay, current.RecurrenceRule, current.OnlineMeetingUrl)
            || !value.Attendees.Select(a => a.Address.Address).SequenceEqual(current.Attendees.Select(a => a.Address.Address), StringComparer.OrdinalIgnoreCase))
            throw new MailException(MailError.AccessDenied, "Only the organiser can change this meeting. You can propose a new time instead.");
        var kept = current with { ShowAs = value.ShowAs, ReminderMinutes = value.ReminderMinutes, Private = value.Private, Categories = value.Categories };
        Store(w, value.Occurrence != null && series.Master.Occurrence == null ? series.With(kept) : series with { Master = kept });
        return kept;
    }

    public static void Cancel(Work w, string account, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment)
    {
        var series = w.Text("SELECT series FROM event WHERE mailbox=$1 AND id=$2", account, id) is { } json ? Work.Unpack<Series>(json) : throw new MailException(MailError.NotFound, Missing);
        bool one = scope == SeriesScope.ThisOccurrence && occurrence != null && series.Master.RecurrenceRule != null;
        var target = one ? series.At(occurrence!.Value) ?? throw new MailException(MailError.NotFound, Missing) : series.Master;
        if (one) Store(w, series with { Excluded = [.. series.Excluded, occurrence!.Value], Overrides = [.. series.Overrides.Where(o => o.Occurrence != occurrence)] });
        else Drop(w, series);
        if (!notify) return;
        if (series.Mine) Uninvite(w, target with { Sequence = series.NextSequence }, target.Attendees, comment);
        else if (!target.Cancelled) Reply(w, account, target, ResponseStatus.Declined, comment, null);
    }

    public static CalendarEvent Respond(Work w, string account, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment, bool send, (DateTimeOffset Start, DateTimeOffset End)? proposed)
    {
        if (response is not (ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined)) throw new MailException(MailError.Invalid, "Choose accept, tentative or decline.");
        if (proposed is { } p && (!send || p.End < p.Start)) throw new MailException(MailError.Invalid, send ? "The proposed end is before the start." : "A proposed time has to be sent to the organiser.");
        var series = Find(w, account, uid) ?? throw new MailException(MailError.NotFound, Missing);
        if (series.Mine) throw new MailException(MailError.Invalid, "You're the organiser of this meeting.");
        var target = (occurrence is { } original ? series.At(original) : series.Master) ?? throw new MailException(MailError.NotFound, Missing);
        if (target.Cancelled) throw new MailException(MailError.Invalid, "This meeting was cancelled.");
        if (proposed != null && !target.AllowProposals) throw new MailException(MailError.NotSupported, "The organiser of this meeting doesn't take proposals for another time.");
        CalendarEvent Answered(CalendarEvent e) => e.Cancelled ? e : e with
        {
            MyResponse = response, ShowAs = response switch { ResponseStatus.Accepted => series.Intended, ResponseStatus.Tentative => BusyStatus.Tentative, _ => BusyStatus.Free },
            Attendees = [.. e.Attendees.Select(a => Mailboxes.Find(w, a.Address.Address) == account ? a with { Status = response } : a)]
        };
        var answered = Answered(target);
        // Answering the series answers every occurrence, including those with their own details.
        Store(w, occurrence != null && series.Master.Occurrence != occurrence ? series.With(answered) : series with { Master = answered, Overrides = [.. series.Overrides.Select(Answered)] });
        if (send) Reply(w, account, target, response, comment, proposed);
        return answered;
    }

    /// <summary>Invites more people, from the organiser's calendar or an attendee's. The organiser's copy learns of them, and the organiser is told by mail when it wasn't them.</summary>
    public static void Forward(Work w, string account, string uid, DateTimeOffset? occurrence, IReadOnlyList<MailAddress> to, string? comment)
    {
        var series = Find(w, account, uid) ?? throw new MailException(MailError.NotFound, Missing);
        var seen = (occurrence is { } original ? series.At(original) : series.Master) ?? throw new MailException(MailError.NotFound, Missing);
        if (seen.Cancelled) throw new MailException(MailError.Invalid, "This meeting was cancelled.");
        if (to.Any(p => !Reserved.Allows(p.Address))) throw new MailException(MailError.Rejected, Reserved.Refusal);
        // What goes on is the organiser's own copy, where that can be reached. An attendee's may be older.
        var host = Mailboxes.Find(w, seen.Organizer.Address) is { } home && Find(w, home, uid) is { Mine: true } own ? own : series;
        var target = (occurrence is { } at ? host.At(at) : host.Master) ?? seen;
        Attendee[] added = [.. to.Where(p => p.Address.Length > 0 && !p.Same(target.Organizer.Address) && !target.Attendees.Any(a => a.Address.Same(p.Address))).DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).Select(p => new Attendee(p, false, ResponseStatus.NotResponded))];
        if (added.Length == 0) throw new MailException(MailError.Invalid, "Everyone you named is invited already.");
        CalendarEvent With(CalendarEvent e) => e with { Attendees = [.. e.Attendees, .. added.Where(a => !e.Attendees.Any(b => b.Address.Same(a.Address.Address)))], MyResponse = e.MyResponse == ResponseStatus.None ? ResponseStatus.Organizer : e.MyResponse };
        target = With(target);
        if (host.Mine) Store(w, host = occurrence != null ? host.With(target) : host with { Master = target, Overrides = [.. host.Overrides.Select(With)] });
        var self = Mailboxes.AddressOf(w, account); bool organiser = Mailboxes.Find(w, target.Organizer.Address) == account;
        List<Shared> events = [new(target, host.Intended, target.Occurrence == null ? host.Excluded : [], comment)];
        if (target.Occurrence == null) events.AddRange(host.Overrides.Where(o => o.IsException).Select(o => new Shared(o, o.ShowAs, [])));
        Send(w, target with { Account = account }, [.. added.Select(a => a.Address)], [], "REQUEST", events, (organiser ? "" : "FW: ") + target.Title, comment, organiser ? target.Organizer : self, host.Master.Account);
        if (organiser) return;
        // A calendar takes an invitation only from its organiser. This one is passed on by the service itself, which knows it to be real.
        foreach (var box in added.Select(a => Mailboxes.Find(w, a.Address.Address)).OfType<string>().Distinct().Where(b => Find(w, b, uid) == null))
            foreach (var shared in events) Accept(w, box, Find(w, box, uid), target.HideAttendees ? shared with { Event = For(shared.Event, Mailboxes.AddressOf(w, box)) } : shared, [.. (shared.Event.Files ?? []).Select(f => (f, File(w, host.Master.Account, uid, f.Id)))]);
        using var told = new MimeMessage { Subject = "Meeting forward notification: " + target.Title, Date = w.Now, MessageId = $"{Guid.NewGuid():N}@{self.Domain}" };
        told.From.Add(self.ToMailbox()); told.To.Add(target.Organizer.ToMailbox()); told.Headers.Add("Auto-Submitted", "auto-generated");
        told.Body = new TextPart("html") { Text = $"<html><body><p>{Notices.Escape(self.Display)} forwarded your invitation to {Notices.Escape(string.Join(", ", added.Select(a => a.Address.ToString())))}.</p><p><b>When:</b> {Notices.Escape(When(target))}</p></body></html>" };
        var wire = told.ToBytes(); Delivery.Dispatch(w, account, Parsed.Read(wire)!, wire, [target.Organizer], null);
    }
    static CalendarEvent For(CalendarEvent e, MailAddress person) => e with { Attendees = [.. e.Attendees.Where(a => a.Address.Same(person.Address))] };

    // Messages out

    static string When(CalendarEvent e)
    {
        var culture = CultureInfo.InvariantCulture;
        if (e.AllDay) return e.Start.ToString("dddd d MMMM yyyy", culture) + ", all day";
        var day = e.Start.ToString("dddd d MMMM yyyy HH:mm", culture) + "–" + e.End.ToString(e.End.Date == e.Start.Date ? "HH:mm" : "dddd d MMMM yyyy HH:mm", culture);
        return $"{day} ({e.TimeZone}){(e.RecurrenceRule != null && e.Occurrence == null ? ", repeating" : "")}";
    }

    static Attendee[] Added(CalendarEvent before, IEnumerable<Attendee> now) => [.. now.Where(a => !before.Attendees.Any(b => b.Address.Same(a.Address.Address)))];
    static void Invite(Work w, Series series, CalendarEvent target, IReadOnlyList<Attendee> people, bool update)
    {
        if (people.Count == 0) return;
        List<Shared> events = [new(target, target.ShowAs, target.Occurrence == null ? series.Excluded : [])];
        if (target.Occurrence == null) events.AddRange(series.Overrides.Where(o => o.IsException).Select(o => new Shared(o, o.ShowAs, [])));
        Send(w, target, [.. people.Where(a => !a.Optional).Select(a => a.Address)], [.. people.Where(a => a.Optional).Select(a => a.Address)], "REQUEST", events, (update ? "Updated: " : "") + target.Title, null);
    }

    static void Uninvite(Work w, CalendarEvent target, IReadOnlyList<Attendee> people, string? comment)
    {
        if (people.Count > 0) Send(w, target, [.. people.Select(a => a.Address)], [], "CANCEL", [new(target, BusyStatus.Free, [], comment)], "Cancelled: " + target.Title, comment);
    }

    static void Reply(Work w, string account, CalendarEvent target, ResponseStatus response, string? comment, (DateTimeOffset Start, DateTimeOffset End)? proposed)
    {
        var self = target.Attendees.FirstOrDefault(a => Mailboxes.Find(w, a.Address.Address) == account)?.Address ?? Mailboxes.AddressOf(w, account);
        var answer = target with { Attendees = [new(self, false, response)], BodyHtml = "", OnlineMeetingUrl = null, RecurrenceRule = null };
        if (proposed is { } time) answer = answer with { Start = time.Start.In(target.TimeZone), End = time.End.In(target.TimeZone) };
        var label = proposed != null ? "New Time Proposed: " : response switch { ResponseStatus.Accepted => "Accepted: ", ResponseStatus.Tentative => "Tentative: ", _ => "Declined: " };
        Send(w, answer, [target.Organizer], [], proposed != null ? "COUNTER" : "REPLY", [new(answer, BusyStatus.Busy, [], comment)], label + target.Title, comment, self);
    }

    static void Send(Work w, CalendarEvent about, IReadOnlyList<MailAddress> to, IReadOnlyList<MailAddress> cc, string method, IEnumerable<Shared> events, string subject, string? comment, MailAddress? from = null, string? files = null)
    {
        from ??= about.Organizer;
        // Whose attendees are hidden writes to each of them alone, so nobody learns of the others from the invitation either.
        if (about.HideAttendees && method is "REQUEST" or "CANCEL" && to.Count + cc.Count > 1)
        {
            foreach (var person in to.Concat(cc)) Send(w, about, [person], [], method, events.Select(s => s with { Event = For(s.Event, person) }), subject, comment, from, files);
            return;
        }
        var html = (string.IsNullOrWhiteSpace(comment) ? "" : $"<p>{Notices.Escape(comment)}</p>")
            + $"<p><b>When:</b> {Notices.Escape(When(about))}{(about.Location.Length > 0 ? $"<br><b>Where:</b> {Notices.Escape(about.Location)}" : "")}</p>" + about.BodyHtml
            + (about.OnlineMeetingUrl is { } url ? $"<p>Join the meeting: <a href=\"{Notices.Escape(url)}\">{Notices.Escape(url)}</a></p>" : "");
        using var message = new MimeMessage { Subject = subject, Date = w.Now, MessageId = $"{Guid.NewGuid():N}@{from.Domain}" };
        message.From.Add(from.ToMailbox());
        message.To.AddRange(to.Select(a => a.ToMailbox()));
        message.Cc.AddRange(cc.Select(a => a.ToMailbox()));
        var calendar = new TextPart("calendar") { Text = Itip.Write(method, events, w.Now) };
        calendar.ContentType.Parameters.Add("method", method);
        message.Body = new MultipartAlternative { new TextPart("plain") { Text = Parsed.PlainText(html).Trim() + "\r\n" }, new TextPart("html") { Text = $"<html><body>{html}</body></html>" }, calendar };
        if (method == "REQUEST" && about.Files is { Count: > 0 } carried)
        {
            var whole = new Multipart("mixed") { message.Body };
            foreach (var f in carried) whole.Add(new MimePart(ContentType.TryParse(f.ContentType, out var type) && !type.IsMimeType("multipart", "*") && !type.IsMimeType("message", "*") ? type : new("application", "octet-stream")) { FileName = f.Name, ContentDisposition = new(ContentDisposition.Attachment) { FileName = f.Name }, ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(File(w, files ?? about.Account, about.Uid, f.Id))) });
            message.Body = whole;
        }
        var result = Delivery.Submit(w, new(about.Account, $"meeting-{Guid.NewGuid():N}", from, to, cc, [], message.ToBytes(), message.MessageId));
        if (result.Outcome != SubmitOutcome.Accepted) throw new MailException(MailError.Rejected, result.Message ?? "The meeting message couldn't be sent.");
    }

    // Messages in

    /// <summary>Applies a meeting message to the calendar it arrived in, as long as it comes from the person entitled to send it.</summary>
    public static void Receive(Work w, string mailbox, Parsed parsed, byte[] wire)
    {
        if (Itip.Read(parsed.Calendar!) is not { } message) return;
        (EventFile, byte[])[] files = [];
        if (message.Method == "REQUEST") { using var from = new MemoryStream(wire, false); using var mail = MimeMessage.Load(from); files = [.. Attached(mail).Select(p => (new EventFile("", p.Name, p.Entity.ContentType.MimeType, 0), p.Open()))]; }
        // A pattern this calendar can't work out would make the whole calendar unreadable, so it stays an ordinary message.
        foreach (var shared in message.Events.Where(e => Itip.Problem(e.Event) == null).OrderBy(e => e.Event.Occurrence != null))
        {
            var series = Find(w, mailbox, shared.Event.Uid);
            bool fromOrganiser = parsed.Header.From.Same(shared.Event.Organizer.Address) && (series == null || series.Master.Organizer.Same(shared.Event.Organizer.Address));
            switch (message.Method)
            {
                case "REQUEST" when fromOrganiser && series is not { Mine: true } && Mailboxes.Find(w, shared.Event.Organizer.Address) != mailbox:
                    Accept(w, mailbox, series, shared, files);
                    break;
                case "CANCEL" when fromOrganiser && series is { Mine: false }:
                    Withdraw(w, series, shared.Event);
                    break;
                case "REPLY" or "COUNTER" when series is { Mine: true }:
                    Track(w, series, shared.Event, parsed.Header.From, message.Method == "COUNTER");
                    break;
            }
        }
    }

    static void Accept(Work w, string mailbox, Series? series, Shared shared, (EventFile File, byte[] Content)[] files)
    {
        var e = shared.Event;
        var known = series == null ? null : e.Occurrence is { } original ? series.At(original) : series.Master;
        // A late copy of an older invitation must not undo a newer one.
        if ((known ?? series?.Master) is { } current && e.Sequence < current.Sequence) return;
        bool sameTime = known is { Cancelled: false } && (known.Start, known.End, known.RecurrenceRule ?? "") == (e.Start, e.End, e.Occurrence != null ? known.RecurrenceRule ?? "" : e.RecurrenceRule ?? "");
        var response = sameTime ? known!.MyResponse : ResponseStatus.NotResponded;
        var mine = e with
        {
            Account = mailbox, Id = series?.Master.Id ?? w.NewId("e", mailbox), MyResponse = response,
            ShowAs = !sameTime ? (shared.Intended == BusyStatus.Free ? BusyStatus.Free : BusyStatus.Tentative) : response == ResponseStatus.Accepted ? shared.Intended : known!.ShowAs,
            ReminderMinutes = known != null ? known.ReminderMinutes : 15, RecurrenceRule = e.Occurrence != null ? series?.Master.RecurrenceRule : e.RecurrenceRule,
            Attendees = [.. e.Attendees.Select(a => (Mailboxes.Find(w, a.Address.Address) == mailbox ? a with { Status = response } : a) with { Answered = null, Proposed = null })], HideAttendees = false,
            Private = known?.Private ?? e.Private, Categories = known?.Categories ?? [], Files = [.. files.Select(f => Put(w, mailbox, e.Uid, f.File, f.Content))], HasFiles = files.Length > 0
        };
        if (e.Occurrence == null || series == null)
        {
            var own = sameTime ? series!.Overrides.Select(o => o.IsException ? o : Rebased(mine, o)) : [];
            Store(w, new(mine, shared.Intended, shared.Excluded, [.. own]));
        }
        else Store(w, series.Master.Occurrence == e.Occurrence ? series with { Master = mine, Intended = shared.Intended } : series.With(mine) with { Excluded = [.. series.Excluded.Where(x => x != e.Occurrence)] });
    }

    static void Withdraw(Work w, Series series, CalendarEvent e)
    {
        CalendarEvent Off(CalendarEvent x) => x with { Cancelled = true, ShowAs = BusyStatus.Free, Sequence = e.Sequence };
        if (e.Occurrence is { } original && series.Master.Occurrence != original)
        {
            if (series.At(original) is { } known && e.Sequence >= known.Sequence) Store(w, series.With(Off(known)));
        }
        else if (e.Sequence >= series.Master.Sequence) Store(w, series with { Master = Off(series.Master), Overrides = [.. series.Overrides.Select(Off)] });
    }

    static void Track(Work w, Series series, CalendarEvent e, MailAddress from, bool counter)
    {
        // Only the attendee's own answer counts, whatever else the message claims.
        if (e.Attendees.FirstOrDefault(a => a.Address.Same(from.Address)) is not { Status: not ResponseStatus.NotResponded } answer) return;
        answer = answer with { Answered = w.Now, Proposed = counter ? new(e.Start, e.End) : null };
        CalendarEvent Record(CalendarEvent x) => x with
        {
            Attendees = x.Attendees.Any(a => a.Address.Same(from.Address)) ? [.. x.Attendees.Select(a => a.Address.Same(from.Address) ? a with { Status = answer.Status, Answered = answer.Answered, Proposed = answer.Proposed } : a)] : [.. x.Attendees, answer]
        };
        if (e.Occurrence is { } original)
        {
            if (series.At(original) is { } known && e.Sequence >= known.Sequence) Store(w, series.With(Record(known)));
        }
        else if (e.Sequence >= series.Master.Sequence) Store(w, series with { Master = Record(series.Master), Overrides = [.. series.Overrides.Select(Record)] });
    }
}
