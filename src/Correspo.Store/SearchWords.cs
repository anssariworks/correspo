namespace Correspo;

/// <summary>Where a piece of text that is shown comes from, because subject: and attachment: look only there.</summary>
public enum SearchPlace { Subject, Text, File }

/// <summary>
/// The words of a search, for whoever shows what it found: the rows, the open email and the list of subjects. They are read by the
/// same rules as the index is asked by, so what is marked is what was found.
/// </summary>
public sealed class SearchWords
{
    public static readonly SearchWords None = new([]);
    static readonly SearchContext anywhere = new(DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, DayOfWeek.Monday);
    readonly Node[] asked; readonly Node.Text[] terms;

    SearchWords(Node[] asked)
    {
        this.asked = asked; terms = [.. asked.SelectMany(SearchQuery.Shown)];
        InText = [.. terms.Where(t => t.Field is Field.Any or Field.Body).Select(t => t.Exact ? "\"" + t.Typed + "\"" : t.Typed).Distinct(StringComparer.OrdinalIgnoreCase)];
    }
    /// <param name="searches">What is looked for in all mail and what is looked for in the list. Both must be there.</param>
    public static SearchWords Of(params IEnumerable<string> searches) => new([.. searches.Select(s => new SearchQuery(s, anywhere).Root).OfType<Node>()]);

    /// <summary>False while nothing is asked for.</summary>
    public bool Asks => asked.Length > 0;
    /// <summary>False when nothing is looked for that could be marked.</summary>
    public bool Any => terms.Length > 0;
    /// <summary>What to look for in the text of an email, each as it was typed. Words side by side are one piece, and one in quotation marks is meant as it stands.</summary>
    public IReadOnlyList<string> InText { get; }

    /// <summary>Where the words stand in a text, in its own spelling, from the first to the last and never one over another.</summary>
    public IReadOnlyList<(int Start, int End)> In(string text, SearchPlace place)
    {
        var here = terms.Where(t => t.Field == Field.Any || t.Field == place switch { SearchPlace.Subject => Field.Subject, SearchPlace.File => Field.Attachment, _ => Field.Body }).ToArray();
        if (here.Length == 0 || text.Length == 0) return [];
        var (folded, map) = Folding.FoldWithMap(text, 0, text.Length); var found = new List<(int Start, int End)>();
        foreach (var t in here)
        {
            for (int at = 0; Folding.Find(folded, t.Words, !t.Exact, at) is { } hit; at = hit.End) found.Add(hit);
            // Outside the text of an email a part of a word is found as well.
            if (place != SearchPlace.Text && SearchSql.Fragment(t) is { } part) for (int at = 0; (at = folded.IndexOf(part, at, StringComparison.Ordinal)) >= 0; at += part.Length) found.Add((at, at + part.Length));
        }
        var spans = new List<(int Start, int End)>();
        foreach (var (start, end) in found.OrderBy(f => f.Start).ThenByDescending(f => f.End))
        {
            int from = map[start], to = Folding.After(text, map[end - 1]);
            if (spans.Count == 0 || from >= spans[^1].End) spans.Add((from, to)); else if (to > spans[^1].End) spans[^1] = (spans[^1].Start, to);
        }
        return spans;
    }

    /// <summary>True for a subject the search finds by its name. A part of a single word is enough there, however short.</summary>
    public bool Names(string subject)
    {
        if (asked.Length == 0) return true;
        string folded = Folding.Fold(subject);
        bool Holds(Node node, bool wanted) => node switch
        {
            Node.All all => all.Parts.All(p => Holds(p, wanted)), Node.Either either => either.Parts.Any(p => Holds(p, wanted)), Node.Not not => !Holds(not.Inner, !wanted),
            Node.Text { Field: Field.Any or Field.Subject } t => wanted && t.Piece is { } part && folded.Contains(part, StringComparison.Ordinal) || Folding.Find(folded, t.Words, wanted && !t.Exact) != null,
            _ => false,
        };
        return asked.All(a => Holds(a, true));
    }

    /// <summary>One entry of <see cref="InText"/> as a pattern over folded text, for the page that shows the email.</summary>
    public static string Pattern(string typed)
    {
        const string word = @"\p{L}\p{N}\p{Co}"; bool exact = typed.StartsWith('"'); var words = Folding.Words(Folding.Fold(typed));
        return string.Join($"[^{word}]+", words.Select(w => Stem.Of(w, exact, words.Length == 1)).Select(s => (s.Varies ? $"(?:{string.Join('|', s.Leads.OrderByDescending(l => l.Length))})" : "") + s.Core)) + (exact && words.Length > 0 ? $"(?![{word}])" : "");
    }
}
