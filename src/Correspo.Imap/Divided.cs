using System.Text;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace Correspo.Imap;

/// <summary>
/// Reads the text of a large message and leaves its files on the server until somebody opens one. The server tells how the message is built, and that says which part is the text.
/// A message that is small, or built in an unusual way, is read whole, so nothing is ever shown differently because of its size.
/// </summary>
static class Divided
{
    /// <summary>Marks a part by its number on the server, in contrast to a place in the complete message.</summary>
    public const char Named = '~';
    const uint Light = 256 << 10;

    public static async Task<RawMessage?> ReadAsync(ImapFolder folder, UniqueId uid, CancellationToken cancel)
    {
        var known = (await folder.FetchAsync([uid], new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Size | MessageSummaryItems.BodyStructure), cancel).ConfigureAwait(false)).FirstOrDefault(m => m.UniqueId == uid);
        // A message of one part has nothing beside its text.
        if (known is not { Size: > Light, Body: BodyPartMultipart body } || Plan(body) is not { } plan) return null;
        var formats = new Formats.MessageFormats();
        async Task<MessageContent> TextAsync(BodyPartText part)
        {
            var entity = await folder.GetBodyPartAsync(uid, part, cancel).ConfigureAwait(false);
            // One part with its own header is a complete message of its own, so its letters are read by the same rules as always.
            using var alone = new MemoryStream(); await entity.WriteToAsync(alone, cancel).ConfigureAwait(false);
            return formats.Read(default, new() { Mime = alone.ToArray() });
        }
        var shown = await TextAsync(plan.Html ?? plan.Plain!).ConfigureAwait(false);
        if (shown.Problem != null || plan is { Html: not null, Plain: not null } && Formats.MessageFormats.Empty(shown.Html)) return null;
        using var head = await folder.GetStreamAsync(uid, "HEADER", cancel).ConfigureAwait(false); using var all = new MemoryStream(); await head.CopyToAsync(all, cancel).ConfigureAwait(false);
        return new()
        {
            Native = plan.Html != null ? BodyFormat.Html : BodyFormat.PlainText, Html = plan.Html != null ? shown.Html : null, Text = plan.Html == null ? shown.Text : null, InternetHeaders = Encoding.UTF8.GetString(all.ToArray()).TrimEnd(),
            Attachments = [.. plan.Files.Select(File)]
        };
    }

    public static async Task<byte[]> FileAsync(ImapFolder folder, UniqueId uid, string id, CancellationToken cancel)
    {
        var entity = await folder.GetBodyPartAsync(uid, id.TrimStart(Named), cancel).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        if (entity is MessagePart { Message: { } message }) await message.WriteToAsync(bytes, cancel).ConfigureAwait(false);
        else if (entity is MimePart { Content: { } content }) await content.DecodeToAsync(bytes, cancel).ConfigureAwait(false);
        return bytes.ToArray();
    }

    sealed record Parts(BodyPartText? Html, BodyPartText? Plain, IReadOnlyList<BodyPart> Files);

    /// <summary>One text, perhaps in both forms, and files beside it. Anything else is null.</summary>
    static Parts? Plan(BodyPart body)
    {
        BodyPartText? html = null, plain = null; List<BodyPart> files = []; bool odd = false;
        void Walk(BodyPart part)
        {
            switch (part)
            {
                case BodyPartMultipart many:
                    if (many.ContentType.MediaSubtype.ToLowerInvariant() is not ("mixed" or "related" or "alternative")) odd = true;
                    foreach (var child in many.BodyParts) Walk(child);
                    break;
                case BodyPartMessage attached: files.Add(attached); break;
                case BodyPartText text when !text.IsAttachment && string.IsNullOrEmpty(text.FileName):
                    if (text.IsHtml && html == null) html = text; else if (text.IsPlain && plain == null) plain = text; else odd = true;
                    break;
                case BodyPartBasic file:
                    // An invitation, sealed mail and Outlook's own envelope are understood only as a whole.
                    odd |= file.ContentType.IsMimeType("text", "calendar") || file.ContentType.MediaSubtype.Contains("pkcs7", StringComparison.OrdinalIgnoreCase) || file.ContentType.MediaSubtype.Contains("pgp", StringComparison.OrdinalIgnoreCase)
                        || file.ContentType.MediaSubtype.Contains("tnef", StringComparison.OrdinalIgnoreCase) || "winmail.dat".Equals(file.FileName, StringComparison.OrdinalIgnoreCase) || file.ContentType.IsMimeType("message", "*") || file.ContentLocation != null && file.ContentId == null;
                    files.Add(file);
                    break;
            }
        }
        Walk(body);
        // Both forms side by side, outside a choice between them, are two texts and not one.
        if (html != null && plain != null && !Alternative(body, html, plain)) odd = true;
        return odd || html == null && plain == null ? null : new(html, plain, files);
    }
    static bool Alternative(BodyPart part, BodyPart one, BodyPart other) => part is BodyPartMultipart many && (many.ContentType.IsMimeType("multipart", "alternative") && Holds(many, one) && Holds(many, other) || many.BodyParts.Any(p => Alternative(p, one, other)));
    static bool Holds(BodyPart part, BodyPart wanted) => part == wanted || part is BodyPartMultipart many && many.BodyParts.Any(p => Holds(p, wanted));

    static AttachmentInfo File(BodyPart part, int number)
    {
        var basic = (BodyPartBasic)part; bool message = part is BodyPartMessage; string type = message ? "message/rfc822" : basic.ContentType.MimeType.ToLowerInvariant();
        string name = (basic.FileName ?? (part as BodyPartMessage)?.Envelope?.Subject ?? "").Trim();
        if (message) name = (name.Length > 0 ? name.Replace('/', '-').Replace('\\', '-') : "message") + (name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? "" : ".eml");
        name = Formats.MessageFormats.FileName(name, type, number + 1);
        if (type == "application/octet-stream") type = MimeTypes.GetMimeType(name);
        // Written as letters, a file is a third longer than it is, and every line of it ends with two more.
        long size = "base64".Equals(basic.ContentTransferEncoding, StringComparison.OrdinalIgnoreCase) ? basic.Octets * 3L / 4 * 76 / 78 : basic.Octets;
        return new(Named + part.PartSpecifier, name, type, size, ContentId: message ? null : basic.ContentId?.Trim('<', '>', ' '), Kind: message ? AttachmentKind.Message : AttachmentKind.File);
    }
}
