using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Correspo.Formats;

/// <summary>Finds the headers of the emails quoted in a message, as mail programs write them above the older text, and marks the place under each.</summary>
static partial class QuotedHeads
{
    const int Most = 60;
    const string Mark = "data-quoted";

    [GeneratedRegex(@"^[\s>*_|-]*(?:(?<from>From|Von|De|Da|Van|من)|(?<sent>Sent|Date|Gesendet|Datum|Envoyé|Enviado(?: el)?|Fecha|Inviato|Data|Verzonden|تاريخ الإرسال|تم الإرسال|أرسلت|التاريخ)|(?<subject>Subject|Betreff|Objet|Asunto|Assunto|Oggetto|Onderwerp|الموضوع)|(?<other>To|Cc|An|À|A|Para|Aan|Importance|Attachments|Reply-To|إلى|نسخة))[\s*_]*:[\s*_]*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Label();
    [GeneratedRegex(@"^[\s>]*(?:On|Le)\s(?<when>.{6,70}?\d{1,2}[:.]\d{2}(?:\s?[AP]\.?M\.?)?),?\s+(?<who>\S.{0,160}?)\s*(?:wrote|a écrit)\s?:\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Wrote();
    [GeneratedRegex(@"^\s*\p{L}{2,12}\.?,\s*")] private static partial Regex Weekday();
    [GeneratedRegex(@"\s+(?:at|à|um|kl\.?)\s+|,\s*(?=\d{1,2}:)", RegexOptions.IgnoreCase)] private static partial Regex At();
    [GeneratedRegex(@"\s*\((?:GMT|UTC)[^)]*\)|\s*\([A-Z]{2,5}\)\s*$", RegexOptions.IgnoreCase)] private static partial Regex Zone();
    [GeneratedRegex(@"[+-]\d{2}:?\d{2}\s*$")] private static partial Regex Offset();

    /// <param name="Last">The last piece of the page that belongs to the line.</param>
    readonly record struct Line(string Text, INode Last, List<IText> Words);

    public static IReadOnlyList<QuotedHead> Find(IElement body)
    {
        // Only the marks made here count, not some the sender wrote.
        foreach (var forged in body.QuerySelectorAll("[" + Mark + "]")) forged.RemoveAttribute(Mark);
        var lines = Lines(body); var found = Heads([.. lines.Select(l => l.Text)]).Take(Most).ToList();
        // Programs write a font of their own into the lines of a header. One that this PC lacks would show them in another one than the mail around them.
        foreach (var (_, first, last) in found) if (Label().IsMatch(lines[first].Text)) Fonts.Plain(lines[first..(last + 1)].SelectMany(l => l.Words));
        for (int i = 0; i < found.Count; i++) Place(body, lines[found[i].Last].Last, i);
        return [.. found.Select(f => f.Head)];
    }

    /// <summary>
    /// What the sender wrote in a plain text: all that stands above the first quoted email. Where the quoted lines are marked one by one, it goes on
    /// with what was written between and under them. An email quoted without such marks, as Outlook does it, reaches to the end: nothing tells an answer inside it from the rest.
    /// </summary>
    public static string Own(string text)
    {
        var lines = PlainText.Normalise(text).Split('\n'); var tidy = lines.Select(l => Space().Replace(l, " ").Trim()).ToList();
        var heads = Heads(tidy).ToDictionary(h => h.First, h => h.Last); var own = new List<string>();
        int Next(int i) { do i++; while (i < lines.Length && tidy[i].Length == 0); return i; }
        for (int i = 0; i < lines.Length; i++)
        {
            if (tidy[i].StartsWith('>')) continue;
            // A line that is only drawn parts an agenda or a form as well. Above a header it belongs to the older email.
            if (heads.TryGetValue(i, out int last) || Parting().IsMatch(tidy[i]) || Drawn().IsMatch(tidy[i]) && heads.ContainsKey(Next(i)))
            {
                i = Math.Max(i, last); int next = Next(i);
                if (next < lines.Length && (tidy[next].StartsWith('>') || heads.ContainsKey(next))) continue;
                break;
            }
            own.Add(lines[i]);
        }
        return string.Join('\n', own).TrimEnd();
    }
    [GeneratedRegex("^_{10,}$")] private static partial Regex Drawn();
    /// <summary>The line some programs write above a quoted email.</summary>
    [GeneratedRegex(@"^(?:-{2,}\s*(?:Original Message|Forwarded message|Ursprüngliche Nachricht|Message d'origine|الرسالة الأصلية)\s*-{2,}|Begin forwarded message:)$", RegexOptions.IgnoreCase)] private static partial Regex Parting();

    /// <summary>Each header with the numbers of its first and its last line.</summary>
    static IEnumerable<(QuotedHead Head, int First, int Last)> Heads(IReadOnlyList<string> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length > 2000) continue;
            if (Label().Match(lines[i]) is { Success: true } first && first.Groups["from"].Success && first.Groups["value"].Value.Trim() is { Length: > 0 } from)
            {
                string sent = "", subject = ""; bool named = false, others = false; int last = i;
                for (int j = i + 1, loose = 0; j < lines.Count && loose < 8; j++)
                {
                    var m = lines[j].Length > 2000 ? null : Label().Match(lines[j]);
                    if (m is not { Success: true }) { if (named) break; if (lines[j].Length > 0) loose++; continue; } // a long list of people goes on in the next line
                    if (m.Groups["from"].Success) break;
                    string value = m.Groups["value"].Value.Trim(); loose = 0; last = j;
                    if (m.Groups["sent"].Success) sent = value; else if (m.Groups["subject"].Success) { subject = value; named = true; } else others = true;
                }
                if (named && (sent.Length > 0 || others)) { yield return (new(Tidy(from), Times(sent), Tidy(subject)), i, last); i = last; }
                continue;
            }
            // "On … wrote:", which other programs put there instead. It may be broken over a few lines.
            if (!lines[i].TrimStart(' ', '>').StartsWith("On ", StringComparison.OrdinalIgnoreCase) && !lines[i].TrimStart(' ', '>').StartsWith("Le ", StringComparison.OrdinalIgnoreCase)) continue;
            string text = "";
            for (int j = i; j < Math.Min(lines.Count, i + 4) && text.Length < 400; j++)
            {
                text = (text + " " + lines[j].TrimStart(' ', '>')).Trim(); if (!text.EndsWith(':')) continue;
                if (Wrote().Match(text) is { Success: true } m && Times(m.Groups["when"].Value) is { Count: > 0 } times) { yield return (new(Tidy(m.Groups["who"].Value), times, ""), i, j); i = j; }
                break;
            }
        }
    }

    static void Place(IElement body, INode after, int number)
    {
        // Behind the whole last line: out of the bold or coloured words it ends with, but not out of what holds the text below it as well.
        while (after is not IElement { LocalName: "br" } && after.NextSibling == null && after.Parent is IElement up && up != body && !IsBlock(up)) after = up;
        var place = body.Owner!.CreateElement("span"); place.SetAttribute(Mark, number.ToString(CultureInfo.InvariantCulture));
        if (after.NextSibling is { } next) after.Parent!.InsertBefore(place, next); else after.Parent!.AppendChild(place);
    }

    static List<Line> Lines(IElement body)
    {
        var lines = new List<Line>(); var text = new System.Text.StringBuilder(); INode? last = null; List<IText> words = [];
        void End() { if (last != null) lines.Add(new(Space().Replace(text.ToString(), " ").Trim(), last, words)); text.Clear(); last = null; words = []; }
        void Walk(INode parent)
        {
            foreach (var node in parent.ChildNodes.ToArray())
                switch (node)
                {
                    case IText t: text.Append(t.Data); words.Add(t); if (last != null || !string.IsNullOrWhiteSpace(t.Data)) last = t; break;
                    case IElement { LocalName: "br" } br: last = br; End(); break;
                    case IElement { LocalName: "td" or "th" } cell: text.Append(' '); Walk(cell); text.Append(' '); break;
                    case IElement e when IsBlock(e): End(); Walk(e); End(); break;
                    case IElement e: Walk(e); break;
                }
        }
        Walk(body); End();
        return lines;
    }
    [GeneratedRegex(@"[\s\u00A0\u202F]+")] private static partial Regex Space();
    static bool IsBlock(IElement e) => e.LocalName is "div" or "p" or "table" or "tbody" or "thead" or "tfoot" or "tr" or "td" or "th" or "ul" or "ol" or "li" or "blockquote" or "pre" or "hr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
        or "section" or "article" or "header" or "footer" or "main" or "nav" or "aside" or "address" or "center" or "dl" or "dt" or "dd" or "figure" or "figcaption" or "dir" or "menu" or "details" or "summary";

    static string Tidy(string text) => new([.. text.Trim(' ', '*', '_', '"', '\u200E', '\u200F').Where(c => c is not ('\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))]);

    static readonly CultureInfo[] readers = [.. new[] { "en-GB", "en-US", "fr-FR", "de-DE", "es-ES", "it-IT", "nl-NL", "ar-AE" }.Select(CultureInfo.GetCultureInfo)];
    /// <summary>03/04 is a day in March for some and in April for others, so a date may have more than one reading.</summary>
    internal static IReadOnlyList<DateTime> Times(string text)
    {
        text = At().Replace(Weekday().Replace(Zone().Replace(Tidy(Space().Replace(text, " ")), ""), ""), " ").Trim(); if (text.Length is < 8 or > 80) return [];
        if (Offset().IsMatch(text)) return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var exact) ? [exact.UtcDateTime] : [];
        return [.. readers.Prepend(CultureInfo.CurrentCulture).Select(c => DateTime.TryParse(text, c, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.NoCurrentDateDefault, out var t) && t.Year is > 1990 and < 2200 && t.Kind == DateTimeKind.Unspecified ? t : default)
            .Where(t => t != default).Distinct()];
    }
}
