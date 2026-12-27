using System.Net;
using System.Text.RegularExpressions;

namespace Correspo.Outgoing;

/// <summary>The few things planning and send checks need to know about a draft's HTML. All patterns run in linear time on hostile input.</summary>
static class Markup
{
    const RegexOptions Safe = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.ExplicitCapture;
    static readonly Regex Cid = new("""cid:(?<id>[^"'\s<>)]+)""", Safe);
    static readonly Regex RootDirection = new("""<(html|body)\b[^<>]*\bdir\s*=\s*["']?rtl\b""", Safe);
    static readonly Regex Div = new(@"<(?<close>/)?div\b", Safe);
    static readonly Regex SignatureStart = new("""<div\b[^<>]*\bcorrespo-signature\b""", Safe);
    static readonly Regex Quote = new("""
        <\w+\b[^<>]*\b(id|class)\s*=\s*["']?[^"'<>]*(divRplyFwdMsg|appendonsend|correspo-quote|gmail_quote|OutlookMessageHeader)|<\w+\b[^<>]*border-top\s*:\s*solid\s+#(E1E1E1|B5C4DF)|<blockquote\b[^<>]*\btype\s*=\s*["']?cite|-----\s*Original Message\s*-----|<(b|strong)\b[^<>]*>(\s|<[^<>]*>)*(From|من)(\s|&nbsp;)*:
        """, Safe);

    /// <summary>Content ids an HTML fragment refers to, in the form attachments carry them.</summary>
    public static HashSet<string> ContentIds(string html) =>
        Cid.Matches(html).Select(m => ContentId(m.Groups["id"].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string ReplaceContentIds(string html, IReadOnlyDictionary<string, string> renamed) =>
        Cid.Replace(html, m => renamed.TryGetValue(ContentId(m.Groups["id"].Value), out var id) ? "cid:" + id : m.Value);

    static string ContentId(string reference) => BareId(Uri.UnescapeDataString(WebUtility.HtmlDecode(reference)));
    public static string BareId(string? contentId) => (contentId ?? "").Trim().TrimStart('<').TrimEnd('>');

    /// <summary>An explicit right-to-left document wins. Otherwise the script most of the opening text is written in decides.</summary>
    public static bool RightToLeft(string html, params IEnumerable<string> texts)
    {
        if (RootDirection.IsMatch(html)) return true;
        foreach (var text in texts)
        {
            int right = 0, left = 0;
            foreach (char c in text)
            {
                if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC') { if (char.IsLetter(c)) right++; }
                else if (char.IsLetter(c)) left++;
                if (right + left >= 400) break;
            }
            if (right + left > 0) return right > left;
        }
        return false;
    }

    /// <summary>Splits a draft into what the user wrote and the quoted history. The user's own signature belongs to neither.</summary>
    public static (string Written, string Quoted) Split(string html)
    {
        var (start, end) = Signature(html);
        int quote = EndOfOwnText(html);
        return (start < quote ? html[..start] + html[Math.Min(end, quote)..quote] : html[..quote], html[quote..]);
    }

    /// <summary>Where the quoted history starts, or the end of the text without one. A line in the signature isn't mistaken for it.</summary>
    public static int EndOfOwnText(string html)
    {
        var (start, end) = Signature(html);
        var quote = Quote.Match(html);
        if (quote.Success && quote.Index >= start && quote.Index < end) quote = Quote.Match(html, end);
        return quote.Success ? quote.Index : html.Length;
    }

    /// <summary>Extent of the first signature block, or an empty range at the end when there is none.</summary>
    static (int Start, int End) Signature(string html)
    {
        var start = SignatureStart.Match(html);
        if (!start.Success) return (html.Length, html.Length);
        int depth = 0;
        for (var tag = Div.Match(html, start.Index); tag.Success; tag = tag.NextMatch())
            if ((depth += tag.Groups["close"].Success ? -1 : 1) == 0)
                return (start.Index, html.IndexOf('>', tag.Index) is >= 0 and var close ? close + 1 : html.Length);
        return (start.Index, html.Length);
    }
}