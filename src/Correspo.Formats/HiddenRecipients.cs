using System.Text;
using MimeKit;
using MimeKit.IO;
using MimeKit.IO.Filters;
using MimeKit.Utils;

namespace Correspo.Formats;

/// <summary>
/// Takes the lines with hidden recipients out of a message, however deeply it lies inside others and also where one is packed as a file. Every other byte stays as it is.
/// One rule for whatever leaves this PC: an attached email, a saved email that is attached as a file, also Outlook's own kind and also inside a zip file, and the message a service is given.
/// </summary>
static class HiddenRecipients
{
    /// <summary>Each packing makes a message a third larger, so nothing real comes near this.</summary>
    const int Deepest = 24;

    /// <summary>What one attachment may cost. A zip file can be made to unpack without end, and nothing real comes near this either.</summary>
    internal sealed class Effort { public int Depth; public long Left = 1L << 30; }

    /// <returns>The same array when there was nothing to take out.</returns>
    public static byte[] Without(byte[] mime) => Without(mime, new Effort());
    /// <summary>A file on its way out. Emails lose their hidden recipients, whichever program saved them and also where they lie in a zip file. Everything else is not looked into.</summary>
    /// <returns>The same array when there was nothing to take out.</returns>
    public static byte[] Without(string name, string type, byte[] file) => Without(name, type, file, new Effort());
    internal static byte[] Without(string name, string type, byte[] file, Effort effort)
    {
        if (effort.Depth >= Deepest) return file;
        effort.Depth++;
        try { return OutlookFile.Is(file) ? OutlookFile.Without(file, effort) : ZipFiles.Is(name, type, file) ? ZipFiles.Without(file, effort) : IsMessage(name, type) ? Without(file, effort) : file; }
        finally { effort.Depth--; }
    }
    /// <summary>Whether a file with this name may be an email or hold one. Its content decides.</summary>
    public static bool Concerns(string name, string type) => IsMessage(name, type) || OutlookFile.Named(name, type) || ZipFiles.Named(name, type);

    static byte[] Without(byte[] mime, Effort effort)
    {
        var places = new Places();
        try { using var stream = new MemoryStream(mime, false); new Finder(stream, places).ReadMessage(); }
        catch (Exception e) when (e is FormatException or IOException or ArgumentException or InvalidOperationException) { }
        // What can't be taken apart may still begin with the lines of a message.
        if (!places.Heads.Contains(0)) places.Heads.Add(0);
        var changes = new List<(int From, int To, byte[] New)>();
        foreach (long head in places.Heads) Lines(mime, (int)head, changes);
        foreach (var (head, from, to) in places.Files) if (Packed(mime, (int)head, (int)from, (int)to, effort) is { } made) changes.Add(((int)from, (int)to, made));
        if (changes.Count == 0) return mime;

        using var kept = new MemoryStream(mime.Length); int at = 0;
        foreach (var (from, to, made) in changes.OrderBy(c => c.From))
        {
            if (from < at) continue;
            kept.Write(mime, at, from - at); kept.Write(made); at = to;
        }
        kept.Write(mime, at, mime.Length - at);
        return kept.ToArray();
    }

    /// <summary>The lines to take out of the header that begins here. It ends at the first empty line.</summary>
    static void Lines(byte[] mime, int at, List<(int From, int To, byte[] New)> changes)
    {
        bool hidden = false;
        while (at < mime.Length)
        {
            int next = Array.IndexOf(mime, (byte)'\n', at) is >= 0 and var end ? end + 1 : mime.Length; var line = mime.AsSpan(at, next - at);
            if (line.TrimEnd("\r\n"u8).IsEmpty) return;
            // A line that begins with a space goes on with the one before it.
            if (line[0] is not ((byte)' ' or (byte)'\t')) hidden = line.IndexOf((byte)':') is > 0 and < 40 and var colon && Encoding.ASCII.GetString(line[..colon]).Trim().ToLowerInvariant() is "bcc" or "resent-bcc";
            if (hidden) changes.Add((at, next, []));
            at = next;
        }
    }

    /// <summary>The header of a message as a text, without those lines. The same text when there were none.</summary>
    internal static string Lines(string header)
    {
        var bytes = Encoding.UTF8.GetBytes(header); var changes = new List<(int From, int To, byte[] New)>(); Lines(bytes, 0, changes);
        if (changes.Count == 0) return header;
        using var kept = new MemoryStream(); int at = 0;
        foreach (var (from, to, _) in changes) { kept.Write(bytes, at, from - at); at = to; }
        kept.Write(bytes, at, bytes.Length - at); return Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length);
    }

    /// <summary>A message that travels as a file inside this one, without its hidden recipients. Null when nothing had to be taken out, or when it is no message.</summary>
    static byte[]? Packed(byte[] mime, int head, int from, int to, Effort effort)
    {
        HeaderList headers;
        try { using var lines = new MemoryStream(mime, head, from - head, false); headers = HeaderList.Load(lines); } catch (FormatException) { return null; }
        var type = ContentType.TryParse(headers[HeaderId.ContentType] ?? "", out var given) ? given : new("application", "octet-stream");
        string name = (ContentDisposition.TryParse(headers[HeaderId.ContentDisposition] ?? "", out var place) ? place.FileName : null) ?? type.Name ?? "";
        if (!Concerns(name, type.MimeType)) return null;
        MimeUtils.TryParse(headers[HeaderId.ContentTransferEncoding] ?? "", out ContentEncoding encoding);
        byte[] inside; using (var open = new MemoryStream()) { new MimeContent(new MemoryStream(mime, from, to - from, false), encoding).DecodeTo(open); inside = open.ToArray(); }
        var clean = Without(name, type.MimeType, inside, effort);
        if (ReferenceEquals(clean, inside)) return null;
        using var made = new MemoryStream();
        if (encoding is ContentEncoding.Base64 or ContentEncoding.QuotedPrintable or ContentEncoding.UUEncode)
        {
            using var filtered = new FilteredStream(made); filtered.Add(EncoderFilter.Create(encoding, mime.AsSpan(from, to - from).IndexOf("\r\n"u8) >= 0 ? NewLineFormat.Dos : NewLineFormat.Unix));
            filtered.Write(clean); filtered.Flush();
        }
        else made.Write(clean);
        bool ended = to > from && mime[to - 1] == '\n', ends = made.Length > 0 && made.GetBuffer()[made.Length - 1] == '\n';
        if (ended && !ends) made.Write("\r\n"u8);
        return made.ToArray();
    }

    /// <summary>A saved email, by its name or by what it is said to be. Also the header of one, which a report about an undelivered message brings back.</summary>
    public static bool IsMessage(string name, string type) => name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) || type.ToLowerInvariant() is "message/rfc822" or "message/global" or "text/rfc822-headers" or "message/global-headers";

    sealed class Places { public HashSet<long> Heads { get; } = []; public List<(long Head, long From, long To)> Files { get; } = []; }

    /// <summary>Walks a message without building it, and notes where every message inside it begins and where the content of every file lies.</summary>
    sealed class Finder(Stream stream, Places places) : MimeReader(stream, MimeFormat.Entity)
    {
        (long From, long To) content;
        protected override void OnMimeMessageBegin(long beginOffset, int beginLineNumber, CancellationToken cancel) { places.Heads.Add(beginOffset); base.OnMimeMessageBegin(beginOffset, beginLineNumber, cancel); }
        protected override void OnMimePartContentEnd(long beginOffset, int beginLineNumber, long endOffset, int lines, NewLineFormat? format, CancellationToken cancel) { content = (beginOffset, endOffset); base.OnMimePartContentEnd(beginOffset, beginLineNumber, endOffset, lines, format, cancel); }
        protected override void OnMimePartEnd(ContentType type, long beginOffset, int beginLineNumber, long headersEndOffset, long endOffset, int lines, CancellationToken cancel)
        {
            if (content.To > content.From && content.From >= beginOffset) places.Files.Add((beginOffset, content.From, content.To));
            content = default; base.OnMimePartEnd(type, beginOffset, beginLineNumber, headersEndOffset, endOffset, lines, cancel);
        }
    }
}
