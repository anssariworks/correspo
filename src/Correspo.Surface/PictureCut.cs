using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Correspo.Surface;

/// <summary>Cuts a part out of a picture. A photo stays a JPEG, everything else becomes a PNG, which loses nothing.</summary>
static class PictureCut
{
    /// <summary>The part is given in shares of the picture as it is seen, which for a photo can be a turned one.</summary>
    public static DroppedImage Of(byte[] bytes, string type, double x, double y, double width, double height)
    {
        using var source = new MemoryStream(bytes, false);
        var frame = BitmapDecoder.Create(source, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        BitmapSource seen = Upright(frame);
        int left = Math.Clamp((int)Math.Round(x * seen.PixelWidth), 0, seen.PixelWidth - 1), top = Math.Clamp((int)Math.Round(y * seen.PixelHeight), 0, seen.PixelHeight - 1);
        var part = new CroppedBitmap(seen, new Int32Rect(left, top, Math.Clamp((int)Math.Round(width * seen.PixelWidth), 1, seen.PixelWidth - left), Math.Clamp((int)Math.Round(height * seen.PixelHeight), 1, seen.PixelHeight - top)));
        bool photo = type.Contains("jpeg", StringComparison.OrdinalIgnoreCase) || type.Contains("jpg", StringComparison.OrdinalIgnoreCase);
        BitmapEncoder encoder = photo ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        // Only the colours travel on. Where and when a photo was taken stays out.
        encoder.Frames.Add(BitmapFrame.Create(part, null, null, frame.ColorContexts));
        using var made = new MemoryStream(); encoder.Save(made);
        return photo ? new("picture.jpg", "image/jpeg", made.ToArray()) : new("picture.png", "image/png", made.ToArray());
    }

    /// <summary>A phone saves a photo as the sensor saw it and notes how to turn it. The page follows that note, so the cut has to as well.</summary>
    static BitmapSource Upright(BitmapFrame frame)
    {
        int way = 1;
        try { if (frame.Metadata is BitmapMetadata note && note.ContainsQuery("/app1/ifd/{ushort=274}")) way = Convert.ToInt32(note.GetQuery("/app1/ifd/{ushort=274}"), System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or InvalidCastException or FormatException) { }
        if (way is < 2 or > 8) return frame;
        var turn = new TransformGroup();
        if (way is 2 or 4 or 5 or 7) turn.Children.Add(new ScaleTransform(-1, 1));
        double angle = way switch { 3 or 4 => 180, 5 or 8 => 270, 6 or 7 => 90, _ => 0 };
        if (angle != 0) turn.Children.Add(new RotateTransform(angle));
        return new TransformedBitmap(frame, turn);
    }
}
