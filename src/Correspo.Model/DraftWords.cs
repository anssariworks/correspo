using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Correspo;

/// <summary>What became of a draft that lay in a mailbox.</summary>
public enum DraftFate
{
    /// <summary>The mailbox doesn't know it any more.</summary>
    Gone,
    Here, Sent, Deleted
}

/// <summary>
/// Whether two drafts are the same to somebody who reads them: the same people, subject, words, links, pictures and names of files. A mail service writes a draft in its own way when it keeps it, with other quotes, other white space
/// and other sizes, and it may do so again later. None of that is a change that anybody made.
/// </summary>
public static class DraftWords
{
    /// <summary>Tells these prints from those of earlier versions, which also counted what the service had changed by itself.</summary>
    const string Kind = "w3:";

    /// <param name="files">The names of the files a reader sees listed. Pictures in the text are counted there.</param>
    public static string Of(IEnumerable<MailAddress> to, IEnumerable<MailAddress> cc, IEnumerable<MailAddress> bcc, string subject, string body, bool html, IEnumerable<string> files)
    {
        var said = new StringBuilder(body.Length / 2 + 256);
        foreach (var people in new[] { to, cc, bcc }) said.AppendJoin(',', people.Select(p => p.Address.Trim().ToLowerInvariant()).Where(a => a.Length > 0).Distinct().Order(StringComparer.Ordinal)).Append('\n');
        Letters(said, subject); said.Append('\n'); int pictures = 0; var links = new List<string>();
        Letters(said, html ? WebUtility.HtmlDecode(Bare(body, ref pictures, links)) : body); said.Append('\n').Append(pictures).Append('\n').AppendJoin(' ', links).Append('\n');
        foreach (var name in files.Order(StringComparer.Ordinal)) { Letters(said, name); said.Append('\n'); }
        return Kind + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToString())))[..24];
    }

    static void Letters(StringBuilder to, string text)
    {
        foreach (char c in text) if (!char.IsWhiteSpace(c) && !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format) to.Append(c);
    }

    /// <summary>The text between the tags, still encoded. Read once from front to back, so that a broken message can't make it slow.</summary>
    static string Bare(string html, ref int pictures, List<string> links)
    {
        var text = new StringBuilder(html.Length); var endless = new HashSet<string>();
        for (int i = 0; i < html.Length;)
        {
            if (html[i] != '<') { text.Append(html[i++]); continue; }
            if (Starts(html, i, "<!--")) { int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal); if (end < 0) break; i = end + 3; continue; }
            if (i + 1 >= html.Length || !(char.IsAsciiLetter(html[i + 1]) || html[i + 1] is '/' or '!' or '?')) { text.Append(html[i++]); continue; }
            foreach (var hidden in (string[])["head", "style", "script", "title"])
                if (Starts(html, i + 1, hidden) && (i + 1 + hidden.Length >= html.Length || !char.IsAsciiLetterOrDigit(html[i + 1 + hidden.Length])) && !endless.Contains(hidden))
                {
                    int close = html.IndexOf("</" + hidden, i, StringComparison.OrdinalIgnoreCase); if (close < 0) endless.Add(hidden); else i = close;
                    break;
                }
            if (Starts(html, i, "<img")) pictures++;
            bool link = Starts(html, i, "<a") && i + 2 < html.Length && char.IsWhiteSpace(html[i + 2]); int from = i;
            char quote = '\0';
            for (i++; i < html.Length; i++)
                if (quote != '\0') { if (html[i] == quote) quote = '\0'; }
                else if (html[i] is '"' or '\'') quote = html[i];
                else if (html[i] == '>') { i++; break; }
            if (link && Target(html[from..Math.Min(i, html.Length)]) is { } target) links.Add(target);
        }
        return text.ToString();
        // Where it leads, in one spelling. A place inside the email itself is written anew by many services.
        static string? Target(string tag)
        {
            for (int at = 2; (at = tag.IndexOf("href", at, StringComparison.OrdinalIgnoreCase)) > 0; at += 4)
            {
                if (!char.IsWhiteSpace(tag[at - 1]) && tag[at - 1] is not ('"' or '\'')) continue;
                var rest = tag.AsSpan(at + 4).TrimStart(); if (rest.Length < 2 || rest[0] != '=') continue; rest = rest[1..].TrimStart(); if (rest.Length == 0) return null;
                int end = rest[0] is '"' or '\'' ? rest[1..].IndexOf(rest[0]) + 1 : rest.IndexOfAny(" \t\r\n>"); string place = WebUtility.HtmlDecode((end > 0 ? rest[..end] : rest).Trim("\"'> ").ToString()).Trim();
                return Uri.TryCreate(place, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri.AbsoluteUri.TrimEnd('/') : null;
            }
            return null;
        }
        static bool Starts(string text, int at, string word) => string.Compare(text, at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }
}
