using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit.Text;

namespace Correspo.Formats;

enum RtfKind { Native, Html, Text }

/// <param name="Id">Position in the source, stable however often the same RTF is read.</param>
sealed record RtfPicture(int Id, string ContentType, byte[] Bytes, double Width, double Height)
{
    public string AttachmentId => "r" + Id.ToString(CultureInfo.InvariantCulture);
    public string ContentId => $"picture{Id}@rtf.correspo.invalid";
    /// <summary>Browsers can't draw Windows metafiles, so those stay ordinary files.</summary>
    public bool Displayable => ContentType is not ("image/emf" or "image/wmf");
    public string Name => "picture" + Id.ToString(CultureInfo.InvariantCulture) + ContentType switch
        { "image/png" => ".png", "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/bmp" => ".bmp", "image/emf" => ".emf", _ => ".wmf" };
}

sealed record RtfBody(BodyFormat Native, string Html, string Text, string? Problem = null);

static partial class Rtf
{
    [GeneratedRegex(@"\G[\r\n]*(?:\{|\\([a-z]+)(-?\d+)? ?|\\\*)")] private static partial Regex Token();
    [GeneratedRegex(@"(?:\uE800|&#59392;)(\d{1,5})(?:\uE801|&#59393;)")] private static partial Regex Marker();

    public static string Decode(byte[] rtf) => Encoding.Latin1.GetString(rtf);

    /// <summary>MS-OXRTFEX: only the first ten tokens decide whether RTF wraps HTML or plain text.</summary>
    public static RtfKind Classify(string rtf)
    {
        int at = 0;
        if (!rtf.StartsWith(@"{\rtf1", StringComparison.Ordinal)) return RtfKind.Native;
        for (int i = 0; i < 10 && Token().Match(rtf, at) is { Success: true } token; i++, at = token.Index + token.Length)
            if (token.Groups[1].Value == "fromhtml" && token.Groups[2].Value == "1") return RtfKind.Html;
            else if (token.Groups[1].Value == "fromtext") return RtfKind.Text;
        return RtfKind.Native;
    }

    public static RtfBody Read(byte[] bytes)
    {
        var rtf = Decode(bytes);
        if (!rtf.AsSpan().TrimStart().StartsWith(@"{\rtf")) return new(BodyFormat.RichText, "", "", "The formatted text in this message is damaged and could not be read.");
        switch (Classify(rtf))
        {
            case RtfKind.Html:
                var html = Convert(new RtfToHtml { ExtractEncapsulatedHtml = true }, rtf);
                return new(BodyFormat.Html, html, PlainText.FromHtml(html));
            case RtfKind.Text:
                var text = PlainText.Normalise(Convert(new RtfToText(), rtf)).TrimEnd('\n');
                return new(BodyFormat.PlainText, "", text);
        }
        var marked = Pictures(rtf, out var pictures);
        string? problem = null;
        if (RtfLoader.ToHtml(marked) is not { } body)
        {
            body = Convert(new RtfToHtml { ExtractEncapsulatedHtml = false, OutputHtmlFragment = true }, marked);
            problem = "Some of the formatting in this rich text message could not be shown.";
        }
        body = Marker().Replace(body, m => pictures.Find(p => p.Id.ToString(CultureInfo.InvariantCulture) == m.Groups[1].Value) is { Displayable: true } p ? Image(p) : "");
        return new(BodyFormat.RichText, body, PlainText.FromHtml(body), problem);
    }

    static string Convert(TextConverter converter, string rtf)
    {
        using var writer = new StringWriter();
        converter.Convert(new StringReader(rtf), writer);
        return writer.ToString();
    }

    static string Image(RtfPicture p)
    {
        static string Side(string name, double pixels) => pixels >= 1 ? $" {name}=\"{Math.Round(pixels)}\"" : "";
        return $"<img src=\"cid:{p.ContentId}\" alt=\"\"{Side("width", p.Width)}{Side("height", p.Height)}>";
    }

    public static List<RtfPicture> Pictures(byte[] bytes)
    {
        var rtf = Decode(bytes);
        if (Classify(rtf) != RtfKind.Native) return [];
        Pictures(rtf, out var pictures);
        return pictures;
    }

    /// <summary>
    /// Takes pictures out as their original bytes and leaves a private-use marker in the text, so no image decoder touches them
    /// here and their position survives any converter. Word stores a second, older copy in \nonshppict, which is skipped.
    /// </summary>
    static string Pictures(string rtf, out List<RtfPicture> pictures)
    {
        pictures = [];
        var output = new StringBuilder(rtf.Length);
        bool modern = false;
        int copied = 0;
        for (int at = 0; at < rtf.Length;)
        {
            char c = rtf[at];
            if (c == '\\') { at = SkipControl(rtf, at); continue; }
            if (c != '{') { at++; continue; }
            var kind = GroupKind(rtf, at);
            if (kind == "") { at++; continue; }
            int end = GroupEnd(rtf, at);
            output.Append(rtf, copied, at - copied);
            if (kind is "pict" or "shppict" || kind == "nonshppict" && !modern)
            {
                int start = kind == "pict" ? at : rtf.IndexOf(@"{\pict", at, end - at, StringComparison.Ordinal);
                if (start >= 0 && Picture(rtf.AsSpan(start, GroupEnd(rtf, start) - start), pictures.Count + 1) is { } picture)
                {
                    pictures.Add(picture);
                    output.Append(@"{\uc1\u-6144?").Append(picture.Id).Append(@"\u-6143?}");
                    modern = kind == "shppict";
                }
            }
            else if (kind == "nonshppict") modern = false;
            at = copied = end;
        }
        return output.Append(rtf, copied, rtf.Length - copied).ToString();
    }

    static string GroupKind(string rtf, int at)
    {
        var head = rtf.AsSpan(at + 1, Math.Min(24, rtf.Length - at - 1)).TrimStart("\r\n ");
        if (head.StartsWith(@"\*")) head = head[2..].TrimStart("\r\n ");
        foreach (var name in new[] { "pict", "shppict", "nonshppict", "objdata", "listpicture" })
            if (head.StartsWith("\\" + name) && (head.Length == name.Length + 1 || !char.IsAsciiLetter(head[name.Length + 1]))) return name;
        return "";
    }

    /// <summary>Moves past a control word or symbol, including the raw bytes that follow \bin.</summary>
    static int SkipControl(ReadOnlySpan<char> rtf, int at)
    {
        int i = at + 1;
        if (i >= rtf.Length) return rtf.Length;
        if (!char.IsAsciiLetter(rtf[i])) return i + 1;
        while (i < rtf.Length && char.IsAsciiLetter(rtf[i])) i++;
        bool binary = rtf[(at + 1)..i].SequenceEqual("bin");
        int digits = i;
        if (i < rtf.Length && rtf[i] == '-') i++;
        while (i < rtf.Length && char.IsAsciiDigit(rtf[i])) i++;
        int length = binary && int.TryParse(rtf[digits..i], out int n) && n > 0 ? n : 0;
        if (i < rtf.Length && rtf[i] == ' ') i++;
        return (int)Math.Min(rtf.Length, (long)i + length);
    }

    static int GroupEnd(ReadOnlySpan<char> rtf, int at)
    {
        for (int depth = 0; at < rtf.Length;)
        {
            char c = rtf[at];
            if (c == '\\') { at = SkipControl(rtf, at); continue; }
            at++;
            if (c == '{') depth++;
            else if (c == '}' && --depth <= 0) return at;
        }
        return rtf.Length;
    }

    static RtfPicture? Picture(ReadOnlySpan<char> group, int id)
    {
        using var data = new MemoryStream(group.Length / 2);
        string type = "";
        double width = 0, height = 0, goalWidth = 0, goalHeight = 0, scaleX = 100, scaleY = 100;
        int high = -1;
        for (int at = 1; at < group.Length;)
        {
            char c = group[at];
            if (c == '{') { at += GroupEnd(group[at..], 0); continue; }
            if (c != '\\')
            {
                if (char.IsAsciiHexDigit(c))
                {
                    int digit = c <= '9' ? c - '0' : (c | 32) - 'a' + 10;
                    if (high < 0) high = digit;
                    else { data.WriteByte((byte)(high << 4 | digit)); high = -1; }
                }
                at++;
                continue;
            }
            int next = SkipControl(group, at), end = at + 1;
            while (end < next && char.IsAsciiLetter(group[end])) end++;
            var word = group[(at + 1)..end];
            int stop = end;
            while (stop < next && (char.IsAsciiDigit(group[stop]) || group[stop] == '-')) stop++;
            double value = double.TryParse(group[end..stop], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : 0;
            switch (word)
            {
                case "pngblip": type = "image/png"; break;
                case "jpegblip": type = "image/jpeg"; break;
                case "emfblip": type = "image/emf"; break;
                case "wmetafile": type = "image/wmf"; break;
                case "dibitmap": type = "image/bmp"; break;
                case "picw": width = value; break;
                case "pich": height = value; break;
                case "picwgoal": goalWidth = value; break;
                case "pichgoal": goalHeight = value; break;
                case "picscalex": scaleX = value; break;
                case "picscaley": scaleY = value; break;
                case "bin":
                    int from = Math.Min(next, stop < next && group[stop] == ' ' ? stop + 1 : stop);
                    foreach (char b in group[from..next]) data.WriteByte((byte)b);
                    break;
            }
            at = next;
        }
        var bytes = data.ToArray();
        if (bytes.Length < 8 || type == "") return null;
        if (type == "image/bmp")
        {
            if ((bytes = Bitmap(bytes)).Length == 0) return null;
        }
        else if (bytes[0] == 0x89 && bytes[1] == 'P') type = "image/png";
        else if (bytes[0] == 0xFF && bytes[1] == 0xD8) type = "image/jpeg";
        else if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F') type = "image/gif";
        double Pixels(double goal, double raw, double scale) => Math.Min(4000, (goal > 0 ? goal / 15 : type is "image/wmf" or "image/emf" ? raw * 96 / 2540 : raw) * (scale > 0 ? scale : 100) / 100);
        return new(id, type, bytes, Pixels(goalWidth, width, scaleX), Pixels(goalHeight, height, scaleY));
    }

    /// <summary>RTF stores a bitmap without its file header, so one is added.</summary>
    static byte[] Bitmap(byte[] dib)
    {
        if (dib.Length < 40) return [];
        int header = BitConverter.ToInt32(dib, 0), bits = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16), used = BitConverter.ToInt32(dib, 32);
        if (header is < 40 or > 124 || used is < 0 or > 256) return [];
        int palette = bits <= 8 ? (used == 0 ? 1 << Math.Max(1, bits) : used) * 4 : header == 40 && compression == 3 ? 12 : 0;
        var file = new byte[dib.Length + 14];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.TryWriteBytes(file.AsSpan(2), file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(10), 14 + header + palette);
        dib.CopyTo(file, 14);
        return file;
    }
}
