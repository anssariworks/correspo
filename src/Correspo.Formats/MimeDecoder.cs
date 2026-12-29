using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.IO;
using MimeKit.Text;
using MimeKit.Tnef;

namespace Correspo.Formats;

/// <summary>
/// Walks one message once and collects its body, files and invitation. Attachment ids are positions in the message,
/// so a later request for one file finds the same part again without any state being kept.
/// </summary>
sealed partial class MimeDecoder : IDisposable
{
    sealed record File(AttachmentInfo Info, Func<byte[]> Bytes);
    /// <summary>What one part contributes to the visible message. RTF stays undecoded until the reader needs it.</summary>
    /// <param name="Envelope">It comes out of winmail.dat, which repeats the plain text beside it in full formatting.</param>
    sealed record Body(string? Html = null, string? Text = null, byte[]? Rtf = null, bool Envelope = false)
    {
        public bool Rich => Html != null || Rtf != null;
        public bool Empty => !Rich && Text == null;
    }

    static readonly ParserOptions Options = new() { CharsetEncoding = Charsets.Arabic, MaxMimeDepth = 64 };
    readonly List<File> files = [];
    readonly List<IDisposable> open = [];
    readonly SortedSet<string> problems = new(StringComparer.Ordinal);
    string? calendar;

    /// <summary>What the bar above an email can show and answer. Any other calendar is a file.</summary>
    [GeneratedRegex(@"^METHOD\s*[:;].*\b(?:REQUEST|CANCEL|REPLY|COUNTER)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Invites();

    public void Dispose() { foreach (var item in open) item.Dispose(); }

    public static MessageContent Read(MessageKey key, byte[] mime)
    {
        using var decoder = new MimeDecoder(); using var watch = Patience.Begin(mime.Length);
        var body = decoder.Walk(mime);
        var (native, html, text, files) = decoder.Finish(body, []);
        return new MessageContent
        {
            Key = key, Native = native, Html = html, Text = text, Rtf = body.Html == null ? body.Rtf : null, Attachments = files,
            InternetHeaders = Headers(mime), Calendar = decoder.calendar, Problem = decoder.problems.Count > 0 ? string.Join(" ", decoder.problems) : null
        };
    }

    /// <summary>The parts a MAPI store exposes. Its own flag says which body the author wrote, because Outlook derives the others from it.</summary>
    public static MessageContent Read(MessageKey key, RawMessage raw)
    {
        using var decoder = new MimeDecoder(); using var watch = Patience.Begin((raw.Html?.Length ?? 0) + (raw.Rtf?.Length ?? 0));
        var body = new Body(raw.Html, raw.Text, raw.Rtf);
        if (raw is { Native: BodyFormat.RichText, Rtf.Length: > 0 }) body = body with { Html = null };
        else if (raw.Native == BodyFormat.PlainText && !string.IsNullOrWhiteSpace(raw.Text)) body = new(Text: raw.Text);
        else if (string.IsNullOrWhiteSpace(raw.Html)) body = body with { Html = null };
        if (body is { Html: null, Rtf.Length: > 0 }) decoder.AddPictures(body.Rtf!, "");
        var (native, html, text, files) = decoder.Finish(body, raw.Attachments);
        return new MessageContent
        {
            Key = key, Native = native, Html = html, Text = text, Rtf = raw.Rtf, InternetHeaders = raw.InternetHeaders, Calendar = decoder.calendar,
            Parted = raw.Attachments.Count > 0, Attachments = files, Problem = decoder.problems.Count > 0 ? string.Join(" ", decoder.problems) : null
        };
    }

    public static byte[]? Attachment(RawMessage raw, string id)
    {
        using var decoder = new MimeDecoder(); using var watch = Patience.Begin(raw.Mime?.Length ?? 0);
        if (raw.Mime != null) decoder.Walk(raw.Mime);
        else if (raw.Rtf != null) decoder.AddPictures(raw.Rtf, "");
        return decoder.files.Find(f => f.Info.Id == id) is { } file ? decoder.Safely(() => file.Bytes(), null!) : null;
    }

    public static Dictionary<string, byte[]> Attachments(RawMessage raw, IReadOnlyCollection<string> ids)
    {
        using var decoder = new MimeDecoder(); using var watch = Patience.Begin(raw.Mime?.Length ?? 0);
        if (raw.Mime != null) decoder.Walk(raw.Mime);
        else if (raw.Rtf != null) decoder.AddPictures(raw.Rtf, "");
        var wanted = ids.ToHashSet(); var found = new Dictionary<string, byte[]>();
        foreach (var file in decoder.files) if (wanted.Contains(file.Info.Id) && decoder.Safely(() => file.Bytes(), null!) is { } bytes) found[file.Info.Id] = bytes;
        return found;
    }

    /// <param name="given">The files the service named, beside those found here.</param>
    (BodyFormat, string Html, string Text, IReadOnlyList<AttachmentInfo> Files) Finish(Body body, IReadOnlyList<AttachmentInfo> given)
    {
        AttachmentInfo[] found = [.. given, .. files.Select(f => f.Info)]; bool pictures = found.Any(a => a.Picture && a.ContentId != null);
        // Without a look at the page every file is listed and the page stays as it came, so nothing is lost with it.
        Sight Look(string html) { try { return Sight.Of(html, pictures); } catch (Exception e) when (e is not OutOfMemoryException) { return new(Sight.Plain(html), new HashSet<string>(), false); } }
        var plain = PlainText.Normalise(body.Text ?? "");
        if (body.Html is { } html)
        {
            var sight = Look(html);
            if (!sight.Blank || !Sight.Words(plain)) return (BodyFormat.Html, html, sight.Text.Length > 0 ? sight.Text : plain, Placed(found, sight.Pictures));
        }
        else if (body.Rtf is { Length: > 0 } rtf)
        {
            RtfBody read;
            try { read = Rtf.Read(rtf); }
            catch (Exception e) when (e is not OutOfMemoryException) { read = new(BodyFormat.RichText, "", "", "The formatted text in this message is damaged and could not be read."); }
            if (read.Problem != null) problems.Add(read.Problem);
            if (read.Html.Length > 0) return (read.Native, read.Html, read.Text, Placed(found, pictures ? Look(read.Html).Pictures : new HashSet<string>()));
            if (read.Text.Length > 0) return (read.Native, PlainText.ToHtml(read.Text), read.Text, Placed(found, new HashSet<string>()));
        }
        return (BodyFormat.PlainText, plain.Length > 0 ? PlainText.ToHtml(plain) : "", plain, Placed(found, new HashSet<string>()));
    }

    /// <summary>A picture the page shows stands in the text. Everything else is a file the user must be able to see, and so is a second picture under an id that is already taken.</summary>
    static IReadOnlyList<AttachmentInfo> Placed(IEnumerable<AttachmentInfo> found, IReadOnlySet<string> shown)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. found.Select(a => a with { ContentId = a.ContentId?.Trim('<', '>', ' ') }).Select(a => a with { Inline = a.Picture && a.ContentId is { Length: > 0 } id && taken.Add(id) && shown.Contains(id) })];
    }

    static string? Headers(byte[] mime)
    {
        var bytes = mime.AsSpan();
        int crlf = bytes.IndexOf("\r\n\r\n"u8), lf = bytes.IndexOf("\n\n"u8);
        int end = crlf >= 0 && (lf < 0 || crlf < lf) ? crlf : lf >= 0 ? lf : bytes.Length;
        return end is > 0 and < 1 << 20 ? Charsets.Decode(mime[..end], null, false) : null;
    }

    // ---- MIME ----

    sealed class Issues : IMimeComplianceLogger
    {
        public bool Truncated, TooDeep;
        public void Log(in MimeComplianceIssue issue)
        {
            Truncated |= issue.Violation is MimeComplianceViolation.MessageTruncated or MimeComplianceViolation.MissingMultipartBoundary or MimeComplianceViolation.IncompleteBase64Quantum;
            TooDeep |= issue.Violation == MimeComplianceViolation.MimeDepthLimitExceeded;
        }
    }

    Body Walk(byte[] mime)
    {
        MimeMessage message;
        var issues = new Issues();
        try
        {
            var parser = new MimeParser(Options, new MemoryStream(mime, false), MimeFormat.Entity) { ComplianceLogger = issues };
            message = parser.ParseMessage();
        }
        catch (Exception e) when (e is FormatException or IOException or ArgumentException or InvalidOperationException)
        {
            problems.Add("This message is damaged. Its content is shown as it was received.");
            return new(Text: Charsets.Decode(mime, null, false));
        }
        open.Add(message);
        if (issues.Truncated) problems.Add("This message is incomplete. Part of it may be missing.");
        if (issues.TooDeep) problems.Add("This message has too many nested parts, so some were not opened.");
        return message.Body is { } root ? Safely(() => Part(root, "1", false), new Body()) : new Body();
    }

    T Safely<T>(Func<T> read, T otherwise)
    {
        try { return read(); }
        // One unreadable part must not hide the rest of the message.
        catch (Exception e) when (e is not (OutOfMemoryException or Patience.Over)) { problems.Add("Part of this message is damaged and could not be read."); return otherwise; }
        catch (Patience.Over) { return otherwise; }
    }

    Body Part(MimeEntity entity, string id, bool alternative)
    {
        switch (entity)
        {
            case MessagePart nested: AddMessage(nested, id); return new();
            case Multipart multipart: return Parts(multipart, id);
            case TnefPart tnef: return Tnef(tnef, id);
            case TextPart text when !text.IsAttachment || alternative || text.ContentType.IsMimeType("text", "calendar") && text.ContentType.Parameters.Contains("method"): return Text(text, id, alternative);
            case MimePart part:
                if (part.ContentType.IsMimeType("application", "pkcs7-mime") || part.ContentType.IsMimeType("application", "x-pkcs7-mime") || part.ContentType.IsMimeType("application", "pgp-encrypted"))
                    problems.Add("This message is encrypted or sealed, and Correspo can't open that yet. The protected content is attached.");
                if (IsTnef(part)) return Tnef(part, id);
                if (!part.IsAttachment && (part.ContentType.IsMimeType("text", "rtf") || part.ContentType.IsMimeType("application", "rtf")) && alternative && Bytes(part) is { Length: > 0 } rtf)
                {
                    AddPictures(rtf, id + "-");
                    return new(Rtf: rtf);
                }
                AddFile(part, id);
                return new();
            default: return new();
        }
    }

    Body Parts(Multipart multipart, string id)
    {
        bool alternative = multipart.ContentType.IsMimeType("multipart", "alternative"), related = multipart.ContentType.IsMimeType("multipart", "related");
        if (multipart.ContentType.IsMimeType("multipart", "encrypted")) problems.Add("This message is encrypted or sealed, and Correspo can't open that yet. The protected content is attached.");
        var body = new Body();
        var located = new List<(string Location, string ContentId)>(); var forms = new List<(Body Body, string Id, MimePart? Part)>(); string first = "";
        for (int i = 0; i < multipart.Count; i++)
        {
            var child = multipart[i];
            var childId = id + "-" + (i + 1);
            var part = Safely(() => Part(child, childId, alternative), new Body());
            if (related && child is MimePart { ContentId: null, ContentLocation: { } location } && files.Count > 0 && files[^1].Info.Id == childId)
            {
                var given = childId + "@location.correspo.invalid";
                files[^1] = files[^1] with { Info = files[^1].Info with { ContentId = given } };
                located.Add((location.OriginalString, given));
            }
            if (part.Empty) continue;
            if (alternative) forms.Add((part, childId, child as MimePart));
            else if (body.Empty) (body, first) = (part, childId);
            else body = Joined(body, part, first, childId);
        }
        if (alternative) body = Chosen(forms);
        foreach (var (location, contentId) in located)
            if (body.Html is { } html && !Patience.Spent) body = body with { Html = html.Replace("\"" + location + "\"", "\"cid:" + contentId + "\"", StringComparison.Ordinal).Replace("'" + location + "'", "'cid:" + contentId + "'", StringComparison.Ordinal) };
        return body;
    }

    /// <summary>
    /// The form of the text that is shown. Senders order them from plainest to richest, so the last readable one of each kind is the best, and one with a name of its own comes after all the others.
    /// Each kind stands for the same words. A second one of a kind may hold others, and then it is offered as a file.
    /// </summary>
    Body Chosen(List<(Body Body, string Id, MimePart? Part)> forms)
    {
        static bool Named(MimePart? part) => part != null && (part.IsAttachment || FileName(part) != null);
        var ordered = forms.Where(f => !Named(f.Part)).Reverse().Concat(forms.Where(f => Named(f.Part)).Reverse()).ToList();
        int html = ordered.FindIndex(f => f.Body.Html != null), rtf = ordered.FindIndex(f => f.Body.Rtf != null), text = ordered.FindLastIndex(f => f.Body.Text != null && !Named(f.Part)); if (text < 0) text = ordered.FindIndex(f => f.Body.Text != null);
        var body = new Body(html < 0 ? null : ordered[html].Body.Html, text < 0 ? null : ordered[text].Body.Text, rtf < 0 ? null : ordered[rtf].Body.Rtf); string? said = null;
        foreach (var (other, id, part) in forms)
        {
            int at = ordered.FindIndex(f => f.Id == id); if (at == html || at == rtf || at == text || other.Html == null && other.Text == null) continue;
            if (!(part?.IsAttachment ?? false) && Known(other)) continue;
            if (Named(part)) AddFile(part!, id); else AddText(other, id);
        }
        return body;

        bool Known(Body other)
        {
            try { said ??= Said(body) + "\n" + body.Text; return Sight.Says(said, Said(other)); } catch (Patience.Over) { return false; }
        }
    }
    static string Said(Body body) => body.Html is { } html ? PlainText.FromHtml(html) : body.Text ?? "";

    /// <summary>Two parts of an email that stand one after the other.</summary>
    Body Joined(Body body, Body part, string bodyId, string partId)
    {
        if (!part.Rich && !Sight.Words(part.Text ?? "")) return body;
        if (!body.Rich && !Sight.Words(body.Text ?? "")) return part;
        // Beside a page, formatted text is turned into one as well.
        if (body.Html != null && part is { Html: null, Rtf: { } rtf } && Safely(() => Rtf.Read(rtf), null!) is { Html.Length: > 0 } read) part = part with { Html = read.Html, Text = read.Text, Rtf = null };
        if (!body.Rich && part.Rtf != null && part.Html == null)
        {
            if (part.Envelope) return part with { Text = part.Text ?? body.Text };
            AddText(body, bodyId); return part;
        }
        if (body.Rtf != null && body.Html == null) { AddText(part, partId); return body; }
        // What winmail.dat holds and the copy beside it are one text, whatever form each of them has.
        if (body.Envelope != part.Envelope && Safely(() => Sight.Same(Said(body), Said(part)), false)) return body.Rich || !part.Rich ? body with { Text = body.Text ?? part.Text } : part with { Text = part.Text ?? body.Text };
        var text = body.Text == null || part.Text == null ? body.Text ?? part.Text : body.Text + "\n\n" + part.Text;
        return body.Rich || part.Rich ? new(AsHtml(body) + AsHtml(part), text) : new(Text: text);
    }

    static string AsHtml(Body body) => body.Html ?? PlainText.ToHtml(body.Text ?? "");

    /// <summary>Text that follows a rich text body can't be merged into it, so it is offered as a file.</summary>
    void AddText(Body part, string id)
    {
        var bytes = Encoding.UTF8.GetBytes(part.Html ?? part.Text ?? "");
        bool html = part.Html != null;
        files.Add(new(new(id, html ? "message text.htm" : "message text.txt", html ? "text/html" : "text/plain", bytes.Length), () => bytes));
    }

    Body Text(TextPart part, string id, bool alternative)
    {
        var type = part.ContentType;
        if (type.IsMimeType("text", "calendar"))
        {
            var said = Charsets.Decode(Bytes(part), type.Charset, false); bool another = calendar != null && calendar.Trim().ReplaceLineEndings() != said.Trim().ReplaceLineEndings();
            calendar ??= said;
            if (another || !Invites().IsMatch(said) || !alternative && (part.IsAttachment || FileName(part) != null)) AddFile(part, id);
            return new();
        }
        bool shown = type.MediaSubtype.ToLowerInvariant() is "plain" or "html" or "enriched" or "richtext" or "rtf";
        if (!shown || FileName(part) != null && !alternative) { AddFile(part, id); return new(); }
        var bytes = Bytes(part);
        if (type.IsMimeType("text", "rtf")) { AddPictures(bytes, id + "-"); return new(Rtf: bytes); }
        var text = Charsets.Decode(bytes, type.Charset, part.IsHtml);
        if (part.IsHtml) return string.IsNullOrWhiteSpace(text) ? new() : new(Html: text);
        if (part.IsEnriched) return new(Html: Convert(new EnrichedToHtml { OutputHtmlFragment = true }, text));
        if (part.IsFlowed) text = Convert(new FlowedToText { DeleteSpace = string.Equals(type.Parameters["delsp"], "yes", StringComparison.OrdinalIgnoreCase) }, text);
        return new(Text: PlainText.Normalise(text));
    }

    static string Convert(TextConverter converter, string text)
    {
        using var writer = new StringWriter();
        converter.Convert(new StringReader(text), writer);
        return writer.ToString();
    }

    // ---- Files ----

    static byte[] Bytes(MimePart part)
    {
        if (part.Content == null) return [];
        using var memory = new MemoryStream();
        part.Content.DecodeTo(memory);
        return memory.ToArray();
    }

    static string? FileName(MimePart part) => string.IsNullOrWhiteSpace(part.FileName) ? null : part.FileName;

    /// <summary>Keeps the last path segment only. What else a name may hold is the same for every file.</summary>
    internal static string Name(string? name, string contentType, int number)
    {
        name = FileNames.Readable(name);
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Trim(' ', '.');
        return name.Length > 0 ? FileNames.Cut(name, FileNames.Longest) : $"attachment {number}{(MimeTypes.TryGetExtension(contentType, out var known) ? known : ".bin")}";
    }

    void AddFile(MimePart part, string id)
    {
        using var measure = new MeasuringStream();
        part.Content?.DecodeTo(measure);
        var type = part.ContentType.MimeType.ToLowerInvariant();
        if (type == "message/rfc822") { Add(id, FileName(part) ?? "message.eml", type, measure.Length, part.ContentId, () => Bytes(part), AttachmentKind.Message); return; }
        Add(id, FileName(part), type, measure.Length, part.ContentId, () => Bytes(part));
    }

    void Add(string id, string? name, string type, long size, string? contentId, Func<byte[]> bytes, AttachmentKind kind = AttachmentKind.File)
    {
        name = Name(name, type, files.Count + 1);
        if (type is "application/octet-stream" or "") type = MimeTypes.GetMimeType(name);
        files.Add(new(new(id, name, type, size, ContentId: string.IsNullOrWhiteSpace(contentId) ? null : contentId, Kind: kind), bytes));
    }

    void AddMessage(MessagePart part, string id)
    {
        if (part.Message is not { } message) return;
        AddMessage(message, id, string.IsNullOrWhiteSpace(part.ContentDisposition?.FileName ?? part.ContentType.Name) ? null : part.ContentDisposition?.FileName ?? part.ContentType.Name);
    }

    void AddMessage(MimeMessage message, string id, string? name)
    {
        byte[] Write()
        {
            using var memory = new MemoryStream();
            message.WriteTo(memory);
            return memory.ToArray();
        }
        using var measure = new MeasuringStream();
        message.WriteTo(measure);
        var subject = (message.Subject ?? "").Replace('/', '-').Replace('\\', '-');
        name ??= string.IsNullOrWhiteSpace(subject) ? "message" : subject;
        Add(id, name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? name : name.TrimEnd('.', ' ') + ".eml", "message/rfc822", measure.Length, null, Write, AttachmentKind.Message);
    }

    void AddPictures(byte[] rtf, string prefix)
    {
        foreach (var p in Safely(() => Rtf.Pictures(rtf), []))
            files.Add(new(new(prefix + p.AttachmentId, p.Name, p.ContentType, p.Bytes.Length, ContentId: p.Displayable ? p.ContentId : null), () => p.Bytes));
    }

    // ---- winmail.dat ----

    static bool IsTnef(MimePart part)
    {
        if (!string.Equals(FileName(part), "winmail.dat", StringComparison.OrdinalIgnoreCase) || part.Content == null) return false;
        using var stream = part.Content.Open();
        Span<byte> head = stackalloc byte[4];
        return stream.ReadAtLeast(head, 4, false) == 4 && head.SequenceEqual((ReadOnlySpan<byte>)[0x78, 0x9F, 0x3E, 0x22]);
    }

    Body Tnef(MimePart part, string id)
    {
        TnefMessage message;
        try
        {
            using var stream = new MemoryStream(Bytes(part));
            message = TnefMessage.Load(stream, null, default);
        }
        catch (Exception e) when (e is TnefException or IOException or FormatException or ArgumentException)
        {
            problems.Add("The Outlook-formatted part of this message is damaged. It is attached as winmail.dat.");
            AddFile(part, id);
            return new();
        }
        open.Add(message);
        for (int i = 0; i < message.Attachments.Count; i++)
        {
            var attachment = message.Attachments[i];
            var childId = $"{id}-t{i + 1}";
            Safely(() => { AddTnef(attachment, childId); return true; }, false);
        }
        if (calendar == null && message.MessageClass is { } kind && (kind.StartsWith("IPM.Schedule", StringComparison.OrdinalIgnoreCase) || kind.StartsWith("IPM.Microsoft Schedule", StringComparison.OrdinalIgnoreCase)))
            calendar = Safely(() =>
            {
                using var converted = message.ConvertToMime(null, default);
                return converted.Message.BodyParts.OfType<TextPart>().FirstOrDefault(t => t.ContentType.IsMimeType("text", "calendar"))?.Text;
            }, null);

        var html = Safely(() => message.HtmlBody?.GetText(), null);
        var text = Safely(() => message.TextBody?.GetText(), null);
        byte[]? rtf = Safely(() =>
        {
            if (message.RtfBody == null) return null;
            using var decoded = message.RtfBody.OpenDecodedRead();
            using var memory = new MemoryStream();
            decoded.CopyTo(memory);
            return memory.ToArray();
        }, null);
        if (string.IsNullOrWhiteSpace(html)) html = null;
        if (html == null && rtf is { Length: > 0 }) AddPictures(rtf, id + "-");
        return new(html, text, html == null && rtf is { Length: > 0 } ? rtf : null, Envelope: true);
    }

    void AddTnef(TnefAttachment attachment, string id)
    {
        if (attachment.IsEmbeddedMessage)
        {
            using var nested = attachment.LoadEmbeddedMessage(default);
            var converted = nested.ConvertToMime(null, default);
            open.Add(converted);
            AddMessage(converted.Message, id, string.IsNullOrWhiteSpace(attachment.FileName) ? null : attachment.FileName);
            return;
        }
        byte[] Read()
        {
            using var stream = attachment.OpenRead();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        if (!attachment.HasContent) { problems.Add("An attachment arrived without its content."); return; }
        Add(id, attachment.FileName, attachment.MimeType?.ToLowerInvariant() ?? "application/octet-stream", attachment.Length, attachment.ContentId, Read);
    }
}
