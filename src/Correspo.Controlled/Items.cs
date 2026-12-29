using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Correspo.Controlled;

/// <summary>Stored messages and the changes people make to them.</summary>
static class Items
{
    const string Columns = "id, mailbox, folder, received, unread, flag, due, reminder, categories, replied, forwarded, conversation, head, change, receipt";
    const string Moved = "That message is no longer there. It may have been moved or deleted somewhere else.";

    /// <summary>Stores one copy and returns its key. The bytes are kept exactly as given.</summary>
    public static MessageKey Add(Work w, string mailbox, string folder, byte[] mime, Parsed parsed, string envelope, bool unread, bool outgoing = false, string? receipt = null)
    {
        var id = w.NewId("m", mailbox);
        var header = parsed.Header with { Outgoing = outgoing, Size = mime.Length, Bcc = outgoing || parsed.Header.Draft ? parsed.Header.Bcc : [] };
        if (header.Sent == default) header = header with { Sent = w.Now };
        w.Run("""
            INSERT INTO item(id, mailbox, folder, received, unread, receipt, envelope, internet_id, conversation, head, change)
            VALUES($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
            """, id, mailbox, folder, w.Now, unread, receipt, envelope, header.InternetMessageId, Conversation(w, mailbox, header), Work.Pack(header), w.Change);
        w.Run("INSERT INTO mime VALUES((SELECT seq FROM item WHERE id=$1), $2)", id, mime);
        return new(mailbox, id);
    }

    /// <summary>A reply joins the conversation of the message it names. Subjects play no part, so chains that share one stay apart.</summary>
    static string Conversation(Work w, string mailbox, MessageHeader header)
    {
        foreach (var id in header.References.Reverse().Prepend(header.InReplyTo ?? "").Where(r => r.Length > 0).Take(20))
            if (w.Text("SELECT conversation FROM item WHERE mailbox=$1 AND internet_id=$2 LIMIT 1", mailbox, id) is { } known) return known;
        var root = header.References.FirstOrDefault() ?? header.InReplyTo ?? header.InternetMessageId;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.Length > 0 ? root : "item " + w.Change.ToString(CultureInfo.InvariantCulture))), 0, 8);
    }

    static MessageHeader Read(SqliteDataReader r) => Work.Unpack<MessageHeader>(r.GetString(12)) with
    {
        Key = new(r.GetString(1), r.GetString(0)), FolderId = r.GetString(2), Received = new(r.GetInt64(3), TimeSpan.Zero), Unread = r.GetBoolean(4),
        Flag = r.GetInt32(5) == 0 ? FollowUp.None : new((FlagState)r.GetInt32(5), Moment(r, 6), Moment(r, 7)),
        Categories = r.IsDBNull(8) ? [] : Work.Unpack<string[]>(r.GetString(8)),
        Replied = r.GetBoolean(9), Forwarded = r.GetBoolean(10), ConversationId = r.GetString(11), Stamp = r.GetInt64(13).ToString(CultureInfo.InvariantCulture), ReadReceiptRequested = !r.IsDBNull(14)
    };
    static DateTimeOffset? Moment(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : DateTimeOffset.ParseExact(r.GetString(column), "O", CultureInfo.InvariantCulture);
    static string? Moment(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);

    /// <param name="clause">Fixed SQL from this module, never text from outside.</param>
    public static List<MessageHeader> Where(Work w, string clause, params object?[] args) => w.Rows($"SELECT {Columns} FROM item WHERE {clause}", Read, args);
    public static MessageHeader? Get(Work w, MessageKey key) => Where(w, "id=$1 AND mailbox=$2", key.Id, key.Account).FirstOrDefault();
    public static byte[] Mime(Work w, string id) => w.First("SELECT bytes FROM mime WHERE seq=(SELECT seq FROM item WHERE id=$1)", r => r.GetFieldValue<byte[]>(0), id)
        ?? throw new MailException(MailError.NotFound, Moved);

    public static List<StoredItem> Evidence(Work w, string mailbox)
    {
        var folders = Mailboxes.Folders(w, mailbox).ToDictionary(f => f.Id);
        return w.Rows("SELECT i.id, i.folder, m.bytes, i.unread, i.received, i.envelope FROM item i JOIN mime m ON m.seq=i.seq WHERE i.mailbox=$1 ORDER BY i.received, i.seq",
            r => new StoredItem(new(mailbox, r.GetString(0)), folders[r.GetString(1)], r.GetFieldValue<byte[]>(2), r.GetBoolean(3), new(r.GetInt64(4), TimeSpan.Zero), r.GetString(5)), mailbox);
    }

    public static void Set(Work w, MessageKey key, string column, object? value) =>
        w.Run($"UPDATE item SET {column}=$1, change=$2 WHERE id=$3", value, w.Stamp(key.Account), key.Id);

    public static void SetFlag(Work w, MessageKey key, FollowUp flag) =>
        w.Run("UPDATE item SET flag=$1, due=$2, reminder=$3, remind_at=$4, change=$5 WHERE id=$6", flag.State, Moment(flag.Due), Moment(flag.Reminder),
            flag.State == FlagState.Flagged && flag.Reminder > w.Now ? flag.Reminder : null, w.Stamp(key.Account), key.Id);

    /// <summary>A draft by its key, or by the message id it was put there with. Other programs edit it in place, and then it keeps its key.</summary>
    public static (OnlineDraft?, DraftFate) Draft(Work w, string mailbox, string? id, string mark)
    {
        string drafts = Mailboxes.Folder(w, mailbox, FolderKind.Drafts); var found = id == null ? null : Get(w, new(mailbox, id));
        if (found == null && mark.Length > 0) found = Where(w, "mailbox=$1 AND folder=$2 AND internet_id=$3", mailbox, drafts, mark).FirstOrDefault();
        // Another program may send a draft as a new item. It carries its message id wherever it goes.
        if (found == null && id != null && mark.Length > 0 && Where(w, "mailbox=$1 AND folder=$2 AND internet_id=$3", mailbox, Mailboxes.Folder(w, mailbox, FolderKind.Sent), mark).Count > 0) return (null, DraftFate.Sent);
        return found == null ? default : found.FolderId == drafts ? (new(found, Convert.ToHexString(SHA256.HashData(Mime(w, found.Key.Id)), 0, 8)), DraftFate.Here) : (null, found.Draft ? DraftFate.Deleted : DraftFate.Sent);
    }
    public static OnlineDraft PutDraft(Work w, Submission s, string? over)
    {
        var mime = s.Bcc.Count == 0 ? s.Mime : RawHeaders.Edit(s.Mime, [], ("Bcc", RawHeaders.Addresses(s.Bcc)));
        var parsed = Parsed.Read(mime) ?? throw new MailException(MailError.Invalid, "The draft isn't complete, so it can't be kept.");
        parsed = parsed with { Header = parsed.Header with { Draft = true, ReadReceiptRequested = false } }; string drafts = Mailboxes.Folder(w, s.Account, FolderKind.Drafts);
        if (over == null || Get(w, new(s.Account, over))?.FolderId != drafts) return Draft(w, s.Account, Add(w, s.Account, drafts, mime, parsed, s.From.Address, unread: false).Id, "").Item1!;
        var key = new MessageKey(s.Account, over); w.Run("UPDATE mime SET bytes=$1 WHERE seq=(SELECT seq FROM item WHERE id=$2)", mime, over); w.Run("UPDATE item SET received=$1 WHERE id=$2", w.Now, over);
        Set(w, key, "head", Work.Pack(parsed.Header with { Size = mime.Length })); return Draft(w, s.Account, over, "").Item1!;
    }

    public static void Remove(Work w, MessageKey key)
    {
        w.Run("DELETE FROM mime WHERE seq=(SELECT seq FROM item WHERE id=$1)", key.Id);
        if (w.Run("DELETE FROM item WHERE id=$1", key.Id) > 0) w.Run("INSERT INTO gone VALUES($1, $2, $3, $4)", w.Stamp(key.Account), key.Account, key.Id, w.Now);
    }

    public static MessageKey CopyTo(Work w, MessageKey key, MailFolder target)
    {
        var id = w.NewId("m", target.Account);
        w.Run("""
            INSERT INTO item(id, mailbox, folder, received, unread, flag, due, reminder, remind_at, categories, replied, forwarded, envelope, internet_id, conversation, head, change)
            SELECT $1, $2, $3, received, unread, flag, due, reminder, remind_at, categories, replied, forwarded, envelope, internet_id, conversation, head, $4 FROM item WHERE id=$5
            """, id, target.Account, target.Id, w.Change, key.Id);
        w.Run("INSERT INTO mime SELECT (SELECT seq FROM item WHERE id=$1), bytes FROM mime WHERE seq=(SELECT seq FROM item WHERE id=$2)", id, key.Id);
        return new(target.Account, id);
    }

    /// <summary>
    /// Applies one change to one item. The id survives a move inside a mailbox. Between mailboxes the item is copied and removed, and gets a new key.
    /// </summary>
    /// <param name="overtaken">Tells whether another session changed this part of the item after the caller last saw it.</param>
    public static ItemResult Apply(Work w, MailChange change, MessageKey key, Func<MessageKey, Aspect, bool> overtaken)
    {
        if (key.Id == null || key.Account == null || Get(w, key) is not { } item) return Fail(MailError.NotFound, Moved);
        if (Mailboxes.FolderOf(w, item.FolderId)!.Kind == FolderKind.Outbox && change is not (MailChange.SetCategories or MailChange.SetFlag))
            return Fail(MailError.Invalid, "This message is waiting to be sent. Cancel the delayed send first.");
        switch (change)
        {
            case MailChange.SetUnread { Unread: var unread }:
                if (item.Unread == unread) return Done();
                if (overtaken(key, Aspect.Unread)) return Overtaken();
                Set(w, key, "unread", unread);
                return Edited(Aspect.Unread);
            case MailChange.SetFlag { Flag: var flag }:
                if (item.Flag == flag) return Done();
                if (overtaken(key, Aspect.Flag)) return Overtaken();
                SetFlag(w, key, flag);
                return Edited(Aspect.Flag);
            case MailChange.SetCategories categories:
                string[] wanted = [.. categories.Onto(item.Categories).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)];
                if (item.Categories.SequenceEqual(wanted)) return Done();
                if (categories.Opened == null && overtaken(key, Aspect.Categories)) return Overtaken();
                Set(w, key, "categories", wanted.Length == 0 ? null : Work.Pack(wanted));
                return Edited(Aspect.Categories);
            case MailChange.AnswerReceipt { Send: var send }:
                if (send && Mailboxes.FolderOf(w, item.FolderId)!.Kind == FolderKind.Junk) return Fail(MailError.Invalid, "Receipts aren't sent for junk mail.");
                Receipts.Answer(w, item, send);
                return Done();
            case MailChange.Move { FolderId: var folder }:
                if (Target(folder) is not { } target) return Fail(MailError.NotFound, "That folder no longer exists.");
                if (target.Id == item.FolderId) return Done();
                if (target.Kind == FolderKind.Outbox) return Fail(MailError.Invalid, "Messages can't be moved into the Outbox.");
                if (overtaken(key, Aspect.Folder)) return Overtaken();
                if (target.Account == key.Account) { Set(w, key, "folder", target.Id); return Edited(Aspect.Folder); }
                var moved = CopyTo(w, key, target);
                Remove(w, key);
                return new(key, true, NewKey: moved);
            case MailChange.Copy { FolderId: var folder }:
                if (Target(folder) is not { } into) return Fail(MailError.NotFound, "That folder no longer exists.");
                if (into.Kind == FolderKind.Outbox) return Fail(MailError.Invalid, "Messages can't be copied into the Outbox.");
                CopyTo(w, key, into);
                return Done();
            case MailChange.Purge:
                if (overtaken(key, Aspect.Folder)) return Overtaken();
                Remove(w, key);
                return Done();
            default: return Fail(MailError.NotSupported, "The practice mailbox doesn't support that change.");
        }

        MailFolder? Target(string id) => Mailboxes.FolderOf(w, id);
        ItemResult Done() => new(key, true);
        ItemResult Edited(Aspect aspect) { w.Edits.Add((key.Id, aspect, w.Change)); return Done(); }
        ItemResult Fail(MailError error, string message) => new(key, false, error, message);
        ItemResult Overtaken() => Fail(MailError.Conflict, "This message was changed somewhere else first. Refresh and try again.");
    }
}

/// <summary>Incremental sync. A cursor is a position in the change sequence, or a place in a first download that isn't finished.</summary>
static class Sync
{
    public const int PageSize = 250;
    /// <summary>How long deletions are remembered. A client away for longer starts again.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <returns>The page, and the change number up to which the client is now up to date.</returns>
    public static (SyncPage Page, long Seen) Next(Work w, string mailbox, string? cursor)
    {
        var epoch = w.Meta("epoch")![..8];
        var fields = cursor?.Split('.') ?? [];
        if (fields.Length >= 3 && fields[0] == epoch && Numbers(fields[2..]) is { } at && at[0] <= w.Change && at[0] >= long.Parse(w.Meta("floor")!, CultureInfo.InvariantCulture))
        {
            if (fields[1] == "d" && at.Length == 1) return Changes(w, mailbox, epoch, at[0]);
            if (fields[1] == "i" && at.Length == 4) return First(w, mailbox, epoch, at[0], at[1], at[2], (int)at[3], false);
        }
        return First(w, mailbox, epoch, w.Change, long.MaxValue, long.MaxValue, 0, cursor != null);
    }

    static long[]? Numbers(string[] fields)
    {
        var numbers = new long[fields.Length];
        for (int i = 0; i < fields.Length; i++) if (!long.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers;
    }

    /// <summary>Newest first, so the messages someone opens with arrive on the first page.</summary>
    static (SyncPage, long) First(Work w, string mailbox, string epoch, long mark, long received, long seq, int done, bool reset)
    {
        var places = w.Rows("SELECT received, seq FROM item WHERE mailbox=$1 AND (received, seq) < ($2, $3) ORDER BY received DESC, seq DESC LIMIT $4",
            r => (Received: r.GetInt64(0), Seq: r.GetInt64(1)), mailbox, received, seq, PageSize);
        var items = places.Count == 0 ? [] : Items.Where(w, "mailbox=$1 AND (received, seq) < ($2, $3) ORDER BY received DESC, seq DESC LIMIT $4", mailbox, received, seq, PageSize);
        int total = (int)w.Number("SELECT COUNT(*) FROM item WHERE mailbox=$1", mailbox);
        done += items.Count;
        if (items.Count == PageSize)
            return (new(items, [], $"{epoch}.i.{mark}.{places[^1].Received}.{places[^1].Seq}.{done}", true, done, Math.Max(done, total), reset), mark);
        // Anything that changed while the pages were being read is picked up by an ordinary round.
        return (new(items, [], $"{epoch}.d.{mark}", w.Change > mark, done, done, reset), mark);
    }

    static (SyncPage, long) Changes(Work w, string mailbox, string epoch, long since)
    {
        var changed = Items.Where(w, "mailbox=$1 AND change>$2 ORDER BY change LIMIT $3", mailbox, since, PageSize);
        var gone = w.Rows("SELECT change, id FROM gone WHERE mailbox=$1 AND change>$2 ORDER BY change LIMIT $3", r => (Change: r.GetInt64(0), Id: r.GetString(1)), mailbox, since, PageSize);
        var order = changed.Select(h => long.Parse(h.Stamp, CultureInfo.InvariantCulture)).Concat(gone.Select(g => g.Change)).Order().ToList();
        bool more = order.Count > PageSize || changed.Count == PageSize || gone.Count == PageSize;
        long upTo = more ? order[Math.Min(PageSize, order.Count) - 1] : w.Change;
        List<MessageHeader> upserts = [.. changed.Where(h => long.Parse(h.Stamp, CultureInfo.InvariantCulture) <= upTo)];
        List<string> removed = [.. gone.Where(g => g.Change <= upTo).Select(g => g.Id)];
        return (new(upserts, removed, $"{epoch}.d.{upTo}", more, upserts.Count + removed.Count, upserts.Count + removed.Count), upTo);
    }

    public static void Prune(Work w)
    {
        if (w.Number("SELECT MAX(change) FROM gone WHERE at<$1", w.Now - Retention) is not (> 0 and var last)) return;
        w.Run("DELETE FROM gone WHERE change<=$1", last);
        w.SetMeta("floor", last.ToString(CultureInfo.InvariantCulture));
    }
}
