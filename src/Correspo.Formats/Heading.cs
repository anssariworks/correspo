using System.Text;
using System.Text.RegularExpressions;
using MimeKit.Utils;

namespace Correspo.Formats;

/// <summary>The lines above a message that has no mailbox entry, such as an attached one, read from its own headers.</summary>
public static partial class Heading
{
    static readonly string[] Shown = ["From", "Date", "To", "Cc", "Subject"];
    [GeneratedRegex(@"\r?\n[ \t]+")] private static partial Regex Fold();
    [GeneratedRegex(@"^([!-9;-~]+)[ \t]*:(.*)$")] private static partial Regex Field();

    /// <summary>One line for each field that is present. A field given twice counts once, and a folded line never passes for a field of its own.</summary>
    public static IReadOnlyList<(string Name, string Value)> Read(string? headers)
    {
        var fields = Fold().Replace(headers ?? "", " ").Split('\n').Select(l => Field().Match(l.TrimEnd('\r'))).Where(m => m.Success)
            .ToLookup(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        return [.. Shown.Where(fields.Contains).Select(name => (name, Plain(fields[name].First()))).Where(f => f.Item2.Length > 0)];
    }

    /// <summary>The moment its line "Date" names.</summary>
    public static DateTimeOffset? Moment(string value) => DateUtils.TryParse(value, out var at) && at != default ? at : null;

    static string Plain(string value)
    {
        var text = Rfc2047.DecodeText(Encoding.UTF8.GetBytes(value.Trim()));
        return PlainMarks.Strip(new string([.. text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)])).Trim();
    }
}
