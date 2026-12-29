using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Correspo.Formats;

/// <summary>
/// Which font a received text really gets. A browser shows a text in Times New Roman when its sender named only fonts this PC doesn't have,
/// such as the ones Outlook and Apple Mail bring along. Every such list ends with the reader's own fonts instead.
/// </summary>
static partial class Fonts
{
    public const string Reader = "Aptos,Calibri,'Segoe UI',sans-serif", Points = "11";
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase) { "serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui", "ui-serif", "ui-sans-serif", "ui-monospace", "ui-rounded", "math", "emoji", "inherit", "initial", "unset", "revert" };
    [GeneratedRegex(@"times|roman|garamond|palatino|baskerville|bodoni|didot|minion|book antiqua|bookman|century schoolbook|new york|(?<!sans[ -]?)\bserif\b", RegexOptions.IgnoreCase)] private static partial Regex Serifs();
    [GeneratedRegex(@"courier|consolas|menlo|monaco|\bmono\b|lucida console", RegexOptions.IgnoreCase)] private static partial Regex Even();
    /// <summary>What Apple Mail writes where it means the reader's own font.</summary>
    [GeneratedRegex(@"-webkit-standard|-apple-system|-webkit-body", RegexOptions.IgnoreCase)] private static partial Regex Own();

    /// <summary>The same list with something at its end that every PC has.</summary>
    public static string Settled(string families)
    {
        var names = families.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (names.Count == 0 || names.Any(n => Generic.Contains(n))) { return Own().IsMatch(families) && !names.Any(n => Generic.Contains(n) && !n.Equals("serif", StringComparison.OrdinalIgnoreCase)) ? Reader : families; }
        names.RemoveAll(n => Own().IsMatch(n));
        return string.Join(",", names.Append(names.Any(n => Serifs().IsMatch(n)) ? "Georgia,serif" : names.Any(n => Even().IsMatch(n)) ? "Consolas,monospace" : Reader));
    }

    public static void Settle(IElement body)
    {
        foreach (var element in body.QuerySelectorAll("[style*='font'],font[face]"))
        {
            Patience.Check();
            if (element.GetAttribute("face") is { Length: > 0 } face && Settled(face) is var better && better != face) element.SetAttribute("face", better.Replace("'", ""));
            if (element.GetAttribute("style") is not { } style || !style.Contains("font", StringComparison.OrdinalIgnoreCase)) continue;
            var all = Css.Declarations(style); bool changed = false;
            for (int i = 0; i < all.Count; i++)
            {
                string value = all[i].Name switch { "font-family" => Settled(all[i].Value), "font" when Shorthand.Match(all[i].Value) is { Success: true } m => all[i].Value[..m.Length] + Settled(all[i].Value[m.Length..]), _ => all[i].Value };
                if (value != all[i].Value) { all[i] = all[i] with { Value = value }; changed = true; }
            }
            if (changed) element.SetAttribute("style", Css.Format(all));
        }
    }
    /// <summary>Everything before the families of a "font" value, which ends with the size.</summary>
    static readonly Regex Shorthand = new(@"^.*?\d[\d.]*(?:pt|px|em|rem|%|in|cm|mm|pc)(?:\s*/\s*[\d.]+[a-z%]*)?\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Word writes Times New Roman over the head of a quoted email when it finds no font there, so one head can look unlike all the others around it.
    /// A mail program wrote that head, not a person: it gets the reader's font.
    /// </summary>
    public static void Plain(IEnumerable<IText> head)
    {
        foreach (var text in head)
        {
            if (string.IsNullOrWhiteSpace(text.Data) || text.ParentElement is not { } parent || !Times(parent)) continue;
            if (parent.LocalName is "span" or "font" or "b" or "strong" or "i" or "em" or "a" or "u" or "bdi" or "bdo") { parent.SetAttribute("style", (parent.GetAttribute("style") is { Length: > 0 } was ? was.TrimEnd(' ', ';') + ";" : "") + "font-family:" + Reader); continue; }
            var span = parent.Owner!.CreateElement("span"); span.SetAttribute("style", "font-family:" + Reader); parent.ReplaceChild(span, text); span.AppendChild(text);
        }
    }
    static bool Times(IElement? from)
    {
        for (var e = from; e != null; e = e.ParentElement)
        {
            var family = Css.Declarations(e.GetAttribute("style") ?? "").LastOrDefault(d => d.Name == "font-family").Value ?? e.GetAttribute("face");
            if (family != null) return family.TrimStart(' ', '"', '\'').StartsWith("Times", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
