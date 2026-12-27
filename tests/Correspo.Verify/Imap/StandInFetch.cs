using System.Globalization;
using System.Text;
using MimeKit;
using MimeKit.Utils;

namespace Correspo.Verify.ImapFakes;

/// <summary>Writes the parts of a FETCH answer: envelope, structure, flags and bytes.</summary>
static class StandInFetch
{
    public static string Answer(Slot slot, List<StandInImap.Word> items, bool uid, bool modseq, out bool read)
    {
        var letter = slot.Letter;
        List<string> say = [];
        read = false;
        if (uid && !items.Any(i => i.Text.Equals("UID", StringComparison.OrdinalIgnoreCase))) say.Add("UID " + slot.Uid);
        for (int i = 0; i < items.Count; i++)
        {
            string item = items[i].Text, upper = item.ToUpperInvariant();
            if (upper is "BODY.PEEK[HEADER.FIELDS" or "BODY[HEADER.FIELDS") throw new InvalidOperationException("split item");
            if (upper == "UID") say.Add("UID " + slot.Uid);
            else if (upper == "FLAGS") say.Add($"FLAGS ({string.Join(' ', letter.Flags)})");
            else if (upper == "INTERNALDATE") say.Add("INTERNALDATE \"" + letter.Arrived.ToString("dd-MMM-yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + letter.Arrived.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", "") + "\"");
            else if (upper == "RFC822.SIZE") say.Add("RFC822.SIZE " + letter.Bytes.Length);
            else if (upper == "MODSEQ") say.Add($"MODSEQ ({slot.Mod})");
            else if (upper == "X-GM-MSGID") say.Add("X-GM-MSGID " + letter.Id);
            else if (upper == "X-GM-THRID") say.Add("X-GM-THRID " + letter.Thread);
            else if (upper == "X-GM-LABELS") say.Add($"X-GM-LABELS ({Labels(letter)})");
            else if (upper == "ENVELOPE") say.Add("ENVELOPE " + Envelope(letter.Mime));
            else if (upper == "BODYSTRUCTURE") say.Add("BODYSTRUCTURE " + Structure(letter.Mime.Body!));
            else if (upper.StartsWith("BODY", StringComparison.Ordinal))
            {
                read |= !upper.StartsWith("BODY.PEEK", StringComparison.Ordinal);
                string section = item[(item.IndexOf('[') + 1)..item.LastIndexOf(']')], partial = item[(item.LastIndexOf(']') + 1)..];
                var bytes = Section(letter, section);
                string origin = "";
                if (partial.Length > 0)
                {
                    var range = partial.Trim('<', '>').Split('.');
                    int from = int.Parse(range[0]);
                    bytes = [.. bytes.Skip(from).Take(int.Parse(range[1]))];
                    origin = $"<{from}>";
                }
                say.Add($"BODY[{section}]{origin} {Literal(Wire.Raw(bytes))}");
            }
            else throw new InvalidOperationException("unknown item " + item);
        }
        if (modseq && !items.Any(i => i.Text.Equals("MODSEQ", StringComparison.OrdinalIgnoreCase))) say.Add($"MODSEQ ({slot.Mod})");
        return string.Join(' ', say);
    }

    public static string Labels(Letter letter) => string.Join(' ', letter.Labels.Select(l => Text(StandInImap.Utf7(l))));
    static string Literal(string raw) => $"{{{raw.Length}}}\r\n{raw}";
    static string Text(string? value) => value == null ? "NIL" : value.All(c => c is >= ' ' and <= '~') ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : Literal(Wire.Raw(Encoding.UTF8.GetBytes(value)));

    static byte[] Section(Letter letter, string section)
    {
        if (section.Length == 0) return letter.Bytes;
        if (section.StartsWith("HEADER.FIELDS", StringComparison.OrdinalIgnoreCase))
        {
            var names = section[(section.IndexOf('(') + 1)..section.IndexOf(')')].Split(' ').ToHashSet(StringComparer.OrdinalIgnoreCase);
            var text = new StringBuilder();
            foreach (var header in letter.Mime.Headers.Where(h => names.Contains(h.Field))) text.Append(header.Field).Append(": ").Append(header.Value.ReplaceLineEndings("\r\n ")).Append("\r\n");
            return Encoding.UTF8.GetBytes(text + "\r\n");
        }
        if (section.Equals("HEADER", StringComparison.OrdinalIgnoreCase)) return letter.Bytes[..(letter.Bytes.AsSpan().IndexOf("\r\n\r\n"u8) + 4)];
        if (section.Equals("TEXT", StringComparison.OrdinalIgnoreCase)) return letter.Bytes[(letter.Bytes.AsSpan().IndexOf("\r\n\r\n"u8) + 4)..];
        // "2.MIME" is the header of a part. The part itself is what stands below it, and of an attached message that is the message.
        bool head = section.EndsWith(".MIME", StringComparison.OrdinalIgnoreCase); if (head) section = section[..^5];
        MimeEntity? entity = letter.Mime.Body;
        foreach (int index in section.Split('.').Select(int.Parse))
            entity = entity is Multipart many ? many[index - 1] : entity is MessagePart { Message.Body: { } inner } ? inner is Multipart parts ? parts[index - 1] : inner : index == 1 ? entity : throw new InvalidOperationException("no part " + section);
        using var output = new MemoryStream();
        if (head) { var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos; entity!.Headers.WriteTo(format, output); }
        else if (entity is MimePart part) part.Content?.WriteTo(output); else if (entity is MessagePart { Message: { } attached }) attached.WriteTo(output); else entity!.WriteTo(output);
        return output.ToArray();
    }

    static string Envelope(MimeMessage m) =>
        $"({Text(m.Headers["Date"])} {Encoded(m.Headers, "Subject")} {People(m.From)} {(m.Sender == null ? People(m.From) : People([m.Sender]))} {(m.ReplyTo.Count == 0 ? People(m.From) : People(m.ReplyTo))} {People(m.To)} {People(m.Cc)} {People(m.Bcc)} {Text(m.Headers["In-Reply-To"])} {Text(m.Headers["Message-ID"])})";
    /// <summary>Servers hand over encoded words as they stand in the message.</summary>
    static string Encoded(HeaderList headers, string name) => headers.FirstOrDefault(h => h.Field == name) is { } header ? Text(Encoding.UTF8.GetString(header.RawValue).Trim().ReplaceLineEndings("").Replace("\t", " ")) : "NIL";
    static string People(InternetAddressList list) => list.Count == 0 ? "NIL" : "(" + string.Concat(list.Mailboxes.Select(p =>
        $"({(string.IsNullOrEmpty(p.Name) ? "NIL" : Text(Encoding.ASCII.GetString(Rfc2047.EncodePhrase(Encoding.UTF8, p.Name))))} NIL {Text(p.Address.Split('@')[0])} {Text(p.Address.Split('@')[^1])})")) + ")";

    static string Parameters(IEnumerable<Parameter> all) => all.Any() ? "(" + string.Join(' ', all.Select(p => Text(p.Name) + " " + Text(p.Value.All(char.IsAscii) ? p.Value : Encoding.ASCII.GetString(Rfc2047.EncodeText(Encoding.UTF8, p.Value))))) + ")" : "NIL";
    static string Disposition(MimeEntity e) => e.ContentDisposition is { } d ? $"({Text(d.Disposition)} {Parameters(d.Parameters)})" : "NIL";

    static string Encoding7(MimeEntity entity) => (entity as MimePart)?.ContentTransferEncoding switch { ContentEncoding.EightBit => "8bit", ContentEncoding.Base64 => "base64", ContentEncoding.QuotedPrintable => "quoted-printable", _ => "7bit" };

    static string Structure(MimeEntity entity)
    {
        var type = entity.ContentType;
        if (entity is Multipart many) return $"({string.Concat(many.Select(Structure))} {Text(type.MediaSubtype)} {Parameters(type.Parameters)} {Disposition(entity)} NIL)";
        long size;
        using (var output = new MemoryStream()) { if (entity is MimePart { Content: { } content }) content.WriteTo(output); else entity.WriteTo(output); size = output.Length; }
        string head = $"({Text(type.MediaType)} {Text(type.MediaSubtype)} {Parameters(type.Parameters)} {Text(entity.ContentId == null ? null : "<" + entity.ContentId + ">")} NIL {Text(Encoding7(entity))} {size}";
        string tail = $" NIL {Disposition(entity)} NIL)";
        return entity switch
        {
            MessagePart { Message: { } inner } => $"{head} {Envelope(inner)} {Structure(inner.Body!)} 10{tail}",
            _ when type.MediaType.Equals("text", StringComparison.OrdinalIgnoreCase) => $"{head} 5{tail}",
            _ => head + tail
        };
    }
}
