using System.Globalization;

namespace Correspo;

/// <summary>Drafts kept on this computer, with the plain text of each.</summary>
internal sealed record DraftSet(IReadOnlyList<(Draft Draft, string Text)> Items, bool Failed)
{
    /// <summary>What the mailbox calls its copies of drafts from here. Where the drafts of this PC are shown, those would only show them twice.</summary>
    public IReadOnlySet<MessageKey> Online { get; init; } = new HashSet<MessageKey>();
    public static readonly DraftSet Empty = new([], false);

    public static MessageHeader Header(Draft d, string text, string folder) => new()
    {
        Key = MessageKey.ForDraft(d.Account, d.Id), FolderId = folder, Subject = d.Subject, From = d.From, To = d.To, Cc = d.Cc, Bcc = d.Bcc,
        InReplyTo = d.InReplyTo, References = d.References, Sent = d.Updated, Received = d.Updated, Draft = true, Importance = d.Importance,
        Sensitivity = d.Sensitivity, ReadReceiptRequested = d.ReadReceipt, Stamp = d.Revision.ToString(CultureInfo.InvariantCulture),
        AttachmentNames = d.Attachments.Where(a => !a.Inline).Select(a => a.Name).ToArray(), Size = d.Attachments.Sum(a => a.Size),
        Preview = PreviewText.Own(string.Join(' ', text[..Math.Min(text.Length, 800)].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), true),
    };
}

/// <summary>Every question asked of the index. Runs on a read-only connection, inside one snapshot.</summary>
/// <param name="own">What an email says itself, above what it quotes.</param>
internal sealed class IndexReader(Headers headers, SearchContext context, Func<string, string> own)
{
    const int SnippetRows = 200;

    readonly record struct Hit(long Id, long Version, long Subject, string Mid, long Standing, long Date, bool Notice, bool Quoted, int Away);
    /// <summary>Both empty for mail that belongs to no subject folder.</summary>
    readonly record struct Name(string Uid, string Text);

    // Subject folders

    const string FolderColumns = "s.id, s.uid, s.name, s.key, s.context, s.addresses, s.count, s.unread, s.latest, s.drafts";
    sealed record FolderRow(long Id, string Uid, string Name, string Key, string Context, string Addresses, int Count, int Unread, long Latest, bool Drafts);
    static readonly Func<Microsoft.Data.Sqlite.SqliteDataReader, FolderRow> folderRow = r =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9) > 0);

    /// <summary>The same numbers as the subject table keeps for all accounts, counted for one of them.</summary>
    static List<FolderRow> Within(Db db, Accounts only) => db.Once($"""
        SELECT s.id, s.uid, s.name, s.key, s.context, s.addresses, t.count, t.unread, t.latest, s.drafts FROM subject s JOIN (
          SELECT m.subject AS id, count(DISTINCT m.mid) AS count, count(DISTINCT CASE WHEN m.unread=1 AND NOT {only.Stood("o.unread=0")} THEN m.mid END) AS unread, max(m.date) AS latest
          FROM message m WHERE m.gone=0 AND m.zone=0 AND m.draft=0 AND m.subject<>0 AND {only.Holds} GROUP BY m.subject) t ON t.id = s.id
        WHERE s.count > 0 ORDER BY t.latest DESC, s.id DESC
        """, folderRow, []);

    public IReadOnlyList<SubjectFolder> Subjects(Db db, SubjectOrder order, DraftSet drafts, string? account = null)
    {
        var rows = account != null ? Within(db, Accounts.Of(db, account)) : db.All($"SELECT {FolderColumns} FROM subject s WHERE s.count > 0 ORDER BY s.latest DESC, s.id DESC", folderRow);
        var answered = drafts.Items.Select(d => SubjectOf(db, d.Draft)).ToHashSet();
        var shared = rows.GroupBy(r => r.Key).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToArray());
        var folders = rows.Select(row => Folder(row, shared.GetValueOrDefault(row.Key), answered.Contains(row.Id))).ToList();
        if (order == SubjectOrder.Alphabetical)
        {
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth | CompareOptions.NumericOrdering;
            folders = [.. folders.OrderBy(f => f.Name, Comparer<string>.Create((a, b) => compare.Compare(a, b, options)))];
        }
        // Of two subjects with as many messages the one with newer mail comes first, as in the plain order.
        else if (order == SubjectOrder.MostMessages) folders = [.. folders.OrderByDescending(f => f.Count)];
        return folders;
    }

    static SubjectFolder Folder(FolderRow row, FolderRow[]? namesakes, bool answered)
    {
        bool twins = namesakes?.Any(o => o.Id != row.Id && o.Context == row.Context) == true;
        return new(row.Uid, row.Name, row.Count, row.Unread, new(row.Latest, TimeSpan.Zero), twins ? row.Addresses : row.Context, namesakes?.Length > 1, HasDraft: row.Drafts || answered, Shared: namesakes?.Length > 1 ? row.Key : "");
    }

    public SubjectFolder? Subject(Db db, string uid, DraftSet drafts)
    {
        long id = Resolve(db, uid);
        if (db.All($"SELECT {FolderColumns} FROM subject s WHERE s.id=$1 AND s.items > 0", folderRow, id) is not [var row]) return null;
        var namesakes = db.All($"SELECT {FolderColumns} FROM subject s WHERE s.key=$1 AND s.count > 0", folderRow, row.Key);
        return Folder(row, [.. namesakes], drafts.Items.Any(d => SubjectOf(db, d.Draft) == id));
    }

    /// <summary>Row id behind a public id, following merges. 0 when it was never known here.</summary>
    static long Resolve(Db db, string uid) => db.Number("SELECT coalesce(target, id) FROM subject WHERE uid=$1", uid);

    /// <summary>Null for mail that belongs to no subject folder: a meeting message, mail without a subject, or a notice whose email isn't here.</summary>
    public string? SubjectOf(Db db, MessageKey key, DraftSet drafts)
    {
        var (subject, notice) = key.IsLocalDraft
            ? (drafts.Items.Where(d => d.Draft.Id == key.DraftId).Select(d => SubjectOf(db, d.Draft)).FirstOrDefault(), false)
            : db.All("SELECT m.subject, m.notice FROM message m JOIN account a ON a.id = m.account WHERE a.name=$1 AND m.item=$2 AND m.gone=0",
                r => (r.GetInt64(0), r.GetInt64(1) == 1), key.Account, key.Id).FirstOrDefault();
        return subject != 0 && Named(db, subject, notice) is { Uid.Length: > 0 } name ? name.Uid : null;
    }

    /// <summary>
    /// The folder an item names as its subject. A notice names the one it is counted and listed in, so it names none while the email
    /// it speaks about is in Deleted Items: that folder is not among the subjects then.
    /// </summary>
    static Name Named(Db db, long subject, bool notice) =>
        db.All($"SELECT uid, name FROM subject WHERE id=$1 AND {(notice ? "count" : "items")} > 0", r => new Name(r.GetString(0), r.GetString(1)), subject) is [var found] ? found : new("", "");

    /// <summary>The folder a local draft answers into: that of its exact source, or of the message it names if the source has moved.</summary>
    static long SubjectOf(Db db, Draft draft)
    {
        long id = draft.Source is { } source
            ? db.Number("SELECT m.subject FROM message m JOIN account a ON a.id = m.account WHERE a.name=$1 AND m.item=$2", source.Account, source.Id) : 0;
        return id != 0 || Chains.CleanId(draft.InReplyTo) is not { Length: > 0 } mid ? id : db.Number("SELECT subject FROM message WHERE mid=$1 ORDER BY id LIMIT 1", mid);
    }

    public MessageHeader? Header(Db db, MessageKey key) =>
        db.All("SELECT m.id, m.version FROM message m JOIN account a ON a.id = m.account WHERE a.name=$1 AND m.item=$2 AND m.gone=0",
            r => (r.GetInt64(0), r.GetInt64(1)), key.Account, key.Id) is [var (id, version)] ? headers.Get(db, id, version) : null;

    // Lists

    /// <summary>One scope as a condition, and the pieces that a draft on this computer is tested against.</summary>
    sealed class Plan
    {
        public string Where = "1";
        public readonly List<object?> Values = [];
        public bool Exact, Drafts, Shortened;
        public string? Unknown, Misread;
        /// <summary>The accounts it is limited to, or null.</summary>
        public IReadOnlySet<string>? Only;
        /// <summary>Where a search looks, before its own words narrow it.</summary>
        public string Area = "1";
        public object?[] AreaValues = [];
        public long Subject;
        public string Title = "", Missing = "";
        public Node? Search;
        public SearchSql? Sql;
        /// <summary>What is found in Deleted Items and Junk is only counted.</summary>
        public bool Away;
    }

    public MessageList List(Db db, ListScope scope, BoxFilter filter, DraftSet drafts, CancellationToken cancel)
    {
        // In one account only its own copies speak: read or filed in another account is not read or filed here.
        var accounts = Accounts.Of(db, scope.Kind == ScopeKind.Folder ? null : scope.Account);
        var plan = Compile(db, scope, accounts);
        string box = filter switch { BoxFilter.Inbox => " AND m.outgoing=0 AND m.draft=0", BoxFilter.Sent => " AND m.outgoing=1 AND m.draft=0", _ => "" };
        // Mail that says it itself comes first, and then mail that only quotes it. An email nobody has looked at yet counts as the first.
        bool wordy = SearchQuery.ReadsText(plan.Search), divided = wordy && plan.Sql != null;
        string quoted = divided ? $"m.quoted=1 AND NOT {plan.Sql!.Own(plan.Search!)}" : "0";
        string absent = plan.Away ? $"CASE WHEN m.zone<>2 THEN 0 WHEN m.folder IN (SELECT id FROM folder WHERE kind={(int)FolderKind.Outbox}) THEN 2 ELSE 1 END" : "0";
        var hits = db.Once($"SELECT m.id, m.version, m.subject, m.mid, m.outgoing, m.date, m.account, m.notice, {quoted}, {absent} FROM message m WHERE m.gone=0 AND {plan.Where}{box} ORDER BY {(divided ? "9, " : "")}m.date DESC, m.id DESC",
            r => new Hit(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), accounts.Standing(r.GetInt64(6), r.GetInt64(4)), r.GetInt64(5), r.GetInt64(7) == 1, r.GetInt64(8) == 1, r.GetInt32(9)), plan.Values);
        int away = 0;
        if (plan.Away)
        {
            var there = hits.Where(h => h.Away == 1).Select(h => h.Mid).ToHashSet(); hits.RemoveAll(h => h.Away != 0);
            // One with another copy among the results isn't missing.
            if (there.Count > 0) { there.ExceptWith(hits.Select(h => h.Mid)); away = there.Count; }
        }

        var names = new Dictionary<(long, bool), Name>();
        Name NameOf(long id, bool notice = false)
        {
            if (names.TryGetValue((id, notice), out var name)) return name;
            return names[(id, notice)] = Named(db, id, notice);
        }

        var shown = SearchQuery.Shown(plan.Search).ToArray();
        var rows = new List<(long Date, MessageRow Row)>(hits.Count);
        foreach (var (hit, copies) in plan.Exact ? hits.Select(h => (h, (List<Hit>?)null)) : Collapse(hits))
        {
            // A snippet may have to read a long body, so a search checks at every row.
            if (shown.Length > 0 || (rows.Count & 255) == 0) cancel.ThrowIfCancellationRequested();
            var header = headers.Get(db, hit.Id, hit.Version);
            if (plan.Drafts && drafts.Online.Count > 0 && drafts.Online.Contains(header.Key)) continue;
            var name = NameOf(hit.Subject, hit.Notice);
            string? snippet = shown.Length > 0 && rows.Count < SnippetRows ? Snippet(header, db.Text("SELECT text FROM body WHERE id=$1", hit.Id), shown) : null;
            rows.Add((hit.Date, new(header, name.Uid, name.Text, snippet, copies?.Select(c => headers.Get(db, c.Id, c.Version).Key).ToArray()) { Quoted = hit.Quoted }));
        }

        if (plan.Drafts && filter == BoxFilter.All && drafts.Items.Count > 0)
        {
            foreach (var (draft, text) in drafts.Items)
            {
                if (plan.Only is { } only && !only.Contains(draft.Account)) continue;
                long subject = SubjectOf(db, draft);
                if (plan.Subject != 0 && plan.Subject != subject) continue;
                var header = DraftSet.Header(draft, text, db.Text("SELECT f.name FROM folder f JOIN account a ON a.id = f.account WHERE a.name=$1 AND f.kind=$2", draft.Account, (int)FolderKind.Drafts) ?? "");
                string account = plan.Search != null ? AccountText(db, draft.Account) : "";
                if (plan.Search != null && !new DraftText(header, account, text).Matches(plan.Search)) continue;
                var name = NameOf(subject);
                rows.Add((header.Sent.UtcTicks, new(header, name.Uid, name.Text, shown.Length > 0 ? Snippet(header, text, shown) : null) { Quoted = wordy && !new DraftText(header, account, own(text)).Matches(plan.Search!) }));
            }
            rows = [.. rows.OrderBy(r => r.Row.Quoted).ThenByDescending(r => r.Date)];
        }

        // Text that is still to be read, and text that could not be read, matter only to a search that looks at text.
        bool complete = Synced(db, plan.Only), indexed = !wordy || db.Number("SELECT EXISTS(SELECT 1 FROM message WHERE indexed=0 AND tries=0 AND gone=0)") == 0;
        long unreadable = !wordy ? 0 : db.Once($"SELECT count(*) FROM message m WHERE m.indexed=0 AND m.tries>0 AND m.gone=0 AND {plan.Area}{box}", r => r.GetInt64(0), plan.AreaValues)[0];
        string? notice = plan.Missing.Length > 0 ? plan.Missing
            : plan.Shortened ? "This search is very long, so only its first part was used."
            : plan.Unknown != null ? $"{plan.Unknown}: isn't supported, so it was searched as a word."
            : plan.Misread != null ? plan.Misread
            : plan.Drafts && drafts.Failed ? "Drafts on this computer couldn't be read."
            : !complete ? "Your mail is still arriving, so older messages may be missing."
            : !indexed ? "Still indexing, so some may be missing."
            : unreadable > 0 ? $"The text of {(unreadable == 1 ? "1 message" : $"{unreadable:N0} messages")} could not be read." : null;
        return new(scope, filter, rows.ConvertAll(r => r.Row), complete && indexed && !plan.Shortened && !(plan.Drafts && drafts.Failed), notice, plan.Title) { Away = scope.Within == null ? away : 0 };
    }

    static bool Synced(Db db, IReadOnlySet<string>? only) => only != null
        ? only.Count > 0 && only.All(name => db.Number("SELECT complete FROM account WHERE name=$1", name) == 1)
        : db.Number("SELECT count(*) > 0 AND min(complete) = 1 FROM account") == 1;

    static string AccountText(Db db, string name) =>
        db.Text("SELECT json FROM account WHERE name=$1", name) is { } json ? Folding.Fold(Describe(Headers.Parse<Account>(json))) : Folding.Fold(name);
    static string Describe(Account a) => $"{a.Id}\n{a.Name}\n{a.Address}";

    Plan Compile(Db db, ListScope scope, Accounts accounts)
    {
        const string ordinary = "m.zone=0 AND m.draft=0";
        string archive = $"SELECT id FROM folder WHERE kind={(int)FolderKind.Archive}";
        var plan = new Plan { Only = scope.Account == null ? null : scope.Kind == ScopeKind.Folder ? new HashSet<string> { scope.Account } : accounts.Names };
        switch (scope.Kind)
        {
            // Archiving means "done with this". Unread mail stays in Unread even there, so nothing unread is ever hidden.
            case ScopeKind.Latest: (plan.Where, plan.Title) = ($"{ordinary} AND m.folder NOT IN ({archive}) AND NOT {accounts.Stood($"o.folder IN ({archive})")}", "Latest mail"); break;
            case ScopeKind.Unread: (plan.Where, plan.Title) = ($"{ordinary} AND m.unread=1 AND NOT {accounts.Stood("o.unread=0")}", "Unread"); break;
            case ScopeKind.Sent: (plan.Where, plan.Title) = (ordinary + " AND m.outgoing=1", "Sent"); break;
            case ScopeKind.Flagged: (plan.Where, plan.Title) = ($"{ordinary} AND m.flag={(int)FlagState.Flagged}", "Flagged"); break;
            case ScopeKind.Drafts: (plan.Where, plan.Title, plan.Drafts) = ("(m.draft=1 OR m.zone=1) AND m.zone<>2", "Drafts", true); break;
            case ScopeKind.Folder:
                var folder = db.All("SELECT f.id, f.title FROM folder f JOIN account a ON a.id = f.account WHERE f.name=$1 AND a.name=coalesce($2, a.name) ORDER BY f.id",
                    r => (Id: r.GetInt64(0), Title: r.GetString(1)), scope.Id, scope.Account).FirstOrDefault();
                plan.Exact = true;
                plan.Where = "m.folder=" + folder.Id;
                plan.Title = folder.Title ?? "";
                if (folder.Id == 0) plan.Missing = "This folder no longer exists.";
                break;
            case ScopeKind.Subject:
                plan.Subject = Resolve(db, scope.Id ?? "");
                // 0 is not a folder. It is what all mail outside the subject folders carries.
                plan.Where = plan.Subject == 0 ? "0" : $"m.subject={plan.Subject} AND m.zone<>2";
                plan.Drafts = plan.Subject != 0;
                plan.Title = db.Text("SELECT name FROM subject WHERE id=$1 AND items > 0", plan.Subject) ?? "";
                if (db.Number("SELECT count(*) FROM subject WHERE id=$1 AND items > 0", plan.Subject) == 0) plan.Missing = "This subject no longer exists.";
                break;
            case ScopeKind.Search:
                var query = new SearchQuery(scope.Query ?? "", context);
                if (scope.Within != null) plan = Compile(db, scope.Within, accounts);
                // Like Outlook, a search of everything leaves Deleted Items and Junk alone unless the query names a folder. It says how much it left there.
                else (plan.Where, plan.Title, plan.Drafts, plan.Away) = (query.Root == null ? "m.zone<>2" : "1", "All mail", true, query.Root != null && !SearchQuery.NamesFolder(query.Root));
                plan.Title = "Results in " + plan.Title;
                plan.Shortened |= query.Shortened;
                plan.Unknown ??= query.Unknown;
                plan.Misread ??= query.Misread;
                (plan.Area, plan.AreaValues) = (plan.Where + (plan.Away ? " AND m.zone<>2" : ""), plan.Values.ToArray());
                if (query.Root is { } root)
                {
                    var folders = db.All("SELECT id, title, account FROM folder", r => (r.GetInt64(0), Folding.Fold(r.GetString(1)), r.GetInt64(2)));
                    var names = db.All("SELECT id, json FROM account", r => (r.GetInt64(0), Folding.Fold(Describe(Headers.Parse<Account>(r.GetString(1))))));
                    // In a folder every copy is a row of its own and speaks for itself.
                    plan.Sql = new(plan.Values, folders, names, (table, expression) => SearchSql.Occurs(db, table, expression), plan.Exact ? null : accounts);
                    plan.Where += " AND " + plan.Sql.Condition(root);
                    plan.Search = plan.Search == null ? root : new Node.All([plan.Search, root]);
                }
                if (accounts.Names != null) plan.Only = accounts.Names;
                break;
        }
        if (scope.Account != null && scope.Kind != ScopeKind.Folder) plan.Where += " AND " + accounts.Holds;
        return plan;
    }

    /// <summary>
    /// One row per internet message. The user's own copy stands for one in a shared mailbox, which belongs to colleagues too.
    /// Within that, a received copy stands for the sent one, because that is the copy with a read state to act on. The choice never depends on state that a command can change, or rows would jump when they're marked as read.
    /// </summary>
    static IEnumerable<(Hit, List<Hit>?)> Collapse(List<Hit> hits)
    {
        var groups = new Dictionary<string, (int Best, List<int>? Others)>(hits.Count, StringComparer.Ordinal);
        for (int i = 0; i < hits.Count; i++)
        {
            ref var group = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(groups, hits[i].Mid, out bool known);
            if (!known) { group = (i, null); continue; }
            group.Others ??= [];
            if (hits[i].Standing < hits[group.Best].Standing) { group.Others.Add(group.Best); group.Best = i; }
            else group.Others.Add(i);
        }
        for (int i = 0; i < hits.Count; i++)
        {
            var (best, rest) = groups[hits[i].Mid];
            if (best == i) yield return (hits[i], rest?.Order().Select(n => hits[n]).ToList());
        }
    }

    static string? Snippet(MessageHeader header, string? body, Node.Text[] terms)
    {
        var inBody = terms.Where(t => t.Field is Field.Any or Field.Body).ToArray();
        if (body != null && inBody.Length > 0 && Snippets.Around(body, inBody) is { } line) return line;
        var inFiles = terms.Where(t => t.Field is Field.Any or Field.Attachment).ToArray();
        return header.AttachmentNames.FirstOrDefault(name => Folding.Fold(name) is var folded
            && inFiles.Any(t => Folding.Find(folded, t.Words, !t.Exact) != null || (SearchSql.Fragment(t) is { } part && folded.Contains(part, StringComparison.Ordinal))));
    }
}
