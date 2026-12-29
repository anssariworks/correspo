using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Correspo.Formats;

/// <summary>Moves between readable text and simple markup. Text always uses a single \n between lines.</summary>
static partial class PlainText
{
    [GeneratedRegex(@"(?<url>\b(?:https?://|www\.)[^\s<>""']+)|(?<mail>\b[\w.+-]{1,64}@[\w-]{1,63}(?:\.[\w-]{1,63}){1,8}\b)", RegexOptions.IgnoreCase)] private static partial Regex Links();
    [GeneratedRegex(@"[ \t\r\n\f]+")] private static partial Regex Space();

    public static bool IsRightToLeft(string text)
    {
        foreach (char c in text)
        {
            if (IsRtlLetter(c)) return true;
            if (char.IsLetter(c)) return false;
        }
        return false;
    }
    public static bool IsRtlLetter(char c) => c is >= '\u0590' and <= '\u08FF' && char.IsLetter(c) || c is >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';

    /// <summary>One block per line, each with its own direction, so Arabic and English lines both read correctly.</summary>
    public static string ToHtml(string text)
    {
        var html = new StringBuilder(text.Length + text.Length / 4);
        foreach (var line in Normalise(text).TrimEnd('\n').Split('\n'))
        {
            html.Append(IsRightToLeft(line) ? "<div dir=\"rtl\">" : "<div>");
            if (string.IsNullOrWhiteSpace(line)) html.Append("<br>");
            else Inline(html, line);
            html.Append("</div>");
        }
        return html.ToString();
    }

    public static string Normalise(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "");

    static void Inline(StringBuilder html, string line)
    {
        int at = 0;
        foreach (Match m in Links().Matches(line))
        {
            var target = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '،', '؛', '؟', '»');
            if (m.Groups["url"].Success && target.Length < 5) continue;
            Escape(html, line.AsSpan(at, m.Index - at), at == 0);
            var address = m.Groups["mail"].Success ? "mailto:" + target : target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + target : target;
            html.Append("<a href=\"").Append(WebUtility.HtmlEncode(address)).Append("\">").Append(WebUtility.HtmlEncode(target)).Append("</a>");
            at = m.Index + target.Length;
        }
        Escape(html, line.AsSpan(at), at == 0);
    }

    /// <summary>Escapes text and keeps runs of spaces and tabs visible.</summary>
    public static void Escape(StringBuilder html, ReadOnlySpan<char> text, bool lineStart)
    {
        for (int i = 0; i < text.Length; i++)
            switch (text[i])
            {
                case '&': html.Append("&amp;"); break;
                case '<': html.Append("&lt;"); break;
                case '>': html.Append("&gt;"); break;
                case '"': html.Append("&quot;"); break;
                case '\u00A0': html.Append("&nbsp;"); break;
                case '\t': html.Append("<span style=\"white-space:pre\">\t</span>"); break;
                case ' ' when i == 0 ? lineStart : text[i - 1] == ' ': html.Append("&nbsp;"); break;
                case < ' ': break;
                default: html.Append(text[i]); break;
            }
    }

    public static string FromHtml(string html, bool addresses = false)
    {
        using var document = MailHtml.Parse(html);
        return FromDocument(document, addresses);
    }
    public static string FromDocument(AngleSharp.Html.Dom.IHtmlDocument document, bool addresses = false) => document.Body is { } body ? new Writer(addresses).Write(body) : "";

    sealed partial class Writer(bool addresses)
    {
        readonly StringBuilder text = new();
        /// <summary>Line breaks owed before the next visible character.</summary>
        int breaks;
        bool space, started;

        [GeneratedRegex(@"(?:^|;)\s*display\s*:\s*none|mso-hide\s*:\s*all", RegexOptions.IgnoreCase)] private static partial Regex Hidden();
        [GeneratedRegex(@"(?:^|;)\s*margin(?:-bottom)?\s*:\s*0", RegexOptions.IgnoreCase)] private static partial Regex Tight();

        public string Write(IElement body)
        {
            Children(body, false, "");
            return string.Join('\n', text.ToString().Split('\n').Select(l => l.TrimEnd(' ', '\u00A0'))).Trim('\n');
        }

        void Break(int lines) => breaks = Math.Max(breaks, lines);

        void Put(string value, string indent)
        {
            if (breaks > 0)
            {
                if (started) text.Append('\n', breaks).Append(indent);
                breaks = 0; space = false;
            }
            // An empty line at the start counts as begun, although nothing stands there yet.
            if (space && text.Length > 0 && text[^1] is not (' ' or '\n' or '\t')) text.Append(' ');
            space = false; started = true;
            text.Append(value);
        }

        void Children(INode node, bool pre, string indent) { foreach (var child in node.ChildNodes) Node(child, pre, indent); }

        void Node(INode node, bool pre, string indent)
        {
            Patience.Check();
            if (node is IText leaf) { Text(leaf.Data, pre, indent); return; }
            if (node is not IElement e) return;
            var style = e.GetAttribute("style") ?? "";
            if (Hidden().IsMatch(style)) return;
            switch (e.LocalName)
            {
                case "script" or "style" or "head" or "title" or "template" or "select" or "textarea" or "object" or "iframe" or "svg" or "math": return;
                case "br": if (!started) return; breaks++; return;
                case "hr": Break(1); Put("----------------------------------------", indent); Break(1); return;
                case "ul" or "ol": List(e, pre, indent); return;
                case "table": Break(1); Table(e, pre, indent); Break(1); return;
                case "p" or "blockquote" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "pre":
                    int gap = e.LocalName == "p" && (Tight().IsMatch(style) || e.ClassName?.StartsWith("Mso", StringComparison.Ordinal) == true) ? 1 : 2;
                    Break(gap); Children(e, pre || e.LocalName == "pre", indent); Break(gap);
                    return;
                case "div" or "section" or "article" or "header" or "footer" or "main" or "aside" or "nav" or "center" or "address" or "dl" or "dt" or "dd" or "li" or "form" or "figure" or "figcaption" or "tr" or "caption":
                    Break(1); Children(e, pre, indent);
                    Break(1);
                    return;
                case "a":
                    int before = text.Length;
                    Children(e, pre, indent);
                    if (addresses && text.Length > before && Urls.Written(e.GetAttribute("href") ?? "") is { } url && !url.StartsWith('#'))
                    {
                        var shown = text.ToString(before, text.Length - before).Trim();
                        var bare = url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? url[7..] : url;
                        if (!shown.TrimEnd('/').Equals(bare.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) text.Append(" <").Append(bare).Append('>');
                    }
                    return;
                default: Children(e, pre || style.Contains("white-space:pre", StringComparison.OrdinalIgnoreCase) || style.Contains("white-space: pre", StringComparison.OrdinalIgnoreCase), indent); return;
            }
        }

        void Text(string data, bool pre, string indent)
        {
            if (data.Length == 0) return;
            if (pre)
            {
                var lines = Normalise(data).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) breaks++;
                    if (lines[i].Length > 0) Put(lines[i], indent);
                }
                return;
            }
            data = Space().Replace(data, " ");
            bool lead = data[0] == ' ', trail = data.Length > 1 && data[^1] == ' ';
            var words = data.Trim(' ');
            if (lead && breaks == 0) space = true;
            if (words.Length == 0) return;
            // A paragraph holding one no-break space is how Word writes an empty line.
            if (words == "\u00A0" && breaks > 0) { Put("", indent); return; }
            Put(words.Replace('\u00A0', ' '), indent);
            space = trail;
        }

        void List(IElement list, bool pre, string indent)
        {
            Break(1);
            bool ordered = list.LocalName == "ol";
            int number = int.TryParse(list.GetAttribute("start"), out var start) ? start : 1;
            var type = list.GetAttribute("type") ?? "";
            var style = list.GetAttribute("style") ?? "";
            foreach (var child in list.ChildNodes)
            {
                if (child is not IElement item) continue;
                if (item.LocalName != "li") { Node(item, pre, indent + "   "); continue; }
                if (int.TryParse(item.GetAttribute("value"), out var set)) number = set;
                // An item that only holds a deeper list is a missing level, not a numbered line.
                bool blank = item.FirstElementChild is { LocalName: "ul" or "ol" } && string.IsNullOrWhiteSpace(item.FirstChild is IText t ? t.Data : "");
                var marker = !ordered ? "• " : ListNumber.Format(blank ? number : number++, type, style) + ". ";
                Break(1);
                if (!blank) Put(marker, indent);
                foreach (var part in item.ChildNodes)
                {
                    // The first block inside an item continues on the marker's line.
                    if (part is IElement { LocalName: "p" or "div" } block && text.Length >= marker.Length && breaks == 0) { Children(block, pre, indent + new string(' ', marker.Length)); Break(1); }
                    else Node(part, pre, indent + new string(' ', marker.Length));
                }
                Break(1);
            }
            Break(1);
        }

        void Table(IElement table, bool pre, string indent)
        {
            foreach (var row in Rows(table))
            {
                Break(1);
                bool first = true;
                foreach (var cell in row.Children.Where(c => c.LocalName is "td" or "th"))
                {
                    if (!first) Put("\t", indent);
                    first = false;
                    var content = new Writer(addresses).Write(cell);
                    // A cell with several lines is part of the page layout, so its lines stay lines.
                    if (content.Length > 0) Put(indent.Length == 0 ? content : content.Replace("\n", "\n" + indent), indent);
                }
            }
        }

        static IEnumerable<IElement> Rows(IElement table)
        {
            foreach (var child in table.Children)
                if (child.LocalName == "tr") yield return child;
                else if (child.LocalName is "tbody" or "thead" or "tfoot") foreach (var row in child.Children.Where(r => r.LocalName == "tr")) yield return row;
        }
    }
}

/// <summary>Converts between list positions and the way they are written.</summary>
static class ListNumber
{
    static readonly (int Value, string Text)[] Numerals = [(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")];

    public static string Format(int number, string type, string style) => type switch
    {
        "a" => Letters(number), "A" => Letters(number).ToUpperInvariant(), "i" => Roman(number), "I" => Roman(number).ToUpperInvariant(),
        _ when style.Contains("lower-alpha") || style.Contains("lower-latin") => Letters(number),
        _ when style.Contains("upper-alpha") || style.Contains("upper-latin") => Letters(number).ToUpperInvariant(),
        _ when style.Contains("lower-roman") => Roman(number),
        _ when style.Contains("upper-roman") => Roman(number).ToUpperInvariant(),
        _ => number.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    static string Letters(int number)
    {
        if (number < 1) return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var text = "";
        for (; number > 0; number = (number - 1) / 26) text = (char)('a' + (number - 1) % 26) + text;
        return text;
    }

    static string Roman(int number)
    {
        if (number is < 1 or > 3999) return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        foreach (var (value, sign) in Numerals) for (; number >= value; number -= value) text.Append(sign);
        return text.ToString();
    }

    /// <summary>Reads the last component of a marker such as "3.", "(b)", "iv)", "1.2.3" or "٣.". Null when it isn't a number.</summary>
    public static int? Read(string marker, string type)
    {
        var part = marker.Trim(' ', '\u00A0', '\t', '.', ')', '(', '-', ':', '\r', '\n').Split('.', '-')[^1].Trim();
        if (part.Length is 0 or > 9) return null;
        if (part.All(char.IsDigit)) return int.TryParse(string.Concat(part.Select(c => (int)char.GetNumericValue(c))), out int n) ? n : null;
        part = part.ToLowerInvariant();
        if (type is "i" or "I")
        {
            int total = 0, at = 0;
            foreach (var (value, sign) in Numerals) while (string.CompareOrdinal(part, at, sign, 0, sign.Length) == 0) { total += value; at += sign.Length; }
            return at == part.Length ? total : null;
        }
        if (type is "a" or "A" && part.Length <= 3 && part.All(char.IsAsciiLetterLower)) return part.Aggregate(0, (sum, c) => sum * 26 + c - 'a' + 1);
        return null;
    }
}
