using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace Correspo.Formats;

/// <summary>Decodes text whose declared character set may be missing or wrong. Arabic mail is often sent as windows-1256 under another label.</summary>
static partial class Charsets
{
    [GeneratedRegex(@"<meta\b[^>]{0,300}?charset\s*=\s*[""']?\s*([\w.:-]{2,40})", RegexOptions.IgnoreCase)] private static partial Regex Meta();

    public static readonly Encoding Arabic, Western;

    static Charsets()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Arabic = Encoding.GetEncoding(1256);
        Western = Encoding.GetEncoding(1252);
    }
    /// <summary>Makes the Windows code pages available to every library in the process that asks for them by name.</summary>
    public static void Register() { }

    public static string Decode(byte[] bytes, string? charset, bool html)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (string.IsNullOrWhiteSpace(charset) && html && Meta().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096))) is { Success: true } meta) charset = meta.Groups[1].Value;
        return Choose(bytes, Find(charset)).GetString(bytes);
    }

    static Encoding? Find(string? name)
    {
        name = name?.Trim(' ', '"', '\'').ToLowerInvariant();
        if (string.IsNullOrEmpty(name)) return null;
        if (name is "us-ascii" or "ascii" or "iso-8859-1" or "latin1" or "iso8859-1") return Western;
        if (name.StartsWith("cp", StringComparison.Ordinal) && int.TryParse(name[2..], out int page)) name = "windows-" + page;
        try { return Encoding.GetEncoding(name); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return null; }
    }

    static Encoding Choose(byte[] bytes, Encoding? declared)
    {
        int high = 0, paired = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 0x80) continue;
            high++;
            if (i > 0 && bytes[i - 1] >= 0x80 || i + 1 < bytes.Length && bytes[i + 1] >= 0x80) paired++;
        }
        if (declared is { CodePage: 1200 or 1201 or 12000 or 12001 or 65000 } || high == 0) return declared ?? Encoding.UTF8;

        // Text in another encoding almost never happens to be valid UTF-8. East Asian double bytes can, so those need more evidence.
        if (Utf8.IsValid(bytes) && (declared is null or { IsSingleByte: true } or { CodePage: 65001 } || high >= 24)) return Encoding.UTF8;
        // A few broken bytes in UTF-8 are damage. If nothing in it is well formed, the label is wrong.
        if (declared is { CodePage: 65001 } && WellFormed(bytes) * 2 > high) return Encoding.UTF8;

        // Accented letters in Western text stand alone. Arabic letters come in runs.
        bool runs = high >= 4 && paired > high * .6;
        if (declared is null or { CodePage: 65001 }) return runs ? Arabic : Western;
        return declared.CodePage == 1252 && runs ? Arabic : declared;
    }

    /// <summary>Bytes that belong to complete UTF-8 sequences.</summary>
    static int WellFormed(byte[] bytes)
    {
        int count = 0;
        for (var rest = bytes.AsSpan(); rest.Length > 0;)
        {
            var status = Rune.DecodeFromUtf8(rest, out _, out int used);
            if (status == System.Buffers.OperationStatus.Done && used > 1) count += used;
            rest = rest[Math.Max(1, used)..];
        }
        return count;
    }
}
