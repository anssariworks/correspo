using MimeKit;

namespace Correspo.Formats;

/// <summary>
/// Read receipts for services that leave them to the mail program (RFC 8098). A receipt says that a message was displayed, and nothing else about its reader.
/// </summary>
public static class Receipts
{
    /// <summary>Who asked to be told, or null when nobody did or the request can't be read.</summary>
    /// <param name="headers">The raw header block of the message.</param>
    public static MailAddress? AskedBy(byte[] headers)
    {
        try
        {
            using var stream = new MemoryStream(headers);
            var list = HeaderList.Load(stream);
            return list[HeaderId.DispositionNotificationTo] is { } value && InternetAddressList.TryParse(value, out var people) && people.Mailboxes.FirstOrDefault() is { Address: { Length: > 0 } address } asked
                ? new(asked.Name ?? "", address) : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>The receipt as a complete message to <paramref name="asked"/>. It goes out through the same door as any other mail.</summary>
    public static byte[] Build(MailAddress reader, MailAddress asked, string internetMessageId, string subject, DateTimeOffset now, string token)
    {
        using var mime = new MimeMessage { Subject = "Read: " + subject.ReplaceLineEndings(" "), Date = now, MessageId = $"{token}@{(reader.Domain.Length > 0 ? reader.Domain : "correspo.invalid")}" };
        mime.From.Add(new MailboxAddress(reader.Name, reader.Address)); mime.To.Add(new MailboxAddress(asked.Name, asked.Address));
        string id = internetMessageId.Trim('<', '>', ' ');
        if (id.Length > 0) { mime.InReplyTo = id; mime.References.Add(id); }
        mime.Headers.Add("Auto-Submitted", "auto-replied");
        var note = new MessageDispositionNotification();
        note.Fields.Add("Final-Recipient", "rfc822; " + reader.Address);
        if (id.Length > 0) note.Fields.Add("Original-Message-ID", "<" + id + ">");
        note.Fields.Add("Disposition", "manual-action/MDN-sent-manually; displayed");
        mime.Body = new MultipartReport("disposition-notification")
        {
            new TextPart("plain") { Text = $"Your message \"{subject.ReplaceLineEndings(" ")}\" was displayed on {now:d MMMM yyyy} at {now:HH:mm}.\r\nThis doesn't say that it was understood or acted on.\r\n" }, note
        };
        using var output = new MemoryStream();
        var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos;
        mime.WriteTo(format, output);
        return output.ToArray();
    }
}
