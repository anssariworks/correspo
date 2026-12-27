using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using MimeKit;
using MimeKit.Utils;

namespace Correspo.Formats;

/// <summary>Builds the message as other mail programs expect it. Bcc has no input here, so it can't appear.</summary>
static partial class MimeEncoder
{
    const string SealedMark = "company:";
    [GeneratedRegex(@"^data:(image/[\w.+-]+)(?:;[\w=-]+)*;base64,", RegexOptions.IgnoreCase)] private static partial Regex Data();
    [GeneratedRegex("^[A-Za-z][A-Za-z-]{0,30}$")] private static partial Regex Token();

    public static byte[] Encode(OutgoingMessage message)
    {
        using var mime = new MimeMessage();
        mime.From.Add(Address(message.From));
        if (message.Sender is { } sender && !sender.Same(message.From.Address)) mime.Sender = Address(sender);
        mime.To.AddRange(message.To.Select(Address));
        mime.Cc.AddRange(message.Cc.Select(Address));
        mime.Subject = OneLine(message.Subject);
        mime.Date = message.Date == default ? TimeProvider.System.GetLocalNow() : message.Date;
        mime.Headers.Replace(HeaderId.MessageId, "<" + (MessageId(message.InternetMessageId) ?? MimeUtils.GenerateMessageId("correspo.invalid")) + ">");
        if (MessageId(message.InReplyTo) is { } parent) mime.Headers.Replace(HeaderId.InReplyTo, "<" + parent + ">");
        var chain = message.References.Select(MessageId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        // One id per line keeps long chains inside the line limit.
        if (chain.Length > 0) mime.Headers.Replace(HeaderId.References, string.Join(" ", chain.Select(r => "<" + r + ">")));
        if (message.Importance != Importance.Normal)
        {
            bool high = message.Importance == Importance.High;
            mime.Headers.Add(HeaderId.Importance, high ? "high" : "low");
            mime.Headers.Add(HeaderId.XPriority, high ? "1" : "5");
        }
        if (message.Sensitivity != Sensitivity.Normal)
            mime.Headers.Add(HeaderId.Sensitivity, message.Sensitivity switch { Sensitivity.Personal => "Personal", Sensitivity.Private => "Private", _ => "Company-Confidential" });
        var reports = Address(message.Sender ?? message.From);
        if (message.ReadReceipt) mime.Headers.Add(HeaderId.DispositionNotificationTo, "<" + reports.GetAddress(true) + ">");
        if (message.DeliveryReceipt) mime.Headers.Add(HeaderId.ReturnReceiptTo, "<" + reports.GetAddress(true) + ">");

        mime.Body = Body(message);
        using var output = new MemoryStream();
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        format.ParameterEncodingMethod = ParameterEncodingMethod.Rfc2231;
        mime.WriteTo(format, output);
        return output.ToArray();
    }

    static MimeEntity Body(OutgoingMessage message)
    {
        var alternatives = new Multipart("alternative");
        var (html, images, signature) = Pictures(message);
        string plainText = PlainText.FromHtml(html, addresses: true);
        // The company's own words, in both forms, after everything that reads or rewrites markup is done.
        if (signature != null) { plainText = plainText.Replace(signature, message.Signature!.Text); html = html.Replace(signature, message.Signature.Html); }
        alternatives.Add(Text("plain", plainText));
        if (message.Format != BodyFormat.PlainText)
        {
            var markup = Text("html", "<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\"></head><body>" + html + "</body></html>");
            if (images.Count == 0) alternatives.Add(markup);
            else
            {
                var related = new Multipart("related") { markup };
                related.ContentType.Parameters["type"] = "text/html";
                foreach (var image in images) related.Add(image);
                alternatives.Add(related);
            }
        }
        if (!string.IsNullOrWhiteSpace(message.Calendar))
        {
            var invitation = Text("calendar", message.Calendar);
            if (message.CalendarMethod is { } method && Token().IsMatch(method.Trim())) invitation.ContentType.Parameters["method"] = method.Trim().ToUpperInvariant();
            alternatives.Add(invitation);
        }
        MimeEntity body = alternatives;
        if (alternatives.Count == 1) { body = alternatives[0]; alternatives.Clear(); }

        var files = message.Attachments.Where(a => !(a.Info.Inline && a.Info.ContentId is { Length: > 0 }) && a.Info.Kind != AttachmentKind.CloudLink).ToArray();
        bool plain = message.Format == BodyFormat.PlainText;
        if (files.Length == 0 && !(plain && images.Count > 0)) return body;
        var mixed = new Multipart("mixed") { body };
        // Plain text can't show a picture, so it travels as a file instead of disappearing.
        if (plain) foreach (var image in images) { image.ContentDisposition!.Disposition = ContentDisposition.Attachment; mixed.Add(image); }
        foreach (var (info, bytes) in files) mixed.Add(info.Kind == AttachmentKind.Message ? Message(info, bytes) : File(info.Name, info.ContentType, Discreet(info.Name, bytes), ContentDisposition.Attachment));
        return mixed;
    }

    static TextPart Text(string subtype, string text)
    {
        var part = new TextPart(subtype);
        part.SetText(Encoding.UTF8, PlainText.Normalise(text).Replace("\n", "\r\n"));
        part.ContentTransferEncoding = part.GetBestEncoding(EncodingConstraint.SevenBit);
        return part;
    }

    /// <summary>
    /// Final body and the pictures it really shows. A picture the author deleted from the text is left out, since nobody could see that it's
    /// still attached. Pasted data: images become ordinary parts, because Outlook and most webmail don't display them.
    /// </summary>
    /// <returns>Signature is the mark that stands where the company signature belongs, or null without one.</returns>
    static (string Html, List<MimePart> Images, string? Signature) Pictures(OutgoingMessage message)
    {
        using var document = MailHtml.Parse(message.Html);
        MailHtml.Clean(document, null);
        if (document.Body is not { } body) return ("", [], null);
        string? signature = null;
        // The sender's own stands above the quoted messages, which keep theirs as they came.
        if (message.Signature != null && body.QuerySelectorAll($"[data-signature^='{SealedMark}']").FirstOrDefault(e => e.Closest("[data-source]") == null) is { } place) place.TextContent = signature = "correspo" + Guid.NewGuid().ToString("N");
        foreach (var marked in body.QuerySelectorAll("[data-source],[data-signature]")) { marked.RemoveAttribute("data-source"); if (!message.Unsent) marked.RemoveAttribute("data-signature"); }

        var known = new Dictionary<string, (DraftAttachment Info, byte[] Bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in message.Attachments) if (a.Info.Inline && a.Info.ContentId is { Length: > 0 } id) known.TryAdd(id.Trim('<', '>', ' '), a);
        var used = new Dictionary<string, MimePart>(StringComparer.Ordinal);
        string? Refer(string url)
        {
            string key;
            if (Data().Match(url) is { Success: true } data)
            {
                if (used.TryGetValue(url, out var same)) return "cid:" + same.ContentId;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(Uri.UnescapeDataString(url[data.Length..])); }
                catch (FormatException) { return null; }
                var type = data.Groups[1].Value.ToLowerInvariant();
                key = url;
                used[key] = File($"image{used.Count + 1:000}{(MimeTypes.TryGetExtension(type, out var extension) ? extension : ".png")}", type, bytes, ContentDisposition.Inline);
                SetId(used[key], $"image{used.Count:000}.{Guid.NewGuid():N}@correspo.invalid");
            }
            else if (url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            {
                var id = Urls.ContentId(url);
                if (!known.TryGetValue(id, out var picture)) return url;
                key = id.ToLowerInvariant();
                if (!used.ContainsKey(key)) SetId(used[key] = File(picture.Info.Name, picture.Info.ContentType, picture.Bytes, ContentDisposition.Inline), id);
            }
            else return url;
            return "cid:" + used[key].ContentId;
        }
        foreach (var image in body.QuerySelectorAll("img[src]"))
            if (Refer(image.GetAttribute("src")!) is { } url) image.SetAttribute("src", url); else image.Remove();
        foreach (var element in body.QuerySelectorAll("[background]"))
            if (Refer(element.GetAttribute("background")!) is { } url) element.SetAttribute("background", url); else element.RemoveAttribute("background");
        foreach (var element in body.QuerySelectorAll("[style*='url(']"))
            element.SetAttribute("style", CssUrl().Replace(element.GetAttribute("style")!, m => Refer(m.Groups[1].Value) is { } url ? $"url(\"{url}\")" : "none"));

        foreach (var (info, _) in message.Attachments)
            if (info.Kind == AttachmentKind.CloudLink && Urls.Link(info.Url ?? "") is { } link && !body.QuerySelectorAll("a[href]").Any(a => a.GetAttribute("href") == link))
            {
                var line = document.CreateElement("p");
                line.InnerHtml = $"<a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(info.Name)}</a>";
                var quote = body.QuerySelector("." + Quotation.Marker);
                if (quote?.Parent is { } parent) parent.InsertBefore(line, quote); else body.AppendChild(line);
            }
        return (body.InnerHtml, [.. used.Values], signature);
    }
    [GeneratedRegex(@"url\(""([^""]*)""\)")] private static partial Regex CssUrl();

    /// <summary>Set as a header because MimeKit refuses ids without a domain, which some mail programs do use.</summary>
    static void SetId(MimePart part, string id) => part.Headers.Replace(HeaderId.ContentId, "<" + new string(id.Where(c => c is > ' ' and < '\u007F' and not ('<' or '>')).ToArray()) + ">");

    static MimePart File(string name, string type, byte[] bytes, string disposition)
    {
        name = OneLine(name);
        if (!MimeKit.ContentType.TryParse(OneLine(type), out var parsed) || parsed.MediaType is "multipart" or "message") parsed = new MimeKit.ContentType("application", "octet-stream");
        parsed.Parameters.Clear();
        // Exact bytes matter more than readable source, so every file travels as base64.
        var part = new MimePart(parsed) { Content = new MimeContent(new MemoryStream(bytes, false)), ContentTransferEncoding = ContentEncoding.Base64, ContentDisposition = new ContentDisposition(disposition) };
        if (name.Length > 0) { part.ContentDisposition.FileName = name; part.ContentType.Name = name; }
        part.ContentDisposition.Size = bytes.Length;
        return part;
    }

    /// <summary>An attached message keeps its own headers except Bcc, which its sender's copy may still hold.</summary>
    static MimeEntity Message(DraftAttachment info, byte[] bytes)
    {
        try
        {
            var inner = MimeMessage.Load(new MemoryStream(bytes, false));
            WithoutBcc(inner);
            return new MessagePart { Message = inner, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment) { FileName = OneLine(info.Name) } };
        }
        catch (FormatException) { return File(info.Name, "application/octet-stream", bytes, ContentDisposition.Attachment); }
    }

    /// <summary>A saved email that is attached as a file can still name its hidden recipients. Those lines stay here, and every other byte travels as it is.</summary>
    static byte[] Discreet(string name, byte[] bytes)
    {
        if (!name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)) return bytes;
        var kept = new MemoryStream(bytes.Length); int at = 0; bool hidden = false, any = false;
        while (at < bytes.Length)
        {
            int end = Array.IndexOf(bytes, (byte)'\n', at) is >= 0 and var stop ? stop + 1 : bytes.Length; var line = bytes.AsSpan(at, end - at);
            if (line.SequenceEqual("\n"u8) || line.SequenceEqual("\r\n"u8)) break;
            // A line that begins with a space goes on with the one before it.
            if (line[0] is not ((byte)' ' or (byte)'\t')) hidden = line.IndexOf((byte)':') is > 0 and var colon && System.Text.Encoding.ASCII.GetString(line[..colon]).Trim().ToLowerInvariant() is "bcc" or "resent-bcc";
            if (hidden) any = true; else kept.Write(line);
            at = end;
        }
        if (!any) return bytes;
        kept.Write(bytes, at, bytes.Length - at); return kept.ToArray();
    }

    static void WithoutBcc(MimeMessage message)
    {
        message.Headers.RemoveAll(HeaderId.Bcc);
        message.Headers.RemoveAll(HeaderId.ResentBcc);
        foreach (var nested in message.BodyParts.OfType<MessagePart>()) if (nested.Message != null) WithoutBcc(nested.Message);
    }

    static MailboxAddress Address(MailAddress person)
    {
        var address = person.Address.Trim();
        // Changing an address could send mail to someone else, so an unusable one stops the message instead.
        if (address.Length is 0 or > 320 || address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>' or ',' or ';') || address.IndexOf('@') is <= 0 || address.EndsWith('@'))
            throw new MailException(MailError.Invalid, "An address in this message is not valid.");
        try { return new MailboxAddress(OneLine(person.Name), address); }
        catch (Exception e) when (e is FormatException or ArgumentException) { throw new MailException(MailError.Invalid, "An address in this message is not valid.", e); }
    }

    /// <summary>A line break in a header value would let text start a header of its own.</summary>
    static string OneLine(string? text) => new string((text ?? "").Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray()).Trim();

    static string? MessageId(string? id)
    {
        id = new string((id ?? "").Where(c => c is > ' ' and < '\u007F' and not ('<' or '>')).ToArray());
        return id.Length is > 0 and < 900 ? id : null;
    }
}
