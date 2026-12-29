using System.Text;

namespace Correspo;

internal enum Field { Any, Subject, From, To, Cc, Body, Attachment }
internal enum Trait { Unread, Files, Flag, Importance }

/// <summary>Parsed search. Every node either becomes SQL or tests one local draft.</summary>
internal abstract record Node
{
    public sealed record All(IReadOnlyList<Node> Parts) : Node;
    public sealed record Either(IReadOnlyList<Node> Parts) : Node;
    public sealed record Not(Node Inner) : Node;
    /// <summary>Words that stand side by side.</summary>
    /// <param name="Exact">In closed quotation marks. Otherwise the last word may be unfinished.</param>
    /// <param name="Typed">As somebody typed it, for the find box of an open email.</param>
    /// <param name="Piece">The folded text of a single word, which may also be a part of one outside the text of an email.</param>
    public sealed record Text(Field Field, Stem[] Words, bool Exact, string Typed, string? Piece) : Node;
    public sealed record Is(Trait Trait, int Value) : Node;
    public sealed record Between(bool Sent, long From, long To) : Node;
    public sealed record Category(string Name) : Node;
    public sealed record Folder(string Name) : Node;
    public sealed record InAccount(string Name) : Node;
}

/// <summary>
/// A person as the search reads them: the words of the name and of the address, folded as the index holds them.
/// The suggestions of a list ask this before they put a name into the field, to know whose mail that name will find.
/// </summary>
public static class PersonWords
{
    public static string[] Of(MailAddress person) => Folding.Words(Folding.Fold(person.Name + " " + person.Address));
    public static string[] Of(string text) => Folding.Words(Folding.Fold(text));
    /// <summary>True when the words stand together and in order among the text's words, which is what a phrase in quotes matches.</summary>
    public static bool Holds(string[] text, string[] phrase)
    {
        for (int at = 0; at + phrase.Length <= text.Length; at++)
            if (text.AsSpan(at, phrase.Length).SequenceEqual(phrase)) return true;
        return false;
    }
}

/// <summary>What a search term needs to know about its surroundings.</summary>
internal sealed record SearchContext(DateTimeOffset Now, TimeZoneInfo Zone, DayOfWeek WeekStart, bool MonthFirst = false);

/// <summary>
/// Reads words, "phrases", -exclusions, OR, brackets and Outlook-style terms such as from:nora or received:last week.
/// Words side by side are one piece of text and are looked for as they stand. Whatever isn't a word ends the piece: a term, quotation
/// marks, an exclusion, a group. All of these must match, and OR has the lowest precedence. Nothing is a syntax error, because a query is
/// usually half typed: an operator that isn't known counts as ordinary words.
/// </summary>
internal sealed class SearchQuery
{
    const int MaxLength = 2000, MaxTerms = 48, MaxDepth = 12;
    readonly string text;
    readonly SearchContext context;
    int at, depth, terms;

    /// <summary>Null when the query says nothing yet.</summary>
    public Node? Root { get; }
    public bool Shortened { get; private set; }
    /// <summary>An Outlook term that Correspo knows but can't search for.</summary>
    public string? Unknown { get; private set; }
    /// <summary>What to say about the first expression that was typed to its end and still couldn't be read: a day that doesn't exist, a state mail doesn't have, a name the search doesn't know.</summary>
    public string? Misread { get; private set; }

    public SearchQuery(string query, SearchContext context)
    {
        this.context = context;
        Shortened = query.Length > MaxLength;
        // Pasted words bring marks nobody sees. In front of a minus or an expression they would hide it.
        text = Bare(string.Concat((Shortened ? query[..MaxLength] : query).Where(c => !Folding.IsInvisible(c))));
        Root = Or(Field.Any);
    }

    /// <summary>Brackets hold together what OR, quotation marks, a minus or an expression divides. Around mere words they are signs of a text somebody typed or pasted, and say nothing.</summary>
    static string Bare(string text)
    {
        if (!text.Contains('(')) return text;
        var signs = text.ToCharArray();
        for (int i = 0; i < text.Length; i++)
        {
            if (IsQuote(text[i])) { do i++; while (i < text.Length && !IsQuote(text[i])); continue; }
            if (text[i] != '(' || i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] != '(') continue;
            // "subject: (design route)" and NOT (…) mean the group.
            string before = text[..i].TrimEnd(); if (before.EndsWith("NOT", StringComparison.Ordinal) || Named(before[(before.LastIndexOfAny([' ', '\n', '\t', '(']) + 1)..]) && before[^1] is ':' or '\uFF1A') continue;
            int end = text.IndexOf(')', i); if (end < 0) end = text.Length;
            string inner = text[(i + 1)..end];
            if (inner.Any(c => c == '(' || IsQuote(c)) || inner.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(w => w == "OR" || w[0] == '-' && w.Length > 1 || Named(w))) continue;
            signs[i] = ' '; if (end < text.Length) signs[end] = ' ';
            i = end;
        }
        return new(signs);
    }

    Node? Or(Field field)
    {
        var parts = new List<Node>();
        do { if (And(field) is { } part) parts.Add(part); } while (Take("OR"));
        return parts.Count > 1 ? new Node.Either(parts) : parts.FirstOrDefault();
    }

    Node? And(Field field)
    {
        var parts = new List<Node>(); var beside = new StringBuilder();
        void End() { if (Words(field, beside.ToString(), false) is { } together) parts.Add(together); beside.Clear(); }
        while (true)
        {
            Space();
            if (at >= text.Length || (text[at] == ')' && depth > 0) || Peek("OR")) break;
            // AND and NOT are words of a sentence, as in DO NOT PRINT, unless they stand at something that isn't a word.
            if (Peek("AND") && !((beside.Length > 0 || parts.Count == 0) && Loose(at + 3, false))) { at += 3; continue; }
            bool not = false;
            while (at < text.Length)
            {
                if (Peek("NOT") && !Loose(at + 3, true)) { not = !not; at += 3; }
                else if (Minus(at)) { not = !not; at++; }
                else break;
                Space();
            }
            if (at >= text.Length) break;
            var (words, part) = Term(field);
            if (words != null && !not) { if (beside.Length > 0) beside.Append(' '); beside.Append(words); continue; }
            if (words != null) part = Words(field, words, false);
            End(); if (part != null) parts.Add(not ? new Node.Not(part) : part);
        }
        End();
        return parts.Count > 1 ? new Node.All(parts) : parts.FirstOrDefault();
    }

    /// <summary>True when what follows is a word of the text, and not an expression, a group, quotation marks or an exclusion.</summary>
    /// <param name="end">The answer when nothing follows.</param>
    bool Loose(int from, bool end)
    {
        while (true)
        {
            while (from < text.Length && char.IsWhiteSpace(text[from])) from++;
            if (from >= text.Length || (text[from] == ')' && depth > 0)) return end;
            if (text[from] == '(' || IsQuote(text[from]) || Minus(from)) return false;
            string word = text[from..Edge(from)];
            if (word is "NOT" or "AND") { from += word.Length; continue; }
            return word == "OR" ? end : !Named(word);
        }
    }

    /// <summary>A minus leaves out what it is written onto. A dash between words, or a row of them, does nothing.</summary>
    bool Minus(int i) => text[i] == '-' && i + 1 < text.Length && text[i + 1] is var next && (next == '(' || IsQuote(next) || next != '-' && text.AsSpan(i + 1, Edge(i + 1) - i - 1).ContainsWord());

    /// <summary>Where the word that begins here ends.</summary>
    int Edge(int from)
    {
        while (from < text.Length && !char.IsWhiteSpace(text[from]) && !IsQuote(text[from]) && !(text[from] == ')' && depth > 0)) from++;
        return from;
    }

    /// <returns>Words when what stands here is only text, which goes on with the words beside it. Otherwise what is asked for, or nothing while that is unfinished.</returns>
    (string? Words, Node? Part) Term(Field field)
    {
        if (text[at] == '(') return (null, Group(field));
        if (text[at] == ')') { at++; return ("", null); }
        if (IsQuote(text[at])) { string phrase = Quoted(out bool closed); return (null, Words(field, phrase, closed)); }

        int start = at;
        string word = text[start..(at = Edge(start))];
        int colon = word.IndexOfAny([':', '\uFF1A']);
        if (colon <= 0 || !word.AsSpan(0, colon).ContainsOnlyLetters()) return (word, null);

        string name = Folding.Fold(word[..colon]), value = word[(colon + 1)..];
        bool exact = false, quoted = false;
        if (value.Length == 0 && at < text.Length && IsQuote(text[at])) { value = Quoted(out exact); quoted = true; }
        Field? into = Into(name);
        bool known = into != null || facts.Contains(name);
        // "from: nora" is from:nora. A name that nothing follows says nothing yet, and neither does one that the next expression follows.
        if (known && value.Length == 0 && !quoted)
        {
            Space();
            if (at >= text.Length || (text[at] == ')' && depth > 0) || Peek("OR") || Peek("AND") || Peek("NOT")) return default;
            if (IsQuote(text[at])) value = Quoted(out exact);
            else if (text[at] == '(') return (null, into is { } grouped ? Group(grouped) : null);
            else
            {
                int from = at;
                value = text[from..(at = Edge(from))];
                if (Named(value)) { at = from; return default; }
            }
        }
        if (into is { } narrowed)
        {
            if (value.StartsWith('(')) { at = start + colon + 1; return (null, Group(narrowed)); }
            // from:- names nobody, so it says nothing. It isn't a search for the word "from".
            return (null, Words(narrowed, value, exact));
        }
        if (known)
        {
            if (Fact(name, value) is { } fact) return (null, Count(fact));
            // Neither does a value that can still become one the search reads.
            if (value.Length == 0 || Pending(name, value, exact)) return default;
            if (name == "followupflag") Unknown ??= name;
            else Misread ??= $"{name}:{(value.Length > 24 ? value[..24] + "…" : value)} wasn't understood, so it was searched as words.";
        }
        else if (value.Length > 0 && name is "size" or "messagesize" or "bcc" or "due" or "kind") Unknown ??= name;
        // A word with a colon inside it that isn't an address on the web or a path: somebody meant an expression the search doesn't have.
        else if (value.Length > 0 && name.Length > 1 && value[0] is not ('/' or '\\') && name is not ("mailto" or "tel" or "re" or "fw" or "fwd" or "aw" or "sv")) Misread ??= $"{name}: isn't a search expression, so it was searched as words.";
        return (word.EndsWith(value, StringComparison.Ordinal) ? word : word + value, null);
    }

    static Field? Into(string name) => name switch
    {
        "from" => Field.From, "to" => Field.To, "cc" => Field.Cc, "subject" => Field.Subject, "body" => Field.Body,
        "attachment" or "attachments" => Field.Attachment, _ => null,
    };
    /// <summary>The names of the terms that test a fact. With the fields above, they are every expression the search has.</summary>
    static readonly HashSet<string> facts =
    [
        "hasattachment", "hasattachments", "has", "is", "before", "after", "isread", "read", "isflagged", "flagged", "flag", "hasflag", "followupflag",
        "importance", "category", "categories", "folder", "account", "received", "sent",
    ];
    /// <summary>True for a word that is itself an expression, such as is:unread, so that it isn't taken for the value of the one before it.</summary>
    static bool Named(string word)
    {
        int colon = word.IndexOfAny([':', '\uFF1A']);
        return colon > 0 && word.AsSpan(0, colon).ContainsOnlyLetters() && Folding.Fold(word[..colon]) is var name && (Into(name) != null || facts.Contains(name));
    }

    static readonly string[] spans = ["today", "yesterday", "this week", "last week", "this month", "last month", "this year", "last year", .. DateWords.Named];
    /// <summary>
    /// True while a value at the very end of the text can still become one the search reads, as "is:unr" and "before:12/3/20" can.
    /// Nothing is said about those: the notice is for what was typed to its end and still wasn't understood.
    /// </summary>
    bool Pending(string name, string raw, bool closed)
    {
        if (closed || at < text.Length) return false;
        string value = Folding.Fold(raw);
        string[]? values = name switch
        {
            "hasattachment" or "hasattachments" or "isread" or "read" => ["yes", "true", "no", "false"],
            "has" => ["attachment", "attachments", "flag"],
            "is" => ["unread", "read", "flagged", "complete", "completed"],
            "isflagged" or "flagged" or "flag" or "hasflag" => ["yes", "true", "no", "false", "flagged", "none", "complete", "completed"],
            "importance" => ["high", "low", "normal", "medium"],
            _ => null,
        };
        if (values != null) return values.Any(v => v.StartsWith(value, StringComparison.Ordinal));
        if (name is not ("before" or "after" or "received" or "sent")) return false;
        // The second day of a range is typed like the first.
        int dots = value.LastIndexOf("..", StringComparison.Ordinal);
        string day = (dots >= 0 ? value[(dots + 2)..] : value).TrimStart('<', '>', '=');
        if (day.Length == 0 || spans.Any(s => s.StartsWith(day, StringComparison.Ordinal) || s.Replace(" ", "").StartsWith(day, StringComparison.Ordinal))) return true;
        // A day whose year has all four digits is finished. If it still can't be read, it is a day that doesn't exist.
        string[] parts = day.TrimEnd('.').Split(day.Contains('-') ? '-' : '/');
        return parts.Length <= 3 && parts.All(p => p.All(char.IsAsciiDigit)) && !(parts.Length == 3 && parts[2].Length > 0 && Math.Max(parts[0].Length, parts[2].Length) >= 4);
    }

    Node? Group(Field field)
    {
        at++;
        if (depth >= MaxDepth) return null;
        depth++;
        var inner = Or(field);
        depth--;
        if (at < text.Length && text[at] == ')') at++;
        return inner;
    }

    /// <summary>Terms that test a fact about the message instead of its words. Null when the value makes no sense.</summary>
    Node? Fact(string name, string raw)
    {
        string value = Folding.Fold(raw);
        bool? yes = value switch { "yes" or "true" => true, "no" or "false" => false, _ => null };
        // "last week" is one value without quotes too, wherever a day is asked for.
        if (name is "before" or "after" or "received" or "sent" && value is "this" or "last" && NextWord() is "week" or "month" or "year") { value += NextWord(); Space(); while (at < text.Length && char.IsLetter(text[at])) at++; }
        switch (name)
        {
            case "hasattachment" or "hasattachments": return yes is { } has ? new Node.Is(Trait.Files, has ? 1 : 0) : null;
            // The short forms other mail programs taught: has:attachment, is:unread, before: and after: a day.
            case "has": return value switch { "attachment" or "attachments" => new Node.Is(Trait.Files, 1), "flag" => new Node.Is(Trait.Flag, (int)FlagState.Flagged), _ => null };
            case "is":
                return value switch
                {
                    "unread" => new Node.Is(Trait.Unread, 1), "read" => new Node.Is(Trait.Unread, 0), "flagged" => new Node.Is(Trait.Flag, (int)FlagState.Flagged),
                    "complete" or "completed" => new Node.Is(Trait.Flag, (int)FlagState.Complete), _ => null,
                };
            case "before" or "after":
                return DateWords.Parse((name == "before" ? "<" : ">") + value, context.Now, context.Zone, context.WeekStart, context.MonthFirst) is { } side ? new Node.Between(false, side.From, side.To) : null;
            case "isread" or "read": return yes is { } read ? new Node.Is(Trait.Unread, read ? 0 : 1) : null;
            case "isflagged" or "flagged" or "flag" or "hasflag" or "followupflag":
                if (value is "complete" or "completed") return new Node.Is(Trait.Flag, (int)FlagState.Complete);
                if (value == "flagged") yes = true;
                if (value == "none") yes = false;
                return yes switch { true => new Node.Is(Trait.Flag, (int)FlagState.Flagged), false => new Node.Is(Trait.Flag, (int)FlagState.None), _ => null };
            case "importance":
                return value switch
                {
                    "high" => new Node.Is(Trait.Importance, (int)Importance.High), "low" => new Node.Is(Trait.Importance, (int)Importance.Low),
                    "normal" or "medium" => new Node.Is(Trait.Importance, (int)Importance.Normal), _ => null,
                };
            case "category" or "categories": return value.Length > 0 ? new Node.Category(value) : null;
            case "folder": return value.Length > 0 ? new Node.Folder(value) : null;
            case "account": return value.Length > 0 ? new Node.InAccount(value) : null;
            case "received" or "sent":
                return DateWords.Parse(value, context.Now, context.Zone, context.WeekStart, context.MonthFirst) is { } range ? new Node.Between(name == "sent", range.From, range.To) : null;
        }
        return null;
    }

    string NextWord()
    {
        int from = at;
        while (from < text.Length && text[from] == ' ') from++;
        int to = from;
        while (to < text.Length && char.IsLetter(text[to])) to++;
        return to == from ? "" : Folding.Fold(text[from..to]);
    }

    Node? Words(Field field, string typed, bool exact)
    {
        string folded = Folding.Fold(typed); var words = Folding.Words(folded);
        if (words.Length > MaxTerms - terms) { Shortened = true; words = words[..(MaxTerms - terms)]; }
        // Punctuation alone, like the bars in "Cove Energy | AR26", says nothing.
        if (words.Length == 0) return null;
        terms += words.Length;
        return new Node.Text(field, [.. words.Select(w => Stem.Of(w, exact, words.Length == 1))], exact, typed.Trim(), exact || folded.Contains(' ') ? null : folded);
    }

    Node? Count(Node node)
    {
        if (terms < MaxTerms) { terms++; return node; }
        Shortened = true;
        return null;
    }

    void Space() { while (at < text.Length && char.IsWhiteSpace(text[at])) at++; }

    bool Peek(string word) => string.CompareOrdinal(text, at, word, 0, word.Length) == 0
        && (at + word.Length == text.Length || char.IsWhiteSpace(text[at + word.Length]) || text[at + word.Length] is '(' or ')');

    bool Take(string word)
    {
        if (!Peek(word)) return false;
        at += word.Length;
        return true;
    }

    static bool IsQuote(char c) => c is '"' or '\u201C' or '\u201D' or '\u201E' or '\u00AB' or '\u00BB';

    string Quoted(out bool closed)
    {
        int start = ++at;
        while (at < text.Length && !IsQuote(text[at])) at++;
        closed = at < text.Length;
        string phrase = text[start..at];
        if (closed) at++;
        return phrase;
    }

    /// <summary>The words a result should show in context.</summary>
    public static IEnumerable<Node.Text> Shown(Node? node) => node switch
    {
        Node.Text t => [t],
        Node.All all => all.Parts.SelectMany(Shown),
        Node.Either either => either.Parts.SelectMany(Shown),
        _ => [],
    };

    /// <summary>True when the answer depends on message text and not only on headers.</summary>
    public static bool ReadsText(Node? node) => node switch
    {
        Node.Text t => t.Field is Field.Any or Field.Body,
        Node.Not not => ReadsText(not.Inner),
        Node.All all => all.Parts.Any(ReadsText),
        Node.Either either => either.Parts.Any(ReadsText),
        _ => false,
    };

    /// <summary>True when the query names a folder, so it may look inside Deleted Items and Junk too.</summary>
    public static bool NamesFolder(Node? node) => node switch
    {
        Node.Folder => true,
        Node.All all => all.Parts.Any(NamesFolder),
        Node.Either either => either.Parts.Any(NamesFolder),
        _ => false,
    };
}

file static class Letters
{
    public static bool ContainsOnlyLetters(this ReadOnlySpan<char> text)
    {
        foreach (char c in text) if (!char.IsLetter(c)) return false;
        return true;
    }
    public static bool ContainsWord(this ReadOnlySpan<char> text)
    {
        foreach (char c in text) if (char.IsLetterOrDigit(c) || char.IsSurrogate(c)) return true;
        return false;
    }
}

/// <summary>Turns a parsed search into a condition on message m. Values travel as parameters, never as SQL text.</summary>
/// <param name="occurs">Asks whether a full-text table has any row for an expression.</param>
/// <param name="standing">Given for a list that shows one row for an email with copies in several mailboxes. Whether it is unread or flagged is then asked of the copy that stands for it.</param>
internal sealed class SearchSql(List<object?> values, IReadOnlyList<(long Id, string Name, long Account)> folders, IReadOnlyList<(long Id, string Text)> accounts, Func<string, string, bool> occurs, Accounts? standing = null)
{
    /// <summary>More ways than this to write one sentence don't occur in anybody's mail.</summary>
    const int Most = 64;
    readonly Dictionary<(string Table, Stem[] Words, bool Open), string?> together = [];
    public static bool Occurs(Db db, string table, string expression) => db.Number($"SELECT EXISTS(SELECT 1 FROM {table} WHERE {table} MATCH $1)", expression) == 1;

    string State(string column) => standing?.Spoken(column) ?? "m." + column;

    public string Condition(Node node, bool wanted = true) => node switch
    {
        Node.All all => "(" + string.Join(" AND ", all.Parts.Select(p => Condition(p, wanted))) + ")",
        Node.Either either => "(" + string.Join(" OR ", either.Parts.Select(p => Condition(p, wanted))) + ")",
        Node.Not not => "NOT " + Condition(not.Inner, !wanted),
        Node.Text text => Words(text, wanted),
        Node.Is { Trait: Trait.Unread } n => $"{State("unread")}={n.Value}",
        Node.Is { Trait: Trait.Files } n => $"m.files={n.Value}",
        Node.Is { Trait: Trait.Flag } n => $"{State("flag")}={n.Value}",
        Node.Is n => $"m.importance={n.Value}",
        Node.Between b => $"(m.{(b.Sent ? "sent" : "received")} >= {Value(b.From)} AND m.{(b.Sent ? "sent" : "received")} < {Value(b.To)})",
        Node.Category c => $"instr(m.categories, {Value(c.Name)}) > 0",
        Node.Folder f => "m.folder IN (" + string.Join(',', Folders(f.Name)) + ")",
        Node.InAccount a => "m.account IN (" + string.Join(',', accounts.Where(x => x.Text.Contains(a.Name, StringComparison.Ordinal)).Select(x => x.Id)) + ")",
        _ => throw new InvalidOperationException(),
    };

    /// <summary>An exact folder name wins over folders that merely contain the text.</summary>
    IEnumerable<long> Folders(string name)
    {
        var exact = folders.Where(f => f.Name == name).ToArray();
        return (exact.Length > 0 ? exact : folders.Where(f => f.Name.Contains(name, StringComparison.Ordinal))).Select(f => f.Id);
    }

    public string Value(object? value) { values.Add(value); return "$" + values.Count; }

    /// <summary>
    /// Whether an email that was found says it itself, and doesn't only carry it in what it quotes. Its subject, its people and its files are its own.
    /// </summary>
    /// <param name="met">What every email in the answer fulfils anyway needn't be asked again.</param>
    public string Own(Node node, bool met = true) => node switch
    {
        Node.All all => "(" + string.Join(" AND ", all.Parts.Select(p => Own(p, met))) + ")",
        Node.Either either => "(" + string.Join(" OR ", either.Parts.Select(p => Own(p, false))) + ")",
        Node.Text text => Words(text, true, "own"),
        _ => met ? "1" : Condition(node),
    };

    /// <param name="body">The table to ask for the text: all of it, or only what is the email's own.</param>
    string Words(Node.Text t, bool wanted, string body = "words")
    {
        string column = t.Field switch
        {
            Field.Subject => "subject : ", Field.From => "sender : ", Field.To => "recipients : ", Field.Cc => "copied : ", Field.Attachment => "files : ", _ => "",
        };
        // An exclusion takes whole words only. "-art" must not hide "party".
        bool open = !t.Exact && wanted;
        var places = new List<string>();
        if (t.Field != Field.Body && Together("head", t.Words, open) is { } head) places.Add(Match("head", $"{column}({head})"));
        if (t.Field != Field.Body && open && Fragment(t) is { } fragment) places.Add(Match("part", column + "\"" + fragment.Replace("\"", "\"\"") + "\""));
        if (t.Field is Field.Any or Field.Body && Together("words", t.Words, open) is { } text) places.Add(Match(body, text));
        return places.Count == 0 ? "0" : "(" + string.Join(" OR ", places) + ")";
    }

    /// <summary>
    /// The words side by side, for a full-text table. A word that may have others written onto it is looked for in each form that occurs,
    /// and of those only the ones that stand beside the words before them. Null when there are none.
    /// </summary>
    string? Together(string table, Stem[] words, bool open)
    {
        if (together.TryGetValue((table, words, open), out var known)) return known;
        var begun = new List<string> { "" };
        for (int i = 0; i < words.Length && begun.Count > 0; i++)
        {
            var word = words[i]; bool last = i == words.Length - 1, varied = words.Take(i + 1).Any(w => w.Varies);
            string Phrase(string text) => $"\"{text}\"{(last && open ? " *" : "")}";
            var forms = word.Leads.Select(l => l + word.Core).Where(f => !word.Varies || occurs(table, Phrase(f))).ToArray();
            begun = [.. begun.SelectMany(b => forms.Select(f => i == 0 ? f : b + " " + f)).Where(p => i == 0 || !varied || occurs(table, Phrase(p))).Take(Most)];
            if (last) return together[(table, words, open)] = begun.Count == 0 ? null : string.Join(" OR ", begun.Select(Phrase));
        }
        return together[(table, words, open)] = null;
    }

    string Match(string table, string expression) => $"m.id IN (SELECT rowid FROM {table} WHERE {table} MATCH {Value(expression)})";

    /// <summary>The trigram index can only find three characters or more.</summary>
    public static string? Fragment(Node.Text t) => t.Piece is { } piece && piece.EnumerateRunes().Take(3).Count() == 3 ? piece : null;
}

/// <summary>A draft on this computer isn't in the index, so it's searched here with the same rules.</summary>
internal sealed record DraftText(MessageHeader Header, string Account, string Body)
{
    readonly string[] fields =
    [
        "", Folding.Fold(Header.Subject), Folding.Fold(Header.From.ToString()), People(Header.To), People(Header.Cc), Folding.Fold(Body), string.Join('\n', Header.AttachmentNames.Select(Folding.Fold)),
    ];
    static string People(IEnumerable<MailAddress> people) => string.Join('\n', people.Select(p => Folding.Fold(p.ToString())));

    public bool Matches(Node node, bool wanted = true) => node switch
    {
        Node.All all => all.Parts.All(p => Matches(p, wanted)),
        Node.Either either => either.Parts.Any(p => Matches(p, wanted)),
        Node.Not not => !Matches(not.Inner, !wanted),
        Node.Text { Field: Field.Any } t => Enumerable.Range(1, 6).Any(f => Has(f, t, wanted)),
        Node.Text t => Has((int)t.Field, t, wanted),
        Node.Is { Trait: Trait.Files } n => Header.AttachmentNames.Count > 0 == (n.Value == 1),
        Node.Is { Trait: Trait.Importance } n => (int)Header.Importance == n.Value,
        Node.Is n => n.Value == 0,
        Node.Between b => Header.Sent.UtcTicks >= b.From && Header.Sent.UtcTicks < b.To,
        Node.Folder f => "drafts".Contains(f.Name, StringComparison.Ordinal),
        Node.InAccount a => Account.Contains(a.Name, StringComparison.Ordinal),
        _ => false,
    };

    bool Has(int field, Node.Text t, bool wanted) =>
        Folding.Find(fields[field], t.Words, !t.Exact && wanted) != null
        || (field != (int)Field.Body && !t.Exact && wanted && SearchSql.Fragment(t) is { } part && fields[field].Contains(part, StringComparison.Ordinal));
}

/// <summary>A line of the original text around the first match.</summary>
internal static class Snippets
{
    const int Before = 40, After = 120, Window = 16_000;

    public static string? Around(string original, IReadOnlyList<Node.Text> terms)
    {
        // Words that stand together may begin in one window and end in the next.
        int overlap = Math.Clamp(3 * terms.Max(t => t.Words.Sum(w => w.Core.Length + 8)), 400, Window / 2);
        for (int start = 0; start < original.Length; start += Window - overlap)
        {
            var (folded, map) = Folding.FoldWithMap(original, start, Math.Min(Window, original.Length - start));
            foreach (var term in terms)
                if (Folding.Find(folded, term.Words, !term.Exact) is { } hit) return Cut(original, map[hit.Start], Folding.After(original, map[hit.End - 1]));
        }
        return null;
    }

    static string Cut(string text, int start, int end)
    {
        int from = Edge(text, Math.Max(0, start - Before), start), to = Math.Min(text.Length, end + After);
        if (to < text.Length)
        {
            int space = text.LastIndexOfAny([' ', '\n', '\t'], to - 1, to - end);
            if (space > end) to = space;
            else if (char.IsLowSurrogate(text[to])) to--;
        }
        var line = new StringBuilder(to - from + 2);
        if (from > 0) line.Append('…');
        foreach (char c in text.AsSpan(from, to - from))
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) line.Append(c);
            else if (line.Length > 0 && line[^1] is not (' ' or '…')) line.Append(' ');
        if (to < text.Length) line.Append('…');
        return line.ToString().Trim();
    }

    /// <summary>Moves forward to the start of a word, but never past the match.</summary>
    static int Edge(string text, int from, int match)
    {
        if (from == 0) return 0;
        for (int i = from; i < match; i++) if (char.IsWhiteSpace(text[i])) return i + 1;
        return char.IsLowSurrogate(text[from]) ? from - 1 : from;
    }
}
