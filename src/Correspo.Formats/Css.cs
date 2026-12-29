using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;

namespace Correspo.Formats;

readonly record struct Declaration(string Name, string Value, bool Important = false);

/// <summary>Just enough CSS to read a style attribute and to move style-block rules onto the elements they match.</summary>
static class Css
{
    /// <summary>
    /// Splits a declaration list. Comments are removed and escapes decoded, so later checks see what a browser would see.
    /// A declaration that can't be read unambiguously is dropped.
    /// </summary>
    public static List<Declaration> Declarations(string css)
    {
        var found = new List<Declaration>();
        var text = new StringBuilder();
        int colon = -1, depth = 0;
        char quote = '\0';
        bool bad = false;
        void Finish()
        {
            if (!bad && quote == '\0' && depth == 0 && colon > 0)
            {
                string name = text.ToString(0, colon).Trim().ToLowerInvariant(), value = text.ToString(colon + 1, text.Length - colon - 1).Trim();
                int bang = value.LastIndexOf('!');
                bool important = bang >= 0 && value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase);
                if (important) value = value[..bang].TrimEnd();
                if (value.Length > 0 && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')) found.Add(new(name, value, important));
            }
            text.Clear(); colon = -1; depth = 0; quote = '\0'; bad = false;
        }
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '\\')
            {
                int start = ++i, code = 0;
                while (i < css.Length && i - start < 6 && char.IsAsciiHexDigit(css[i])) code = code * 16 + Convert.ToInt32(css[i++].ToString(), 16);
                if (i > start) { if (i < css.Length && css[i] is ' ' or '\t' or '\n') i++; i--; }
                else if (i < css.Length) code = css[i];
                if (code is < 32 or > 0x10FFFF or (>= 0xD800 and < 0xE000) || "\"'();:{}\\/<>".Contains((char)Math.Min(code, 0xFFFF))) bad = true;
                else text.Append(char.ConvertFromUtf32(code));
            }
            else if (quote != '\0')
            {
                if (c is '\n' or '\r') bad = true;
                if (c == quote) quote = '\0';
                text.Append(c);
            }
            else if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? css.Length : end + 1;
                text.Append(' ');
            }
            else if (c == ';' && depth == 0) Finish();
            else
            {
                if (c is '"' or '\'') quote = c;
                else if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ':' && colon < 0) colon = text.Length;
                else if (c is '{' or '}') bad = true;
                if (depth < 0) { bad = true; depth = 0; }
                text.Append(char.IsWhiteSpace(c) && c != '\u00A0' ? ' ' : c);
            }
        }
        Finish();
        return found;
    }

    public static string Format(IEnumerable<Declaration> declarations) => string.Join(";", declarations.Select(d => d.Name + ":" + d.Value));

    /// <summary>Points from a CSS length, or null when it is relative or unreadable.</summary>
    public static double? Points(string? value)
    {
        value = value?.Trim().ToLowerInvariant() ?? "";
        int end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || value[end] is '.' or '-' or '+')) end++;
        if (!double.TryParse(value.AsSpan(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return null;
        return value[end..].Trim() switch
        {
            "pt" => number, "px" => number * .75, "in" => number * 72, "cm" => number * 72 / 2.54, "mm" => number * 7.2 / 2.54, "pc" => number * 12,
            "" when number == 0 => 0, _ => null
        };
    }
}

/// <summary>The rules of a document's style blocks that apply to an ordinary screen, plus Word's list definitions.</summary>
sealed partial class StyleSheet
{
    sealed record Rule(string Selectors, List<Declaration> Declarations);
    readonly List<Rule> rules = [];
    readonly CssSelectorParser parser = new();

    /// <summary>Word's @list blocks by name, for example "l0:level1".</summary>
    public Dictionary<string, List<Declaration>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static StyleSheet From(IDocument document)
    {
        var sheet = new StyleSheet();
        foreach (var style in document.QuerySelectorAll("style"))
            if (Applies(style.GetAttribute("media") ?? "") && style.GetAttribute("type") is null or "" or "text/css") sheet.Read(style.TextContent, 0);
        return sheet;
    }

    static bool Applies(string media) => media.ToLowerInvariant().Replace("only ", "").Split(',').Any(m => m.Trim() is "" or "screen" or "all");

    void Read(string css, int depth)
    {
        int at = 0;
        while (at < css.Length)
        {
            int end = Scan(css, at, "{;", out char stop);
            string head = Clean(css[at..end]);
            at = end + 1;
            if (stop == '\0') return;
            if (stop == ';') continue;
            int close = Block(css, at);
            string body = css[at..close];
            at = close + 1;
            if (head.StartsWith("@media", StringComparison.OrdinalIgnoreCase)) { if (depth < 4 && Applies(head[6..])) Read(body, depth + 1); }
            else if (head.StartsWith("@list ", StringComparison.OrdinalIgnoreCase)) Lists[head[6..].Trim()] = Css.Declarations(body);
            else if (!head.StartsWith('@') && head.Length is > 0 and < 4000)
            {
                // Of a property a rule names many times only the last counts, so no rule can be longer than there are properties.
                var kept = Cascade(Css.Declarations(body).Where(d => Presentation.Allowed(d.Name) || d.Name is "mso-list" or "mso-special-format").OrderBy(d => d.Important)).ToList();
                if (kept.Count > 0) rules.Add(new(head, kept));
            }
        }
    }

    static string Clean(string head) => Comments().Replace(head, " ").Trim();
    [GeneratedRegex(@"/\*.*?(?:\*/|$)|<!--|-->", RegexOptions.Singleline)] private static partial Regex Comments();

    /// <summary>Index of the first of <paramref name="stops"/> outside strings and comments.</summary>
    static int Scan(string css, int at, string stops, out char stop)
    {
        for (char quote = '\0'; at < css.Length; at++)
        {
            char c = css[at];
            if (c == '\\') at++;
            else if (quote != '\0') { if (c == quote || c == '\n') quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '/' && at + 1 < css.Length && css[at + 1] == '*') { at = css.IndexOf("*/", at + 2, StringComparison.Ordinal); if (at < 0) break; at++; }
            else if (stops.Contains(c)) { stop = c; return at; }
        }
        stop = '\0';
        return css.Length;
    }

    static int Block(string css, int at)
    {
        for (int depth = 1; ; at++)
        {
            at = Scan(css, at, "{}", out char stop);
            if (stop == '\0') return css.Length;
            depth += stop == '{' ? 1 : -1;
            if (depth == 0) return at;
        }
    }

    readonly record struct Hit(Priority Weight, int Order, List<Declaration> Declarations);

    /// <summary>Writes the cascaded result into each element's style attribute, with the element's own style on top.</summary>
    public void Inline(IDocument document)
    {
        if (rules.Count == 0) return;
        var all = document.All.ToArray();
        var classes = new Dictionary<string, List<IElement>>(StringComparer.OrdinalIgnoreCase);
        var tags = new Dictionary<string, List<IElement>>(StringComparer.OrdinalIgnoreCase);
        static void Index(Dictionary<string, List<IElement>> map, string key, IElement element)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(element);
        }
        foreach (var element in all)
        {
            Index(tags, element.LocalName, element);
            if (element.GetAttribute("class") is { Length: > 0 } own) foreach (var name in own.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct()) Index(classes, name, element);
        }
        var hits = new Dictionary<IElement, List<Hit>>();
        // A hostile sheet can pair thousands of rules with thousands of elements, so the work is bounded: what is compared, and what is written afterwards.
        long budget = 4_000_000, lines = 12_000_000, deadline = Environment.TickCount64 + 3000;
        for (int order = 0; order < rules.Count && budget > 0 && lines > 0; order++)
            foreach (var part in rules[order].Selectors.Split(','))
            {
                var text = part.Trim().Replace(":link", "[href]", StringComparison.OrdinalIgnoreCase);
                if (text.Length == 0 || text.Contains(':') && !text.Contains("\\:") && !text.Contains("-child") && !text.Contains(":not(")) continue;
                if (Matcher(text) is not { } selector) continue;
                var last = text[(text.LastIndexOfAny([' ', '>', '+', '~']) + 1)..];
                IReadOnlyList<IElement> candidates = all;
                if (!last.Contains('[') && !last.Contains('(') && !last.Contains(']') && !last.Contains(')'))
                {
                    int dot = last.IndexOf('.');
                    string key = dot >= 0 ? new string(last.Skip(dot + 1).TakeWhile(c => c is not ('.' or '#' or ':')).ToArray()) : last;
                    if (dot >= 0) candidates = classes.GetValueOrDefault(key) ?? [];
                    else if (key.Length > 0 && key.All(char.IsAsciiLetterOrDigit)) candidates = tags.GetValueOrDefault(key) ?? [];
                }
                budget -= candidates.Count;
                foreach (var element in candidates)
                    if (Environment.TickCount64 > deadline) { budget = 0; break; }
                    else if (selector.Match(element))
                    {
                        if (!hits.TryGetValue(element, out var list)) hits[element] = list = [];
                        list.Add(new(selector.Weight, order, rules[order].Declarations)); lines -= rules[order].Declarations.Count;
                    }
            }
        foreach (var (element, list) in hits)
        {
            Patience.Check();
            list.Sort((a, b) => a.Weight.CompareTo(b.Weight) is var c and not 0 ? c : a.Order.CompareTo(b.Order));
            var own = Css.Declarations(element.GetAttribute("style") ?? "");
            var sheet = list.SelectMany(h => h.Declarations).ToList();
            element.SetAttribute("style", Css.Format(Cascade(sheet.Where(d => !d.Important).Concat(own.Where(d => !d.Important))
                .Concat(sheet.Where(d => d.Important)).Concat(own.Where(d => d.Important)))));
        }
    }

    sealed record Selector(Priority Weight, Func<IElement, bool> Match);

    /// <summary>
    /// Finds the nearest matching ancestor for each step of "a b c". Trying every combination, as a general matcher does, takes
    /// practically for ever on a deep document with a hostile selector.
    /// </summary>
    Selector? Matcher(string text)
    {
        if (Parse(text) is not { } whole) return null;
        if (text.AsSpan().IndexOfAny("[]()>+~") >= 0)
            return Joined().Replace(text, "$1").Count(c => c is ' ' or '~') > 2 ? null : new(whole.Specificity, e => whole.Match(e, null));
        var steps = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Parse).ToArray();
        if (steps.Any(step => step == null)) return null;
        return new(whole.Specificity, element =>
        {
            if (!steps[^1]!.Match(element, null)) return false;
            int left = steps.Length - 2;
            for (var above = element.ParentElement; left >= 0 && above != null; above = above.ParentElement) if (steps[left]!.Match(above, null)) left--;
            return left < 0;
        });
    }

    [GeneratedRegex(@"\s*([>+~])\s*")] private static partial Regex Joined();

    ISelector? Parse(string text)
    {
        try { return parser.ParseSelector(text); }
        catch (DomException) { return null; }
    }

    /// <summary>Later declarations win. The winner moves to the end so a shorthand still overrides an earlier longhand.</summary>
    static IEnumerable<Declaration> Cascade(IEnumerable<Declaration> ordered)
    {
        var kept = new List<Declaration>();
        var seen = new HashSet<string>();
        foreach (var d in ordered.Reverse()) if (seen.Add(d.Name)) kept.Add(d);
        kept.Reverse();
        return kept;
    }
}
