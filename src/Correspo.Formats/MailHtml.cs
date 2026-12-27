using System.Text;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace Correspo.Formats;

/// <summary>What the reader may show, and a tally of what it withheld. Absent for editing, where references stay as written.</summary>
sealed class ImageRules(bool allowRemote, IReadOnlyDictionary<string, string> parts)
{
    public int Blocked { get; private set; }
    public SortedSet<string> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);
    public Dictionary<string, string> Remote => ids.ToDictionary(p => p.Value, p => p.Key);

    public string? Resolve(string url)
    {
        if (url.StartsWith("cid:", StringComparison.Ordinal)) return parts.GetValueOrDefault(Urls.ContentId(url));
        if (!Urls.IsRemote(url)) return url;
        if (!allowRemote) { Block(url); return null; }
        if (!ids.TryGetValue(url, out var id)) ids[url] = id = "remote-" + (ids.Count + 1);
        return RenderedMessage.PartPrefix + id;
    }

    public void Block(string url)
    {
        Blocked++;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0) Hosts.Add(uri.IdnHost);
    }
}

static partial class Urls
{
    [GeneratedRegex(@"^(https?):[\\/]*|^[\\/]{2,}", RegexOptions.IgnoreCase)] private static partial Regex Web();
    [GeneratedRegex(@"^(mailto|tel|sip):", RegexOptions.IgnoreCase)] private static partial Regex Other();
    [GeneratedRegex(@"^data:image/(png|gif|jpe?g|bmp|webp|x-icon|vnd\.microsoft\.icon)(;[\w=-]+)*;base64,", RegexOptions.IgnoreCase)] private static partial Regex Data();

    public static bool IsRemote(string url) => url.StartsWith("http", StringComparison.Ordinal);
    public static string ContentId(string url) => Uri.UnescapeDataString(url[4..]).Trim('<', '>');

    /// <summary>Removes what a browser ignores inside a URL, so a disguised scheme is judged by what it really is.</summary>
    static string Squash(string url)
    {
        url = url.Trim();
        return url.Any(c => c < ' ') ? new string(url.Where(c => c >= ' ').ToArray()).Trim() : url;
    }

    static string? Remote(string url, Uri? root)
    {
        var web = Web().Match(url);
        if (web.Success) return (web.Groups[1].Success ? web.Groups[1].Value.ToLowerInvariant() : "https") + "://" + url[web.Length..];
        return root != null && !Regex.IsMatch(url, @"^[a-zA-Z][\w+.-]*:") && Uri.TryCreate(root, url, out var whole) && whole.Scheme is "http" or "https" ? whole.AbsoluteUri : null;
    }

    public static string? Link(string url, Uri? root = null)
    {
        url = Squash(url);
        return url.StartsWith('#') || Other().IsMatch(url) ? url : Remote(url, root);
    }

    public static string? Image(string url, Uri? root = null)
    {
        url = Squash(url);
        if (url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)) return "cid:" + url[4..];
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var data = Data().Match(url);
            return data.Success && url.AsSpan(data.Length).IndexOfAnyExcept(Base64) < 0 ? url : null;
        }
        return url.Length == 0 ? null : Remote(url, root);
    }
    static readonly System.Buffers.SearchValues<char> Base64 = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=% ");
}

/// <summary>The CSS a message may use. Anything that could move content over the application's own surface, animate or fetch is left out.</summary>
static partial class Presentation
{
    static readonly HashSet<string> Names = [.. """
        color background background-color background-image background-repeat background-repeat-x background-repeat-y background-attachment
        background-position background-position-x background-position-y background-size background-clip background-origin
        border border-top border-right border-bottom border-left border-color border-style border-width border-collapse border-spacing border-radius
        border-top-color border-right-color border-bottom-color border-left-color border-top-style border-right-style border-bottom-style border-left-style
        border-top-width border-right-width border-bottom-width border-left-width
        border-top-left-radius border-top-right-radius border-bottom-left-radius border-bottom-right-radius
        margin margin-top margin-right margin-bottom margin-left padding padding-top padding-right padding-bottom padding-left
        width height min-width max-width min-height max-height box-sizing display float clear overflow visibility opacity
        font font-family font-size font-style font-weight font-variant font-stretch line-height letter-spacing word-spacing
        text-align text-decoration text-decoration-line text-decoration-color text-decoration-style text-indent text-transform text-shadow
        vertical-align white-space word-break word-wrap overflow-wrap direction unicode-bidi tab-size writing-mode
        list-style list-style-type list-style-position table-layout caption-side empty-cells box-shadow object-fit
        page-break-before page-break-after page-break-inside flex flex-direction flex-wrap justify-content align-items gap
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
    static readonly HashSet<string> Functions = ["rgb", "rgba", "hsl", "hsla", "url", "calc", "min", "max", "clamp",
        "linear-gradient", "radial-gradient", "repeating-linear-gradient", "repeating-radial-gradient"];

    [GeneratedRegex(@"url\(\s*(?:""([^""]*)""|'([^']*)'|([^)]*?))\s*\)", RegexOptions.IgnoreCase)] private static partial Regex Url();
    [GeneratedRegex(@"""[^""]*""|'[^']*'")] private static partial Regex Strings();
    [GeneratedRegex(@"([\w-]*)\(")] private static partial Regex Calls();
    [GeneratedRegex(@"(?:https?:)?//[^\s""')]+", RegexOptions.IgnoreCase)] private static partial Regex Addresses();
    [GeneratedRegex(@"\bwindow(text)?\b", RegexOptions.IgnoreCase)] private static partial Regex SystemColours();

    public static IEnumerable<string> AllNames => Names;
    public static bool Allowed(string name) => Names.Contains(name);

    public static Declaration? Clean(Declaration d, ImageRules? images, Uri? root)
    {
        if (!Allowed(d.Name) || d.Value.AsSpan().ContainsAny('<', '>'))
        {
            if (images != null) foreach (Match m in Addresses().Matches(d.Value)) if (Urls.Image(m.Value) is { } url) images.Resolve(url);
            return null;
        }
        string value = d.Value;
        if (Calls().Matches(Strings().Replace(value, "")).Any(m => !Functions.Contains(m.Groups[1].Value.ToLowerInvariant())))
        {
            if (images != null) foreach (Match m in Addresses().Matches(value)) if (Urls.Image(m.Value) is { } url) images.Resolve(url);
            return null;
        }
        bool picture = d.Name is "background" or "background-image";
        value = Url().Replace(value, m =>
        {
            var url = Urls.Image(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value, root);
            if (url != null && images != null) url = images.Resolve(url);
            return url == null || !picture ? "" : "url(\"" + url.Replace("\"", "%22") + "\")";
        }).Trim();
        if (value.Length == 0) return null;
        if (value.Contains("window", StringComparison.OrdinalIgnoreCase) && !value.Contains("url(")) value = SystemColours().Replace(value, m => m.Groups[1].Success ? "#000000" : "#FFFFFF");
        return d with { Value = value, Important = false };
    }
}

/// <summary>
/// Turns untrusted markup into a presentational subset. Style blocks are moved onto elements first, then this class removes everything
/// that isn't on its lists, and HtmlSanitizer checks the result again with the same lists as an independent gate.
/// </summary>
static partial class MailHtml
{
    /// <summary>Marks structure that Correspo itself reads back, such as quoted history. All other classes are dropped once inlined.</summary>
    public const string ClassPrefix = "correspo-";
    public const string Blank = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    static readonly HashSet<string> Tags = [.. """
        a abbr acronym address area article aside b bdi bdo big blockquote br caption center cite code col colgroup dd del details dfn dir div dl dt em
        figcaption figure font footer h1 h2 h3 h4 h5 h6 header hr i img ins kbd li main map mark menu nav ol p pre q s samp section small span strike
        strong sub summary sup table tbody td tfoot th thead time tr tt u ul var wbr
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
    /// <summary>Removed with everything inside. Other unknown elements are unwrapped, so their text survives.</summary>
    static readonly HashSet<string> Dropped = [.. """
        script style link meta base title head iframe frame frameset object embed applet template noembed noframes xmp plaintext listing
        textarea select option optgroup datalist input canvas audio video source track param portal dialog slot
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
    static readonly HashSet<string> Attributes = [.. """
        style class dir lang title align valign width height border cellpadding cellspacing bgcolor background color face size start type value reversed
        nowrap colspan rowspan span alt src href name usemap shape coords hspace vspace noshade summary clear compact rules frame scope char charoff datetime
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    static readonly HtmlSanitizer Gate = CreateGate();
    static readonly IConfiguration Styles = Configuration.Default.WithCss();

    static HtmlSanitizer CreateGate()
    {
        var gate = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = Tags, AllowedAttributes = Attributes, AllowedCssProperties = new HashSet<string>(Presentation.AllNames),
            AllowedAtRules = new HashSet<AngleSharp.Css.Dom.CssRuleType>(), AllowedClasses = new HashSet<string>(),
            AllowedSchemes = new HashSet<string> { "http", "https", "mailto", "tel", "sip", "cid", "data" },
            UriAttributes = new HashSet<string> { "href", "src", "background" }, AllowDataAttributes = true
        });
        gate.FilterUrl += (_, e) => e.SanitizedUrl = e.Tag?.LocalName is "a" or "area" ? Urls.Link(e.OriginalUrl) : Urls.Image(e.OriginalUrl);
        return gate;
    }

    /// <summary>Nesting is capped by the parser, which keeps every recursive walk over the tree within a small stack.</summary>
    public static IHtmlDocument Parse(string html) =>
        new HtmlParser(new HtmlParserOptions { IsScripting = false, MaximumDepth = 400 }, BrowsingContext.New(Styles)).ParseDocument(html);

    public static string Fragment(string html)
    {
        using var document = Parse(html);
        return Fragment(document);
    }

    public static string Fragment(IHtmlDocument document)
    {
        Clean(document, null);
        return document.Body?.InnerHtml ?? "";
    }

    /// <summary>Sanitises in place. Only the inside of the body is safe to use afterwards.</summary>
    public static void Clean(IHtmlDocument document, ImageRules? images)
    {
        StyleSheet.From(document).Inline(document);
        if (document.Body is not { } body) return;
        var root = document.QuerySelector("base[href]")?.GetAttribute("href") is { } href && Uri.TryCreate(href.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" ? uri : null;
        CarryBody(document, body);
        Strip(body, images, root);
        Gate.SanitizeDom(document, body);
        foreach (var element in body.QuerySelectorAll("[style*='rgba(']")) element.SetAttribute("style", Opaque().Replace(element.GetAttribute("style")!, HexColour));
    }

    [GeneratedRegex(@"rgba\((\d{1,3}), (\d{1,3}), (\d{1,3}), 1\)")] private static partial Regex Opaque();
    /// <summary>Classic Outlook doesn't understand rgba(), so opaque colours go back to the form it does.</summary>
    static string HexColour(Match m) => $"#{byte.Parse(m.Groups[1].Value):X2}{byte.Parse(m.Groups[2].Value):X2}{byte.Parse(m.Groups[3].Value):X2}";

    [GeneratedRegex("^(?:[0-9a-f]{3}|[0-9a-f]{6})$", RegexOptions.IgnoreCase)] private static partial Regex BareHex();
    static string? AttributeColour(string? value) => string.IsNullOrWhiteSpace(value) ? null : BareHex().IsMatch(value.Trim()) ? "#" + value.Trim() : value.Trim();

    /// <summary>Body-level direction, colours and font move to a wrapper, because only the inside of the body is kept.</summary>
    static void CarryBody(IHtmlDocument document, IHtmlElement body)
    {
        var html = document.DocumentElement;
        var style = new List<Declaration>();
        if (AttributeColour(body.GetAttribute("bgcolor")) is { } back) style.Add(new("background-color", back));
        if (AttributeColour(body.GetAttribute("text")) is { } text) style.Add(new("color", text));
        if (body.GetAttribute("background") is { Length: > 0 } picture) style.Add(new("background-image", "url(\"" + picture.Replace("\"", "%22") + "\")"));
        foreach (var source in new[] { html, body })
            style.AddRange(Css.Declarations(source.GetAttribute("style") ?? "").Where(d => !(d.Name.StartsWith("margin", StringComparison.Ordinal)
                || d.Name is "width" or "height" or "min-width" or "min-height" or "max-width" or "max-height" or "overflow" or "display" or "float")));
        if (AttributeColour(body.GetAttribute("link")) is { } link)
            foreach (var a in body.QuerySelectorAll("a[href]"))
                if (a.GetAttribute("style") is var own && !Css.Declarations(own ?? "").Any(d => d.Name == "color")) a.SetAttribute("style", "color:" + link + ";" + own);
        string? dir = body.GetAttribute("dir") ?? html.GetAttribute("dir"), lang = body.GetAttribute("lang") ?? html.GetAttribute("lang");
        if (style.Count == 0 && string.IsNullOrWhiteSpace(dir) && string.IsNullOrWhiteSpace(lang)) return;
        var wrapper = document.CreateElement("div");
        if (!string.IsNullOrWhiteSpace(dir)) wrapper.SetAttribute("dir", dir.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(lang)) wrapper.SetAttribute("lang", lang.Trim());
        if (style.Count > 0) wrapper.SetAttribute("style", Css.Format(style));
        while (body.FirstChild is { } child) wrapper.AppendChild(child);
        body.AppendChild(wrapper);
    }

    static void Strip(IElement body, ImageRules? images, Uri? root)
    {
        var pending = new Stack<INode>();
        void Children(INode parent) { for (int i = parent.ChildNodes.Length - 1; i >= 0; i--) pending.Push(parent.ChildNodes[i]); }
        Children(body);
        while (pending.TryPop(out var node))
        {
            if (node is IText) continue;
            if (node is not IElement element) { node.Parent?.RemoveChild(node); continue; }
            var name = element.LocalName;
            if (name == "video" && element.GetAttribute("poster") is { Length: > 0 } poster)
            {
                var still = element.Owner!.CreateElement("img");
                still.SetAttribute("src", poster);
                foreach (var size in new[] { "width", "height" }) if (element.GetAttribute(size) is { } value) still.SetAttribute(size, value);
                element.Parent!.ReplaceChild(still, element);
                pending.Push(still);
            }
            else if (Dropped.Contains(name) || element.NamespaceUri != "http://www.w3.org/1999/xhtml")
            {
                if (images != null)
                    foreach (var lost in element.QuerySelectorAll("[srcset],[src]").Prepend(element).Where(e => e.LocalName is "source" or "img" or "input" or "image"))
                        if (First(lost, root) is { } url) images.Resolve(url);
                element.Remove();
            }
            else if (!Tags.Contains(name))
            {
                Children(element);
                while (element.FirstChild is { } child) element.Parent!.InsertBefore(child, element);
                element.Remove();
            }
            else
            {
                if (Filter(element, images, root)) Children(element);
                else element.Remove();
            }
        }
    }

    /// <summary>The address an image would load. A srcset only offers sharper versions, so its first entry stands in when src is missing.</summary>
    static string? First(IElement image, Uri? root)
    {
        if (image.GetAttribute("src") is { } src && Urls.Image(src, root) is { } url) return url;
        return image.GetAttribute("srcset")?.Split(',').Select(c => c.Trim().Split(' ')[0]).Select(c => Urls.Image(c, root)).FirstOrDefault(c => c != null);
    }

    /// <summary>False when the element should go.</summary>
    static bool Filter(IElement element, ImageRules? images, Uri? root)
    {
        var name = element.LocalName;
        foreach (var attribute in element.Attributes.ToArray())
        {
            string key = attribute.Name;
            string? value = attribute.Value;
            if (key == "class") value = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(c => c.StartsWith(ClassPrefix, StringComparison.Ordinal))) is { Length: > 0 } own ? own : null;
            else if (key == "href") value = name is "a" or "area" ? Urls.Link(value, root) : null;
            else if (key == "name") value = name is "a" or "map" ? value : null;
            else if (key == "style") value = Css.Format(Css.Declarations(value).Select(d => Presentation.Clean(d, images, root)).OfType<Declaration>()) is { Length: > 0 } css ? css : null;
            else if (key == "background") value = name is "table" or "tbody" or "tr" or "td" or "th" && Urls.Image(value, root) is { } url ? images == null ? url : images.Resolve(url) : null;
            else if (key is "src" or "srcset") continue;
            else if (!(Attributes.Contains(key) || key is "data-source" or "data-signature" || key.StartsWith("data-" + ClassPrefix, StringComparison.Ordinal))) value = null;
            if (value == null) element.RemoveAttribute(key);
            else if (value != attribute.Value) element.SetAttribute(key, value);
        }
        if (name != "img") { element.RemoveAttribute("src"); element.RemoveAttribute("srcset"); return true; }

        var wanted = First(element, root);
        var shown = wanted == null || images == null ? wanted : images.Resolve(wanted);
        element.RemoveAttribute("srcset");
        if (shown != null) { element.SetAttribute("src", shown); return true; }
        if (images == null) return false;
        // Keep the space and the description of a withheld picture, so the layout doesn't collapse.
        var text = element.GetAttribute("alt");
        var style = Css.Declarations(element.GetAttribute("style") ?? "");
        double? Size(string side) => style.LastOrDefault(d => d.Name == side).Value is { } v ? Css.Points(v) : double.TryParse(element.GetAttribute(side), out var px) ? px * .75 : null;
        if (Size("width") is null && Size("height") is null && !string.IsNullOrWhiteSpace(text)) { element.RemoveAttribute("src"); return true; }
        element.SetAttribute("src", Blank);
        if (!string.IsNullOrWhiteSpace(text) && !element.HasAttribute("title")) element.SetAttribute("title", text);
        if (Size("width") is > 12 && Size("height") is null or > 12) element.SetAttribute("style", Css.Format([.. style.Where(d => !d.Name.StartsWith("border", StringComparison.Ordinal)), new("border", "1px dashed #A0A0A0"), new("box-sizing", "border-box")]));
        return true;
    }
}
