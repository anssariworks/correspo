using System.Runtime.InteropServices;

namespace Correspo.Shell;

/// <summary>
/// The colours of the Quick Picker that is on screen, read from what it shows and not from its settings: the page behind its lists, the ground of its last row, and its accent.
/// Everything else follows from these the way it does in Foldera, because both programs work their shades out alike.
/// </summary>
internal sealed record PickerTone(Color Page, Color Bar, Color Accent)
{
    /// <summary>How much of a button Foldera still shows while it can't be pressed.</summary>
    const double Faint = .38;

    /// <summary>Null when the window can't be read, or doesn't look like Foldera. The row then keeps Correspo's own colours.</summary>
    public static PickerTone? Read(nint window, PickerView view)
    {
        if (!FolderBar.GetWindowRect(window, out var at)) return null;
        int width = at.Right - at.Left, height = at.Bottom - at.Top; if (width is < 100 or > 12000 || height is < 100 or > 12000) return null;
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen); var info = new Info { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        nint bitmap = CreateDIBSection(screen, ref info, 0, out nint bits, 0, 0), before = SelectObject(dc, bitmap);
        try
        {
            if (bits == 0 || !PrintWindow(window, dc, 2)) return null;
            var pixels = new int[width * height]; Marshal.Copy(bits, pixels, 0, pixels.Length);
            var row = view.Row; row.Offset(-at.Left, -at.Top); var use = view.Use; if (!use.IsEmpty) use.Offset(-at.Left, -at.Top);
            return Of(pixels, width, height, row, use, view.Ready);
        }
        finally { SelectObject(dc, before); DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(0, screen); }
    }

    internal static PickerTone? Of(int[] pixels, int width, int height, Rect row, Rect use, bool ready)
    {
        Color At(double x, double y) { int p = pixels[Math.Clamp((int)y, 0, height - 1) * width + Math.Clamp((int)x, 0, width - 1)]; return Color.FromRgb((byte)(p >> 16), (byte)(p >> 8), (byte)p); }
        List<(Color Colour, int Count)> Most(Rect of, int step)
        {
            var seen = new Dictionary<int, int>();
            for (int y = Math.Max(0, (int)of.Top); y < Math.Min(height, of.Bottom); y += step) for (int x = Math.Max(0, (int)of.Left); x < Math.Min(width, of.Right); x += step) { int c = pixels[y * width + x] & 0xFFFFFF; seen[c] = seen.GetValueOrDefault(c) + 1; }
            return [.. seen.OrderByDescending(p => p.Value).Take(400).Select(p => (Color.FromRgb((byte)(p.Key >> 16), (byte)(p.Key >> 8), (byte)p.Key), p.Value))];
        }
        static int Far(Color a, Color b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        static int Vivid(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
        var all = Most(new(0, 0, width, height), 1); if (all.Count < 8) return null; // nothing was drawn
        // The left end of the last row holds nothing but its ground.
        Color bar = At(row.Left + 3, row.Top + row.Height / 2);
        // The page is the common colour whose last row would have just this ground.
        Color? page = null; foreach (var (colour, _) in all.Take(24)) if (Far(Palette.ColorsFor("Ocean", null, colour)["Bar"], bar) <= 1) { page = colour; break; }
        if (page is not { } paper) return null;
        Color? accent = null;
        if (use.Width > 20 && use.Height > 10)
        {
            var fill = Most(new(use.Left + use.Width * .04, use.Top + use.Height * .3, use.Width * .1, use.Height * .4), 1)[0].Colour;
            byte Whole(byte seen, byte under) => (byte)Math.Clamp(Math.Round(under + (seen - under) / (ready ? 1 : Faint)), 0, 255);
            accent = Color.FromRgb(Whole(fill.R, bar.R), Whole(fill.G, bar.G), Whole(fill.B, bar.B));
        }
        // A faint button gives the accent only nearly. The folders in the lists have it exactly.
        var drawn = all.Where(c => Vivid(c.Colour) > 36 && c.Count > 24).ToList();
        if (accent is { } about && drawn.Where(c => Far(c.Colour, about) <= 8).Select(c => (Color?)c.Colour).FirstOrDefault() is { } exact) accent = exact;
        else if (accent == null || Far(accent.Value, bar) < 40) accent = drawn.Count > 0 ? drawn[0].Colour : null;
        return accent is { } a ? new(paper, bar, a) : null;
    }

    struct Info { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, X, Y, Used, Important, Room; }
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref Info info, uint use, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint thing);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint thing);
}
