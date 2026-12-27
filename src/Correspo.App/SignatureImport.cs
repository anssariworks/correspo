using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Correspo.Shell;

/// <param name="Notes">What did not come along, in sentences for the user.</param>
sealed record ImportedSignature(string Name, string Html, IReadOnlyList<DraftAttachment> Images, IReadOnlyList<string> Notes);

/// <summary>Reads a signature file such as the ones Outlook keeps, with the pictures beside it. Nothing outside the file's own folder is read.</summary>
static partial class SignatureImport
{
    public const int LargestPicture = 5 * 1024 * 1024;
    const int LargestFile = 2 * 1024 * 1024, MostPictures = 40;

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comment();
    [GeneratedRegex("""<img\b(?:[^>"']|"[^"]*"|'[^']*')*>""", RegexOptions.IgnoreCase)] private static partial Regex Picture();
    [GeneratedRegex("""(?<=\s)src\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""", RegexOptions.IgnoreCase)] private static partial Regex Source();
    [GeneratedRegex("""(?<=\s)srcset\s*=\s*(?:"[^"]*"|'[^']*'|[^\s>]+)""", RegexOptions.IgnoreCase)] private static partial Regex SourceSet();
    // Both read sanitised markup, where every attribute is written name="value" and quotes inside a value are escaped.
    [GeneratedRegex("""<[a-z](?:[^>"]|"[^"]*")*>""")] private static partial Regex Tag();
    [GeneratedRegex("""\s([\w:-]+)="[^"]*""" + "\"")] private static partial Regex Attribute();
    [GeneratedRegex("""<meta\b[^>]{0,300}?charset\s*=\s*["']?\s*([\w.:-]{2,40})""", RegexOptions.IgnoreCase)] private static partial Regex Charset();
    [GeneratedRegex("^data:image/[^;,]+(?:;[^,]*)?;base64,(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Data();

    public static async Task<ImportedSignature> ReadAsync(string file, IMessageFormats formats, IDraftStore store, CancellationToken cancel)
    {
        if (new FileInfo(file) is { Length: > LargestFile }) throw new MailException(MailError.TooLarge, "The file is too large for a signature.");
        string html = Comment().Replace(Decode(await File.ReadAllBytesAsync(file, cancel)), ""), folder = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var images = new Dictionary<string, DraftAttachment?>(StringComparer.OrdinalIgnoreCase);
        var addresses = Picture().Matches(html).Select(m => Source().Match(m.Value)).Where(m => m.Success).Select(Address).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var address in addresses.Where(a => !IsRemote(a)))
            images[address] = images.Count < MostPictures && await Task.Run(() => Load(address, folder), cancel) is { } p
                ? await store.AttachBytesAsync(p.Name, p.Type, p.Bytes, true, NewId(), cancel) : null;
        html = Picture().Replace(html, m =>
        {
            var tag = SourceSet().Replace(m.Value, "");
            return Source().Match(tag) is { Success: true } s && images.TryGetValue(Address(s), out var image) ? image == null ? "" : tag[..s.Index] + $"src=\"cid:{image.ContentId}\"" + tag[(s.Index + s.Length)..] : tag;
        });
        html = await Task.Run(() => Clean(formats, html), cancel);
        if (formats.PlainText(html).Trim().Length == 0 && !html.Contains("<img", StringComparison.OrdinalIgnoreCase)) throw new MailException(MailError.Invalid, "The file has no text or pictures.");
        var notes = new List<string>(); int lost = images.Values.Count(i => i == null), remote = addresses.Count(IsRemote);
        if (lost > 0) notes.Add(lost == 1 ? "One picture was missing or not usable, so it was left out." : $"{lost} pictures were missing or not usable, so they were left out.");
        if (remote > 0) notes.Add(remote == 1 ? "One picture stays on the internet, so recipients may not see it." : $"{remote} pictures stay on the internet, so recipients may not see them.");
        return new(Path.GetFileNameWithoutExtension(file), html, Used(html, images.Values.OfType<DraftAttachment>()), notes);
        static string Address(Match m) => WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Trim();
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..16] + "@correspo.invalid";
    /// <summary>Safe markup without the marks by which drafts find a signature. Correspo adds those itself when it inserts one.</summary>
    public static string Clean(IMessageFormats formats, string html) => Tag().Replace(formats.Sanitise(html), t => Attribute().Replace(t.Value, a => a.Groups[1].Value is "class" || a.Groups[1].Value.StartsWith("data-", StringComparison.Ordinal) ? "" : a.Value));
    /// <summary>The pictures the markup still shows.</summary>
    public static IReadOnlyList<DraftAttachment> Used(string html, IEnumerable<DraftAttachment> images) =>
        images.Where(i => i.ContentId is { Length: > 0 } id && (html.Contains("cid:" + id, StringComparison.OrdinalIgnoreCase) || html.Contains("cid:" + Uri.EscapeDataString(id), StringComparison.OrdinalIgnoreCase))).DistinctBy(i => i.ContentId).ToList();
    static bool IsRemote(string address) => address.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("//", StringComparison.Ordinal);

    static (string Name, string Type, byte[] Bytes)? Load(string address, string folder)
    {
        try
        {
            if (Data().Match(address) is { Success: true } data)
            {
                if (data.Groups[1].Length > LargestPicture * 4L / 3 + 4) return null;
                var inside = Convert.FromBase64String(Uri.UnescapeDataString(data.Groups[1].Value));
                return Kind(inside) is { } t ? ("picture." + Extension(t), t, inside) : null;
            }
            // Outlook writes relative addresses, with spaces and Arabic letters percent-encoded.
            string path = address.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.LocalPath : Uri.UnescapeDataString(address);
            if (path.Contains(':') && !Path.IsPathFullyQualified(path)) return null;
            path = Path.GetFullPath(Path.Combine(folder, path.Replace('/', '\\')));
            if (!path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase) || new FileInfo(path) is not { Exists: true, Length: > 0 and <= LargestPicture } found) return null;
            // A link inside the folder could still lead out of it.
            for (FileSystemInfo? at = found; at != null && at.FullName.Length > folder.Length; at = at is FileInfo f ? f.Directory : ((DirectoryInfo)at).Parent) if (at.LinkTarget != null) return null;
            var bytes = File.ReadAllBytes(path);
            return Kind(bytes) is { } type ? (Path.GetFileName(path), type, bytes) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException) { return null; }
    }
    static string Extension(string type) => type == "image/jpeg" ? "jpg" : type["image/".Length..];
    /// <summary>The picture format by its first bytes, whatever the file is called. Null for anything a mail program may not show.</summary>
    public static string? Kind(byte[] b)
    {
        bool Starts(ReadOnlySpan<byte> with, int at = 0) => b.AsSpan(Math.Min(at, b.Length)).StartsWith(with);
        return Starts([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png" : Starts([0xFF, 0xD8, 0xFF]) ? "image/jpeg" : Starts("GIF8"u8) ? "image/gif" : Starts("BM"u8) && b.Length > 54 ? "image/bmp" : Starts("RIFF"u8) && Starts("WEBP"u8, 8) ? "image/webp" : null;
    }

    static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        // Text in another encoding almost never happens to be valid UTF-8, so valid UTF-8 wins over what the file says.
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var name = Charset().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096))) is { Success: true } m ? m.Groups[1].Value : "windows-1252";
        try { return Encoding.GetEncoding(name.StartsWith("iso-8859-1", StringComparison.OrdinalIgnoreCase) && name.Length == 10 ? "windows-1252" : name).GetString(bytes); }
        catch (ArgumentException) { return Encoding.GetEncoding(1252).GetString(bytes); }
    }
}
