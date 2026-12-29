using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace Correspo.Formats;

/// <summary>
/// What a person sees of a page: its words and the pictures that stand in it. Taken from the cleaned page and not from its source, where an address can also stand in a comment, a script or a link.
/// The reader, the list of files, an answer and a forward all go by this.
/// </summary>
/// <param name="Text">Its words, as the search and an answer in plain text have them.</param>
/// <param name="Pictures">The content ids of the pictures it shows.</param>
/// <param name="Blank">It shows neither words nor a picture.</param>
sealed record Sight(string Text, IReadOnlySet<string> Pictures, bool Blank)
{
    static readonly IReadOnlySet<string> None = new HashSet<string>();
    /// <summary>With fewer words than this, it is looked up whether a style hides them.</summary>
    const int Few = 400;

    /// <param name="files">Whether the email has pictures that could stand in the page. Only then, and for a page without words, is the longer look needed.</param>
    public static Sight Of(string html, bool files)
    {
        using var document = MailHtml.Parse(html);
        string text = PlainText.FromDocument(document);
        bool few = text.Length < Few;
        if (!few && !files) return new(text, None, false);
        MailHtml.Clean(document, null, own: false);
        if (document.Body is not { } body) return new(text, None, !Words(text));
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool any = false;
        foreach (var (url, element) in Addresses(body))
        {
            if (Hidden(element)) continue;
            any = true;
            if (url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)) ids.Add(Urls.ContentId(url));
        }
        return new(text, ids, few && !any && !Words(PlainText.FromDocument(document)));
    }

    /// <summary>Every picture a cleaned page names, with the element that shows it.</summary>
    static IEnumerable<(string Url, IElement Element)> Addresses(IElement body)
    {
        foreach (var element in body.QuerySelectorAll("img[src],[background],[style*='url(']"))
        {
            Patience.Check();
            if (element.LocalName == "img" && element.GetAttribute("src") is { Length: > 0 } src) yield return (src, element);
            if (element.GetAttribute("background") is { Length: > 0 } back) yield return (back, element);
            foreach (var d in Css.Declarations(element.GetAttribute("style") ?? "")) if (d.Name is "background" or "background-image") foreach (var url in Presentation.Addresses(d.Value)) yield return (url, element);
        }
    }

    /// <summary>A picture nobody sees: taken out of the page, or no larger than a dot, as the pixels are that count who opens an email.</summary>
    static bool Hidden(IElement element)
    {
        if (element.LocalName == "img" && Side(element, "width") is <= 2 && Side(element, "height") is <= 2) return true;
        for (var at = element; at != null; at = at.ParentElement)
            if (at.GetAttribute("style") is { Length: > 0 } style && (style.Contains("none", StringComparison.OrdinalIgnoreCase) || style.Contains("hidden", StringComparison.OrdinalIgnoreCase) || style.Contains("opacity", StringComparison.OrdinalIgnoreCase)))
                foreach (var d in Css.Declarations(style))
                    if (d.Name == "display" && Is(d, "none") || d.Name == "visibility" && Is(d, "hidden") || d.Name == "opacity" && double.TryParse(d.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double share) && share <= 0) return true;
        return false;
        static bool Is(Declaration d, string value) => d.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
    }
    static double? Side(IElement image, string side)
    {
        if (Css.Declarations(image.GetAttribute("style") ?? "").LastOrDefault(d => d.Name == side).Value is { } value) return Css.Points(value) / .75;
        return double.TryParse(image.GetAttribute(side), NumberStyles.Float, CultureInfo.InvariantCulture, out double pixels) ? pixels : null;
    }

    /// <summary>Whether a text holds anything one can see.</summary>
    public static bool Words(string text)
    {
        foreach (char c in text) if (!char.IsWhiteSpace(c) && !char.IsControl(c) && c is not ('\u034F' or '\u2800' or '\u3164') && char.GetUnicodeCategory(c) != UnicodeCategory.Format) return true;
        return false;
    }

    /// <summary>Whether a page shows nothing at all. Most pages are known by their first words.</summary>
    public static bool Empty(string html)
    {
        if (html.Length == 0 || Plain(html, Few).Length >= Few) return html.Length == 0;
        try { using var watch = Patience.Begin(html.Length); return Of(html, false).Blank; } catch (Patience.Over) { return false; }
    }

    /// <summary>The letters and digits of a text, without anything two programs may set differently.</summary>
    static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    /// <summary>Whether everything <paramref name="other"/> says stands in <paramref name="shown"/> as well.</summary>
    public static bool Says(string shown, string other) => Letters(shown).Contains(Letters(other), StringComparison.Ordinal);

    /// <summary>Whether two texts are the same letter in two forms. A plain copy adds the addresses of links and drops what it can't show, so most of the words decide.</summary>
    public static bool Same(string one, string other)
    {
        // A page that is only a picture says nothing that words beside it could repeat.
        if (Letters(one).Length == 0 || Letters(other).Length == 0) return false;
        if (Says(one, other) || Says(other, one)) return true;
        var (few, many) = (Set(one), Set(other)); if (few.Count > many.Count) (few, many) = (many, few);
        return few.Count(many.Contains) >= few.Count * .7;
        static HashSet<string> Set(string text) => new string([.. text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    static readonly HashSet<string> Silent = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "title", "template", "textarea", "select", "svg", "math", "xmp", "noembed", "noframes" };
    static readonly HashSet<string> Lines = new(StringComparer.OrdinalIgnoreCase) { "p", "div", "br", "tr", "li", "table", "ul", "ol", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "blockquote", "pre", "section", "article" };

    /// <summary>The words of a page read from its source in one go. For a page that takes too long to build.</summary>
    /// <param name="enough">Stops once so many letters are found.</param>
    public static string Plain(string html, int enough = int.MaxValue)
    {
        var raw = new StringBuilder();
        for (int at = 0; at < html.Length && raw.Length < enough;)
        {
            int open = html.IndexOf('<', at);
            foreach (char c in html.AsSpan(at, (open < 0 ? html.Length : open) - at)) if (!char.IsWhiteSpace(c) || c == '\u00A0') raw.Append(c); else if (raw.Length > 0 && raw[^1] is not (' ' or '\n')) raw.Append(' ');
            if (open < 0) break;
            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0) { at = After("-->", open + 4); continue; }
            int name = open + 1; bool closes = name < html.Length && html[name] == '/'; if (closes) name++;
            int end = name; while (end < html.Length && char.IsAsciiLetterOrDigit(html[end])) end++;
            if (end == name && !closes && !(name < html.Length && html[name] is '!' or '?')) { raw.Append('<'); at = open + 1; continue; }
            var tag = html[name..Math.Min(end, name + 20)];
            if (!closes && Silent.Contains(tag)) { at = After("</" + tag, end); if (at < html.Length) at = After(">", at); continue; }
            if (Lines.Contains(tag)) { if (raw.Length > 0 && raw[^1] != '\n') raw.Append('\n'); } else if (tag is "td" or "th") raw.Append(' ');
            at = After(">", end);
        }
        return PlainText.Normalise(WebUtility.HtmlDecode(raw.ToString())).Trim();
        int After(string what, int from) => html.IndexOf(what, from, StringComparison.OrdinalIgnoreCase) is >= 0 and var found ? found + what.Length : html.Length;
    }
}
