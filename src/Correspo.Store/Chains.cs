using System.Collections.Frozen;

namespace Correspo;

/// <summary>
/// Decides which subject folder a message belongs to. Every message leaves evidence behind: the message ids it carries, its conversation
/// and its correspondents. A new message joins the folders with the same subject whose evidence it shares, and merges them when
/// there are several. Evidence outlives the message, so a folder keeps its id when mail is moved, removed or delivered again.
/// Two clients who write under one title stay apart, whoever in the own company sees both, because folders that were merged can't be parted again:
/// a link to a known message decides alone. Without one, mail with somebody outside joins only by the people outside. Mail among colleagues joins by the
/// colleague, unless it names a message that isn't here yet, which will say more, or unless the colleague is known from several outside chains.
/// </summary>
internal static class Chains
{
    // Evidence kinds. External and Inside are the correspondents of messages with and without people outside the account's own domain.
    const string Id = "m", Conversation = "c", Outside = "x", External = "e", Inside = "i", Alone = "s";
    // What a notice leaves for the email it waits for. From: whose mailbox sent it. Names: the email it names, kept under no topic,
    // because a notice may be worded in any language. Neither draws mail into a folder: the email takes the notice in.
    const string From = "n", Names = "w";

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

    static string Address(MailAddress person) => person.Address.Trim().ToLowerInvariant();

    /// <param name="filed">What <see cref="SubjectText.Filed(MessageHeader)"/> says about the message. Never <see cref="Filing.None"/>.</param>
    /// <param name="keep">A folder the message is in and stays in, or 0.</param>
    /// <returns>The folder for this message, and the folders that were merged into it.</returns>
    public static (long Subject, IReadOnlyList<long> Merged) Assign(Db db, MessageHeader h, (Filing Filing, string Subject) filed, Account owner, long keep = 0)
    {
        var (_, text, letter) = SubjectText.Parse(filed.Subject);
        long topic = Topic(db, text);
        bool notice = filed.Filing != Filing.Mail;
        var (own, lookups) = Evidence(h, owner, filed.Filing);

        var found = new List<long>();
        void Find(IEnumerable<long> folders) { foreach (long folder in folders) if (!found.Contains(folder)) found.Add(folder); }
        // "R: Budget" and "Budget" may be one chain. "R: Budget" and "I: Budget" are not, unless "Budget" ties them together.
        List<long> Known(long under, string kind, string value, string initial) => db.All("""
            SELECT DISTINCT coalesce(s.target, s.id) FROM evidence e JOIN subject s ON s.id = e.subject
            WHERE e.topic=$1 AND e.kind=$2 AND e.value=$3 AND ($4 = '' OR e.letter = '' OR e.letter = $4) ORDER BY 1
            """, r => r.GetInt64(0), under, kind, value, initial);

        if (keep != 0) Find(db.All("SELECT coalesce(target, id) FROM subject WHERE id=$1", r => r.GetInt64(0), keep));
        // A notice goes to the email it names, wherever that is filed: its wording is the other side's, in any language.
        // The email it answers comes first among those it names, and the first one that is here decides.
        if (notice)
            foreach (var (_, id) in own.Where(e => e.Kind == Names))
            {
                Find(db.All("SELECT DISTINCT coalesce(s.target, s.id) FROM message m JOIN subject s ON s.id = m.subject WHERE m.mid=$1 AND m.notice=0 ORDER BY 1", r => r.GetInt64(0), id));
                if (found.Count > 0) break;
            }
        foreach (var (kind, value) in lookups.Where(l => l.Kind is Id or Conversation)) Find(Known(topic, kind, value, letter));
        int linked = found.Count;
        // A folder that holds only this message itself, as when a draft is sent, is no link to another one.
        if (notice || !found.Any(folder => db.Number("SELECT EXISTS(SELECT 1 FROM message WHERE subject=$1 AND mid<>$2)", folder, Identity(h)) > 0))
        {
            var people = lookups.Where(l => l.Kind is not (Id or Conversation)).SelectMany(l => Known(topic, l.Kind, l.Value, letter)).Distinct().ToList();
            if (!notice && people.Count > 0 && !lookups.Any(l => l.Kind is Outside or Alone))
            {
                var inside = people.Where(folder => db.Number("SELECT EXISTS(SELECT 1 FROM evidence e JOIN subject s ON s.id = e.subject WHERE e.topic=$1 AND e.kind=$2 AND coalesce(s.target, s.id)=$3)", topic, Outside, folder) == 0).ToList();
                people = Named(h).Length > 0 ? [] : inside.Count > 0 ? inside : people.Count == 1 ? people : [];
            }
            Find(people);
        }

        // An unsent draft goes to its best match. It must not glue two folders together before it's sent.
        if (h.Draft && found.Count > 1) found.RemoveRange(1, found.Count - 1);
        // Neither must a notice: a colleague who is copied on two chains of one name is away for both. It goes to the email it names, and
        // when it names none, to the folder where its sender was last written to.
        if (notice && found.Count > 1)
            found = [linked > 0 ? found[0] : found.MaxBy(folder => db.Number("SELECT coalesce(max(date), 0) FROM message WHERE subject=$1 AND notice=0 AND gone=0", folder))];
        long target = found.Count > 0 ? found.Min()
            : db.Number("INSERT INTO subject(uid) VALUES($1) RETURNING id", Guid.NewGuid().ToString("N"));
        var merged = found.Where(s => s != target).ToList();
        foreach (long other in merged) Merge(other);
        foreach (var (kind, value) in h.Draft ? own.Take(1) : own)
            db.Run("INSERT OR IGNORE INTO evidence(topic, kind, value, letter, subject) VALUES($1, $2, $3, $4, $5)", kind == Names ? 0 : topic, kind, value, kind == Names ? "" : letter, target);

        // Notices that came before their email were waiting for it: a first sync brings the newest mail first. The email takes them in.
        // It never joins them, or one automatic reply would draw two chains of one name into one folder.
        if (!notice && !h.Draft)
        {
            var people = Correspondents(h, owner).Select(Address).ToHashSet(StringComparer.Ordinal);
            var senders = db.All("""
                SELECT DISTINCT e.value, coalesce(s.target, s.id) FROM evidence e JOIN subject s ON s.id = e.subject
                WHERE e.topic=$1 AND e.kind=$2 AND ($3 = '' OR e.letter = '' OR e.letter = $3) ORDER BY 2
                """, r => (Sender: r.GetString(0), Folder: r.GetInt64(1)), topic, From, letter);
            foreach (long waiting in senders.Where(s => people.Contains(s.Sender)).Select(s => s.Folder).Concat(Known(0, Names, Identity(h), "")).Distinct().ToArray())
                if (waiting != target && !merged.Contains(waiting) && db.Number("SELECT EXISTS(SELECT 1 FROM message WHERE subject=$1 AND notice=0)", waiting) == 0)
                {
                    Merge(waiting);
                    merged.Add(waiting);
                }
        }
        return (target, merged);

        void Merge(long other)
        {
            db.Run("UPDATE message SET subject=$1 WHERE subject=$2", target, other);
            db.Run("UPDATE subject SET target=$1, items=0, count=0, unread=0, drafts=0 WHERE id=$2 OR target=$2", target, other);
        }
    }

    /// <summary>Folders that hold nothing any more after their items turned out to be no correspondence. What those said about themselves must not draw later mail into them.</summary>
    public static void Forget(Db db, IEnumerable<long> folders)
    {
        long[] empty = [.. folders.Distinct().Where(f => f != 0 && db.Number("SELECT EXISTS(SELECT 1 FROM message WHERE subject=$1)", f) == 0)];
        if (empty.Length > 0) db.Run($"DELETE FROM evidence WHERE subject IN ({string.Join(',', empty)})");
    }

    /// <summary>The messages this one says it answers or passes on.</summary>
    static string[] Named(MessageHeader h) => [.. h.References.Prepend(h.InReplyTo ?? "").SelectMany(r => (r ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Select(CleanId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <param name="filing">Mail leaves its correspondents behind and is looked up by them. A notice from somebody's mailbox is looked up by them and leaves none.</param>
    static (IReadOnlyList<(string Kind, string Value)> Own, IReadOnlyList<(string Kind, string Value)> Lookups) Evidence(MessageHeader h, Account owner, Filing filing)
    {
        // The item's own identity comes first. Strong links are looked up before correspondents.
        List<(string, string)> links = [(Id, Identity(h))], people = [], lookups = [];
        var ids = Named(h);
        // A runaway References header keeps its two informative ends: where the chain began and what was answered.
        if (ids.Length > 100) ids = [.. ids[..50], .. ids[^50..]];
        links.AddRange(ids.Select(id => (Id, id)));
        if (!string.IsNullOrWhiteSpace(h.ConversationId)) links.Add((Conversation, h.ConversationId.Trim()));
        lookups.AddRange(links);
        // A report comes from a postmaster, who writes to everybody. Only what it reports on can say where it belongs.
        if (filing == Filing.Report) return ([.. links, .. ids.Select(id => (Names, id))], lookups);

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
        // Notes to self have no correspondents to compare, so the same titled note stays together.
        if (everyone.Length == 0 && !h.Draft && owner.IsSelf(h.From.Address) && h.To.Concat(h.Cc).Any(p => owner.IsSelf(p.Address)))
        {
            people.Add((Alone, owner.Id));
            lookups.Add((Alone, owner.Id));
        }
        if (filing == Filing.Mail) return ([.. links, .. people.Distinct()], [.. lookups.Distinct()]);
        // Somebody's mailbox is found by the people on the notice, and leaves none of them behind: mail that comes later must not take
        // an automatic reply for a correspondent. It leaves who sent it, for the email it was waiting for.
        (string, string)[] sender = Address(h.From) is { Length: > 0 } from ? [(From, from)] : [];
        return ([.. links, .. ids.Select(id => (Names, id)), .. sender], [.. lookups.Distinct()]);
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
