namespace Correspo;

/// <summary>
/// Whether a sender comes under the name of somebody the user writes to, or from nearly the same domain, and with an address that is new here.
/// It reads the index that is there already and keeps nothing of its own.
/// </summary>
internal static class Familiar
{
    /// <summary>An address that has written for this long is no surprise any more.</summary>
    static readonly TimeSpan Long = TimeSpan.FromDays(30);
    static readonly char[] between = [' ', ',', '.', '-', '_', '\'', '’', '"'];

    public static Unfamiliar? Look(Db db, Headers headers, IReadOnlyList<MailAddress> written, IReadOnlyList<Account> accounts, MessageHeader h)
    {
        string address = h.From.Address.Trim(), domain = Domain(address); if (h.Outgoing || h.Draft || domain.Length == 0 || accounts.Any(a => a.IsSelf(address)) || written.Any(p => p.Same(address))) return null;
        var domains = written.Select(p => Domain(p.Address)).Concat(accounts.SelectMany(a => a.Identities.Select(i => i.Address).Append(a.Address)).Select(p => Domain(p.Address))).Where(d => d.Length > 0).ToHashSet(StringComparer.Ordinal);
        var near = domains.Contains(domain) ? null : domains.FirstOrDefault(d => Alike(d, domain)); var words = Words(h.From.Name);
        var known = near != null ? null : words.Length < 2 || words.Sum(w => w.Length) < 6 ? null : written.FirstOrDefault(p => Named(p, words)) ?? Written(db, headers, words, address);
        // Two people of one organisation can have the same name, and one person two addresses there.
        if (known != null && Domain(known.Address) == domain) known = null;
        if (near == null && known == null || Settled(db, headers, h, address)) return null;
        return near != null ? new(written.FirstOrDefault(p => Domain(p.Address) == near && Named(p, words)) ?? new("", near), true) : new(known!, false);
    }
    /// <summary>Somebody the user has sent mail to under this name, from this PC or any other.</summary>
    static MailAddress? Written(Db db, Headers headers, string[] words, string address)
    {
        MailAddress? found = null;
        foreach (var (id, version) in db.All("SELECT m.id, m.version FROM head JOIN message m ON m.id = head.rowid WHERE head MATCH $1 AND m.outgoing=1 AND m.gone=0 AND m.draft=0 ORDER BY m.date DESC LIMIT 25", r => (r.GetInt64(0), r.GetInt64(1)), "{recipients copied} : (" + string.Join(" AND ", words.Select(Quote)) + ")"))
            foreach (var p in headers.Get(db, id, version) is { } sent ? sent.To.Concat(sent.Cc) : []) if (p.Same(address)) return null; else if (Named(p, words)) found ??= p;
        return found;
    }
    /// <summary>Whether the user has written to this address, or it has written here for a long time.</summary>
    static bool Settled(Db db, Headers headers, MessageHeader h, string address)
    {
        string phrase = Quote(Folding.Fold(address)); var old = h.Date - Long;
        foreach (var (id, version, outgoing) in db.All("SELECT m.id, m.version, m.outgoing FROM head JOIN message m ON m.id = head.rowid WHERE head MATCH $1 AND m.gone=0 AND m.draft=0 ORDER BY m.date LIMIT 25", r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2) != 0), "{sender recipients copied} : " + phrase))
            if (headers.Get(db, id, version) is { } was && (outgoing ? was.To.Concat(was.Cc).Any(p => p.Same(address)) : was.From.Same(address) && was.Date < old)) return true;
        return false;
    }
    public static bool WrittenTo(Db db, Headers headers, IReadOnlyList<MailAddress> written, string address) => written.Any(p => p.Same(address)) || Domain(address).Length > 0 &&
        db.All("SELECT m.id, m.version FROM head JOIN message m ON m.id = head.rowid WHERE head MATCH $1 AND m.outgoing=1 AND m.gone=0 AND m.draft=0 LIMIT 25", r => (r.GetInt64(0), r.GetInt64(1)), "{recipients copied} : " + Quote(Folding.Fold(address.Trim()))).Any(r => headers.Get(db, r.Item1, r.Item2) is { } sent && sent.To.Concat(sent.Cc).Any(p => p.Same(address)));
    static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
    static bool Named(MailAddress p, string[] words) => Words(p.Name).SequenceEqual(words);
    /// <summary>The words of a name in no order, because "Haddad, Nora" is the same person. What stands in brackets says where somebody works. An address is no name.</summary>
    internal static string[] Words(string name)
    {
        int open = name.IndexOf('('); if (open > 0) name = name[..open]; if (name.Contains('@')) return [];
        return [.. Folding.Fold(name).Split(between, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).Distinct().Order(StringComparer.Ordinal)];
    }
    internal static string Domain(string address) => address.LastIndexOf('@') is var at and > 0 ? address[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant() : "";
    /// <summary>"northIine.example" and "northline.example": one letter apart, or letters that look the same. A short name has too many neighbours for that to mean anything.</summary>
    internal static bool Alike(string known, string other)
    {
        if (known == other || known.LastIndexOf('.') is not > 0 || other.LastIndexOf('.') is not > 0 || other.EndsWith("." + known, StringComparison.Ordinal) || known.EndsWith("." + other, StringComparison.Ordinal)) return false;
        string a = Shape(known), b = Shape(other); if (a == b) return true; if (Math.Abs(a.Length - b.Length) > 1) return false;
        int start = 0; while (start < a.Length && start < b.Length && a[start] == b[start]) start++; int ends = 0; while (ends < a.Length - start && ends < b.Length - start && a[^(ends + 1)] == b[^(ends + 1)]) ends++;
        string x = a[start..^ends], y = b[start..^ends]; bool one = x.Length <= 1 && y.Length <= 1 || x.Length == 2 && y.Length == 2 && x[0] == y[1] && x[1] == y[0];
        // Another ending is another country's site of the same firm more often than a trick, and figures often number servers of one service.
        if (!one || start >= a.LastIndexOf('.') || (x + y).Any(char.IsAsciiDigit)) return false;
        int from = start == 0 ? 0 : a.LastIndexOf('.', start - 1) + 1; return a.IndexOf('.', start) - from >= 6;
    }
    static string Shape(string domain)
    {
        // Letters of other alphabets come as xn--, and are compared as they are shown.
        if (domain.Contains("xn--", StringComparison.Ordinal)) try { domain = new System.Globalization.IdnMapping().GetUnicode(domain); } catch (ArgumentException) { }
        var s = new System.Text.StringBuilder(domain.Length); foreach (char c in domain.Replace("rn", "m").Replace("vv", "w")) s.Append(c switch { '0' or 'о' or 'ο' => 'o', '1' or 'i' or 'і' or 'ı' or '|' => 'l', '5' => 's', 'а' or 'α' => 'a', 'е' => 'e', 'р' => 'p', 'с' => 'c', 'х' => 'x', 'у' => 'y', _ => c });
        return s.ToString();
    }
}
