using System.Collections.Frozen;

namespace Correspo;

/// <summary>What one transaction has left to sort: the titles something was filed under, the notices that wait for an email that came, and the folders that changed or were left.</summary>
internal sealed class Unsorted
{
    public readonly HashSet<long> Titles = [], Waiting = [], Folders = [], Left = [];
    public void Clear() { Titles.Clear(); Waiting.Clear(); Folders.Clear(); Left.Clear(); }
}

/// <summary>
/// Decides which subject folder a message belongs to. Mail of one title that is linked for certain, because one answers, passes on or names the other or both are in one conversation,
/// is a thread. A thread only ever grows, so it is the same in whatever order its mail arrives. Every message leaves its evidence with its thread: the ids it carries, its conversation
/// and its correspondents. Evidence outlives the message, so a folder keeps its id when mail is moved, removed or delivered again.
/// A folder is one or more threads of a title. Which ones is decided by the people, and decided again whenever something arrives under that title, always in the order in which the threads were begun
/// and never in the order in which they came: a sync brings the newest mail first, and until 1.3.0 an answer among colleagues that came before what it answers stayed in a folder of its own for good.
/// Two clients who write under one title stay apart, whoever in the own company sees both. Threads with somebody outside join only by the people outside. Threads among colleagues join by the
/// colleague, and go with the client that colleague is known from, unless there were several by then.
/// Drafts and notices follow the mail and never draw any: they have a thread each, and are placed last.
/// </summary>
internal static class Chains
{
    // Evidence kinds. External and Inside are the correspondents of messages with and without people outside the account's own domain.
    const string Id = "m", Conversation = "c", Outside = "x", External = "e", Inside = "i", Alone = "s";
    // What a draft or a notice leaves. Stands: its own id. Names: the email a notice speaks about, kept under no topic, because a notice may be worded in any language.
    const string Stands = "d", Names = "w";
    /// <summary>A title that the index of an earlier version left to sort. The schema step leaves it, under no topic.</summary>
    public const string ToSort = "u";

    static readonly FrozenSet<string> publicDomains = FrozenSet.Create(StringComparer.Ordinal,
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "hotmail.co.uk", "hotmail.fr", "live.com", "live.co.uk", "msn.com",
        "yahoo.com", "yahoo.co.uk", "yahoo.fr", "ymail.com", "rocketmail.com", "aol.com", "icloud.com", "me.com", "mac.com",
        "proton.me", "protonmail.com", "pm.me", "gmx.com", "gmx.de", "gmx.net", "web.de", "t-online.de", "mail.com", "zoho.com",
        "fastmail.com", "tutanota.com", "hey.com", "mail.ru", "yandex.ru", "yandex.com", "qq.com", "163.com", "126.com", "sina.com",
        "naver.com", "daum.net", "orange.fr", "free.fr", "wanadoo.fr", "laposte.net", "libero.it", "btinternet.com", "sky.com", "comcast.net",
        "maktoob.com", "emirates.net.ae", "eim.ae");

    public static string CleanId(string? id) => id?.Trim().TrimStart('<').TrimEnd('>').Trim() ?? "";

    /// <summary>Message-ID when there is one. Two copies of one internet message share it.</summary>
    public static string Identity(MessageHeader h) => CleanId(h.InternetMessageId) is { Length: > 0 } id ? id : "#" + h.Key;

    /// <summary>Everyone on the message except the account itself. Bcc is left out on purpose, so it can't surface in a folder's context.</summary>
    public static IEnumerable<MailAddress> Correspondents(MessageHeader h, Account owner) =>
        new[] { h.From, h.Sender }.OfType<MailAddress>().Concat(h.To).Concat(h.Cc)
            .Where(p => !string.IsNullOrWhiteSpace(p.Address) && !owner.IsSelf(p.Address.Trim()));

    public static bool IsOutside(MailAddress person, Account owner) =>
        Domain(person.Address) is { Length: > 0 } domain && (publicDomains.Contains(domain) || !OwnDomains(owner).Contains(domain));

    static IEnumerable<string> OwnDomains(Account owner) => owner.Identities.Select(i => i.Address).Prepend(owner.Address).Select(a => Domain(a.Address));
    static string Domain(string address) => address.LastIndexOf('@') is >= 0 and var at ? address[(at + 1)..].Trim().ToLowerInvariant() : "";

    static long Topic(Db db, string text) =>
        db.Number("SELECT id FROM topic WHERE text=$1", text) is > 0 and var known ? known : db.Number("INSERT INTO topic(text) VALUES($1) RETURNING id", text);

    static List<(long Thread, long Subject)> Threads(Db db, long topic, string kind, string value, string letter) => db.All("""
        SELECT DISTINCT t.id, t.subject FROM evidence e JOIN thread t ON t.id = e.thread
        WHERE e.topic=$1 AND e.kind=$2 AND e.value=$3 AND ($4 = '' OR e.letter = '' OR e.letter = $4) ORDER BY t.subject = 0, t.subject, t.id
        """, r => (r.GetInt64(0), r.GetInt64(1)), topic, kind, value, letter);
    // "R: Budget" and "Budget" may be one chain. "R: Budget" and "I: Budget" are not, unless "Budget" ties them together.
    static bool Alike(string a, string b) => a.Length == 0 || b.Length == 0 || a == b;

    /// <summary>Puts a message into its thread, and leaves its evidence there. Its folder is decided by <see cref="Sort"/> before the transaction ends.</summary>
    /// <param name="filed">What <see cref="SubjectText.Filed(MessageHeader)"/> says about the message. Never <see cref="Filing.None"/>.</param>
    /// <param name="keep">A thread the message is in and stays in, or 0.</param>
    /// <param name="stood">The folder it is in, or 0. A draft or a notice that nothing draws elsewhere stays there.</param>
    public static (long Thread, long Subject) File(Db db, MessageHeader h, (Filing Filing, string Subject) filed, Account owner, Unsorted unsorted, long keep = 0, long stood = 0)
    {
        var (_, text, letter) = SubjectText.Parse(filed.Subject);
        long topic = Topic(db, text);
        string self = Identity(h);
        unsorted.Titles.Add(topic);
        void Leave(long under, string kind, string value, string initial, long at) => db.Run("INSERT OR IGNORE INTO evidence(topic, kind, value, letter, thread) VALUES($1, $2, $3, $4, $5)", under, kind, value, initial, at);
        (long, long) New(long subject) => (db.Number("INSERT INTO thread(subject) VALUES($1) RETURNING id", subject), subject);

        var stands = Threads(db, topic, Stands, self, letter);
        if (h.Draft || filed.Filing != Filing.Mail)
        {
            var own = stands.Count > 0 ? stands[0] : New(stood);
            Leave(topic, Stands, self, letter, own.Item1);
            if (!h.Draft) foreach (string id in Ends(h)) Leave(0, Names, id, "", own.Item1);
            return own;
        }

        var evidence = Evidence(h, owner, filed.Filing).Own;
        List<(long Thread, long Subject)> known = keep == 0 ? [] : db.All("SELECT id, subject FROM thread WHERE id=$1", r => (r.GetInt64(0), r.GetInt64(1)), keep);
        known = [.. known.Concat(evidence.Where(e => e.Kind is Id or Conversation).SelectMany(e => Threads(db, topic, e.Kind, e.Value, letter))).Distinct().OrderBy(t => t.Subject == 0).ThenBy(t => t.Subject).ThenBy(t => t.Thread)];
        // A draft that was sent is mail now, and stays where it stood if nothing speaks against it.
        if (known.Count == 0 && stands.Count > 0)
        {
            known = stands[..1];
            db.Run("DELETE FROM evidence WHERE topic=$1 AND kind=$2 AND value=$3 AND thread=$4", topic, Stands, self, stands[0].Thread);
        }
        var into = known.Count > 0 ? known[0] : New(0);
        foreach (var other in known.Skip(1)) Fuse(db, topic, into, other, unsorted);
        foreach (var (kind, value) in evidence) Leave(topic, kind, value, letter, into.Item1);
        // Notices that came before their email were waiting for it: a first sync brings the newest mail first.
        unsorted.Waiting.UnionWith(Threads(db, 0, Names, self, "").Select(t => t.Thread));
        return into;
    }

    /// <summary>Two threads turn out to be one.</summary>
    static void Fuse(Db db, long topic, (long Thread, long Subject) into, (long Thread, long Subject) other, Unsorted unsorted)
    {
        db.Run("UPDATE OR IGNORE evidence SET thread=$1 WHERE topic=$2 AND thread=$3", into.Thread, topic, other.Thread);
        db.Run("DELETE FROM evidence WHERE topic=$1 AND thread=$2", topic, other.Thread);
        db.Run("UPDATE message SET thread=$1, subject=$2 WHERE thread=$3", into.Thread, into.Subject, other.Thread);
        db.Run("DELETE FROM thread WHERE id=$1", other.Thread);
        if (other.Subject == 0 || other.Subject == into.Subject) return;
        unsorted.Folders.Add(into.Subject); unsorted.Folders.Add(other.Subject); unsorted.Left.Add(other.Subject);
        Retire(db, other.Subject, into.Subject);
    }

    /// <summary>A folder nothing stands in any more leads to the one its mail went to, for whoever still has it open.</summary>
    static void Retire(Db db, long folder, long into)
    {
        if (db.Number("SELECT EXISTS(SELECT 1 FROM thread WHERE subject=$1)", folder) == 0)
            db.Run("UPDATE subject SET target=$1, items=0, count=0, unread=0, drafts=0 WHERE id=$2 OR target=$2", into, folder);
    }

    static long Folder(Db db) => db.Number("INSERT INTO subject(uid) VALUES($1) RETURNING id", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Decides which threads of a title are one folder, as if they had come in the order in which they were begun. So it depends on what is there and not on how it came, and what is written later leaves the earlier folders as they are.
    /// </summary>
    public static void Sort(Db db, long topic, Unsorted unsorted)
    {
        var rows = db.All($"SELECT e.thread, e.kind, e.value, e.letter FROM evidence e WHERE e.topic=$1 AND e.kind IN ('{Outside}', '{External}', '{Inside}', '{Alone}')",
            r => (Thread: r.GetInt64(0), Kind: r.GetString(1), Value: r.GetString(2), Letter: r.GetString(3)), topic).ToLookup(r => r.Thread);
        if (rows.Count == 0) return;
        // What only its evidence is left of comes last: nobody knows any more when it was begun.
        var threads = rows.Select(t => t.Key).SelectMany(id => db.All("""
            SELECT t.subject, coalesce((SELECT min(date) FROM message WHERE thread=t.id), 9223372036854775807), (SELECT count(*) FROM message WHERE thread=t.id),
              CASE WHEN $2 THEN (SELECT mid FROM message WHERE thread=t.id ORDER BY date, mid LIMIT 1) END FROM thread t WHERE t.id=$1
            """, r => (Id: id, Subject: r.GetInt64(0), Begun: r.GetInt64(1), Mails: r.GetInt64(2), First: r.IsDBNull(3) ? "" : r.GetString(3)), id, rows.Count > 1))
            .OrderBy(t => t.Begun).ThenBy(t => t.First, StringComparer.Ordinal).ThenBy(t => t.Id).ToArray();

        int[] parent = [.. Enumerable.Range(0, threads.Length)];
        // A group is a client's, or it is among colleagues. When several clients fitted a group of colleagues, it holds them and stays by itself.
        var client = new bool[threads.Length]; var several = new List<int>?[threads.Length];
        var outside = new Dictionary<string, List<(int Thread, string Letter)>>(StringComparer.Ordinal); var people = new Dictionary<string, List<(int Thread, string Letter)>>(StringComparer.Ordinal);
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        void Join(int a, int b)
        {
            if ((a = Root(a)) == (b = Root(b))) return;
            parent[b] = a; client[a] |= client[b];
            if (several[b] is { } fitted) (several[a] ??= []).AddRange(fitted);
        }
        for (int i = 0; i < threads.Length; i++)
        {
            var mine = rows[threads[i].Id].ToArray();
            client[i] = mine.Any(r => r.Kind == Outside);
            foreach (var r in mine.Where(r => r.Kind is Outside or Alone))
                foreach (var (other, letter) in outside.GetValueOrDefault(r.Kind + r.Value) ?? [])
                    if (Alike(letter, r.Letter)) Join(other, i);
            int[] near = [.. mine.Where(r => r.Kind is External or Inside).SelectMany(r => (people.GetValueOrDefault(r.Value) ?? []).Where(p => Alike(p.Letter, r.Letter))).Select(p => Root(p.Thread)).Where(g => g != Root(i)).Distinct()];
            if (client[Root(i)])
                // The first client takes along what colleagues had written about it before.
                foreach (int group in near.Where(g => !client[g] && several[g] == null)) Join(i, group);
            else
            {
                foreach (int group in near.Where(g => !client[g])) Join(group, i);
                int[] clients = [.. near.Where(g => client[g])];
                if (several[Root(i)] == null && clients.Length == 1) Join(clients[0], i);
                else if (several[Root(i)] == null && clients.Length > 1) several[Root(i)] = [.. clients];
            }
            foreach (var r in mine)
            {
                var (at, key) = r.Kind is Outside or Alone ? (outside, r.Kind + r.Value) : (people, r.Value);
                if (!at.TryGetValue(key, out var there)) at[key] = there = [];
                // One of each group is enough to find it.
                if (!there.Any(p => p.Letter == r.Letter && Root(p.Thread) == Root(i))) there.Add((i, r.Letter));
            }
        }
        // Clients that turned out to be one since are no longer several.
        for (int i = 0; i < threads.Length; i++)
            if (Root(i) == i && several[i] is { } fitted && !client[i] && fitted.Select(Root).Distinct().ToArray() is [var one]) Join(one, i);

        // A folder stays with whoever has most of its mail. A group that has several folders takes the oldest, one that has none gets one.
        var groups = Enumerable.Range(0, threads.Length).GroupBy(Root).Select(g => g.ToArray()).ToArray();
        var owner = groups.SelectMany((g, n) => g.Where(i => threads[i].Subject != 0).GroupBy(i => threads[i].Subject).Select(f => (Folder: f.Key, Group: n, Mails: f.Sum(i => threads[i].Mails))))
            .GroupBy(f => f.Folder).ToDictionary(f => f.Key, f => f.OrderByDescending(x => x.Mails).ThenBy(x => x.Group).First().Group);
        for (int n = 0; n < groups.Length; n++)
        {
            long[] owned = [.. owner.Where(o => o.Value == n).Select(o => o.Key).Order()];
            long folder = owned.Length > 0 ? owned[0] : Folder(db);
            foreach (int i in groups[n].Where(i => threads[i].Subject != folder)) Move(db, threads[i].Id, threads[i].Subject, folder, unsorted);
            foreach (long left in owned.Skip(1))
            {
                // What else stands there goes along: notices, and what an earlier version had filed there under another title.
                db.Run("UPDATE message SET subject=$1 WHERE subject=$2", folder, left);
                db.Run("UPDATE thread SET subject=$1 WHERE subject=$2", folder, left);
                Retire(db, left, folder);
            }
        }
    }

    static void Move(Db db, long thread, long from, long to, Unsorted unsorted)
    {
        db.Run("UPDATE thread SET subject=$1 WHERE id=$2", to, thread);
        db.Run("UPDATE message SET subject=$1 WHERE thread=$2", to, thread);
        unsorted.Folders.Add(to);
        if (from == 0) return;
        unsorted.Folders.Add(from); unsorted.Left.Add(from);
    }

    /// <summary>The drafts and notices whose place has to be found again: those under the titles that were sorted, those that waited for an email that came, and those whose folder mail has left.</summary>
    public static List<long> Followers(Db db, Unsorted unsorted)
    {
        var threads = new HashSet<long>(unsorted.Waiting);
        foreach (long topic in unsorted.Titles) threads.UnionWith(db.All("SELECT thread FROM evidence WHERE topic=$1 AND kind=$2", r => r.GetInt64(0), topic, Stands));
        foreach (long folder in unsorted.Left)
            threads.UnionWith(db.All("SELECT t.id FROM thread t WHERE t.subject=$1 AND EXISTS(SELECT 1 FROM message WHERE thread=t.id) AND NOT EXISTS(SELECT 1 FROM message WHERE thread=t.id AND notice=0 AND draft=0)", r => r.GetInt64(0), folder));
        return [.. threads.Order()];
    }

    /// <summary>
    /// Puts a draft or a notice where it belongs, now that the mail is sorted. It goes to one folder and never ties two together: an address can still change until a draft is sent,
    /// and a colleague who is copied on two chains of one name is away for both.
    /// </summary>
    public static void Follow(Db db, MessageHeader h, (Filing Filing, string Subject) filed, Account owner, long thread, Unsorted unsorted)
    {
        var (_, text, letter) = SubjectText.Parse(filed.Subject);
        long topic = Topic(db, text), stood = db.Number("SELECT subject FROM thread WHERE id=$1", thread);
        var lookups = Evidence(h, owner, filed.Filing).Lookups;
        long[] Folders(IEnumerable<(string Kind, string Value)> by) => [.. by.SelectMany(l => Threads(db, topic, l.Kind, l.Value, letter)).Select(t => t.Subject).Where(s => s != 0).Distinct()];

        long folder = 0;
        // A notice goes to the email it names, wherever that is filed: its wording is the other side's, in any language. The email it answers comes first among those it names, and the first one that is here decides.
        if (!h.Draft)
            foreach (string id in Ends(h))
                if ((folder = db.Number("SELECT subject FROM message WHERE mid=$1 AND notice=0 AND draft=0 AND subject<>0 ORDER BY subject LIMIT 1", id)) > 0) break;
        if (folder <= 0) folder = Folders(lookups.Where(l => l.Kind is Id or Conversation)).FirstOrDefault();
        if (folder == 0)
        {
            long[] found = Folders(lookups.Where(l => l.Kind is not (Id or Conversation)));
            if (h.Draft && found.Length > 0 && !lookups.Any(l => l.Kind is Outside or Alone))
            {
                long[] inside = [.. found.Where(f => db.Number("SELECT EXISTS(SELECT 1 FROM evidence e JOIN thread t ON t.id = e.thread WHERE e.topic=$1 AND e.kind=$2 AND t.subject=$3)", topic, Outside, f) == 0)];
                found = inside.Length > 0 ? inside : found.Length == 1 ? found : [];
            }
            // Of several, the one that was written in last before it, or first after it.
            folder = found.Length < 2 ? found.FirstOrDefault() : found.MaxBy(f => db.Number("SELECT coalesce(max(CASE WHEN date <= $2 THEN date ELSE -date END), -9223372036854775807) FROM message WHERE subject=$1 AND notice=0 AND draft=0 AND gone=0", f, h.Date.UtcTicks));
        }
        if (folder == 0) folder = stood != 0 && db.Number("SELECT count(*) FROM thread WHERE subject=$1", stood) == 1 ? stood : Folder(db);
        if (folder == stood) return;
        Move(db, thread, stood, folder, unsorted);
        if (stood != 0) Retire(db, stood, folder);
    }

    /// <summary>A draft or a notice that isn't there any more.</summary>
    public static void Gone(Db db, IEnumerable<long> titles, long thread)
    {
        foreach (long topic in titles) db.Run("DELETE FROM evidence WHERE topic=$1 AND kind=$2 AND thread=$3", topic, Stands, thread);
        db.Run("DELETE FROM thread WHERE id=$1", thread);
    }

    /// <summary>Threads that hold nothing any more after their items turned out to be no correspondence. What those said about themselves must not draw later mail into them.</summary>
    public static void Forget(Db db, IEnumerable<long> threads)
    {
        long[] empty = [.. threads.Distinct().Where(t => t != 0 && db.Number("SELECT EXISTS(SELECT 1 FROM message WHERE thread=$1)", t) == 0)];
        if (empty.Length == 0) return;
        db.Run($"DELETE FROM evidence WHERE thread IN ({string.Join(',', empty)})");
        db.Run($"DELETE FROM thread WHERE id IN ({string.Join(',', empty)})");
    }

    /// <summary>The messages this one says it answers or passes on. A runaway References header keeps its two informative ends: where the chain began and what was answered.</summary>
    static string[] Ends(MessageHeader h)
    {
        string[] ids = [.. h.References.Prepend(h.InReplyTo ?? "").SelectMany(r => (r ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Select(CleanId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)];
        return ids.Length > 100 ? [.. ids[..50], .. ids[^50..]] : ids;
    }

    /// <returns>What mail leaves with its thread, and what a draft or a notice is looked up by.</returns>
    static (IReadOnlyList<(string Kind, string Value)> Own, IReadOnlyList<(string Kind, string Value)> Lookups) Evidence(MessageHeader h, Account owner, Filing filing)
    {
        // The item's own identity comes first. Strong links are looked up before correspondents.
        List<(string, string)> links = [(Id, Identity(h)), .. Ends(h).Select(id => (Id, id))], people = [], lookups = [];
        if (!string.IsNullOrWhiteSpace(h.ConversationId)) links.Add((Conversation, h.ConversationId.Trim()));
        lookups.AddRange(links);
        // A report comes from a postmaster, who writes to everybody. Only what it reports on can say where it belongs.
        if (filing == Filing.Report) return (links, lookups);

        var everyone = Correspondents(h, owner).DistinctBy(p => p.Address.Trim().ToLowerInvariant()).ToArray();
        var outside = everyone.Where(p => IsOutside(p, owner)).ToArray();
        foreach (var person in everyone)
        {
            string address = person.Address.Trim().ToLowerInvariant();
            people.Add((outside.Length > 0 ? External : Inside, address));
            if (outside.Length == 0 || filing != Filing.Mail) lookups.Add((Inside, address));
            if (outside.Length == 0) lookups.Add((External, address));
        }
        foreach (var person in outside)
        {
            people.Add((Outside, person.Address.Trim().ToLowerInvariant()));
            if (Domain(person.Address) is var domain && !publicDomains.Contains(domain)) people.Add((Outside, "@" + domain));
        }
        lookups.AddRange(people.Where(p => p.Item1 == Outside));
        // Notes to self have no correspondents to compare, so the same titled note stays together. What names nobody at all stands by itself.
        if (everyone.Length == 0) people.Add((Alone, !h.Draft && owner.IsSelf(h.From.Address) && h.To.Concat(h.Cc).Any(p => owner.IsSelf(p.Address)) ? owner.Id : "#" + Identity(h)));
        return ([.. links, .. people.Distinct()], [.. lookups.Distinct()]);
    }

    /// <summary>A few names that tell this folder apart, and the same people as addresses for when the names are no help.</summary>
    public static (string Names, string Addresses) Context(IEnumerable<(MessageHeader Header, Account Owner)> messages)
    {
        var people = messages.SelectMany(m => Correspondents(m.Header, m.Owner).DistinctBy(p => p.Address.ToLowerInvariant())
                .Select(p => (Person: p, Outside: IsOutside(p, m.Owner))))
            .GroupBy(p => p.Person.Address.Trim().ToLowerInvariant())
            .Select(g => (Person: g.First().Person, Address: g.Key, Count: g.Count(), Outside: g.Any(p => p.Outside))).ToList();
        if (people.Any(p => p.Outside)) people.RemoveAll(p => !p.Outside);
        var ranked = people.OrderByDescending(p => p.Count).ToArray();
        return (Join(ranked.Select(p => p.Person.Display.Trim())), Join(ranked.Select(p => p.Address)));

        string Join(IEnumerable<string> names) => ranked.Length switch
        {
            0 => "Only you",
            <= 3 => string.Join(", ", names),
            _ => string.Join(", ", names.Take(2)) + " +" + (ranked.Length - 2),
        };
    }
}
