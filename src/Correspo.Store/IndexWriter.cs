namespace Correspo;

/// <summary>What was read of one message: the words for the search, and the form in which it is shown.</summary>
/// <param name="Own">What the sender wrote, without the emails quoted in it.</param>
internal sealed record Body(string Text, string Own, MessageContent Content, IReadOnlyDictionary<string, byte[]>? Pictures);

/// <summary>An unindexed body to fetch. The edition says which state of the item it belongs to.</summary>
internal readonly record struct Waiting(long Id, long Edition, MessageKey Key);

internal readonly record struct Tally(int Messages, int Waiting, int Unreadable);

/// <summary>Every change to the index. Runs only on the writer thread, inside a transaction.</summary>
internal sealed class IndexWriter(Headers headers)
{
    /// <summary>One row: what the provider last said, with the user's unconfirmed changes on top of it.</summary>
    sealed class Pending(MessageHeader original)
    {
        public MessageHeader Base = original;
        public readonly List<(long Operation, MailChange Change)> Changes = [];
        public MessageHeader? Result() => Changes.Aggregate((MessageHeader?)Base, (h, c) => h == null ? null : Overlay(c.Change, h));
    }

    readonly record struct Row(long Id, long Version, long Subject, bool Gone, long Thread);

    readonly Dictionary<long, Pending> pending = [];
    readonly Dictionary<string, (long Id, Account Account)> owners = new(StringComparer.Ordinal);
    long version;
    readonly Unsorted unsorted = new();

    static MessageHeader? Overlay(MailChange change, MessageHeader h) => change switch
    {
        MailChange.SetUnread c => h with { Unread = c.Unread },
        MailChange.SetFlag c => h with { Flag = c.Flag },
        MailChange.SetCategories c => h with { Categories = c.Onto(h.Categories) },
        MailChange.Move c => h with { FolderId = c.FolderId },
        MailChange.AnswerReceipt => h with { ReadReceiptRequested = false },
        MailChange.Purge => null,
        _ => h,
    };

    /// <summary>Called once after opening. Changes that a crash left unconfirmed go back to what the provider last said.</summary>
    public void Recover(Db db, Delta delta)
    {
        headers.Clear();
        pending.Clear(); unsorted.Clear();
        version = db.Number("SELECT max(version) FROM message");
        LoadOwners(db);
        Refile(db, delta);
        Rethread(db);
        foreach (var (id, text) in db.All("SELECT id, json FROM pending", r => (r.GetInt64(0), r.GetString(1))))
            if (Find(db, id) is { } row) Put(db, delta, row, Headers.Parse<MessageHeader>(text));
        db.Run("DELETE FROM pending");
        Settle(db, delta);
    }

    /// <summary>
    /// Files the rows of an index from before meeting messages, mail without a subject and notices left the subject folders. It runs once,
    /// on the rows that the second schema step marked. Ordinary mail stays where it is, so its folders keep their ids.
    /// </summary>
    void Refile(Db db, Delta delta)
    {
        // Mail stays in the folder it is in, also when 0.1.0 filed it under "Cancelled: Flight to Doha" and it is filed under "Flight to
        // Doha" from now on. So a folder that holds real mail keeps its id, and whoever had it open finds it again.
        var moving = new List<(Row Row, MessageHeader Header, Filing Filing, bool Stays)>();
        foreach (var row in db.All("SELECT id, version, subject, gone, thread FROM message WHERE notice < 0 AND notice = -1", readRow))
        {
            var h = headers.Get(db, row.Id, row.Version);
            var filed = SubjectText.Filed(h);
            if (filed.Filing != Filing.Mail || filed.Subject.Length != h.Subject.Length) moving.Add((row, h, filed.Filing, filed.Filing == Filing.Mail));
        }
        // Everything else leaves first, so that nothing is filed beside an item that is about to go.
        foreach (var (row, _, filing, stays) in moving)
            db.Run("UPDATE message SET subject=$1, thread=$2, notice=$3 WHERE id=$4", stays ? row.Subject : 0, stays ? row.Thread : 0, filing is Filing.Notice or Filing.Report, row.Id);
        db.Run("UPDATE message SET notice=0 WHERE notice < 0 AND notice = -1");
        // Mail goes first, so that a notice finds the folder of the email it speaks about.
        foreach (var (row, h, _, stays) in moving.OrderBy(m => m.Filing))
        {
            var (subject, thread, notice) = owners.TryGetValue(h.Key.Account, out var owner) ? Place(db, h, owner.Account, stays ? row.Thread : 0) : (0, 0, false);
            db.Run("UPDATE message SET subject=$1, thread=$2, notice=$3 WHERE id=$4", subject, thread, notice, row.Id);
            delta.Subjects.Add(row.Subject);
            delta.Subjects.Add(subject);
        }
        Chains.Forget(db, moving.Select(m => m.Row.Thread));
    }

    /// <summary>
    /// Sorts the titles of an index from before there were threads once more. It runs once, on what the sixth schema step marked. Every folder there was is one thread, so nothing that stood together comes apart.
    /// Drafts and notices get a thread each.
    /// </summary>
    void Rethread(Db db)
    {
        var titles = db.All("SELECT CAST(value AS INTEGER) FROM evidence WHERE topic=0 AND kind=$1", r => r.GetInt64(0), Chains.ToSort);
        if (titles.Count == 0) return;
        unsorted.Titles.UnionWith(titles.Where(t => t != 0));
        foreach (var row in db.All("SELECT id, version, subject, gone, thread FROM message WHERE thread=0 AND subject<>0", readRow))
        {
            var h = headers.Get(db, row.Id, row.Version);
            var (subject, thread, _) = owners.TryGetValue(h.Key.Account, out var owner) ? Place(db, h, owner.Account, 0, row.Subject) : (0, 0, false);
            db.Run("UPDATE message SET subject=$1, thread=$2 WHERE id=$3", subject, thread, row.Id);
            unsorted.Folders.Add(row.Subject);
        }
        db.Run("DELETE FROM evidence WHERE topic=0 AND kind=$1", Chains.ToSort);
    }

    /// <summary>Files the rows that an earlier version kept out of the folders for the words of their subject. By now the service has said which of them are meeting messages.</summary>
    void FileHeld(Db db, Delta delta, (long Id, Account Account) owner)
    {
        foreach (var row in Rows(db, "notice < 0 AND account=$1", owner.Id))
        {
            var h = headers.Get(db, row.Id, row.Version);
            var (subject, thread, notice) = Place(db, h, owner.Account);
            db.Run("UPDATE message SET subject=$1, thread=$2, notice=$3 WHERE id=$4", subject, thread, notice, row.Id);
            delta.Subjects.Add(subject);
            if (thread != 0 && !row.Gone) delta.Update(h.Key);
        }
    }

    /// <summary>
    /// Files one message by the rule of the subject folders and says where: in a folder, or in none (0). Only the kind of an item says that it is
    /// a meeting message. Mail that merely reads like one ("Cancelled: Flight to Doha", "Accepted: the proposal") is mail.
    /// </summary>
    /// <param name="keep">A thread the message is in and stays in, or 0.</param>
    /// <param name="stood">The folder it is in, or 0.</param>
    /// <returns>The folder is 0 for a new thread, until <see cref="Settle"/> has sorted its title.</returns>
    (long Subject, long Thread, bool Notice) Place(Db db, MessageHeader h, Account owner, long keep = 0, long stood = 0)
    {
        var filed = SubjectText.Filed(h);
        if (filed.Filing == Filing.None) return (0, 0, false);
        var (thread, subject) = Chains.File(db, h, filed, owner, unsorted, keep, stood);
        return (subject, thread, filed.Filing != Filing.Mail);
    }

    /// <summary>Sorts the titles under which something was filed in this transaction, mail first. Nothing waits for a later one, so mail stands in its folder as soon as it is here.</summary>
    void Sort(Db db, Delta delta)
    {
        foreach (long topic in unsorted.Titles) Chains.Sort(db, topic, unsorted);
        foreach (long thread in Chains.Followers(db, unsorted))
        {
            if (db.All("SELECT id, version, subject, gone, thread FROM message WHERE thread=$1 ORDER BY id LIMIT 1", readRow, thread) is not [var row]) { Chains.Gone(db, unsorted.Titles, thread); continue; }
            var h = headers.Get(db, row.Id, row.Version);
            if (owners.TryGetValue(h.Key.Account, out var owner) && SubjectText.Filed(h) is var filed && filed.Filing != Filing.None) Chains.Follow(db, h, filed, owner.Account, thread, unsorted);
        }
        delta.Subjects.UnionWith(unsorted.Folders);
        unsorted.Clear();
    }

    void LoadOwners(Db db)
    {
        owners.Clear();
        foreach (var (id, account) in db.All("SELECT id, json FROM account", r => (r.GetInt64(0), Headers.Parse<Account>(r.GetString(1))))) owners[account.Id] = (id, account);
    }

    /// <summary>After a transaction was rolled back, for example because the disk is full: forgets what it had changed in memory.</summary>
    /// <param name="operation">The change that never began, or 0.</param>
    public void Restore(Db db, long operation)
    {
        foreach (var (id, waiting) in pending.ToArray())
        {
            waiting.Changes.RemoveAll(c => c.Operation == operation);
            if (db.Text("SELECT json FROM pending WHERE id=$1", id) is { } text) waiting.Base = Headers.Parse<MessageHeader>(text); else pending.Remove(id);
        }
        unsorted.Clear();
        LoadOwners(db);
    }

    /// <summary>Refreshes what is derived from messages. The last step of every transaction that changes them.</summary>
    public void Settle(Db db, Delta delta)
    {
        if (unsorted.Titles.Count > 0) Sort(db, delta);
        if (delta.TouchesMessages) delta.Aspects |= MailboxAspect.Messages;
        // Mail that belongs to no subject folder carries 0.
        delta.Subjects.Remove(0);
        // An email that the user has read stays unread in a shared mailbox for colleagues, but not for the user.
        string read = delta.Subjects.Count > 0 ? Accounts.Of(db).Stood("o.unread=0") : "";
        foreach (long subject in delta.Subjects) Refresh(db, subject, read);
        if (delta.Subjects.Count > 0) delta.Aspects |= MailboxAspect.Subjects;
    }

    // Accounts and folders

    public void SaveAccounts(Db db, Delta delta, IReadOnlyList<Account> accounts)
    {
        foreach (string name in owners.Keys.Except(accounts.Select(a => a.Id)).ToArray())
        {
            long id = owners[name].Id;
            foreach (var row in Rows(db, "account=$1", id)) Delete(db, delta, row);
            db.Run("DELETE FROM folder WHERE account=$1", id);
            db.Run("DELETE FROM account WHERE id=$1", id);
            owners.Remove(name);
            delta.Aspects |= MailboxAspect.Accounts | MailboxAspect.Folders;
        }
        for (int i = 0; i < accounts.Count; i++)
        {
            string text = Headers.Write(accounts[i]);
            if (db.Number("SELECT count(*) FROM account WHERE name=$1 AND json=$2 AND position=$3", accounts[i].Id, text, i) == 0)
                delta.Aspects |= MailboxAspect.Accounts;
            long id = db.Number("""
                INSERT INTO account(name, json, position) VALUES($1, $2, $3)
                ON CONFLICT(name) DO UPDATE SET json=excluded.json, position=excluded.position RETURNING id
                """, accounts[i].Id, text, i);
            owners[accounts[i].Id] = (id, accounts[i]);
        }
    }

    public void SaveFolders(Db db, Delta delta, string account, IReadOnlyList<MailFolder> folders)
    {
        if (!owners.TryGetValue(account, out var owner)) return;
        var byId = folders.GroupBy(f => f.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        db.Run("UPDATE folder SET position=-1 WHERE account=$1", owner.Id);
        int position = 0;
        foreach (var folder in byId.Values)
        {
            int zone = Zone(folder, byId);
            long before = db.Number("SELECT coalesce((SELECT zone FROM folder WHERE account=$1 AND name=$2), $3)", owner.Id, folder.Id, zone);
            long id = db.Number("""
                INSERT INTO folder(account, name, parent, title, kind, zone, position, total, unread) VALUES($1, $2, $3, $4, $5, $6, $7, $8, $9)
                ON CONFLICT(account, name) DO UPDATE SET parent=excluded.parent, title=excluded.title, kind=excluded.kind, zone=excluded.zone,
                  position=excluded.position, total=excluded.total, unread=excluded.unread RETURNING id
                """, owner.Id, folder.Id, folder.ParentId, folder.Name, (int)folder.Kind, zone, position++, folder.Total, folder.Unread);
            if (before == zone) continue;
            foreach (var row in Rows(db, "folder=$1", id)) { delta.Subjects.Add(row.Subject); if (!row.Gone) delta.Update(Key(db, row.Id)); }
            db.Run("UPDATE message SET zone=$1 WHERE folder=$2", zone, id);
        }
        Rebase(db, owner.Id);
    }

    static int Zone(MailFolder folder, Dictionary<string, MailFolder> byId)
    {
        // The step limit is for a provider that reports a folder as its own ancestor.
        for (int steps = 0; steps < 64; steps++)
        {
            if (folder.Kind is FolderKind.Deleted or FolderKind.Junk or FolderKind.Outbox) return 2;
            if (folder.Kind == FolderKind.Drafts) return 1;
            if (folder.ParentId == null || !byId.TryGetValue(folder.ParentId, out var parent)) return 0;
            folder = parent;
        }
        return 0;
    }

    /// <summary>
    /// Folder counts are the provider's, adjusted by what has changed here since. This records the point to count from.
    /// A provider that reports no counts is given the local ones.
    /// </summary>
    static void Rebase(Db db, long account) => db.Run("""
        UPDATE folder SET base_total = CASE total WHEN 0 THEN 0 ELSE (SELECT count(*) FROM message m WHERE m.folder = folder.id AND m.gone = 0) END,
          base_unread = CASE total WHEN 0 THEN 0 ELSE (SELECT count(*) FROM message m WHERE m.folder = folder.id AND m.gone = 0 AND m.unread = 1) END
        WHERE account=$1
        """, account);

    // Syncing

    public string? Cursor(Db db, string account) => db.Text("SELECT cursor FROM account WHERE name=$1", account);

    /// <param name="fresh">This page starts a complete pass. Items that the pass doesn't mention are dropped when it ends, not before.</param>
    public void Apply(Db db, Delta delta, string account, SyncPage page, bool fresh)
    {
        if (!owners.TryGetValue(account, out var owner)) return;
        if (fresh) db.Run("UPDATE account SET pass=pass+1, resetting=1, complete=0 WHERE id=$1", owner.Id);
        long pass = db.Number("SELECT pass FROM account WHERE id=$1", owner.Id);
        foreach (var header in page.Upserts)
            if (header.Key.Account == account) Upsert(db, delta, owner, header, pass);
        foreach (string item in page.Removed)
            if (Find(db, owner.Id, item) is { } row) Delete(db, delta, row);
        var retyped = new List<long>();
        foreach (var (item, kind) in page.Kinds ?? new Dictionary<string, ItemKind>())
            if (Find(db, owner.Id, item) is { } row)
            {
                Bring(db, delta, row, (pending.TryGetValue(row.Id, out var waiting) ? waiting.Base : headers.Get(db, row.Id, row.Version)) with { Kind = kind });
                retyped.Add(row.Thread);
            }
        Chains.Forget(db, retyped);
        db.Run("UPDATE account SET cursor=$1 WHERE id=$2", page.Cursor, owner.Id);
        Rebase(db, owner.Id);
    }

    /// <returns>True when messages name a folder that the provider hasn't listed yet.</returns>
    public bool Finish(Db db, Delta delta, string account, DateTimeOffset now)
    {
        if (!owners.TryGetValue(account, out var owner)) return false;
        if (db.Number("SELECT resetting FROM account WHERE id=$1", owner.Id) == 1)
            foreach (var row in Rows(db, "account=$1 AND pass < (SELECT pass FROM account WHERE id=$1)", owner.Id)) Delete(db, delta, row);
        FileHeld(db, delta, owner);
        db.Run("UPDATE account SET resetting=0, complete=1, synced=$1 WHERE id=$2", now.UtcTicks, owner.Id);
        Rebase(db, owner.Id);
        return db.Number("SELECT EXISTS(SELECT 1 FROM folder f WHERE f.account=$1 AND f.position < 0 AND EXISTS(SELECT 1 FROM message m WHERE m.folder=f.id))", owner.Id) == 1;
    }

    void Upsert(Db db, Delta delta, (long Id, Account Account) owner, MessageHeader header, long pass)
    {
        if (Find(db, owner.Id, header.Key.Id) is not { } row) { Write(db, delta, null, owner, header, pass); return; }
        Bring(db, delta, row, header);
        db.Run("UPDATE message SET pass=$1 WHERE id=$2 AND pass <> $1", pass, row.Id);
    }

    /// <summary>Takes the provider's word for a row, under whatever the user has changed about it since.</summary>
    void Bring(Db db, Delta delta, Row row, MessageHeader header)
    {
        if (!pending.TryGetValue(row.Id, out var waiting)) { Put(db, delta, row, header); return; }
        waiting.Base = header;
        db.Run("UPDATE pending SET json=$1 WHERE id=$2", Headers.Write(header), row.Id);
        Put(db, delta, row, waiting.Result());
    }

    // The user's own changes

    /// <summary>Shows a change before the provider has agreed to it.</summary>
    /// <returns>The rows it was applied to.</returns>
    public Dictionary<MessageKey, long> Begin(Db db, Delta delta, MailChange change, IEnumerable<MessageKey> keys, long operation)
    {
        var rows = new Dictionary<MessageKey, long>();
        foreach (var key in keys)
        {
            if (!owners.TryGetValue(key.Account, out var owner) || Find(db, owner.Id, key.Id) is not { } row) continue;
            if (change is MailChange.Move move && FolderId(db, owner.Id, move.FolderId, listed: true) == 0) continue;
            if (!pending.TryGetValue(row.Id, out var waiting))
            {
                pending[row.Id] = waiting = new(headers.Get(db, row.Id, row.Version));
                db.Run("INSERT OR REPLACE INTO pending(id, json) VALUES($1, $2)", row.Id, Headers.Write(waiting.Base));
            }
            waiting.Changes.Add((operation, change));
            Put(db, delta, row, waiting.Result());
            rows[key] = row.Id;
        }
        return rows;
    }

    /// <summary>Keeps what the provider accepted and takes back exactly what it refused.</summary>
    public void End(Db db, Delta delta, Dictionary<MessageKey, long> rows, long operation, IEnumerable<ItemResult> results)
    {
        foreach (var result in results)
        {
            if (!rows.TryGetValue(result.Key, out long id) || !pending.TryGetValue(id, out var waiting) || Find(db, id) is not { } row) continue;
            int index = waiting.Changes.FindIndex(c => c.Operation == operation);
            if (index < 0) continue;
            var change = waiting.Changes[index].Change;
            waiting.Changes.RemoveAt(index);
            if (result.Ok)
            {
                if (Overlay(change, waiting.Base) is not { } accepted) { Delete(db, delta, row); continue; }
                waiting.Base = accepted;
                if (change is MailChange.Move && result.NewKey is { } moved && moved != result.Key && moved.Account == result.Key.Account)
                {
                    // A sync may have delivered the item under its new key already. That row is the newer truth.
                    if (Find(db, owners[moved.Account].Id, moved.Id) != null) { Delete(db, delta, row); continue; }
                    waiting.Base = waiting.Base with { Key = moved };
                }
            }
            Put(db, delta, row, waiting.Result());
            if (waiting.Changes.Count > 0) db.Run("UPDATE pending SET json=$1 WHERE id=$2", Headers.Write(waiting.Base), id);
            else { pending.Remove(id); db.Run("DELETE FROM pending WHERE id=$1", id); }
        }
    }

    // Rows

    static readonly Func<Microsoft.Data.Sqlite.SqliteDataReader, Row> readRow = r => new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3) == 1, r.GetInt64(4));
    static List<Row> Rows(Db db, string where, long value) => db.All("SELECT id, version, subject, gone, thread FROM message WHERE " + where, readRow, value);
    static Row? Find(Db db, long id) => Rows(db, "id=$1", id) is [var row] ? row : null;
    static Row? Find(Db db, long account, string item) =>
        db.All("SELECT id, version, subject, gone, thread FROM message WHERE account=$1 AND item=$2", readRow, account, item) is [var row] ? row : null;
    static MessageKey Key(Db db, long id) =>
        db.All("SELECT a.name, m.item FROM message m JOIN account a ON a.id = m.account WHERE m.id=$1", r => new MessageKey(r.GetString(0), r.GetString(1)), id)[0];

    long FolderId(Db db, long account, string name, bool listed = false) =>
        db.Number("SELECT id FROM folder WHERE account=$1 AND name=$2 AND (position >= 0 OR NOT $3)", account, name, listed);

    /// <summary>
    /// Takes the names of the files from the content of an email, once it is here. What the service says about an email leaves out those that the email calls a part of its text:
    /// the open email listed such a PDF, while the list had no paperclip for it and a search for attachments passed it over.
    /// </summary>
    public void Enclose(Db db, Delta delta, long id, long edition, MessageContent content)
    {
        if (content.Problem != null || db.Number("SELECT count(*) FROM message WHERE id=$1 AND edition=$2 AND draft=0", id, edition) == 0 || Find(db, id) is not { } row) return;
        string[] names = [.. content.Attachments.Where(a => a.Listed).Select(a => a.Name.ReplaceLineEndings(" "))]; var now = headers.Get(db, id, row.Version); bool more = names.Length > now.AttachmentNames.Count;
        db.Run("INSERT OR REPLACE INTO enclosed(id, names) VALUES($1, $2)", id, more ? string.Join('\n', names) : "");
        if (more && !row.Gone) Put(db, delta, row, now);
    }
    /// <summary>With the names of all its files, where the service gave fewer than there are.</summary>
    static MessageHeader Whole(Db db, long id, MessageHeader old, MessageHeader h) =>
        SameBody(old, h) && db.Text("SELECT names FROM enclosed WHERE id=$1", id) is { Length: > 0 } names && names.Split('\n') is var all && all.Length > h.AttachmentNames.Count ? h with { AttachmentNames = all } : h;
    /// <summary>Only a draft or a changed size or preview can mean a different body. Flags and folders can't.</summary>
    static bool SameBody(MessageHeader old, MessageHeader h) => old.Size == h.Size && old.Preview == h.Preview && !(h.Draft && old.Stamp != h.Stamp);

    /// <summary>Brings an existing row to this state. Null hides it until the provider confirms that it's gone.</summary>
    void Put(Db db, Delta delta, Row row, MessageHeader? header)
    {
        var old = headers.Get(db, row.Id, row.Version);
        if (header == null)
        {
            if (row.Gone) return;
            db.Run("UPDATE message SET gone=1 WHERE id=$1", row.Id);
            delta.Remove(old.Key);
            delta.Subjects.Add(row.Subject);
            return;
        }
        if (row.Gone)
        {
            db.Run("UPDATE message SET gone=0 WHERE id=$1", row.Id);
            delta.Add(old.Key);
            delta.Subjects.Add(row.Subject);
        }
        header = Whole(db, row.Id, old, header);
        // Providers repeat themselves. Identical news is no news.
        if (Headers.Write(header) == Headers.Write(old)) return;
        Write(db, delta, (row, old), owners[header.Key.Account], header, 0);
    }

    void Write(Db db, Delta delta, (Row Row, MessageHeader Header)? existing, (long Id, Account Account) owner, MessageHeader h, long pass)
    {
        var old = existing?.Header;
        long subject = existing?.Row.Subject ?? 0, thread = existing?.Row.Thread ?? 0;
        var filed = SubjectText.Filed(h);
        // A change that has nothing to do with filing, such as a flag, leaves the item in the folder it is in.
        bool notice = filed.Filing is Filing.Notice or Filing.Report;
        if (old == null || thread == 0 && filed.Filing != Filing.None || old.Subject != h.Subject || old.Kind != h.Kind || old.Draft != h.Draft || old.Outgoing != h.Outgoing || old.ConversationId != h.ConversationId || old.InReplyTo != h.InReplyTo
            || Chains.Identity(old) != Chains.Identity(h) || !old.References.SequenceEqual(h.References)
            || !Chains.Correspondents(old, owner.Account).SequenceEqual(Chains.Correspondents(h, owner.Account)))
        {
            delta.Subjects.Add(subject);
            (subject, thread, notice) = Place(db, h, owner.Account, stood: h.Draft && old is { Draft: true } ? subject : 0);
        }
        delta.Subjects.Add(subject);

        long folder = FolderId(db, owner.Id, h.FolderId);
        if (folder == 0) folder = db.Number("INSERT INTO folder(account, name, title, kind, zone, position) VALUES($1, $2, '', 0, 0, -1) RETURNING id", owner.Id, h.FolderId);
        long sent = h.Sent.UtcTicks, received = h.Received.UtcTicks, date = h.Date.UtcTicks;
        if (sent == 0) sent = received;
        if (received == 0) received = sent;
        if (date == 0) date = received;
        bool sameBody = old != null && SameBody(old, h);

        long id = db.Number("""
            INSERT INTO message(id, account, item, version, folder, zone, subject, mid, date, sent, received, outgoing, unread, draft, flag, importance, files, categories, pass, notice, thread)
            VALUES($1, $2, $3, $4, $5, (SELECT zone FROM folder WHERE id=$5), $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20)
            ON CONFLICT(id) DO UPDATE SET item=excluded.item, version=excluded.version, folder=excluded.folder, zone=excluded.zone, subject=excluded.subject,
              mid=excluded.mid, date=excluded.date, sent=excluded.sent, received=excluded.received, outgoing=excluded.outgoing, unread=excluded.unread,
              draft=excluded.draft, flag=excluded.flag, importance=excluded.importance, files=excluded.files, categories=excluded.categories, notice=excluded.notice, thread=excluded.thread
            RETURNING id
            """, existing?.Row.Id, owner.Id, h.Key.Id, ++version, folder, subject, Chains.Identity(h), date, sent, received, h.Outgoing, h.Unread, h.Draft,
            (int)h.Flag.State, (int)h.Importance, h.AttachmentNames.Count > 0, string.Join('\n', h.Categories.Select(Folding.Fold)), pass, notice, thread);
        db.Run("INSERT OR REPLACE INTO header(id, json) VALUES($1, $2)", id, Headers.Write(h));

        if (old != null && !sameBody)
        {
            db.Run("UPDATE message SET indexed=0, tries=0, retry=0, edition=edition+1 WHERE id=$1", id);
            Kept.Drop(db, id); db.Run("DELETE FROM enclosed WHERE id=$1", id);
            delta.Stale.Add(old.Key);
        }
        string[] text = SearchText(h);
        if (old == null || !SearchText(old).SequenceEqual(text))
        {
            if (old != null) { db.Run("DELETE FROM head WHERE rowid=$1", id); db.Run("DELETE FROM part WHERE rowid=$1", id); }
            db.Run("INSERT INTO head(rowid, subject, sender, recipients, copied, files) VALUES($1, $2, $3, $4, $5, $6)", [id, .. text]);
            db.Run("INSERT INTO part(rowid, subject, sender, recipients, copied, files) VALUES($1, $2, $3, $4, $5, $6)", [id, .. text]);
        }

        if (old == null) delta.Add(h.Key);
        else if (old.Key == h.Key) delta.Update(h.Key);
        else { delta.Remove(old.Key); delta.Add(h.Key); delta.Stale.Add(old.Key); }
    }

    static string[] SearchText(MessageHeader h) =>
        [Folding.Fold(h.Subject), People([h.From, .. h.Sender is { } sender ? [sender] : Array.Empty<MailAddress>()]), People(h.To), People(h.Cc), string.Join('\n', h.AttachmentNames.Select(Folding.Fold))];
    static string People(IEnumerable<MailAddress> people) => string.Join('\n', people.Select(p => Folding.Fold(p.Name + " " + p.Address)));

    void Delete(Db db, Delta delta, Row row)
    {
        var key = Key(db, row.Id);
        foreach (string table in (string[])["message", "header", "body", "pending", "enclosed"]) db.Run($"DELETE FROM {table} WHERE id=$1", row.Id);
        foreach (string table in (string[])["head", "part", "words", "own"]) db.Run($"DELETE FROM {table} WHERE rowid=$1", row.Id);
        Kept.Drop(db, row.Id);
        pending.Remove(row.Id);
        delta.Subjects.Add(row.Subject);
        delta.Stale.Add(key);
        if (!row.Gone) delta.Remove(key);
    }

    // Subject folders

    void Refresh(Db db, long subject, string read)
    {
        // The earliest email names the folder, so a reply that arrives later doesn't rename it. A notice about an email never does.
        var first = db.All("SELECT id, version, subject, gone, thread FROM message WHERE subject=$1 AND gone=0 AND notice=0 ORDER BY zone, draft, date, id LIMIT 1", readRow, subject);
        string name = first is [var row] ? SubjectText.Named(headers.Get(db, row.Id, row.Version)) : "";
        var recent = db.All("""
            SELECT m.id, m.version, a.name FROM message m JOIN account a ON a.id = m.account
            WHERE m.subject=$1 AND m.gone=0 AND m.draft=0 AND m.zone=0 AND m.notice=0 ORDER BY m.date DESC LIMIT 20
            """, r => (Id: r.GetInt64(0), Version: r.GetInt64(1), Account: r.GetString(2)), subject);
        var (names, addresses) = Chains.Context(recent.Select(m => (headers.Get(db, m.Id, m.Version), owners[m.Account].Account)));
        // Notices are part of a folder and are counted in it, but they don't make one. Without an email beside them the folder is empty:
        // not listed, not counted, and no answer to which subject a notice belongs to.
        bool listed = db.Number("SELECT count(*) FROM message WHERE subject=$1 AND gone=0 AND notice=0 AND zone=0 AND draft=0", subject) > 0;
        db.Run($"""
            UPDATE subject SET name=$2, key=$3, context=$4, addresses=$5,
              items=(SELECT count(*) FROM message WHERE subject=$1 AND gone=0 AND $6),
              drafts=(SELECT count(*) FROM message WHERE subject=$1 AND gone=0 AND zone<>2 AND (draft=1 OR zone=1) AND $6),
              (count, unread, latest)=(SELECT count(DISTINCT m.mid), count(DISTINCT CASE WHEN m.unread=1 AND NOT {read} THEN m.mid END), coalesce(max(m.date), 0)
                FROM message m WHERE m.subject=$1 AND m.gone=0 AND m.zone=0 AND m.draft=0 AND $7)
            WHERE id=$1
            """, subject, name, SubjectText.Key(name), names, addresses, first.Count > 0, listed);
    }

    // Bodies

    /// <summary>About a thousand printed pages. What is longer is no text that anybody wrote, and would only make the index slow. Before 1.3 it was 500,000, and what lay behind that was never found.</summary>
    const int LongestText = 2_000_000, LongestBefore = 500_000;
    /// <param name="away">Accounts that can't be reached now. Their mail must not stand in front of the others'.</param>
    public static List<Waiting> NextBodies(Db db, long now, int limit, IReadOnlyCollection<string> away) => db.All($"""
        SELECT m.id, m.edition, a.name, m.item FROM message m JOIN account a ON a.id = m.account
        WHERE m.indexed=0 AND m.gone=0 AND m.retry <= $1{(away.Count == 0 ? "" : $" AND a.id NOT IN ({string.Join(',', db.All("SELECT id, name FROM account", r => (Id: r.GetInt64(0), Name: r.GetString(1))).Where(a => away.Contains(a.Name)).Select(a => a.Id).DefaultIfEmpty(-1))})")} ORDER BY m.date DESC LIMIT $2
        """, r => new Waiting(r.GetInt64(0), r.GetInt64(1), new(r.GetString(2), r.GetString(3))), now, limit);

    /// <summary>Null text means the body couldn't be read. It's tried again later, and searches of text say so until then.</summary>
    public static void SaveBody(Db db, Waiting item, Body? body, DateTimeOffset now, long floor = long.MinValue)
    {
        if (db.Number("SELECT count(*) FROM message WHERE id=$1 AND edition=$2 AND indexed=0", item.Id, item.Edition) == 0) return;
        if (body == null)
        {
            long tries = db.Number("SELECT tries FROM message WHERE id=$1", item.Id);
            var wait = TimeSpan.FromMinutes(Math.Min(1440, Math.Pow(4, tries)));
            db.Run("UPDATE message SET tries=tries+1, retry=$1 WHERE id=$2", (now + wait).UtcTicks, item.Id);
            return;
        }
        string text = Whole(body.Text);
        db.Run("DELETE FROM words WHERE rowid=$1", item.Id);
        db.Run("INSERT INTO words(rowid, body) VALUES($1, $2)", item.Id, Folding.Fold(text));
        db.Run("INSERT OR REPLACE INTO body(id, text) VALUES($1, $2)", item.Id, text);
        db.Run("UPDATE message SET indexed=1 WHERE id=$1", item.Id);
        SaveOwn(db, item.Id, text, body.Own);
        if (floor == long.MinValue || db.Number("SELECT date FROM message WHERE id=$1", item.Id) > floor) Kept.Save(db, item.Id, item.Edition, body.Content, body.Pictures);
    }

    static string Whole(string text) => text.Length > LongestText ? text[..LongestText] : text;

    /// <summary>Only an email that quotes others has its own words kept apart. All the text of any other is its own.</summary>
    static void SaveOwn(Db db, long id, string text, string own)
    {
        string folded = Folding.Fold(Whole(own)); bool quotes = folded.Length < Folding.Fold(text).Length;
        db.Run("DELETE FROM own WHERE rowid=$1", id);
        if (quotes) db.Run("INSERT INTO own(rowid, body) VALUES($1, $2)", id, folded);
        db.Run("UPDATE message SET quoted=$2 WHERE id=$1", id, quotes ? 1 : 0);
    }

    /// <summary>Emails whose text was read before Correspo kept their own words apart, the newest first.</summary>
    public static List<(long Id, long Edition, string Text)> Undivided(Db db, int limit) => db.All(
        "SELECT m.id, m.edition, b.text FROM message m JOIN body b ON b.id = m.id WHERE m.quoted < 0 AND m.indexed = 1 ORDER BY m.date DESC LIMIT $1", r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2)), limit);
    /// <returns>Whether one of them has to be read once more, because its end had been cut off.</returns>
    public static bool Divide(Db db, IEnumerable<(long Id, long Edition, string Text, string Own)> read)
    {
        bool cut = false;
        // A text that has changed since is read again anyway, and divided then.
        foreach (var (id, edition, text, own) in read) if (db.Number("SELECT count(*) FROM message WHERE id=$1 AND edition=$2 AND indexed=1", id, edition) == 1)
            {
                SaveOwn(db, id, text, own);
                if (text.Length == LongestBefore) { db.Run("UPDATE message SET indexed=0, tries=0, retry=0 WHERE id=$1", id); cut = true; }
            }
        return cut;
    }

    public static Tally Count(Db db) => new((int)db.Number("SELECT count(*) FROM message"),
        (int)db.Number("SELECT count(*) FROM message WHERE indexed=0"), (int)db.Number("SELECT count(*) FROM message WHERE indexed=0 AND tries > 0"));
}
