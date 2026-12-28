namespace Correspo;

/// <summary>
/// Tells which emails are quoted in another one. The way there is the hidden reference every answer carries: to the email it answers, from that one to the next, and so on.
/// Each has to agree with what the quoted header says of its sender and time. A gap, such as an email that was never answered to directly, is filled from the mail with the same subject
/// if exactly one email there has that sender, that time and that subject.
/// </summary>
static class Quoted
{
    const int Deepest = 80, Widest = 600;

    public static IReadOnlyList<MessageHeader?> Find(Db db, Headers headers, MessageKey key, IReadOnlyList<QuotedHead> heads)
    {
        var found = new MessageHeader?[heads.Count];
        if (heads.Count == 0 || db.All("SELECT m.id, m.version, m.account, m.subject FROM message m JOIN account a ON a.id = m.account WHERE a.name=$1 AND m.item=$2 AND m.gone=0",
            r => (Id: r.GetInt64(0), Version: r.GetInt64(1), Account: r.GetInt64(2), Subject: r.GetInt64(3)), key.Account, key.Id) is not [var open]) return found;

        var seen = new HashSet<string>(StringComparer.Ordinal); var chain = new List<MessageHeader>(); var at = headers.Get(db, open.Id, open.Version); seen.Add(Chains.Identity(at));
        while (chain.Count < Deepest)
        {
            MessageHeader? next = null;
            foreach (var id in at.References.Reverse().Prepend(at.InReplyTo ?? "").Select(Chains.CleanId))
            {
                if (id.Length == 0 || !seen.Add(id)) continue;
                // The same email may lie in two folders. The copy that still has its files is the one to open.
                if (db.All("SELECT id, version FROM message WHERE mid=$1 AND account=$2 AND gone=0 AND draft=0 ORDER BY files DESC, id LIMIT 1", r => (r.GetInt64(0), r.GetInt64(1)), id, open.Account) is not [var (row, version)]) continue;
                next = headers.Get(db, row, version); break;
            }
            if (next == null) break;
            chain.Add(next); at = next;
        }

        int from = 0; List<MessageHeader>? around = null;
        for (int i = 0; i < heads.Count; i++)
        {
            for (int j = from; j < chain.Count; j++) if (Agrees(heads[i], chain[j])) { found[i] = chain[j]; from = j + 1; break; }
            if (found[i] != null || heads[i].Sent.Count == 0 || heads[i].Subject.Length == 0 || open.Subject == 0) continue;
            around ??= [.. db.All("""
                SELECT m.id, m.version FROM message m WHERE m.subject IN (SELECT o.id FROM subject s JOIN subject o ON o.key = s.key WHERE s.id=$1) AND m.account=$2 AND m.gone=0 AND m.draft=0 AND m.id<>$3
                ORDER BY m.date DESC LIMIT $4
                """, r => (Id: r.GetInt64(0), Version: r.GetInt64(1)), open.Subject, open.Account, open.Id, Widest).Select(r => headers.Get(db, r.Id, r.Version))];
            var some = around.Where(h => Agrees(heads[i], h) && Topic(heads[i].Subject) == Topic(h.Subject)).DistinctBy(Chains.Identity).ToList();
            // Whoever quotes an email writes the time of their own clock. The clock here is the best guess, and any other only where it leaves no doubt.
            var here = some.Where(h => heads[i].Sent.Any(t => t.Kind == DateTimeKind.Utc || Near(t, h.Sent.ToLocalTime().DateTime))).ToList();
            found[i] = here.Count == 1 ? here[0] : here.Count == 0 && some.Count == 1 ? some[0] : null;
        }
        return found;
    }
    /// <summary>The email with this Message-ID. A copy in Deleted Items or Junk only where there is no other.</summary>
    public static MessageHeader? Same(Db db, Headers headers, string account, string id) => Chains.CleanId(id) is { Length: > 0 } mid && db.All("SELECT m.id, m.version FROM message m JOIN account a ON a.id = m.account WHERE m.mid=$1 AND a.name=$2 AND m.gone=0 AND m.draft=0 ORDER BY m.zone, m.files DESC, m.id LIMIT 1",
        r => (r.GetInt64(0), r.GetInt64(1)), mid, account) is [var (row, version)] ? headers.Get(db, row, version) : null;
    static string Topic(string subject) => SubjectText.Parse(subject).Topic;

    internal static bool Agrees(QuotedHead head, MessageHeader email)
    {
        if (!Wrote(head.From, email.From) && !(email.Sender is { } sender && Wrote(head.From, sender))) return false;
        if (head.Sent.Count == 0) return head.Subject.Length > 0 && Topic(head.Subject) == Topic(email.Subject);
        return head.Sent.Any(t => t.Kind == DateTimeKind.Utc ? Near(t, email.Sent.UtcDateTime) : Clock(t, email.Sent.UtcDateTime));
    }
    static bool Near(DateTime written, DateTime sent) => Math.Abs((written - sent).TotalMinutes) < 1.5;
    /// <summary>True when some place on earth had this time on its clocks when the email was sent: the difference is a number of quarter hours that a time zone can have.</summary>
    static bool Clock(DateTime written, DateTime sent)
    {
        double minutes = (written - sent).TotalMinutes, zone = Math.Round(minutes / 15) * 15;
        return zone is >= -12 * 60 and <= 14 * 60 && Math.Abs(minutes - zone) < 1.5;
    }
    /// <summary>By the address where the header has one, otherwise by the name, whichever way round it is written.</summary>
    static bool Wrote(string from, MailAddress person)
    {
        if (from.Contains('@')) return person.Address.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch(from, @"(?<![\w.+-])" + System.Text.RegularExpressions.Regex.Escape(person.Address) + @"(?![\w-]|\.\w)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static string Name(string text) => string.Join(' ', Folding.Fold(text).Split([' ', ',', '"', '\'', '(', ')', '<', '>', '[', ']'], StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        return Name(from) is { Length: > 0 } name && name == Name(person.Name.Length > 0 ? person.Name : person.Address);
    }
}
