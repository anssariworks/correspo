using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Correspo;

/// <summary>How the one person an email goes to is called. With several of them nobody's name is filled in, and none of their names is learned.</summary>
internal sealed partial class Names
{
    static readonly FrozenSet<string> offices = FrozenSet.ToFrozenSet(["accounts", "admin", "billing", "bookings", "careers", "clients", "contact", "digest", "enquiries", "finance", "hello", "helpdesk", "hr", "info", "inquiries", "invoices", "jobs", "legal", "mail",
        "marketing", "news", "newsletter", "noreply", "office", "orders", "press", "reception", "reports", "sales", "service", "support", "team"]);
    static readonly FrozenSet<string> titles = FrozenSet.ToFrozenSet(["mr", "mrs", "ms", "miss", "dr", "eng", "prof", "sir", "الاستاذ", "الاستاذه", "السيد", "السيده", "د", "م"]);
    readonly HashSet<string> others = [];
    public string First { get; private init; } = "";
    public string Last { get; private init; } = "";

    [GeneratedRegex(@"\s*[(\[|/].*$")] private static partial Regex Beside();
    [GeneratedRegex(@"^[\p{L}\p{M}][\p{L}\p{M}'’.-]*$")] private static partial Regex Part();

    public static Names Of(IReadOnlyList<MailAddress> to)
    {
        var people = to.Select(Read).ToList();
        if (people is [var (first, last)]) return new() { First = first, Last = last };
        var all = new Names();
        foreach (var (a, b) in people) { if (a.Length > 0) all.others.Add(Folding.Fold(a)); if (b.Length > 0) all.others.Add(Folding.Fold(b)); }
        return all;
    }

    /// <summary>Two empty names for an address that isn't clearly one person's, because a wrong name in a greeting is worse than none.</summary>
    static (string First, string Last) Read(MailAddress person)
    {
        var local = person.Address.Split('@')[0]; var name = Beside().Replace(PlainMarks.Strip(person.Name).Trim().Trim('"', '\''), "");
        if (offices.Contains(Folding.Fold(local).Replace("-", ""))) return ("", "");
        bool bare = name.Length == 0 || name.Contains('@');
        var parts = (bare ? local.Contains('.') ? local.Split('.') : [] : name.Split(',') is [var family, var given] ? [.. given.Split(' '), family] : name.Split(' '))
            .Select(p => p.Trim()).Where(p => p.Length > 0).SkipWhile(p => titles.Contains(Folding.Fold(p).TrimEnd('.'))).ToList();
        if (parts.Count is 0 or > 5 || !parts.All(Part().IsMatch) || parts[0].Length < 2) return ("", "");
        string first = parts[0], last = parts.Count > 1 ? parts[^1] : ""; var address = Folding.Fold(local);
        // The name of a company or a list says nothing about a person. A person's address usually holds part of the name, unless it is written in other letters.
        if (!bare && first[0] < 0x250 && !address.Contains(Folding.Fold(first)) && !(last.Length > 1 && address.Contains(Folding.Fold(last)))) return ("", "");
        return (Cased(first), Cased(last));
        string Cased(string word) => bare || word.Length > 3 && word.All(char.IsUpper) ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(word.ToLowerInvariant()) : word;
    }

    /// <summary>The stand-in for the name of the recipient, null for the name of one of several, and otherwise the word itself.</summary>
    public string? Stand(string word)
    {
        if (char.IsLower(word[0])) return word;
        var fold = Folding.Fold(word);
        return others.Contains(fold) ? null : First.Length > 0 && fold == Folding.Fold(First) ? PhraseText.First : Last.Length > 0 && fold == Folding.Fold(Last) ? PhraseText.Last : word;
    }
}

/// <summary>The words and marks of what somebody wrote, without what is private in kind.</summary>
internal static partial class PhraseText
{
    /// <summary>Stand for the start of a sentence, and for the first and the last name of the recipient.</summary>
    public const string Start = "\u0002", First = "\u0003", Last = "\u0004";
    const int Longest = 24;

    public static bool IsMark(string piece) => piece is "," or "،" or ";" or "؛" or ":" or "." or "!" or "?" or "؟";
    public static bool Ends(string piece) => piece is "." or "!" or "?" or "؟";
    static bool IsTail(char c) => c is '.' or '!' or '?' or '؟' or ',' or '،' or ';' or '؛' or ':' or ')' or ']' or '}' or '"' or '”' or '’' or '\'' or '»' or '…' or '*';
    static bool IsLead(char c) => c is '(' or '[' or '{' or '"' or '“' or '‘' or '\'' or '«' or '<' or '*';

    static FrozenSet<string> Folded(params string[] words) => words.Select(Folding.Fold).ToFrozenSet();
    static readonly FrozenSet<string> shortened = Folded("mr", "mrs", "ms", "dr", "eng", "prof", "st", "vs", "etc", "approx", "dept", "ext", "no", "ref", "attn", "inc", "ltd", "co");
    static readonly FrozenSet<string> greetings = Folded("hi", "hello", "hey", "dear", "good", "morning", "afternoon", "evening", "greetings", "hallo", "guten", "liebe", "lieber", "bonjour", "salut", "cher", "chère", "hola", "ciao",
        "مرحبا", "أهلا", "عزيزي", "عزيزتي", "الأستاذ", "الأستاذة", "السيد", "السيدة", "السلام", "تحية", "صباح", "مساء", "حضرة");
    /// <summary>What a greeting may say after its first word and still be no name.</summary>
    static readonly FrozenSet<string> anybody = Folded("all", "team", "both", "everyone", "everybody", "sir", "sirs", "madam", "colleagues", "friends", "there", "again", "morning", "afternoon", "evening", "day", "and", "or", "&",
        "mr.", "mrs.", "ms.", "dr.", "eng.", "prof.", "mr", "mrs", "ms", "dr", "tag", "morgen", "abend", "zusammen", "tous", "عليكم", "ورحمة", "الله", "وبركاته", "طيبة", "الخير", "النور", "وبعد", "الجميع", "الزملاء", "السادة", "السيد", "السيدة", "الأستاذ", "الأستاذة",
        "الكرام", "الفاضل", "الفاضلة", "المحترم", "المحترمة", "المحترمين", "بك", "بكم", "وسهلا");
    static readonly FrozenSet<string> closings = Folded("regards", "kind regards", "best regards", "warm regards", "warmest regards", "many thanks", "thanks", "thank you", "thanks and regards", "thanks & regards", "thanks again", "best", "best wishes", "all the best",
        "with best wishes", "sincerely", "yours sincerely", "yours faithfully", "yours truly", "yours", "cheers", "respectfully", "mit freundlichen grüßen", "viele grüße", "beste grüße", "cordialement", "bien cordialement", "saludos",
        "مع التحية", "تحياتي", "مع تحياتي", "خالص التحية", "مع خالص التحية", "مع أطيب التحيات", "أطيب التحيات", "وتفضلوا بقبول فائق الاحترام", "مع الشكر", "مع جزيل الشكر", "شكرا", "شكرا لك", "شكرا جزيلا");

    /// <summary>A line about any of these, and the one after it, are never learned.</summary>
    [GeneratedRegex(@"\b(?:pass\s?(?:word|code|phrase|key)s?|pwd|pin|otp|cvv|cvc|iban|swift|credentials?|user\s?name|log-?in|account\s+(?:number|no)|(?:security|access|verification|activation|licen[cs]e|entry|door|gate)\s+(?:code|key)|codes?\s*(?:is|are|:))\b|كلمة\s+(?:المرور|السر)|كلمه\s+(?:المرور|السر)|الرقم\s+السري|رمز\s+(?:التحقق|الدخول|المرور)|الآيبان", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();
    [GeneratedRegex(@"^\s*(?:[•·▪‣*–-]|\(?[\p{Nd}]{1,3}[.)]|[a-zA-Z][.)])\s+")] private static partial Regex Bullet();

    /// <summary>The lines somebody wrote themselves: up to the signature, and without lines about something secret.</summary>
    /// <param name="signatures">The folded lines of the user's signatures.</param>
    public static List<string> Own(string text, MailAddress from, IReadOnlySet<string> signatures)
    {
        var own = new List<string>(); string name = Folding.Fold(from.Name), first = name.Split(' ')[0]; bool secret = false; int width = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim(); int before = width; width = raw.Length;
            if (line.Length == 0) continue;
            if (line == "--") break;
            var fold = Folding.Fold(line).TrimEnd(',', '،', '.', '!', ' ');
            if (own.Count > 0 && (fold == name || first.Length > 1 && fold == first || fold.Length > 2 && signatures.Contains(fold))) break;
            bool hidden = secret; secret = Secret().IsMatch(line);
            // Tables, and columns drawn with bars, hold values and no sentences.
            if (hidden || secret || line.Contains('\t') || line.Contains('|')) continue;
            // Plain mail breaks its lines at a fixed width, in the middle of a sentence.
            if (own.Count > 0 && before is > 58 and < 81 && char.IsLower(line[0])) { own[^1] += " " + line; continue; }
            own.Add(Bullet().Replace(line, ""));
            if (own.Count > 1 && closings.Contains(fold)) break;
        }
        return own;
    }

    /// <summary>
    /// Cuts a line into runs of words and marks that follow each other within one sentence. Whatever mustn't be learned ends a run: a number, an address, a link, something in brackets, a name in a greeting that isn't the
    /// recipient's. So nothing is ever remembered across it.
    /// </summary>
    /// <param name="opening">The first line of an email, which may be a greeting.</param>
    public static List<List<string>> Runs(ReadOnlySpan<char> line, Names names, bool opening)
    {
        var runs = new List<List<string>>(); List<string> run = [Start]; bool greeting = false; int count = 0;
        void Cut(bool sentence) { runs.Add(run); run = sentence ? [Start] : []; }
        for (int at = 0; at < line.Length;)
        {
            if (char.IsWhiteSpace(line[at])) { at++; continue; }
            int stop = at; while (stop < line.Length && !char.IsWhiteSpace(line[stop])) stop++;
            var chunk = line[at..stop]; at = stop;
            int lead = 0, tail = chunk.Length; while (lead < tail && IsLead(chunk[lead])) lead++; while (tail > lead && IsTail(chunk[tail - 1])) tail--;
            if (lead > 0) Cut(false);
            var core = chunk[lead..tail].ToString(); var after = chunk[tail..];
            if (after is ['.', ..] && core.Length is > 0 and < 7 && shortened.Contains(Folding.Fold(core))) { core += "."; after = after[1..]; }
            if (core.Length == 0) { Cut(after.IndexOfAny('.', '!', '?') >= 0); continue; }
            if (count++ == 0) greeting = opening && greetings.Contains(Folding.Fold(core));
            if (Word(core) is { } word && names.Stand(word) is { } piece && (!greeting || count == 1 || piece is First or Last || char.IsLower(piece[0]) || anybody.Contains(Folding.Fold(piece)))) run.Add(piece); else Cut(false);
            if (after.Length == 0) continue;
            bool ends = after.IndexOfAny('.', '!', '?') >= 0 || after.Contains('؟') || after.Contains('…');
            if (after.Length == 1 && run.Count > 0 && run[^1] != Start && IsMark(after.ToString())) { run.Add(after.ToString()); if (ends) Cut(true); }
            else Cut(ends);
        }
        runs.Add(run); return runs;
    }

    /// <summary>What stands before the caret: the pieces of its sentence, and the letters of the word that is being written. Null where nothing can be suggested.</summary>
    public static (List<string> Run, string Partial)? Before(string line, Names names)
    {
        int from = line.Length; while (from > 0 && !char.IsWhiteSpace(line[from - 1])) from--;
        var partial = line[from..];
        if (partial.Length > 0 && (!char.IsLetter(partial[^1]) && !IsJoined(partial[^1]) || Word(partial) == null)) return null;
        return (Runs(line.AsSpan(0, from), names, true)[^1], partial.Replace('’', '\''));
    }
    static bool IsJoined(char c) => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    /// <summary>The word as it is remembered, or null for what isn't an ordinary word: anything with a digit, an address, a link, or letters mixed as in a code.</summary>
    static string? Word(string core)
    {
        if (core == "&") return core;
        if (core.Length > Longest) return null;
        core = core.Replace('’', '\''); int turns = 0, small = 0, large = 0;
        for (int i = 0; i < core.Length; i++)
        {
            char c = core[i];
            if (char.IsUpper(c)) { large++; if (i > 0 && char.IsLower(core[i - 1])) turns++; } else if (char.IsLower(c)) small++;
            if (!char.IsLetter(c) && !IsJoined(c) && !(c is '\'' or '-' && i > 0 && i < core.Length - 1) && !(c == '.' && i == core.Length - 1 && i > 0) && c != '\u0640' && c != '\u200C') return null;
        }
        return turns > 1 || small == 0 && large > 6 ? null : core;
    }
}
