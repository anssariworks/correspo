using System.Text;
using MimeKit;
using MimeKit.Text;
using MimeKit.Tnef;

namespace Correspo.Controlled;

/// <summary>What the service needs to know about a message. Read once, then shared by every copy that gets delivered.</summary>
sealed record Parsed
{
    static readonly string[] BulkPrecedence = ["bulk", "list", "junk"];

    public required MessageHeader Header { get; init; }
    /// <summary>Readable body text, for rules and quoting.</summary>
    public required string Text { get; init; }
    public string? Calendar { get; init; }
    public string? ReadReceiptTo { get; init; }
    public bool DeliveryReceipt { get; init; }
    /// <summary>Sent by a machine or to a list. Nothing automatic may answer or forward it.</summary>
    public bool Automatic { get; init; }
    public string InternetHeaders { get; init; } = "";
    /// <summary>What rules may ask about a message beyond its header.</summary>
    public RuleTrait Traits { get; init; }
    public RuleRequest? Requested { get; init; }

    /// <summary>Null when the bytes aren't a message at all.</summary>
    public static Parsed? Read(byte[] mime, ItemKind? kind = null)
    {
        try
        {
            using var stream = new MemoryStream(mime, false);
            using var message = MimeMessage.Load(stream);
            return message.Headers.Count == 0 ? null : Read(message, mime.Length, kind);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or IOException or NotSupportedException) { return null; }
    }

    static Parsed Read(MimeMessage message, int size, ItemKind? kind)
    {
        var parts = Parts(message.Body);
        var calendar = parts.Select(p => p.Entity).OfType<TextPart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"));
        var from = message.From.Mailboxes.FirstOrDefault()?.ToAddress() ?? new("", "");
        var sender = message.Sender?.ToAddress();
        var text = message.TextBody ?? (message.HtmlBody is { } html ? PlainText(html) : calendar?.Text ?? "");
        var headers = message.Headers;
        return new()
        {
            Text = text,
            Calendar = calendar?.Text,
            ReadReceiptTo = headers[HeaderId.DispositionNotificationTo] is { } to && InternetAddressList.TryParse(to, out var list) ? list.Mailboxes.FirstOrDefault()?.Address : null,
            DeliveryReceipt = headers.Contains(HeaderId.ReturnReceiptTo),
            Automatic = headers[HeaderId.AutoSubmitted] is { } auto && !auto.Trim().StartsWith("no", StringComparison.OrdinalIgnoreCase)
                || headers[HeaderId.Precedence] is { } precedence && BulkPrecedence.Contains(precedence.Trim(), StringComparer.OrdinalIgnoreCase)
                || headers.Contains(HeaderId.ListId) || headers.Contains(HeaderId.ListUnsubscribe)
                || headers["X-Auto-Response-Suppress"] is { } suppress && !suppress.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)
                || message.Body is MultipartReport,
            InternetHeaders = string.Join("\n", headers.Select(h => $"{h.Field}: {h.Value}")), Traits = TraitsOf(message), Requested = RequestOf(headers["X-Message-Flag"]),
            Header = new()
            {
                Key = default, FolderId = "",
                InternetMessageId = message.MessageId.BareId(),
                InReplyTo = message.InReplyTo.BareId() is { Length: > 0 } parent ? parent : null,
                References = [.. message.References.Select(r => r.BareId()).Where(r => r.Length > 0)],
                Subject = message.Subject ?? "",
                From = from,
                Sender = sender != null && !sender.Same(from.Address) ? sender : null,
                ReplyTo = People(message.ReplyTo), To = People(message.To), Cc = People(message.Cc), Bcc = People(message.Bcc),
                Sent = message.Date == DateTimeOffset.MinValue ? default : message.Date,
                Importance = ImportanceOf(message),
                Sensitivity = headers["Sensitivity"]?.Trim().ToLowerInvariant() switch
                {
                    "personal" => Sensitivity.Personal, "private" => Sensitivity.Private,
                    "company-confidential" or "confidential" => Sensitivity.Confidential, _ => Sensitivity.Normal
                },
                Kind = kind ?? KindOf(message, calendar),
                AttachmentNames = [.. parts.Where(p => !p.Inline).Select(p => p.Name)],
                Preview = Shorten(text, 220),
                Size = size,
                ReadReceiptRequested = headers.Contains(HeaderId.DispositionNotificationTo)
            }
        };
    }

    static MailAddress[] People(InternetAddressList list) => [.. list.Mailboxes.Select(m => m.ToAddress())];

    static Importance ImportanceOf(MimeMessage message) => (message.Importance, message.Priority, message.XPriority) switch
    {
        (MessageImportance.High, _, _) or (_, MessagePriority.Urgent, _) or (_, _, XMessagePriority.High or XMessagePriority.Highest) => Importance.High,
        (MessageImportance.Low, _, _) or (_, MessagePriority.NonUrgent, _) or (_, _, XMessagePriority.Low or XMessagePriority.Lowest) => Importance.Low,
        _ => Importance.Normal
    };

    static RuleTrait TraitsOf(MimeMessage message)
    {
        var (body, headers) = (message.Body?.ContentType, message.Headers); string auto = headers[HeaderId.AutoSubmitted]?.Trim() ?? "", content = headers["Content-Class"]?.Trim() ?? "";
        bool Is(string type, string part) => body?.IsMimeType(type, part) == true;
        bool sealing = Is("application", "pkcs7-mime") || Is("application", "x-pkcs7-mime"), signs = sealing && body!.Parameters["smime-type"] == "signed-data";
        var all = RuleTrait.None; void Add(bool on, RuleTrait trait) { if (on) all |= trait; }
        Add(auto.StartsWith("auto-replied", StringComparison.OrdinalIgnoreCase) && message.Body is not MultipartReport, RuleTrait.AutomaticReply); Add(auto.StartsWith("auto-forwarded", StringComparison.OrdinalIgnoreCase), RuleTrait.Forwarded);
        Add(message.Body is MultipartReport report && report.OfType<MessageDeliveryStatus>().SelectMany(s => s.StatusGroups).Any(g => g["Action"]?.Trim().Equals("failed", StringComparison.OrdinalIgnoreCase) == true), RuleTrait.DeliveryReport);
        Add(Is("multipart", "encrypted") || sealing && !signs, RuleTrait.Encrypted); Add(Is("multipart", "signed") || signs, RuleTrait.Signed); Add(Is("multipart", "voice-message") || content.Equals("voice", StringComparison.OrdinalIgnoreCase), RuleTrait.Voicemail);
        Add(headers.Contains("X-MS-Exchange-Organization-Approval-Initiator"), RuleTrait.ApprovalRequest); Add(content.Equals("rpmsg.message", StringComparison.OrdinalIgnoreCase), RuleTrait.Protected);
        return all;
    }
    /// <summary>Outlook writes the request in words: "Follow up", "No Response Necessary". Words of the sender's own are a request as well, only none with a name.</summary>
    static RuleRequest? RequestOf(string? words) => string.IsNullOrWhiteSpace(words) ? null : words.Trim().Equals("For Your Information", StringComparison.OrdinalIgnoreCase) ? RuleRequest.Fyi : Enum.TryParse<RuleRequest>(words.Replace(" ", ""), true, out var known) ? known : RuleRequest.Any;

    static ItemKind KindOf(MimeMessage message, TextPart? calendar)
    {
        if (message.Body is MultipartReport report)
            return report.ReportType?.ToLowerInvariant() switch { "disposition-notification" => ItemKind.ReadReceipt, "delivery-status" => ItemKind.DeliveryReport, _ => ItemKind.Mail };
        return ItemKinds.OfMethod(calendar?.ContentType.Parameters["method"]);
    }

    /// <summary>One attachment or inline image. <paramref name="Open"/> gives its decoded bytes.</summary>
    public sealed record Part(string Id, string Name, MimeEntity Entity, bool Inline, Func<byte[]> Open);

    /// <summary>Files, inline images and attached messages in document order, looking inside winmail.dat. Body text and report parts aren't listed.</summary>
    public static List<Part> Parts(MimeEntity? root)
    {
        int next = 0;
        return [.. Walk(root, false)];

        IEnumerable<Part> Walk(MimeEntity? entity, bool related)
        {
            switch (entity)
            {
                case Multipart multipart:
                    bool within = multipart is MultipartRelated || (related && multipart is not MultipartReport);
                    foreach (var part in multipart.ToList().SelectMany(child => Walk(child, within))) yield return part;
                    break;
                case MessagePart attached when attached is not TextRfc822Headers:
                    yield return new($"{++next}", Named(attached.ContentDisposition?.FileName ?? attached.ContentType.Name ?? attached.Message?.Subject, ".eml"), attached, false, () => attached.Message?.ToBytes() ?? []);
                    break;
                case TnefPart tnef:
                    foreach (var part in Unwrap(tnef, $"{++next}")) yield return part;
                    break;
                case MessageDeliveryStatus or MessageDispositionNotification: break;
                case TextPart { IsAttachment: false } text when text.ContentType.IsMimeType("text", "calendar") || string.IsNullOrEmpty(text.FileName): yield return new("", "", text, true, () => []); break;
                case MimePart part:
                    bool inline = !part.IsAttachment && part.ContentId != null && related;
                    yield return new($"{++next}", Named(part.FileName, inline ? ".img" : ".dat"), part, inline, () => Decode(part));
                    break;
            }
        }
    }

    static List<Part> Unwrap(TnefPart part, string id)
    {
        List<Part> found = [];
        try
        {
            using var message = part.LoadTnefMessage();
            for (int i = 0; i < message.Attachments.Count; i++)
            {
                using var stream = new MemoryStream();
                if (message.Attachments[i] is { HasContent: true } attachment)
                {
                    using var source = attachment.OpenRead();
                    source.CopyTo(stream);
                }
                var bytes = stream.ToArray();
                found.Add(new($"{id}.{i + 1}", Named(message.Attachments[i].FileName, ".dat"), part, false, () => bytes));
            }
            return found;
        }
        catch (Exception ex) when (ex is FormatException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // An unreadable wrapper is still a file the user received.
            return [new(id, part.FileName ?? "winmail.dat", part, false, () => Decode(part))];
        }
    }

    static byte[] Decode(MimePart part)
    {
        using var stream = new MemoryStream();
        part.Content?.DecodeTo(stream);
        return stream.ToArray();
    }

    static string Named(string? name, string extension) =>
        string.IsNullOrWhiteSpace(name) ? "Attachment" + extension : extension == ".eml" && !name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? name + extension : name;

    public static string PlainText(string html)
    {
        var text = new StringBuilder(html.Length / 2);
        var tokenizer = new HtmlTokenizer(new StringReader(html)) { DecodeCharacterReferences = true };
        int hidden = 0;
        while (tokenizer.ReadNextToken(out var token))
            switch (token)
            {
                case HtmlTagToken { Id: HtmlTagId.Style or HtmlTagId.Script or HtmlTagId.Title } tag: hidden = Math.Max(0, hidden + (tag.IsEndTag ? -1 : tag.IsEmptyElement ? 0 : 1)); break;
                case HtmlTagToken { Id: HtmlTagId.Br or HtmlTagId.P or HtmlTagId.Div or HtmlTagId.TR or HtmlTagId.LI or HtmlTagId.H1 or HtmlTagId.H2 or HtmlTagId.H3 or HtmlTagId.Table }: text.Append('\n'); break;
                case HtmlTagToken { Id: HtmlTagId.TD or HtmlTagId.TH }: text.Append(' '); break;
                case HtmlDataToken data when hidden == 0 && token is not HtmlScriptDataToken: text.Append(data.Data); break;
            }
        return text.ToString();
    }

    /// <summary>One line of at most <paramref name="limit"/> characters, never cutting a surrogate pair.</summary>
    public static string Shorten(string text, int limit)
    {
        var line = new StringBuilder(limit);
        foreach (char c in text)
        {
            if (line.Length >= limit) break;
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) line.Append(c);
            else if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
        }
        if (line.Length > 0 && char.IsHighSurrogate(line[^1])) line.Length--;
        return line.ToString().TrimEnd();
    }
}
