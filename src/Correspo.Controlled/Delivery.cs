using System.Text.RegularExpressions;

namespace Correspo.Controlled;

/// <summary>Takes submissions in and puts copies into mailboxes.</summary>
static partial class Delivery
{
    public const int MaximumSize = 35 * 1024 * 1024, MaximumRecipients = 500;
    public static readonly string[] Hidden = ["Bcc", "Resent-Bcc"];
    static readonly string[] Untrusted = [.. Hidden, "Sender"];

    enum State { Accepted = 1, Deferred, Rejected }
    /// <summary>What a deferred message needs when its time comes.</summary>
    sealed record Envelope(IReadOnlyList<MailAddress> Recipients, string? Shared);

    [GeneratedRegex(@"^\W*(fwd?|إعادة توجيه|wg|tr|rv)\s*[:：]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardPrefix();

    /// <summary>Accepts a message once per token. A repeat of an accepted token returns the first result and delivers nothing.</summary>
    public static SubmitResult Submit(Work w, Submission s)
    {
        if (string.IsNullOrWhiteSpace(s.Token)) return new(SubmitOutcome.Rejected, "The message has no submission token.");
        var (state, item) = w.First("SELECT state, item FROM submission WHERE account=$1 AND token=$2", r => ((State)r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1)), s.Account, s.Token);
        if (state is State.Accepted or State.Deferred) return new(SubmitOutcome.Accepted, SentItem: new(s.Account, item!));

        var (right, owner) = Mailboxes.RightToSend(w, s.Account, s.From.Address);
        IReadOnlyList<MailAddress> recipients = [.. s.To, .. s.Cc, .. s.Bcc];
        Parsed? parsed = null;
        var wire = s.Mime;
        if (Envelope() is { } refusal) return Refuse(w, s, refusal);
        // The MIME is never trusted to be free of Bcc or honest about who sent it. The service writes the Sender line itself.
        wire = RawHeaders.Edit(s.Mime, Untrusted,
            right == SendRight.OnBehalf ? [("Sender", RawHeaders.Addresses([Mailboxes.AddressOf(w, s.Account)]))] : []);
        parsed = Parsed.Read(wire);
        if (parsed == null) return Refuse(w, s, "The message isn't complete, so it can't be sent.");
        if (!parsed.Header.From.Same(s.From.Address)) return Refuse(w, s, "The From line doesn't match the address the message is being sent from.");
        if (parsed.Header.InternetMessageId.Length == 0)
        {
            var id = s.InternetMessageId.BareId() is { Length: > 0 and < 250 } given && given.All(c => c is > ' ' and < '\x7f' and not ('<' or '>')) ? given : $"{Guid.NewGuid():N}@{Mailboxes.Organisation(s.Account)}";
            wire = RawHeaders.Edit(wire, ["Message-ID"], ("Message-ID", $"<{id}>"));
            parsed = parsed with { Header = parsed.Header with { InternetMessageId = id } };
        }

        bool deferred = s.DeferUntil > w.Now;
        var own = s.Bcc.Count == 0 ? wire : RawHeaders.Edit(wire, [], ("Bcc", RawHeaders.Addresses(s.Bcc)));
        var sent = Items.Add(w, s.Account, Mailboxes.Folder(w, s.Account, deferred ? FolderKind.Outbox : FolderKind.Sent), own,
            parsed with { Header = parsed.Header with { Bcc = s.Bcc } }, s.From.Address, unread: false, outgoing: true);
        var shared = owner == s.Account ? null : owner;
        w.Run("INSERT INTO submission VALUES($1, $2, $3, $4, $5, $6) ON CONFLICT(account, token) DO UPDATE SET state=excluded.state, item=excluded.item, due=excluded.due, envelope=excluded.envelope",
            s.Account, s.Token, deferred ? State.Deferred : State.Accepted, sent.Id, deferred ? s.DeferUntil : null, deferred ? Work.Pack(new Envelope(recipients, shared)) : null);
        if (!deferred) Release(w, s.Account, sent.Id, parsed, wire, recipients, shared);
        return new(SubmitOutcome.Accepted, SentItem: sent);

        string? Envelope() =>
            recipients.Count == 0 ? "Add at least one recipient."
            : recipients.Count > MaximumRecipients ? $"A message can go to at most {MaximumRecipients} recipients."
            : recipients.Count(r => !Reserved.Allows(r.Address)) is > 0 and var outside ? $"{Reserved.Refusal} {outside} of {recipients.Count} recipients {(outside == 1 ? "is" : "are")} outside them, so nothing was sent."
            : right == SendRight.None || (s.SharedMailbox != null && Mailboxes.Find(w, s.SharedMailbox) != owner) ? "You don't have permission to send from that address."
            : s.Mime.Length > MaximumSize ? $"The message is {s.Mime.Length / 1048576.0:N1} MB. The limit is {MaximumSize / 1048576} MB."
            : null;
    }

    static SubmitResult Refuse(Work w, Submission s, string reason)
    {
        w.Run("INSERT INTO submission(account, token, state) VALUES($1, $2, $3) ON CONFLICT(account, token) DO UPDATE SET state=excluded.state", s.Account, s.Token, State.Rejected);
        return new(SubmitOutcome.Rejected, reason);
    }

    public static SubmissionState Look(Work w, string account, string token) => (State)w.Number("SELECT state FROM submission WHERE account=$1 AND token=$2", account, token) switch
    {
        State.Accepted or State.Deferred => SubmissionState.Accepted, State.Rejected => SubmissionState.Rejected, _ => SubmissionState.NotFound
    };

    /// <summary>Withdraws a deferred message completely, so its token can be used again.</summary>
    public static bool Cancel(Work w, string account, string token)
    {
        if (w.Text("SELECT item FROM submission WHERE account=$1 AND token=$2 AND state=$3", account, token, State.Deferred) is not { } item) return false;
        w.Run("DELETE FROM submission WHERE account=$1 AND token=$2", account, token);
        Items.Remove(w, new(account, item));
        return true;
    }

    /// <summary>Sends every deferred message whose time has come. It is dated when it actually leaves.</summary>
    public static void ReleaseDue(Work w)
    {
        foreach (var (account, token, item, packed) in w.Rows("SELECT account, token, item, envelope FROM submission WHERE due<=$1 ORDER BY due", r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)), w.Now))
        {
            var envelope = Work.Unpack<Envelope>(packed);
            var own = RawHeaders.Edit(Items.Mime(w, item), ["Date"], ("Date", RawHeaders.Date(w.Now)));
            var wire = RawHeaders.Edit(own, Hidden);
            var parsed = Parsed.Read(wire)!;
            var bcc = Items.Get(w, new(account, item))!.Bcc;
            w.Run("UPDATE mime SET bytes=$1 WHERE seq=(SELECT seq FROM item WHERE id=$2)", own, item);
            w.Run("UPDATE item SET folder=$1, received=$2, head=$3, change=$4 WHERE id=$5", Mailboxes.Folder(w, account, FolderKind.Sent), w.Now,
                Work.Pack(parsed.Header with { Bcc = bcc, Outgoing = true, Size = own.Length }), w.Stamp(account), item);
            w.Run("UPDATE submission SET state=$1, due=NULL, envelope=NULL WHERE account=$2 AND token=$3", State.Accepted, account, token);
            Release(w, account, item, parsed, wire, envelope.Recipients, envelope.Shared);
        }
    }

    static void Release(Work w, string account, string item, Parsed parsed, byte[] wire, IReadOnlyList<MailAddress> recipients, string? shared)
    {
        // Everyone with access to a shared mailbox can read its Sent Items, so that copy is without Bcc.
        if (shared != null) Items.Add(w, shared, Mailboxes.Folder(w, shared, FolderKind.Sent), wire, parsed, parsed.Header.From.Address, unread: false, outgoing: true);
        MarkAnswered(w, account, parsed.Header);
        if (shared != null) MarkAnswered(w, shared, parsed.Header);
        Dispatch(w, account, parsed, wire, recipients, item);
    }

    static void MarkAnswered(Work w, string mailbox, MessageHeader header)
    {
        if ((header.InReplyTo ?? header.References.LastOrDefault()) is not { } parent) return;
        var column = ForwardPrefix().IsMatch(header.Subject) ? "forwarded" : "replied";
        foreach (var original in Items.Where(w, "mailbox=$1 AND internet_id=$2", mailbox, parent)) Items.Set(w, original.Key, column, true);
    }

    /// <summary>Delivers one copy per person and reports what couldn't be delivered to <paramref name="origin"/>.</summary>
    /// <param name="sent">The Sent Items copy, when there is one. Its deliveries are remembered for a later recall.</param>
    public static void Dispatch(Work w, string origin, Parsed parsed, byte[] wire, IEnumerable<MailAddress> recipients, string? sent)
    {
        var drops = Mailboxes.Route(w, recipients.Where(r => Reserved.Allows(r.Address)));
        // An organiser who belongs to an invited group doesn't need their own invitation.
        if (parsed.Header.Kind is ItemKind.MeetingRequest or ItemKind.MeetingCancelled) drops.RemoveAll(d => !d.Direct && d.Mailbox == Mailboxes.Find(w, parsed.Header.From.Address));
        foreach (var drop in drops)
        {
            if (sent != null) w.Run("INSERT OR IGNORE INTO delivered VALUES($1, $2, $3, $4)", sent, drop.Recipient.Name, drop.Recipient.Address.ToLowerInvariant(), drop.Mailbox);
            if (drop.Mailbox != null) Deliver(w, drop, parsed, wire);
        }
        if (parsed.Automatic) return; // Reporting on a report is how mail loops start.
        MailAddress[] failed = [.. drops.Where(d => d.Mailbox == null).Select(d => d.Recipient)], reached = [.. drops.Where(d => d.Mailbox != null).Select(d => d.Recipient)];
        if (failed.Length > 0) w.Then(() => Notices.Undeliverable(w, origin, parsed, wire, failed));
        if (parsed.DeliveryReceipt && reached.Length > 0) w.Then(() => Notices.Delivered(w, origin, parsed, reached));
    }

    public static void Deliver(Work w, Drop drop, Parsed parsed, byte[] wire)
    {
        var mailbox = drop.Mailbox!;
        var key = Items.Add(w, mailbox, Mailboxes.Folder(w, mailbox, FolderKind.Inbox), wire, parsed, drop.Recipient.Address, unread: true, receipt: Receipts.Wanted(parsed));
        if (parsed.Calendar != null) Calendars.Receive(w, mailbox, parsed, wire);
        Rules.OnArrival(w, mailbox, key, parsed);
        AutomaticAnswers.Consider(w, drop, parsed);
    }
}
