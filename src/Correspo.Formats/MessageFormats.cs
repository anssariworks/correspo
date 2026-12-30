using System.Text;
using AngleSharp.Dom;
using Plain = Correspo.Formats.PlainText;

namespace Correspo.Formats;

/// <summary>Reads, shows, quotes and writes messages. Every member is thread-safe and synchronous, and may take a while, so call them off the UI thread.</summary>
public sealed class MessageFormats : IMessageFormats
{
    static MessageFormats() => Charsets.Register();
    const int MostRaw = 64 * 1024;

    public MessageContent Read(MessageKey key, RawMessage raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        try { return raw.Mime != null ? MimeDecoder.Read(key, raw.Mime) : MimeDecoder.Read(key, raw); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The start of it is enough to see what it was. A picture written out as letters would fill thousands of pages.
            var text = Plain.Normalise(raw.Text ?? (raw.Mime != null ? Charsets.Decode(raw.Mime.Length > MostRaw ? raw.Mime[..MostRaw] : raw.Mime, null, false) : ""));
            return new MessageContent
            {
                Key = key, Native = BodyFormat.PlainText, Text = text, Html = text.Length > 0 ? Plain.ToHtml(text) : "", InternetHeaders = raw.InternetHeaders,
                Attachments = raw.Attachments, Problem = "This message is damaged. Its content is shown as it was received."
            };
        }
    }

    public byte[]? Attachment(RawMessage raw, string attachmentId)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(attachmentId);
        return MimeDecoder.Attachment(raw, attachmentId);
    }

    public IReadOnlyDictionary<string, byte[]> Attachments(RawMessage raw, IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(ids);
        return MimeDecoder.Attachments(raw, ids);
    }

    /// <summary>The name of a file as it may be shown and saved, whatever the sender called it.</summary>
    public static string FileName(string? name, string contentType, int number) => MimeDecoder.Name(name, contentType, number);
    /// <summary>Whether a page shows neither words nor a picture. A service that hands over the page alone is then asked for the whole email, because its plain text may say something.</summary>
    public static bool Empty(string html) => Sight.Empty(html);
    /// <summary>The message without the lines that name hidden recipients, at every level. Every other byte stays as it is.</summary>
    public static byte[] WithoutHidden(byte[] mime) => HiddenRecipients.Without(mime);
    public bool MayHide(string name, string type) => HiddenRecipients.Concerns(name, type);
    public byte[] Leaving(string name, string type, byte[] file) => HiddenRecipients.Without(name, type, file);

    public RenderedMessage Render(MessageContent content, RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        using var watch = Patience.Begin(content.Html.Length);
        try { return Reader.Render(content, options); }
        catch (Patience.Over) { }
        watch.Dispose();
        // Its words are read from the source in one go, and what is shown is built of nothing but them.
        var words = content.Text.Length > 0 ? content.Text : Sight.Plain(content.Html);
        return Reader.Render(content with { Text = words }, options with { PlainText = true }, heads: false) with { Notice = "This email is built in a way that takes too long to show. These are its words, without its look and its pictures." };
    }

    public string EditableHtml(MessageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var watch = Patience.Begin(content.Html.Length);
        // Whoever goes on writing must not lose the look of his text without a word.
        try { return MailHtml.Fragment(Markup(content), own: true); }
        catch (Patience.Over e) { throw new MailException(MailError.TooLarge, "This email is built in a way that takes too long to read, so it can't be written on.", e); }
    }

    public string Quote(MessageHeader header, MessageContent content)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(content);
        using var watch = Patience.Begin(content.Html.Length);
        try { return Quotation.Build(header, MailHtml.Fragment(Markup(content), own: false)); }
        catch (Patience.Over) { watch.Dispose(); return Quotation.Build(header, Plain.ToHtml(content.Text.Length > 0 ? content.Text : Sight.Plain(content.Html))); }
    }

    public byte[] Encode(OutgoingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return MimeEncoder.Encode(message);
    }

    public string PlainText(string html)
    {
        using var watch = Patience.Begin(html?.Length ?? 0);
        try { return Plain.FromHtml(html ?? ""); } catch (Patience.Over) { return Sight.Plain(html ?? ""); }
    }
    public string Unquoted(string text) => QuotedHeads.Own(text ?? "");
    public string CleanPaste(string clipboardHtml, PasteMode mode) => Paste.Clean(clipboardHtml ?? "", mode);
    public string Sanitise(string fragment) => MailHtml.Fragment(fragment ?? "", own: true);

    static string Markup(MessageContent content) => content.Html.Length > 0 ? content.Html : Plain.ToHtml(content.Text);
}

/// <summary>Builds the reader's document. Its content policy repeats every restriction, so a mistake in cleaning still can't run or fetch anything.</summary>
static class Reader
{
    /// <param name="heads">Whether the emails quoted in a plain text are looked up.</param>
    public static RenderedMessage Render(MessageContent content, RenderOptions options, bool heads = true)
    {
        var paper = Colour.Parse(options.Background) ?? Colour.White;
        var ink = Colour.Parse(options.Foreground) ?? Colour.Ink;
        var link = Colour.Parse(options.Link) ?? new Colour(0x0B, 0x63, 0xB6);
        if (options.PlainText)
        {
            var text = content.Text.Length > 0 ? content.Text : PlainText.FromHtml(content.Html);
            using var plain = MailHtml.Parse(PlainText.ToHtml(text)); var named = heads && plain.Body is { } lines ? QuotedHeads.Find(lines) : [];
            return new(content.Key, Document(plain.Body?.InnerHtml ?? "", paper, ink, link, options.DarkSurface), 0, []) { Paper = paper.Css, Quotes = named };
        }

        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in content.Attachments)
            if (a.Drawable && a.ContentId is { Length: > 0 } id) parts.TryAdd(id.Trim('<', '>', ' '), RenderedMessage.PartPrefix + Uri.EscapeDataString(a.Id));
        var images = new ImageRules(options.AllowRemoteImages, parts);
        using var document = MailHtml.Parse(content.Html.Length > 0 ? content.Html : PlainText.ToHtml(content.Text));
        MailHtml.Clean(document, images, own: false); IReadOnlyList<QuotedHead> quotes = [];
        if (document.Body is { } body)
        {
            quotes = QuotedHeads.Find(body); Fonts.Settle(body);
            if (options.DarkSurface) DarkSurface.Apply(body, paper, ink, link.ReadableOn(Colour.Parse(options.Hardest) ?? paper), Colour.Parse(options.Hardest));
            // Colours the author chose for white paper need white paper.
            else if (paper.Luminance < .18 && DarkSurface.HasColours(body)) (paper, ink, link) = (Colour.White, Colour.Ink, DarkSurface.Link);
            // A background set on the whole message reaches the edges of the page.
            if (body.Children is [{ LocalName: "div" } only] && Css.Declarations(only.GetAttribute("style") ?? "").LastOrDefault(d => d.Name is "background-color" or "background").Value is { } back
                && Colour.Parse(back) is { } page) paper = page;
        }
        // A message that lies on a picture of its own from edge to edge keeps its light page.
        return new(content.Key, Document(document.Body?.InnerHtml ?? "", paper, ink.ReadableOn(paper), link.ReadableOn(paper), options.DarkSurface && paper.Luminance < .18),
            images.Blocked, [.. images.Hosts]) { RemoteImages = images.Remote, Paper = paper.Css, Quotes = quotes };
    }

    static string Document(string body, Colour paper, Colour ink, Colour link, bool dark) => new StringBuilder(body.Length + 1400)
        // This document type lays images in table cells out the way mail is designed for, without the inheritance quirks of having none.
        .Append("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">")
        .Append("<html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src ").Append(RenderedMessage.Origin).Append(" data:; style-src 'unsafe-inline'; script-src 'none'; object-src 'none'; frame-src 'none'; connect-src 'none'; form-action 'none'; base-uri 'none'\">")
        .Append("<meta name=\"referrer\" content=\"no-referrer\"><meta name=\"color-scheme\" content=\"").Append(dark ? "dark" : "light").Append("\"><title>Message</title><style>")
        .Append("html,body{background:").Append(paper.Css).Append("}body{margin:16px ").Append(RenderedMessage.Side).Append("px;color:").Append(ink.Css)
        .Append(";font:").Append(Fonts.Points).Append("pt ").Append(Fonts.Reader).Append(";overflow-wrap:break-word}a{color:").Append(link.Css).Append("}pre{white-space:pre-wrap}</style></head><body>")
        .Append(body).Append("</body></html>").ToString();
}
