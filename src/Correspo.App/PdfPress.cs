using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Correspo.Shell;

/// <summary>
/// Makes the photographs inside a PDF lighter. PDFsharp takes the document apart and puts it together again, Windows makes the pictures, and Windows' own PDF reader then compares pages of both.
/// Text, fonts, drawings, links and forms are passed on as they are. If a page looks different, the original stays.
/// </summary>
static class PdfPress
{
    /// <param name="lighter">Makes a JPEG smaller. Null when that isn't worth it.</param>
    /// <param name="drawn">Makes a JPEG from rows of colours: bytes, width, height and the number of colours.</param>
    /// <returns>Null when there is nothing to gain.</returns>
    public static byte[]? Make(byte[] file, Func<byte[], (byte[] Bytes, int Wide, int Tall)?> lighter, Func<byte[], int, int, int, (byte[] Bytes, int Wide, int Tall)?> drawn, long least, CancellationToken cancel)
    {
        // What was signed is signed byte for byte.
        if (file.AsSpan().IndexOf("/ByteRange"u8) >= 0) throw new MailException(MailError.Invalid, "It is digitally signed, and any change would break the signature.");
        if (file.AsSpan().IndexOf("/Encrypt"u8) >= 0) throw new MailException(MailError.Invalid, Locked);
        byte[] made;
        try
        {
            using var pdf = PdfReader.Open(new MemoryStream(file, false), PdfDocumentOpenMode.Modify); int changed = 0;
            foreach (var picture in pdf.Internals.GetAllObjects().OfType<PdfDictionary>().Where(d => d.Stream != null && d.Elements.GetName("/Subtype") == "/Image" && d.Stream.Length >= least).ToList())
            {
                cancel.ThrowIfCancellationRequested(); var e = picture.Elements; string filter = Only(e["/Filter"]); int wide = e.GetInteger("/Width"), tall = e.GetInteger("/Height");
                // Colours that count as see-through would no longer be exactly those.
                if (e.ContainsKey("/Mask") && e.GetObject("/Mask") is null or PdfArray || e.ContainsKey("/ImageMask") && e.GetBoolean("/ImageMask") || e.ContainsKey("/Matte") || e.GetDictionary("/SMask")?.Elements.ContainsKey("/Matte") == true || e.ContainsKey("/BitsPerComponent") && e.GetInteger("/BitsPerComponent") != 8) continue;
                var light = filter == "/DCTDecode" && !e.ContainsKey("/DecodeParms") && Usual(picture.Stream.Value) ? lighter(picture.Stream.Value)
                    : filter == "/FlateDecode" && Colours(e) is > 0 and var colours && (long)wide * tall * colours is > 0 and <= 400_000_000 && picture.Stream.UnfilteredValue is { } rows && rows.Length >= wide * tall * colours ? drawn(rows, wide, tall, colours) : null;
                if (light is not { } now || now.Bytes.Length >= picture.Stream.Length * .85) continue;
                picture.Stream.Value = now.Bytes; e.SetName("/Filter", "/DCTDecode"); e.Remove("/DecodeParms"); e.SetInteger("/Width", now.Wide); e.SetInteger("/Height", now.Tall); e.SetInteger("/BitsPerComponent", 8); e.SetInteger("/Length", now.Bytes.Length); changed++;
            }
            if (changed == 0) return null;
            using var to = new MemoryStream(); pdf.Save(to, false); made = to.ToArray();
        }
        catch (Exception ex) when (ex is not (MailException or OperationCanceledException or OutOfMemoryException)) { throw new MailException(MailError.Invalid, "It can't be read. It may be damaged.", ex); }
        if (made.Length >= file.Length * .9) return null;
        return Same(file, made, cancel) ? made : throw new MailException(MailError.Invalid, "The lighter one didn't look like the original, so nothing was changed.");
    }
    const string Locked = "It is protected against changes.";
    static string Only(PdfItem? filter) => filter is PdfArray { Elements.Count: 1 } a ? a.Elements[0].ToString() ?? "" : filter?.ToString() ?? "";
    /// <summary>How many colours a point has where it is a plain matter: grey or red, green and blue.</summary>
    static int Colours(PdfDictionary.DictionaryElements e) => e.GetValue("/ColorSpace") is not PdfArray { Elements.Count: 2 } a ? e.GetName("/ColorSpace") switch { "/DeviceRGB" => 3, "/DeviceGray" => 1, _ => 0 }
        : a.Elements.GetName(0) switch { "/ICCBased" => a.Elements.GetDictionary(1)?.Elements.GetInteger("/N") is int n && n is 1 or 3 ? n : 0, "/CalRGB" => 3, "/CalGray" => 1, _ => 0 };
    /// <summary>A JPEG with one or three colours, kept the way nearly every one is. Four are for print, and some three are kept in a way that only the PDF knows of.</summary>
    static bool Usual(ReadOnlySpan<byte> j)
    {
        bool plain = false; int count = 0;
        for (int i = 2; i + 15 < j.Length && j[i] == 0xFF;)
        {
            byte mark = j[i + 1]; if (mark == 0xFF) { i++; continue; } int size = j[i + 2] << 8 | j[i + 3];
            if (mark == 0xEE && size >= 14 && j.Slice(i + 4, 5).SequenceEqual("Adobe"u8)) plain = j[i + 15] == 0;
            if (mark is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) { if (j[i + 4] != 8) return false; count = j[i + 9]; break; }
            i += 2 + size;
        }
        return count == 1 || count == 3 && !plain;
    }

    // ---- Proof -------------------------------------------------------------------------------------------------------

    const uint Width = 420; const int Pages = 12;
    /// <summary>Lets Windows draw pages of both and compares them. A lighter photograph differs by grains, and a part that went missing by areas.</summary>
    static bool Same(byte[] before, byte[] after, CancellationToken cancel)
    {
        try { return SameAsync(before, after, cancel).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or NotSupportedException or FileFormatException or UnauthorizedAccessException) { return false; }
    }
    static async Task<bool> SameAsync(byte[] before, byte[] after, CancellationToken cancel)
    {
        var a = await OpenAsync(before).ConfigureAwait(false); var c = await OpenAsync(after).ConfigureAwait(false); if (a.PageCount != c.PageCount || a.PageCount == 0) return false; uint step = Math.Max(1, (a.PageCount + Pages - 1) / Pages);
        for (uint n = 0; n < a.PageCount; n += step) { cancel.ThrowIfCancellationRequested(); if (!Alike(await DrawAsync(a, n).ConfigureAwait(false), await DrawAsync(c, n).ConfigureAwait(false))) return false; }
        return true;
    }
    static async Task<Windows.Data.Pdf.PdfDocument> OpenAsync(byte[] file) => await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(file, false).AsRandomAccessStream()).AsTask().ConfigureAwait(false);
    static async Task<(byte[] Points, int Wide, int Tall)> DrawAsync(Windows.Data.Pdf.PdfDocument from, uint n)
    {
        using var page = from.GetPage(n); using var drawn = new Windows.Storage.Streams.InMemoryRandomAccessStream(); await page.RenderToStreamAsync(drawn, new() { DestinationWidth = Width }).AsTask().ConfigureAwait(false);
        var plain = new FormatConvertedBitmap(BitmapDecoder.Create(drawn.AsStream(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgr24, null, 0);
        int stride = (plain.PixelWidth * 3 + 3) / 4 * 4; var all = new byte[stride * plain.PixelHeight]; plain.CopyPixels(all, stride, 0); return (all, stride, plain.PixelHeight);
    }
    /// <summary>Compared in tiles, so that one small picture that went wrong isn't lost in a white page.</summary>
    static bool Alike((byte[] Points, int Wide, int Tall) a, (byte[] Points, int Wide, int Tall) c)
    {
        if (a.Wide != c.Wide || a.Tall != c.Tall) return false; const int tile = 24;
        for (int y = 0; y < a.Tall; y += tile) for (int x = 0; x < a.Wide; x += tile * 3)
            {
                long sum = 0, count = 0; for (int v = y; v < Math.Min(a.Tall, y + tile); v++) for (int u = x; u < Math.Min(a.Wide, x + tile * 3); u++) { sum += Math.Abs(a.Points[v * a.Wide + u] - c.Points[v * a.Wide + u]); count++; }
                if (sum > count * 14) return false;
            }
        return true;
    }
}
