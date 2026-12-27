using System.Text;
using MimeKit;

namespace Correspo.Controlled;

/// <summary>Edits a message's top-level header as bytes, so the body and every other header stay exactly as submitted.</summary>
static class RawHeaders
{
    static readonly FormatOptions Format = FormatOptions.Default;

    /// <summary>Where the header block ends, not counting the blank line. The whole length when there's no body.</summary>
    static int End(byte[] mime)
    {
        int line = 0;
        for (int i = 0; i < mime.Length; i++)
        {
            if (mime[i] != '\n') continue;
            if (i == line || (i == line + 1 && mime[line] == '\r')) return line;
            line = i + 1;
        }
        return mime.Length;
    }

    public static string Text(byte[] mime) => Encoding.UTF8.GetString(mime, 0, End(mime));

    public static byte[] Edit(byte[] mime, IReadOnlyCollection<string> remove, params IEnumerable<(string Name, string Value)> add)
    {
        int end = End(mime);
        using var result = new MemoryStream(mime.Length + 256);
        foreach (var (name, value) in add) result.Write(Encoding.UTF8.GetBytes($"{name}: {value}\r\n"));
        bool keep = true;
        for (int start = 0; start < end;)
        {
            int next = Array.IndexOf(mime, (byte)'\n', start, end - start) is >= 0 and var at ? at + 1 : end;
            // A folded line belongs to the header above it, so it's kept or dropped with it.
            if (mime[start] is not ((byte)' ' or (byte)'\t'))
            {
                int colon = Array.IndexOf(mime, (byte)':', start, next - start);
                var name = colon < 0 ? "" : Encoding.ASCII.GetString(mime, start, colon - start).TrimEnd();
                keep = !remove.Contains(name, StringComparer.OrdinalIgnoreCase);
            }
            if (keep) result.Write(mime, start, next - start);
            start = next;
        }
        result.Write(mime, end, mime.Length - end);
        return result.ToArray();
    }

    public static string Addresses(IEnumerable<MailAddress> people) =>
        string.Join(",\r\n\t", people.Select(p => p.ToMailbox().ToString(Format, true)));

    public static string Date(DateTimeOffset moment) => MimeKit.Utils.DateUtils.FormatDate(moment);
}

static class Conversions
{
    public static MailboxAddress ToMailbox(this MailAddress address) => new(Encoding.UTF8, address.Name, address.Address);
    public static MailAddress ToAddress(this MailboxAddress mailbox) => new(mailbox.Name ?? "", mailbox.Address ?? "");
    public static byte[] ToBytes(this MimeMessage message)
    {
        using var stream = new MemoryStream();
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        // Text written here gets a transfer encoding that every mail server can carry. Text that was loaded keeps the one it came with.
        foreach (var part in message.BodyParts.OfType<TextPart>()) if (part.ContentTransferEncoding == ContentEncoding.Unspecified) part.Prepare(EncodingConstraint.SevenBit);
        message.WriteTo(format, stream);
        return stream.ToArray();
    }
    /// <summary>Message ids are kept without their angle brackets everywhere in this module.</summary>
    public static string BareId(this string? id) => (id ?? "").Trim().Trim('<', '>').Trim();
}
