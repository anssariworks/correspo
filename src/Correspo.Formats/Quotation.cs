using System.Globalization;
using System.Net;

namespace Correspo.Formats;

/// <summary>Quoted history in the shape Outlook writes and other mail programs recognise.</summary>
static class Quotation
{
    public const string Marker = MailHtml.ClassPrefix + "quote";

    public static string Build(MessageHeader header, string body)
    {
        var from = header.Sender is { } sender && !sender.Same(header.From.Address) ? Person(sender) + " on behalf of " + Person(header.From) : Person(header.From);
        var lines = new List<string> { Line("From", from) };
        var sent = header.Sent != default ? header.Sent : header.Received;
        if (sent != default) lines.Add(Line("Sent", Encode(When(sent))));
        if (header.To.Count > 0) lines.Add(Line("To", People(header.To)));
        if (header.Cc.Count > 0) lines.Add(Line("Cc", People(header.Cc)));
        lines.Add(Line("Subject", Isolate(header.Subject)));
        var source = header.InternetMessageId.Trim().Trim('<', '>');
        // Text in it that names no font is shown in the reader's own. Said here, it looks the same while an answer is written and when that answer is read.
        return $"<div class=\"{Marker}\" data-source=\"{Encode(source)}\" style=\"font-family:{Fonts.Reader};font-size:{Fonts.Points}pt\">"
            + "<div dir=\"ltr\" style=\"border:none;border-top:solid #E1E1E1 1.0pt;padding:3.0pt 0cm 0cm 0cm\">"
            + "<p style=\"margin:0cm;font-size:11.0pt;font-family:Calibri,sans-serif;text-align:left\">" + string.Join("<br>", lines) + "</p></div>"
            + "<p style=\"margin:0cm\">&nbsp;</p>" + body + "</div>";
    }

    static string Line(string label, string value) => $"<b>{label}:</b> {value}";
    static string Encode(string text) => WebUtility.HtmlEncode(new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()));
    static string People(IEnumerable<MailAddress> people) => string.Join("; ", people.Select(Person));

    static string Person(MailAddress person) => string.IsNullOrWhiteSpace(person.Name) || person.Same(person.Name.Trim()) ? Encode(person.Address)
        : Isolate(person.Name.Trim()) + (person.Address.Length > 0 ? Encode($" <{person.Address}>") : "");

    /// <summary>Arabic inside this left-to-right block needs its own direction, or punctuation and numbers beside it change places.</summary>
    static string Isolate(string text) => text.Any(PlainText.IsRtlLetter) ? $"<span dir=\"{(PlainText.IsRightToLeft(text) ? "rtl" : "ltr")}\">{Encode(text)}</span>" : Encode(text);

    /// <summary>The way Windows writes dates and times. The clock chosen for Correspo's own windows is left out of it, because this is for text that other people write or get.</summary>
    internal static CultureInfo Region => new(CultureInfo.CurrentCulture.Name);
    /// <summary>The user's own time zone, as Outlook shows it. The labels are English, so the date is too.</summary>
    internal static string When(DateTimeOffset sent)
    {
        var culture = Region.TwoLetterISOLanguageName == "en" ? Region : CultureInfo.GetCultureInfo("en-GB");
        return sent.ToLocalTime().ToString("f", culture).Replace('\u202F', ' ');
    }
}
