using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Correspo.Formats;

/// <summary>
/// Turns clipboard HTML into something an email can carry. Office writes lists as indented paragraphs and keeps its formatting in a style block
/// outside the copied fragment, so the whole context is read before the fragment is cut out.
/// </summary>
static partial class Paste
{
    [GeneratedRegex(@"^(StartHTML|EndHTML|StartFragment|EndFragment):\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Offsets();
    [GeneratedRegex(@"^\s*<(td|th|tr|tbody|thead|tfoot|col|colgroup|li)\b", RegexOptions.IgnoreCase)] private static partial Regex Orphan();
    [GeneratedRegex(@"\bl(\d+)\s+level(\d+)(?:\s+lfo(\d+))?", RegexOptions.IgnoreCase)] private static partial Regex WordList();
    const string Start = "StartFragment", End = "EndFragment";

    public static string Clean(string clipboard, PasteMode mode)
    {
        if (string.IsNullOrWhiteSpace(clipboard)) return "";
        using var document = MailHtml.Parse(Context(clipboard));
        if (document.Body is not { } body) return "";
        KeepFragment(body);
        if (mode == PasteMode.TextOnly)
        {
            Lists(document, new StyleSheet());
            var text = PlainText.FromHtml(body.InnerHtml);
            return text.Contains('\n') ? PlainText.ToHtml(text) : Line(text);
        }
        var sheet = StyleSheet.From(document);
        sheet.Inline(document);
        foreach (var style in document.QuerySelectorAll("style")) style.Remove();
        Lists(document, sheet);
        // The page the text came from doesn't colour or size the message it lands in.
        foreach (var attribute in body.Attributes.ToArray()) if (attribute.Name != "dir") body.RemoveAttribute(attribute.Name);
        document.DocumentElement.RemoveAttribute("style");
        MailHtml.Clean(document, null, own: true);
        // Text copied out of an answer is no quoted email any more, unless the whole of one was copied. With that mark it would count as somebody else's words.
        foreach (var quoted in body.QuerySelectorAll("." + Quotation.Marker).ToArray()) if (!quoted.TextContent.TrimStart().StartsWith("From:", StringComparison.Ordinal)) { quoted.RemoveAttribute("class"); quoted.RemoveAttribute("data-source"); }
        if (mode == PasteMode.Merge) Merge(document, body);
        Tidy(body);
        return body.InnerHtml.Trim('\r', '\n', ' ');
    }

    static string Line(string text)
    {
        var html = new StringBuilder();
        PlainText.Escape(html, text, true);
        return html.ToString();
    }

    // ---- The clipboard container ----

    /// <summary>The markup inside a CF_HTML payload, with its fragment marked by comments. Header offsets count UTF-8 bytes, not characters.</summary>
    static string Context(string clipboard)
    {
        if (!clipboard.TrimStart().StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) return Wrapped(clipboard);
        int markup = clipboard.IndexOf('<');
        if (markup < 0) return "";
        var offsets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Offsets().Matches(clipboard[..markup])) if (int.TryParse(m.Groups[2].Value, out int n)) offsets[m.Groups[1].Value] = n;
        var bytes = Encoding.UTF8.GetBytes(clipboard);
        string Slice(int from, int to) => from >= 0 && to >= from && to <= bytes.Length ? Encoding.UTF8.GetString(bytes, from, to - from) : "";
        int At(string name) => offsets.GetValueOrDefault(name, -1);
        var context = Slice(At("StartHTML"), At("EndHTML"));
        if (!context.Contains('<')) context = clipboard[markup..];
        if (context.Contains("<!--" + Start, StringComparison.Ordinal) || context.Contains("<!-- " + Start, StringComparison.Ordinal)) return context;
        int from = At(Start), to = At(End), first = At("StartHTML"), last = At("EndHTML");
        if (first >= 0 && from >= first && to >= from && last >= to) return Slice(first, from) + "<!--" + Start + "-->" + Slice(from, to) + "<!--" + End + "-->" + Slice(to, last);
        return Slice(from, to) is { Length: > 0 } fragment ? Wrapped(fragment) : context;
    }

    /// <summary>A parser drops cells, rows and items that lost their container, so they get one back.</summary>
    static string Wrapped(string fragment) => Orphan().Match(fragment.Replace("<!--" + Start + "-->", "")) is not { Success: true } orphan ? fragment : orphan.Groups[1].Value.ToLowerInvariant() switch
    {
        "td" or "th" => "<table style=\"border-collapse:collapse\"><tr>" + fragment + "</tr></table>",
        "li" => "<ul>" + fragment + "</ul>",
        _ => "<table style=\"border-collapse:collapse\">" + fragment + "</table>"
    };

    /// <summary>Drops what lies outside the fragment but keeps the elements around it, which is how Excel's table survives.</summary>
    static void KeepFragment(IElement body)
    {
        INode? start = null, end = null;
        // Markers outside the body enclose all of it. An end before the start is a broken payload, so it doesn't count.
        foreach (var comment in body.Descendants<IComment>())
            if (comment.Data.Trim() == Start) { start ??= comment; end = null; }
            else if (comment.Data.Trim() == End) end = comment;
        for (var at = start; at != null && at != body; at = at.Parent)
            foreach (var before in at.Parent!.ChildNodes.TakeWhile(n => n != at).ToArray())
                // Column widths sit in front of the rows that were copied.
                if (before is not IElement { LocalName: "col" or "colgroup" or "style" }) at.Parent!.RemoveChild(before);
        for (var at = end; at != null && at != body; at = at.Parent)
            while (at.NextSibling is { } after) at.Parent!.RemoveChild(after);
    }

    // ---- Office lists ----

    /// <param name="Marker">The number or bullet as the source printed it.</param>
    sealed record Item(IElement Element, string Key, int Level, bool Ordered, string Type, int? Number, int First);
    sealed class Level(IElement list, string key, bool ordered, int next) { public IElement List => list; public string Key => key; public bool Ordered => ordered; public int Next = next; }

    static string StyleOf(IElement e, string name) => Css.Declarations(e.GetAttribute("style") ?? "").LastOrDefault(d => d.Name == name).Value ?? "";
    static bool Mentions(IElement e, string text) => e.GetAttribute("style")?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;

    static void Lists(IDocument document, StyleSheet sheet)
    {
        var stack = new List<Level>();
        // Word numbers each list by its override id, and carries on counting after ordinary paragraphs in between.
        var counters = new Dictionary<(string Key, int Level), int>();
        INode? previous = null;
        foreach (var element in document.QuerySelectorAll("p,h1,h2,h3,h4,h5,h6,div").ToArray())
        {
            if (ReadItem(element, sheet) is not { } item) continue;
            if (stack.Count > 0 && Follower(previous!) != element) stack.Clear();
            while (stack.Count > item.Level) stack.RemoveAt(stack.Count - 1);
            if (stack.Count == item.Level && (stack[^1].Key != item.Key || stack[^1].Ordered != item.Ordered)) stack.RemoveAt(stack.Count - 1);

            foreach (var deeper in counters.Keys.Where(k => k.Key == item.Key && k.Level > item.Level).ToArray()) counters.Remove(deeper);
            int number = item.Number ?? (counters.TryGetValue((item.Key, item.Level), out int last) ? last + 1 : item.First);
            counters[(item.Key, item.Level)] = number;

            while (stack.Count < item.Level)
            {
                bool own = stack.Count == item.Level - 1;
                var list = document.CreateElement(item.Ordered ? "ol" : "ul");
                if (own && item.Ordered && number != 1) list.SetAttribute("start", number.ToString(CultureInfo.InvariantCulture));
                if (own && item.Type.Length == 1) list.SetAttribute("type", item.Type);
                // The paragraphs carry the spacing, so the list adds none.
                list.SetAttribute("style", "margin-top:0;margin-bottom:0" + (own && item.Type.Length > 1 ? ";list-style-type:" + item.Type : ""));
                if (element.GetAttribute("dir") is { Length: > 0 } dir) list.SetAttribute("dir", dir.ToLowerInvariant());
                if (stack.Count == 0) { element.Parent!.InsertBefore(list, element); previous = list; }
                else
                {
                    var parent = stack[^1].List;
                    if (parent.LastElementChild is not { } holder)
                    {
                        holder = document.CreateElement("li");
                        holder.SetAttribute("style", "list-style-type:none");
                        parent.AppendChild(holder);
                    }
                    holder.AppendChild(list);
                }
                stack.Add(new(list, item.Key, item.Ordered, own ? number : 1));
            }

            var level = stack[^1];
            var li = document.CreateElement("li");
            if (item.Ordered && number != level.Next) li.SetAttribute("value", number.ToString(CultureInfo.InvariantCulture));
            level.Next = number + 1;
            // The list supplies the indent now. Everything else about the paragraph still applies.
            var style = Css.Declarations(element.GetAttribute("style") ?? "").Where(d => d.Name is not ("text-indent" or "margin" or "margin-left" or "margin-right" or "mso-list")).ToList();
            if (element.GetAttribute("dir") is { Length: > 0 } side && !string.Equals(side, level.List.GetAttribute("dir") ?? "ltr", StringComparison.OrdinalIgnoreCase)) li.SetAttribute("dir", side.ToLowerInvariant());
            if (element.LocalName is "p" or "div")
            {
                if (style.Count > 0) li.SetAttribute("style", Css.Format(style));
                while (element.FirstChild is { } child) li.AppendChild(child);
                element.Remove();
            }
            else
            {
                element.SetAttribute("style", Css.Format(style));
                li.AppendChild(element);
            }
            level.List.AppendChild(li);
        }
    }

    /// <summary>The next thing the reader sees, ignoring white space and Office comments.</summary>
    static INode? Follower(INode node)
    {
        var next = node.NextSibling;
        while (next is IComment || next is IText text && string.IsNullOrWhiteSpace(text.Data)) next = next!.NextSibling;
        return next;
    }

    static Item? ReadItem(IElement element, StyleSheet sheet)
    {
        if (WordList().Match(StyleOf(element, "mso-list")) is { Success: true } word)
        {
            int level = Math.Clamp(int.TryParse(word.Groups[2].Value, out int n) ? n : 1, 1, 9);
            string marker = "";
            foreach (var ignored in element.QuerySelectorAll("span").Where(s => Mentions(s, "mso-list") && StyleOf(s, "mso-list").Equals("ignore", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                marker += ignored.TextContent;
                INode at = ignored;
                while (at.Parent is IElement { LocalName: "span" or "b" or "i" } parent && parent != element && string.IsNullOrWhiteSpace(parent.TextContent.Replace(ignored.TextContent, ""))) at = parent;
                at.Parent?.RemoveChild(at);
            }
            var rule = sheet.Lists.GetValueOrDefault($"l{word.Groups[1].Value}:level{level}") ?? [];
            string Rule(string name) => rule.LastOrDefault(d => d.Name == name).Value?.ToLowerInvariant() ?? "";
            var format = Rule("mso-level-number-format");
            string type = format switch
            {
                "alpha-lower" => "a", "alpha-upper" => "A", "roman-lower" => "i", "roman-upper" => "I", "bullet" or "image" => Bullet(marker), "" => Guess(marker), _ => "1"
            };
            bool ordered = type.Length == 1;
            return new(element, word.Groups[1].Value + "/" + word.Groups[3].Value, level, ordered, type == "1" ? "" : type,
                ordered ? ListNumber.Read(marker, type) : null, int.TryParse(Rule("mso-level-start-at"), out int first) ? first : 1);
        }
        // PowerPoint marks only the bullet itself and shows depth by indentation.
        if (element.LocalName != "span" && element.QuerySelectorAll("span").FirstOrDefault(s => Mentions(s, "mso-special-format")) is { } bullet && !element.QuerySelectorAll("p,div").Any(inner => inner.Contains(bullet)))
        {
            bool numbered = Mentions(bullet, "numbullet");
            string marker = bullet.TextContent;
            bullet.Remove();
            int level = Math.Clamp((int)Math.Round((Css.Points(StyleOf(element, "margin-left")) ?? 27) / 36 + .25), 1, 9);
            var type = numbered ? Guess(marker) : "";
            return new(element, "slide", level, numbered, type == "1" ? "" : type.Length == 1 ? type : "", numbered ? ListNumber.Read(marker, type) : null, 1);
        }
        return null;
    }

    /// <summary>Without a list definition, the printed marker shows what kind of list it was.</summary>
    static string Guess(string marker)
    {
        var text = marker.Trim(' ', '\u00A0', '\t', '\r', '\n');
        if (text.Any(char.IsDigit)) return "1";
        var letters = text.Trim('(', ')', '.', '-');
        if (letters.Length == 0 || letters == text && letters.Length == 1) return letters == "o" ? "circle" : "disc";
        if (!letters.All(char.IsAsciiLetter)) return "disc";
        bool upper = char.IsAsciiLetterUpper(letters[0]);
        return letters.Length > 1 || letters is "i" or "I" ? upper ? "I" : "i" : upper ? "A" : "a";
    }

    static string Bullet(string marker) => marker.Trim(' ', '\u00A0', '\t', '\r', '\n') switch { "o" => "circle", "§" or "▪" or "■" or "\uF0A7" => "square", _ => "disc" };

    // ---- After sanitising ----

    static readonly HashSet<string> MergedStyles = ["text-align", "vertical-align", "border", "border-top", "border-right", "border-bottom", "border-left", "border-collapse",
        "width", "padding", "padding-top", "padding-right", "padding-bottom", "padding-left", "list-style-type", "direction"];

    /// <summary>Keeps structure and emphasis, and lets the surrounding message decide font, size, colour and spacing.</summary>
    static void Merge(IDocument document, IElement body)
    {
        foreach (var element in body.QuerySelectorAll("*").ToArray())
        {
            var style = Css.Declarations(element.GetAttribute("style") ?? "");
            string Value(string name) => style.LastOrDefault(d => d.Name == name).Value ?? "";
            string line = Value("text-decoration") + Value("text-decoration-line"), weight = Value("font-weight");
            bool cell = element.LocalName is "table" or "tbody" or "tr" or "td" or "th" or "col";
            if (element.LocalName is "span" or "font" or "a" or "li" or "p" or "div" or "td")
            {
                void Wrap(bool on, string tag)
                {
                    if (!on || element.TextContent.Trim('\u00A0', ' ', '\n', '\r').Length == 0 || element.QuerySelector("p,div,ul,ol,table,li") != null) return;
                    var mark = document.CreateElement(tag);
                    while (element.FirstChild is { } child) mark.AppendChild(child);
                    element.AppendChild(mark);
                }
                Wrap(weight is "bold" or "bolder" || int.TryParse(weight, out int w) && w >= 600, "b");
                Wrap(Value("font-style") is "italic" or "oblique", "i");
                Wrap(line.Contains("underline") && element.LocalName != "a", "u");
                Wrap(line.Contains("line-through"), "s");
                if (!cell) { Wrap(Value("vertical-align") == "super", "sup"); Wrap(Value("vertical-align") == "sub", "sub"); }
            }
            // A bold element can be told not to be bold. Dropping that instruction would turn it bold.
            bool plainBold = element.LocalName is "b" or "strong" && (weight is "normal" or "lighter" || int.TryParse(weight, out int light) && light < 600);
            var kept = style.Where(d => MergedStyles.Contains(d.Name) && (cell || d.Name is "text-align" or "list-style-type" or "direction")).ToList();
            if (kept.Count > 0) element.SetAttribute("style", Css.Format(kept)); else element.RemoveAttribute("style");
            foreach (var name in new[] { "color", "face", "size", "bgcolor", "background" }) if (element.LocalName != "hr") element.RemoveAttribute(name);
            if (plainBold || element.LocalName == "font") Unwrap(element);
        }
    }

    static void Unwrap(IElement element)
    {
        while (element.FirstChild is { } child) element.Parent!.InsertBefore(child, element);
        element.Remove();
    }

    static void Tidy(IElement body)
    {
        // Line breaks between blocks only came from the source file's layout. Between words they are spaces.
        static bool Block(INode? node) => node is null or IElement { LocalName: "p" or "div" or "ul" or "ol" or "table" or "hr" or "blockquote" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" };
        foreach (var holder in body.QuerySelectorAll("ul,ol,table,colgroup,tbody,thead,tfoot,tr").Append(body).ToArray())
            foreach (var gap in holder.ChildNodes.OfType<IText>().Where(t => string.IsNullOrWhiteSpace(t.Data) && t.Data.Contains('\n')
                && (holder != body || Block(t.PreviousSibling) || Block(t.NextSibling))).ToArray()) holder.RemoveChild(gap);
        foreach (var span in body.QuerySelectorAll("span").Reverse().ToArray())
            if (!span.HasChildNodes) span.Remove();
            else if (span.Attributes.Length == 0) Unwrap(span);
    }
}
