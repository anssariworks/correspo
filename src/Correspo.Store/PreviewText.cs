using System.Text.RegularExpressions;

namespace Correspo;

/// <summary>What a message itself says, for one line in a list. The history quoted below it belongs to other messages.</summary>
public static partial class PreviewText
{
    [GeneratedRegex(@"(?:[_\-]{5,}\s*)?\bFrom:\s.{1,300}?\b(?:Sent|Date):\s|[_\-]{5,}\s*(?:From:.*)?$|-{2,}\s*(?:Original Message|Forwarded message)\s*-{2,}", RegexOptions.Singleline | RegexOptions.CultureInvariant, 200)]
    private static partial Regex History();

    /// <summary>What turning a page into plain text leaves behind: the address after a picture or link, and drawn lines.</summary>
    [GeneratedRegex(@"<(?:https?|mailto|tel|cid):[^>\s]*>?|\[(?:https?|cid):[^\]\s]*\]?|^\s*[_\-=*~]{5,}|(?<!\S)[_\-=*~]{20,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Leftovers();
    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Gaps();

    /// <param name="blank">A draft that only holds a quote says nothing yet. A received message like that is a bare forward, and its content is all there is to show.</param>
    public static string Own(string text, bool blank = false)
    {
        try
        {
            if (History().Match(text) is { Success: true } quote)
            {
                string own = text[..quote.Index].TrimEnd();
                text = own.Length > 0 || blank ? own : text.TrimStart('_', '-', ' ', '\r', '\n');
            }
            if (!Leftovers().IsMatch(text)) return text;
            string clean = Gaps().Replace(Leftovers().Replace(text, " "), " ").Trim();
            return clean.Length > 0 ? clean : text;
        }
        catch (RegexMatchTimeoutException) { return text; }
    }
}
