using System.IO.Compression;
using System.Windows.Media.Imaging;

namespace Correspo.Shell;

/// <summary>
/// Makes a file lighter for the way: a picture, or the pictures inside a PDF, Word, PowerPoint or Excel file. They keep enough for a screen and for a page on paper.
/// Text, tables and layout are never touched. The file on the PC stays as it is, because a draft carries a copy of its own.
/// </summary>
static class Smaller
{
    /// <summary>The longest side a picture keeps. Below this nobody sees a difference on a screen.</summary>
    const int Longest = 1920;
    const int Quality = 82;
    /// <summary>A file below this isn't worth it, and neither is a picture inside a file.</summary>
    const long Least = 200 << 10;
    const long MostPixels = 150_000_000, MostBytes = 200 << 20;
    static readonly string[] pictures = [".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff"], papers = [".docx", ".pptx", ".xlsx", ".dotx", ".potx"];
    static string End(string name) => Path.GetExtension(name).ToLowerInvariant();
    /// <summary>Whether it can be tried at all.</summary>
    public static bool Can(string name, long size) => size is >= Least and <= MostBytes && (End(name) == ".pdf" || pictures.Contains(End(name)) || papers.Contains(End(name)));

    /// <returns>Null when it can't get noticeably smaller. The name changes only when a picture becomes a JPEG.</returns>
    public static (string Name, byte[] Bytes)? Make(string name, byte[] file, CancellationToken cancel)
    {
        string end = End(name);
        if (papers.Contains(end)) return Paper(file, cancel) is { } lighter && Worth(lighter.Length, file.Length) ? (name, lighter) : null;
        if (end == ".pdf") return PdfPress.Make(file, bytes => Picture(bytes, true, false, true) is { } made ? (made.Bytes, made.Wide, made.Tall) : null, Drawn, Least / 4, cancel) is { } pressed ? (name, pressed) : null;
        if (Picture(file, end is ".jpg" or ".jpeg", false) is not { } made || !Worth(made.Bytes.Length, file.Length)) return null;
        return (Path.ChangeExtension(name, made.Jpeg ? end is ".jpeg" ? ".jpeg" : ".jpg" : ".png"), made.Bytes);
    }
    static bool Worth(long now, long before) => now < before * .9;

    static byte[]? Paper(byte[] file, CancellationToken cancel)
    {
        using var from = Opened(file);
        // A signed document would no longer be the one that was signed.
        if (from.Entries.Any(e => e.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase))) throw new MailException(MailError.Invalid, "It is digitally signed, and any change would break the signature.");
        var made = new MemoryStream();
        using (var into = new ZipArchive(made, ZipArchiveMode.Create, true))
            foreach (var part in from.Entries)
            {
                cancel.ThrowIfCancellationRequested(); string end = End(part.Name);
                using var source = part.Open(); using var all = new MemoryStream(); source.CopyTo(all); byte[] bytes = all.ToArray();
                // The kind of each picture is written down elsewhere in the file, so a PNG stays one here.
                if (bytes.Length >= Least / 2 && part.FullName.Contains("/media/", StringComparison.OrdinalIgnoreCase) && end is ".jpg" or ".jpeg" or ".png" && Picture(bytes, end != ".png", end == ".png") is { } light && Worth(light.Bytes.Length, bytes.Length)) bytes = light.Bytes;
                var put = into.CreateEntry(part.FullName, CompressionLevel.SmallestSize); put.LastWriteTime = part.LastWriteTime; using var target = put.Open(); target.Write(bytes);
            }
        return made.ToArray();
    }

    static ZipArchive Opened(byte[] file)
    {
        try { return new(new MemoryStream(file, false), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new MailException(MailError.Invalid, "It can't be read. It may be damaged or locked with a password."); }
    }

    /// <param name="photo">It is a JPEG already.</param>
    /// <param name="png">It has to stay a PNG.</param>
    /// <param name="inside">It lies in a PDF, which says itself how it is turned and which colours it has.</param>
    static (byte[] Bytes, bool Jpeg, int Wide, int Tall)? Picture(byte[] file, bool photo, bool png, bool inside = false)
    {
        try
        {
            int wide, tall, turn; bool many; IReadOnlyList<ColorContext>? colours;
            using (var look = new MemoryStream(file, false))
            {
                var decoder = BitmapDecoder.Create(look, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None); var frame = decoder.Frames[0]; many = decoder.Frames.Count > 1;
                (wide, tall, turn) = (frame.PixelWidth, frame.PixelHeight, inside ? 1 : Turn(frame)); colours = inside ? null : Profile(frame);
            }
            // A scan of several pages would lose all but the first.
            if (many || (long)wide * tall > MostPixels) return null;
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; image.StreamSource = new MemoryStream(file, false);
            bool shrinks = Math.Max(wide, tall) > Longest; if (shrinks) if (wide >= tall) image.DecodePixelWidth = Longest; else image.DecodePixelHeight = Longest;
            image.Rotation = turn switch { 3 => Rotation.Rotate180, 6 => Rotation.Rotate90, 8 => Rotation.Rotate270, _ => Rotation.Rotate0 }; image.EndInit(); image.Freeze();
            if (png) return shrinks ? Made(new PngBitmapEncoder(), false) : null;
            if (photo) return Made(new JpegBitmapEncoder { QualityLevel = Quality }, true);
            // A photograph is far lighter as a JPEG. A drawing or a screen shot isn't, and looks worse as one. What is see-through has to stay a PNG.
            var drawn = Made(new PngBitmapEncoder(), false); if (Clear(image)) return drawn;
            var taken = Made(new JpegBitmapEncoder { QualityLevel = Quality }, true); return taken.Bytes.Length < drawn.Bytes.Length / 2 ? taken : drawn;
            (byte[] Bytes, bool Jpeg, int, int) Made(BitmapEncoder encoder, bool jpeg) => (Written(encoder, image, colours), jpeg, image.PixelWidth, image.PixelHeight);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or OverflowException or IOException or System.Runtime.InteropServices.COMException or InvalidOperationException) { return null; }
    }
    /// <summary>How a camera was held. The picture is turned for good, because the note about it goes.</summary>
    static int Turn(BitmapFrame frame)
    {
        try { return frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort turn ? turn : 1; }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return 1; }
    }
    /// <summary>What the numbers of the colours mean. A telephone's photograph looks pale without it.</summary>
    static IReadOnlyList<ColorContext>? Profile(BitmapFrame frame) { try { return frame.ColorContexts; } catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or FileFormatException or IOException or System.Runtime.InteropServices.COMException) { return null; } }
    /// <summary>A picture from rows of colours, as a PDF keeps those that never were a JPEG. Only a photograph becomes one: a drawing or a screen shot would hardly get lighter, and blurred.</summary>
    static (byte[] Bytes, int Wide, int Tall)? Drawn(byte[] rows, int wide, int tall, int colours)
    {
        BitmapSource image = BitmapSource.Create(wide, tall, 96, 96, colours == 1 ? PixelFormats.Gray8 : PixelFormats.Rgb24, null, rows, wide * colours); if (Flat(rows, wide, tall, colours)) return null;
        double scale = Longest / (double)Math.Max(wide, tall); if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale)); return (Written(new JpegBitmapEncoder { QualityLevel = Quality }, image), image.PixelWidth, image.PixelHeight);
    }
    /// <summary>Whether many neighbours are exactly the same, as in a drawing and never in a photograph.</summary>
    static bool Flat(byte[] rows, int wide, int tall, int colours)
    {
        long same = 0, all = 0; int row = wide * colours; for (int y = 0; y < tall; y += Math.Max(1, tall / 200)) for (int x = colours; x < row; x += colours) { all++; int at = y * row + x; bool equal = true; for (int k = 0; k < colours; k++) equal &= rows[at + k] == rows[at + k - colours]; if (equal) same++; }
        return same > all * .4;
    }
    static byte[] Written(BitmapEncoder encoder, BitmapSource image, IReadOnlyList<ColorContext>? colours = null) { encoder.Frames.Add(colours is { Count: > 0 } ? BitmapFrame.Create(image, null, null, new(colours.ToList())) : BitmapFrame.Create(image)); using var made = new MemoryStream(); encoder.Save(made); return made.ToArray(); }
    static bool Clear(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32 && image.Format != PixelFormats.Pbgra32) return image.Format == PixelFormats.Indexed8 && image.Palette?.Colors.Any(c => c.A < 255) == true;
        int stride = image.PixelWidth * 4; var line = new byte[stride];
        for (int y = 0; y < image.PixelHeight; y++) { image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, 1), line, stride, 0); for (int x = 3; x < stride; x += 4) if (line[x] < 255) return true; }
        return false;
    }
}
