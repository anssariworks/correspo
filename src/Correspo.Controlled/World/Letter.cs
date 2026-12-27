using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Correspo.Controlled;

/// <summary>Turns the plain notation of the world scripts into the HTML an Outlook user would have sent.</summary>
static partial class Letter
{
    const string Font = "font-family:Calibri,Arial,sans-serif;font-size:11pt;color:#1F1F1F";

    [GeneratedRegex(@"^(?<indent> *)(?<mark>-|\d+\.) (?<text>.*)$")] private static partial Regex ListLine();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex Bold();
    [GeneratedRegex(@"\[([^\]]+)\]\((https://[^)]+)\)")] private static partial Regex Link();

    /// <summary>True when the first letter with a direction is Arabic, which is how a paragraph's direction is decided.</summary>
    public static bool IsArabic(string text) => text.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08FF';

    static string Direction(string text) => IsArabic(text) ? " dir=\"rtl\" style=\"margin:0 0 8pt 0;text-align:right;direction:rtl\"" : " style=\"margin:0 0 8pt 0\"";
    static string Inline(string text) => Link().Replace(Bold().Replace(Notices.Escape(text), "<b>$1</b>"), "<a href=\"$2\">$1</a>").Replace("&#xA;", "<br>").Replace("\n", "<br>");

    public static string Html(string script)
    {
        var html = new StringBuilder();
        foreach (var block in script.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(b => b.Trim('\n')))
        {
            var lines = block.Split('\n');
            if (lines.All(l => ListLine().IsMatch(l))) html.Append(List(lines));
            else if (lines.All(l => l.StartsWith('|'))) html.Append(Table(lines));
            else html.Append($"<p{Direction(block)}>{Inline(block)}</p>");
        }
        return html.ToString();
    }

    static string List(string[] lines)
    {
        var html = new StringBuilder();
        Stack<(int Indent, string Tag)> open = [];
        foreach (var match in lines.Select(l => ListLine().Match(l)))
        {
            int indent = match.Groups["indent"].Length;
            var tag = match.Groups["mark"].Value == "-" ? "ul" : "ol";
            while (open.Count > 0 && open.Peek().Indent > indent) html.Append($"</li></{open.Pop().Tag}>");
            if (open.Count > 0 && open.Peek().Indent == indent) html.Append("</li>");
            else
            {
                html.Append(IsArabic(match.Groups["text"].Value) ? $"<{tag} dir=\"rtl\" style=\"margin:0 0 8pt 0\">" : $"<{tag} style=\"margin:0 0 8pt 0\">");
                open.Push((indent, tag));
            }
            html.Append("<li>" + Inline(match.Groups["text"].Value));
        }
        while (open.Count > 0) html.Append($"</li></{open.Pop().Tag}>");
        return html.ToString();
    }

    static string Table(string[] lines)
    {
        var rows = lines.Select((line, i) => "<tr>" + string.Concat(line.Trim('|', ' ').Split('|').Select((cell, c) =>
            $"<{(i == 0 ? "th" : "td")} style=\"border:1px solid #BFBFBF;padding:4px 10px;text-align:{(c == 0 ? "left" : "right")}{(i == 0 ? ";background:#E8F1F1" : "")}\">{Inline(cell.Trim())}</{(i == 0 ? "th" : "td")}>")) + "</tr>");
        return $"<table style=\"border-collapse:collapse;margin:0 0 10pt 0;{Font}\">{string.Concat(rows)}</table>";
    }

    /// <summary>A statement of income with merged headings, as finance teams paste it from Excel.</summary>
    public static string Financials()
    {
        const string Cell = "border:1px solid #7F9F9F;padding:3px 10px";
        string Row(string name, bool strong, params string[] values) => $"<tr{(strong ? " style=\"font-weight:bold;background:#EEF5F4\"" : "")}><td style=\"{Cell}\">{name}</td>{string.Concat(values.Select(v => $"<td style=\"{Cell};text-align:right\">{v}</td>"))}</tr>";
        return $"""
            <table style="border-collapse:collapse;margin:0 0 10pt 0;font-family:Calibri,sans-serif;font-size:10pt">
            <tr style="background:#0F5F66;color:#FFFFFF"><th rowspan="2" style="{Cell};text-align:left">AED million</th><th colspan="2" style="{Cell}">Group</th><th colspan="2" style="{Cell}">Bank</th></tr>
            <tr style="background:#0F5F66;color:#FFFFFF"><th style="{Cell}">2026</th><th style="{Cell}">2025</th><th style="{Cell}">2026</th><th style="{Cell}">2025</th></tr>
            {Row("Net interest income", false, "1,284.6", "1,190.2", "1,102.0", "1,041.7")}
            {Row("Fees and commissions", false, "312.9", "298.4", "271.5", "260.3")}
            {Row("Operating income", true, "1,597.5", "1,488.6", "1,373.5", "1,302.0")}
            {Row("Operating expenses", false, "(604.1)", "(588.7)", "(522.8)", "(511.9)")}
            {Row("Impairment charge", false, "(118.3)", "(131.0)", "(109.6)", "(120.4)")}
            <tr style="font-weight:bold;background:#EEF5F4"><td style="{Cell}">Profit for the year</td><td style="{Cell};text-align:right">875.1</td><td style="{Cell};text-align:right">768.9</td><td colspan="2" style="{Cell};text-align:center">see note 31</td></tr>
            </table>
            """;
    }

    /// <summary>The practice owner's branded signature: logo on the left, upright gradient, aligned contact fields and an italic tagline.</summary>
    public static string Branded(Person person)
    {
        static string Field(string label, string value) => $"<tr><td style=\"padding:0 8px 2px 0;color:#0F766E;font-weight:bold\">{label}</td><td style=\"padding:0 0 2px 0\">{value}</td></tr>";
        return $"""
            <table cellpadding="0" cellspacing="0" style="border-collapse:collapse;margin:14pt 0 0 0;font-family:'Segoe UI',Arial,sans-serif;font-size:9pt;color:#333333"><tr>
            <td style="padding:0 14px 0 0;vertical-align:middle"><img src="cid:logo@northline.example" width="72" height="72" alt="Northline Reporting"></td>
            <td style="padding:0;width:3px;background:linear-gradient(to bottom,#0F766E,#E0A030)"><img src="cid:divider@northline.example" width="3" height="96" alt=""></td>
            <td style="padding:0 0 0 14px;vertical-align:middle"><div style="font-size:11pt;font-weight:bold;color:#0B4F55">{Notices.Escape(person.Address.Name)}</div><div style="margin:0 0 5px 0">{Notices.Escape(person.Title ?? "")}</div>
            <table cellpadding="0" cellspacing="0" style="border-collapse:collapse;font-size:9pt;color:#333333">{Field("T", Notices.Escape(person.Phone ?? ""))}{Field("E", $"<a href=\"mailto:{person.Address.Address}\" style=\"color:#333333\">{person.Address.Address}</a>")}{Field("W", "<a href=\"https://www.northline.example\" style=\"color:#333333\">www.northline.example</a>")}</table>
            <div style="margin:5px 0 0 0;font-style:italic;color:#0F766E">Clear reports, on time.</div></td>
            </tr></table>
            """;
    }

    public static string Signature(Person person) => person.Company == null ? $"<p style=\"margin:0\">{Notices.Escape(person.Address.Name)}</p>"
        : $"<p style=\"margin:10pt 0 0 0\"><b>{Notices.Escape(person.Address.Name)}</b><br><span style=\"color:#666666;font-size:10pt\">{Notices.Escape(person.Title + " | " + person.Company)}</span></p>";

    public static string Newsletter(string title, string script) => $"""
        <table width="600" align="center" cellpadding="0" cellspacing="0" style="font-family:Georgia,serif;font-size:12pt;color:#222222">
        <tr><td style="background:#1D3557;color:#FFFFFF;padding:18px 24px;font-size:20pt">{Notices.Escape(title)}</td></tr>
        <tr><td><img src="https://images.reportcraft.example/issues/header.jpg" width="600" height="180" alt="Shelves of printed reports"></td></tr>
        <tr><td style="padding:18px 24px">{Html(script)}</td></tr>
        <tr><td style="padding:12px 24px;font-size:9pt;color:#777777">You receive this because you subscribed. <a href="https://www.reportcraft.example/unsubscribe">Unsubscribe</a>
        <img src="https://track.reportcraft.example/open.gif?m=1" width="1" height="1" alt=""></td></tr></table>
        """;

    /// <summary>A shared file sent as a link and not as a copy.</summary>
    public static string CloudLink(string name, string url) => $"""
        <table cellpadding="0" cellspacing="0" style="border:1px solid #C8C8C8;border-radius:4px;margin:6pt 0 10pt 0;font-family:'Segoe UI',sans-serif;font-size:10pt"><tr><td style="padding:8px 12px"><a href="{url}" style="font-weight:bold">{Notices.Escape(name)}</a><br><span style="color:#666666">Shared folder. People at Northline and Cove Energy can view it.</span></td></tr></table>
        """;

    public static string Quote(MailAddress from, DateTimeOffset sent, IEnumerable<MailAddress> to, IEnumerable<MailAddress> cc, string subject, string fragment)
    {
        bool arabic = IsArabic(subject);
        string Line(string english, string label, string value) => $"<b>{(arabic ? label : english)}:</b> {Notices.Escape(value)}<br>";
        var copied = string.Join("; ", cc.Select(a => a.ToString()));
        return $"<div style=\"border:none;border-top:solid #E1E1E1 1.0pt;padding:3.0pt 0 0 0;margin:14pt 0 0 0\"><p{(arabic ? " dir=\"rtl\" style=\"text-align:right\"" : "")}>"
            + Line("From", "من", from.ToString()) + Line("Sent", "تاريخ الإرسال", sent.ToString("dd MMMM yyyy HH:mm", CultureInfo.InvariantCulture)) + Line("To", "إلى", string.Join("; ", to.Select(a => a.ToString())))
            + (copied.Length > 0 ? Line("Cc", "نسخة إلى", copied) : "") + Line("Subject", "الموضوع", subject) + $"</p></div>{fragment}";
    }

    public static string Page(string body) => $"<html><head><meta charset=\"utf-8\"></head><body style=\"{Font}\">{body}</body></html>";
    public static string PlainText(string script) => Bold().Replace(Link().Replace(script, "$1 <$2>"), "$1");
}
