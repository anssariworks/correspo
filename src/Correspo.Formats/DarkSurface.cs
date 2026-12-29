using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Correspo.Formats;

readonly partial record struct Colour(byte R, byte G, byte B)
{
    public static readonly Colour White = new(255, 255, 255), Black = new(0, 0, 0), Ink = new(0x1B, 0x1B, 0x1B);

    [GeneratedRegex(@"^#?(?:([0-9a-f]{6})|([0-9a-f]{3}))$", RegexOptions.IgnoreCase)] private static partial Regex Hex();
    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})[,\s]+(\d{1,3})[,\s]+(\d{1,3})(?:\s*[,/]\s*([\d.]+)(%?))?", RegexOptions.IgnoreCase)] private static partial Regex Rgb();

    public static Colour? Parse(string? text) => Read(text)?.Colour;

    /// <summary>The colour and how much of it there is: 1 covers what lies behind it, 0 is not there at all.</summary>
    public static (Colour Colour, double Share)? Read(string? text)
    {
        text = text?.Trim() ?? "";
        if (Hex().Match(text) is { Success: true } hex)
        {
            var digits = hex.Groups[1].Success ? hex.Groups[1].Value : string.Concat(hex.Groups[2].Value.Select(c => new string(c, 2)));
            int n = int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (new((byte)(n >> 16), (byte)(n >> 8), (byte)n), 1);
        }
        if (Rgb().Match(text) is { Success: true } rgb)
        {
            byte Part(int i) => (byte)Math.Min(255, int.Parse(rgb.Groups[i].Value, CultureInfo.InvariantCulture));
            double share = rgb.Groups[4].Success && double.TryParse(rgb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ? Math.Clamp(rgb.Groups[5].Length > 0 ? a / 100 : a, 0, 1) : 1;
            return (new(Part(1), Part(2), Part(3)), share);
        }
        var named = text.Length is > 2 and < 30 && text.All(char.IsAsciiLetter) ? System.Drawing.Color.FromName(text) : default;
        return named.IsKnownColor && !named.IsSystemColor && named.A == 255 ? (new(named.R, named.G, named.B), 1) : null;
    }

    public string Css => $"#{R:X2}{G:X2}{B:X2}";

    static double Linear(byte v) { double c = v / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
    public double Luminance => .2126 * Linear(R) + .7152 * Linear(G) + .0722 * Linear(B);
    public double Contrast(Colour other)
    {
        double a = Luminance, b = other.Luminance;
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
    public Colour Mix(Colour other, double share)
    {
        static byte Blend(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        return new(Blend(R, other.R, share), Blend(G, other.G, share), Blend(B, other.B, share));
    }
    /// <summary>Black or nearly black, the colour people mean as "ordinary text".</summary>
    public bool IsInk => Math.Max(R, Math.Max(G, B)) < 80 && Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B)) < 24;

    /// <summary>Lightness from 0 to 1, strength and hue in the Oklab space. There a colour can be made lighter or darker and still be seen as the same colour, which mixing with white or black does not give.</summary>
    public (double L, double C, double H) Lch
    {
        get
        {
            double r = Linear(R), g = Linear(G), b = Linear(B);
            double l = Math.Cbrt(.4122214708 * r + .5363325363 * g + .0514459929 * b), m = Math.Cbrt(.2119034982 * r + .6806995451 * g + .1073969566 * b), s = Math.Cbrt(.0883024619 * r + .2817188376 * g + .6299787005 * b);
            double x = 1.9779984951 * l - 2.4285922050 * m + .4505937099 * s, y = .0259040371 * l + .7827717662 * m - .8086757660 * s;
            return (.2104542553 * l + .7936177850 * m - .0040720468 * s, Math.Sqrt(x * x + y * y), Math.Atan2(y, x));
        }
    }
    /// <summary>The nearest colour a screen can show. A strength it can't show is lowered, so the hue never shifts.</summary>
    public static Colour FromLch(double lightness, double strength, double hue)
    {
        lightness = Math.Clamp(lightness, 0, 1);
        (double R, double G, double B) At(double c)
        {
            double x = c * Math.Cos(hue), y = c * Math.Sin(hue);
            double l = Math.Pow(lightness + .3963377774 * x + .2158037573 * y, 3), m = Math.Pow(lightness - .1055613458 * x - .0638541728 * y, 3), s = Math.Pow(lightness - .0894841775 * x - 1.2914855480 * y, 3);
            return (4.0767416621 * l - 3.3077115913 * m + .2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - .3413193965 * s, -.0041960863 * l - .7034186147 * m + 1.7076147010 * s);
        }
        static bool Shown((double R, double G, double B) v) => Math.Min(v.R, Math.Min(v.G, v.B)) >= -.0005 && Math.Max(v.R, Math.Max(v.G, v.B)) <= 1.0005;
        var rgb = At(strength);
        if (!Shown(rgb))
        {
            double low = 0, high = strength;
            for (int i = 0; i < 16; i++) { double middle = (low + high) / 2; if (Shown(At(middle))) low = middle; else high = middle; }
            rgb = At(low);
        }
        static byte Part(double v) { v = Math.Clamp(v, 0, 1); return (byte)Math.Round(255 * (v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055)); }
        return new(Part(rgb.R), Part(rgb.G), Part(rgb.B));
    }

    /// <summary>The nearest shade of this colour that can be read on <paramref name="surface"/>. It gets lighter or darker and keeps its hue.</summary>
    public Colour ReadableOn(Colour surface, double contrast = 4.5)
    {
        if (Contrast(surface) >= contrast) return this;
        bool up = White.Contrast(surface) >= Black.Contrast(surface);
        var (l, c, h) = Lch;
        for (double to = l; to is >= 0 and <= 1; to += up ? .015 : -.015)
            if (FromLch(to, c, h) is var shade && shade.Contrast(surface) >= contrast) return shade;
        return up ? White : Black;
    }
}

/// <summary>
/// Shows a sanitised message on a dark page, the way Outlook does. Light backgrounds turn dark and keep their hue, text turns light and keeps its colour,
/// dark and strongly coloured panels stay as the sender made them, and pictures are never touched. Only the copy on screen changes.
/// </summary>
static partial class DarkSurface
{
    [GeneratedRegex(@"#[0-9a-f]{6}\b|#[0-9a-f]{3}\b|rgba?\([^()]*\)", RegexOptions.IgnoreCase)] private static partial Regex Colours();

    /// <summary>The colour of a link on white paper, which a message that names none gets from the reader.</summary>
    public static readonly Colour Link = new(0x0B, 0x63, 0xB6);
    /// <summary>Text this close to its background was hidden on purpose, and stays hidden.</summary>
    const double Hidden = 1.35;
    /// <summary>From this strength on a background is an accent, such as a button or a highlight, and not paper.</summary>
    const double Vivid = .12;

    public static bool HasColours(IElement body) => body.QuerySelector("[bgcolor],[background],[color],[style*='color'],[style*='background']") != null;

    /// <summary>What lies behind an element and the colour its text inherits, as the sender wrote them and as they are shown.</summary>
    /// <param name="Kept">Inside a part that lies over a picture. Nobody knows how light the picture is, so that part stays as it was designed.</param>
    readonly record struct Scene(Colour Was, Colour Now, Colour TextWas, Colour Text, bool Kept);

    sealed class Tones(Colour paper, Colour hardest, Colour ink, Colour link)
    {
        /// <summary>What text on this background is measured against.</summary>
        Colour Under(Colour now) => now == paper ? hardest : now;
        readonly double paperLight = paper.Lch.L, inkLight = ink.Lch.L;
        readonly Dictionary<Colour, Colour> backs = [];
        readonly Dictionary<(Colour, Colour, Colour, bool), Colour> fores = [];
        public Colour Link => link;

        /// <summary>White becomes the page itself. Greys and pale tints land a little above it, in the same order as before. Dark and vivid panels stay.</summary>
        public Colour Back(Colour c)
        {
            if (backs.TryGetValue(c, out var known)) return known;
            Colour made;
            var (l, strength, hue) = c.Lch;
            if (c.Luminance < .18 || strength >= Vivid) made = c;
            else if (c.Contrast(Colour.White) < 1.06) made = paper;
            else
            {
                // A grey takes the page's own faint tint, so a grey panel on a navy page doesn't look foreign.
                var (_, own, tint) = paper.Lch; bool grey = strength < .02;
                double to = paperLight + (1 - l) * .45;
                made = Colour.FromLch(to, grey ? own : strength, grey ? tint : hue);
                // Light text must still be readable on it.
                while (made.Luminance > .11) made =Colour.FromLch(to -= .02, grey ? own : strength, grey ? tint : hue);
            }
            return backs[c] = made;
        }

        /// <summary>The colour for text that was <paramref name="t"/> on <paramref name="was"/> and now lies on <paramref name="now"/>.</summary>
        /// <param name="inherited">What the text gets when nothing is written on the element. Given for a panel whose text colour comes from outside it.</param>
        public Colour Fore(Colour t, Colour was, Colour now, Colour? inherited = null)
        {
            // A colour written on the text itself that can't be told from its background was meant to hide it, such as the line a newsletter keeps for the message list.
            // A colour that only happens to come from outside a panel was not, and such text is made readable.
            double before = t.Contrast(was); bool meant = before < Hidden && inherited == null;
            if (now == was)
            {
                // The sender's own pair on the sender's own background.
                if (before >= 4.5 || meant) return t;
                return inherited is { } i && i.Contrast(now) >= 4.5 ? i : t.ReadableOn(now);
            }
            if (fores.TryGetValue((t, was, now, meant), out var known)) return known;
            var turned = t.IsInk ? ink : Turn(t, now);
            return fores[(t, was, now, meant)] = meant ? turned : turned.ReadableOn(Under(now));
        }

        /// <summary>A line keeps its strength against its background: a hairline stays faint and a black rule turns into a clear light one.</summary>
        public Colour Edge(Colour c, Colour was, Colour now) => now == was ? c : Turn(c, now);

        /// <summary>Black becomes the page's ink, the old background colour becomes the new one, and everything between keeps its place and its hue.</summary>
        Colour Turn(Colour c, Colour now)
        {
            var (l, strength, hue) = c.Lch;
            return Colour.FromLch(inkLight - l * (inkLight - now.Lch.L), strength, hue);
        }
    }

    /// <param name="hardest">The page may be shown in other shades. This is the one on which light text is hardest to read.</param>
    public static void Apply(IElement body, Colour paper, Colour ink, Colour link, Colour? hardest = null)
    {
        var tones = new Tones(paper, hardest ?? paper, ink, link);
        foreach (var child in body.Children) Adapt(child, new(Colour.White, paper, Colour.Ink, ink, false), tones);
    }

    static void Adapt(IElement element, Scene scene, Tones tones)
    {
        Patience.Check();
        // Pictures stay as they are. The mark only tells the reader which of them stand on a dark background, where a black drawing without paper of its own would be lost.
        // A message may carry any data attribute, so the mark is also taken away where it doesn't belong.
        if (element.LocalName == "img") { if (!scene.Kept && scene.Now.Luminance < .18) element.SetAttribute("data-on-dark", ""); else element.RemoveAttribute("data-on-dark"); return; }
        if (element.LocalName is "br" or "wbr") return;
        var declarations = Css.Declarations(element.GetAttribute("style") ?? "");
        var (was, now, textWas, text, kept) = scene;
        bool changed = false, own = false;

        // ---- What lies behind ----
        bool picture = element.HasAttribute("background") || declarations.Any(d => d.Name is "background" or "background-image" && d.Value.Contains("url(", StringComparison.OrdinalIgnoreCase));
        Colour? Behind(string value) => Colour.Read(value) is { Share: > 0 } c ? scene.Was.Mix(c.Colour, c.Share) : null;
        if (picture)
        {
            // The colour under a picture belongs to the picture. Without one, the white the sender counted on is written out.
            var under = Behind(element.GetAttribute("bgcolor") ?? "");
            foreach (var d in declarations) if (d.Name is "background" or "background-color" && Colours().Matches(d.Value).Select(m => Behind(m.Value)).LastOrDefault(c => c != null) is { } named) under = named;
            if (under == null) { declarations.Add(new("background-color", was.Css)); changed = true; }
            was = now = under ?? was; kept = own = true;
        }
        else
        {
            if (Behind(element.GetAttribute("bgcolor") ?? "") is { } attribute) { was = attribute; now = tones.Back(attribute); element.SetAttribute("bgcolor", now.Css); own = true; }
            for (int i = 0; i < declarations.Count; i++)
            {
                var d = declarations[i];
                if (d.Name is not ("background" or "background-color" or "background-image")) continue;
                // A gradient is judged by its lightest stop, where light text has the least to stand on.
                Colour? lightest = null, shown = null;
                string value = Colours().Replace(d.Value, m =>
                {
                    if (Behind(m.Value) is not { } stop) return m.Value;
                    var turned = tones.Back(stop);
                    if (shown == null || turned.Luminance > shown.Value.Luminance) (lightest, shown) = (stop, turned);
                    return turned.Css;
                });
                if (shown == null) continue;
                (was, now) = (lightest!.Value, shown.Value); own = true;
                if (value != d.Value) { declarations[i] = d with { Value = value }; changed = true; }
            }
            if (own) kept = false;
        }

        // ---- Text ----
        var font = Colour.Parse(element.GetAttribute("color"));
        int at = declarations.FindLastIndex(d => d.Name == "color"); var styled = at >= 0 ? Colour.Parse(declarations[at].Value) : null;
        bool rule = element.LocalName == "hr", anchor = element.LocalName == "a";
        if (kept)
        {
            // As designed. Only what the dark page would otherwise hand down is written out.
            var wanted = styled ?? font ?? (anchor ? Link : textWas);
            if (styled == null && font == null && (anchor ? wanted != tones.Link : picture && wanted != text)) { declarations.Add(new("color", wanted.Css)); changed = true; }
            textWas = text = wanted;
        }
        else if ((styled ?? font) is { } written)
        {
            Colour Shown(Colour c) => rule ? tones.Edge(c, was, now) : tones.Fore(c, was, now);
            if (font is { } f) element.SetAttribute("color", Shown(f).Css);
            if (styled is { } s && Shown(s) != s) { declarations[at] = declarations[at] with { Value = Shown(s).Css }; changed = true; }
            (textWas, text) = (written, Shown(written));
        }
        else if (anchor)
        {
            // A link without a colour of its own takes the page's, which was chosen for the page and not for a panel.
            var shown = tones.Link.Contrast(now) >= 4.5 ? tones.Link : tones.Link.ReadableOn(now);
            if (shown != tones.Link) { declarations.Add(new("color", shown.Css)); changed = true; }
            (textWas, text) = (Link, shown);
        }
        else if (own)
        {
            // A panel with a background of its own may no longer suit the colour its text inherits.
            var shown = tones.Fore(textWas, was, now, text);
            if (shown != text) { declarations.Add(new("color", shown.Css)); changed = true; }
            text = shown;
        }

        // ---- Lines ----
        if (!kept)
            for (int i = 0; i < declarations.Count; i++)
            {
                var d = declarations[i];
                bool line = d.Name.StartsWith("border", StringComparison.Ordinal) && d.Name is not ("border-collapse" or "border-spacing") && !d.Name.EndsWith("radius", StringComparison.Ordinal);
                if (!line && d.Name is not ("text-decoration" or "text-decoration-color")) continue;
                string value = Colours().Replace(d.Value, m => Colour.Parse(m.Value) is { } c ? (line ? tones.Edge(c, was, now) : tones.Fore(c, was, now)).Css : m.Value);
                if (value != d.Value) { declarations[i] = d with { Value = value }; changed = true; }
            }

        if (changed) element.SetAttribute("style", Css.Format(declarations));
        var inside = new Scene(was, now, textWas, text, kept);
        foreach (var child in element.Children) Adapt(child, inside, tones);
    }
}
