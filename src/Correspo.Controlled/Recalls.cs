namespace Correspo.Controlled;

/// <summary>
/// Recall in the manner of cloud Exchange: the request is accepted at once, the delivered copies are removed a little later,
/// a mailbox that can't be reached is tried again for a day, and a report arrives when every recipient has an outcome.
/// </summary>
static class Recalls
{
    static readonly TimeSpan MaximumAge = TimeSpan.FromDays(365), Patience = TimeSpan.FromHours(24);

    public static string? Obstacle(Work w, MessageKey sent)
    {
        if (Items.Get(w, sent) is not { } item) return "That message is no longer in the mailbox.";
        if (!item.Outgoing) return "Only messages you sent can be recalled.";
        if (Mailboxes.FolderOf(w, item.FolderId)!.Kind == FolderKind.Outbox) return "This message hasn't been sent yet. Cancel the delayed send instead.";
        if (item.Kind != ItemKind.Mail) return "Meeting messages can't be recalled. Cancel or update the meeting instead.";
        if (w.Now - item.Received > MaximumAge) return "This message is more than a year old, so it can't be recalled.";
        if (Status(w, sent) != null) return "A recall has already been requested for this message.";
        if (!Delivered(w, sent).Any(d => Inside(sent.Account, d.Mailbox))) return "Nobody in your organisation received this message. Mail sent outside can't be recalled.";
        return null;
    }

    static List<(MailAddress Recipient, string? Mailbox)> Delivered(Work w, MessageKey sent) => w.Rows("SELECT name, address, mailbox FROM delivered WHERE item=$1 ORDER BY address",
        r => (new MailAddress(r.GetString(0), r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2)), sent.Id);

    static bool Inside(string account, string? mailbox) => mailbox != null && Mailboxes.Organisation(mailbox) == Mailboxes.Organisation(account);

    public static RecallStatus Request(Work w, MessageKey sent, bool deleteReadCopies)
    {
        if (Obstacle(w, sent) is { } reason) throw new MailException(MailError.Rejected, reason);
        var status = new RecallStatus(w.NewId("q", sent.Account), sent, w.Now, [.. Delivered(w, sent).Select(d =>
            Inside(sent.Account, d.Mailbox) ? new RecallRecipient(d.Recipient, RecallOutcome.Pending)
            : new RecallRecipient(d.Recipient, RecallOutcome.NotEligible, d.Mailbox == null ? "The message was never delivered to this address." : "Outside your organisation."))]);
        // The header is kept too, so the recall can finish even if the Sent Items copy is deleted meanwhile.
        w.Run("INSERT INTO recall VALUES($1, $2, $3, 0, $4, $5)", sent.Id, sent.Account, deleteReadCopies, Work.Pack(Items.Get(w, sent)), Work.Pack(status));
        return status;
    }

    public static RecallStatus? Status(Work w, MessageKey sent) =>
        w.Text("SELECT status FROM recall WHERE item=$1 AND mailbox=$2", sent.Id, sent.Account) is { } json ? Work.Unpack<RecallStatus>(json) : null;

    public static void Process(Work w, Func<string, bool> unreachable)
    {
        foreach (var (item, deleteRead, header, json) in w.Rows("SELECT item, delete_read, original, status FROM recall WHERE finished=0", r => (r.GetString(0), r.GetBoolean(1), r.GetString(2), r.GetString(3))))
        {
            var before = Work.Unpack<RecallStatus>(json);
            var original = Work.Unpack<MessageHeader>(header);
            var status = before with { Recipients = [.. before.Recipients.Select(r => r.Outcome == RecallOutcome.Pending ? Settle(w, before, original, r, deleteRead, unreachable) : r)] };
            if (status.Finished == before.Finished && status.Recipients.SequenceEqual(before.Recipients)) continue;
            w.Run("UPDATE recall SET status=$1, finished=$2 WHERE item=$3", Work.Pack(status), status.Finished, item);
            w.Touched.Add(before.Original.Account);
            if (status.Finished) Notices.RecallReport(w, before.Original.Account, original, status);
        }
    }

    static RecallRecipient Settle(Work w, RecallStatus recall, MessageHeader original, RecallRecipient recipient, bool deleteRead, Func<string, bool> unreachable)
    {
        var mailbox = Mailboxes.Find(w, recipient.Recipient.Address)!;
        if (unreachable(mailbox))
            return w.Now - recall.Requested < Patience ? recipient : recipient with { Outcome = RecallOutcome.Failed, Reason = "The mailbox couldn't be reached for 24 hours." };
        var copies = Items.Where(w, "mailbox=$1 AND internet_id=$2", mailbox, original.InternetMessageId)
            // Anyone can write any message id, so the sender has to match too.
            .Where(c => !c.Outgoing && c.From.Same(original.From.Address)).ToList();
        if (copies.Count == 0) return recipient with { Outcome = RecallOutcome.Failed, Reason = "The message was no longer in the mailbox." };
        bool read = copies.Any(c => !c.Unread);
        if (read && !deleteRead) return recipient with { Outcome = RecallOutcome.AlreadyRead, Reason = "The recipient had opened it, so it was left in place." };
        foreach (var copy in copies) Items.Remove(w, copy.Key);
        return recipient with { Outcome = RecallOutcome.Recalled, Reason = read ? "The recipient may have seen it before it was removed." : null };
    }
}
