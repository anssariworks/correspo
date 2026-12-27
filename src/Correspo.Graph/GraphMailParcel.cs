using System.Text;
using MimeKit;
using MimeKit.IO;

namespace Correspo.Graph;

/// <summary>A file that is too heavy to travel inside the message and is added to the draft by itself.</summary>
internal sealed record Heavy(string Name, string Type, byte[] Bytes, bool Inline, string? ContentId);

/// <summary>A finished message in the form Microsoft takes it: complete up to a certain size, and beyond that with its heaviest files beside it.</summary>
internal sealed record Parcel(byte[] Mime, IReadOnlyList<Heavy> Files, bool ReadReceipt, bool DeliveryReceipt)
{
    /// <summary>Microsoft takes requests of up to about 4 MB, and base64 makes the message a third longer.</summary>
    public const int Whole = 2_500_000;
    static readonly string[] hidden = ["Bcc", "Resent-Bcc"];

    public static Parcel Pack(Submission s)
    {
        var mime = Without(s.Mime, hidden);
        MimeMessage message;
        try { message = MimeMessage.Load(new MemoryStream(mime, false)); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException) { throw new MailException(MailError.Rejected, "The message isn't complete, so it can't be sent.", ex); }
        using (message)
        {
            if (message.From.Mailboxes.ToArray() is not [var from] || !s.From.Same(from.Address)) throw new MailException(MailError.Rejected, "The From line doesn't match the address the message is being sent from.");
            bool read = message.Headers.Contains(HeaderId.DispositionNotificationTo), delivered = message.Headers.Contains(HeaderId.ReturnReceiptTo);
            if (mime.Length <= Whole) return new(mime, [], read, delivered);

            var parts = new List<(Multipart Holder, MimeEntity Part, long Size)>();
            Collect(message.Body, parts);
            long left = mime.Length;
            var heavy = parts.OrderByDescending(p => p.Size).TakeWhile(p => left > Whole && (left -= p.Size) > long.MinValue).Select(p => p.Part).ToHashSet();
            if (heavy.Count == 0) return new(mime, [], read, delivered);
            var files = parts.Where(p => heavy.Contains(p.Part)).Select(p => Take(p.Part)).ToArray();
            foreach (var (holder, part, _) in parts) if (heavy.Contains(part)) holder.Remove(part);
            using var output = new MemoryStream();
            message.WriteTo(Dos(), output);
            return new(output.ToArray(), files, read, delivered);
        }
    }

    static FormatOptions Dos() { var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos; return format; }

    /// <summary>Every file and picture of the message in its order. The text itself has to stay.</summary>
    static void Collect(MimeEntity? entity, List<(Multipart, MimeEntity, long)> parts)
    {
        if (entity is not Multipart holder) return;
        foreach (var part in holder)
            if (part is Multipart) Collect(part, parts);
            else if (part is MessagePart || part is MimePart && (part.IsAttachment || part is not TextPart))
            {
                using var measure = new MeasuringStream();
                part.WriteTo(measure);
                parts.Add((holder, part, measure.Length));
            }
    }

    static Heavy Take(MimeEntity part)
    {
        using var bytes = new MemoryStream();
        if (part is MessagePart { Message: { } message } attached)
        {
            message.WriteTo(Dos(), bytes);
            var name = attached.ContentDisposition?.FileName ?? attached.ContentType.Name ?? message.Subject ?? "message";
            // As a plain file, because a message part may not be encoded, and what adds it can't know that.
            return new(name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? name : name + ".eml", "application/octet-stream", bytes.ToArray(), false, null);
        }
        var file = (MimePart)part;
        file.Content?.DecodeTo(bytes);
        var id = file.ContentId is { Length: > 0 } given ? given.Trim('<', '>', ' ') : null;
        return new(file.FileName ?? "attachment", file.ContentType.MimeType, bytes.ToArray(), !file.IsAttachment && id != null, id);
    }

    /// <summary>The message without some lines of its own header. Every other byte stays as it is.</summary>
    static byte[] Without(byte[] mime, string[] names)
    {
        using var kept = new MemoryStream(mime.Length);
        bool keep = true;
        int at = 0;
        while (at < mime.Length)
        {
            int next = Array.IndexOf(mime, (byte)'\n', at) is >= 0 and var end ? end + 1 : mime.Length;
            var line = mime.AsSpan(at, next - at);
            if (line.TrimEnd("\r\n"u8).IsEmpty) break;
            // A line that begins with a space goes on with the one before it.
            if (line[0] is not ((byte)' ' or (byte)'\t')) keep = line.IndexOf((byte)':') is not (> 0 and var colon) || !names.Contains(Encoding.ASCII.GetString(line[..colon]).Trim(), StringComparer.OrdinalIgnoreCase);
            if (keep) kept.Write(line);
            at = next;
        }
        kept.Write(mime, at, mime.Length - at);
        return kept.ToArray();
    }
}
