using System.Runtime.InteropServices;

namespace Correspo.Shell;

/// <summary>
/// The fonts offered for writing. A name in a list of fonts is a promise of what the text will look like, so only those that Windows has are offered.
/// Aptos is the one that is often missing: Office brings it along for its own programs and leaves it out of Windows. Microsoft gives it away for all the others.
/// </summary>
static class WritingFonts
{
    public const string Aptos = "Aptos", AptosPage = "https://www.microsoft.com/en-us/download/details.aspx?id=106087";
    /// <summary>The fonts Microsoft brings along with Windows and Office that people write in, by name, and after them those made for Arabic.</summary>
    static readonly string[] known =
    [
        "Aptos", "Aptos Display", "Aptos Narrow", "Arial", "Arial Black", "Arial Narrow", "Bahnschrift", "Book Antiqua", "Bookman Old Style", "Calibri", "Calibri Light", "Cambria", "Candara", "Century", "Century Gothic", "Comic Sans MS", "Consolas", "Constantia", "Corbel", "Courier New", "Franklin Gothic Book", "Franklin Gothic Medium", "Garamond", "Georgia", "Gill Sans MT", "Impact", "Lucida Console", "Lucida Sans Unicode", "Microsoft Sans Serif", "Palatino Linotype", "Rockwell", "Segoe Print", "Segoe Script", "Segoe UI", "Segoe UI Light", "Segoe UI Semibold", "Sitka Text", "Sylfaen", "Tahoma", "Times New Roman", "Trebuchet MS", "Tw Cen MT", "Verdana",
        "Aldhabi", "Andalus", "Arabic Typesetting", "Dubai", "Sakkal Majalla", "Simplified Arabic", "Traditional Arabic", "Urdu Typesetting"
    ];
    static readonly HashSet<string> serifs = new(StringComparer.OrdinalIgnoreCase) { "Book Antiqua", "Bookman Old Style", "Cambria", "Century", "Constantia", "Garamond", "Georgia", "Palatino Linotype", "Rockwell", "Sitka Text", "Sylfaen", "Times New Roman", "Aldhabi", "Andalus", "Arabic Typesetting", "Sakkal Majalla", "Simplified Arabic", "Traditional Arabic", "Urdu Typesetting" };
    static readonly HashSet<string> even = new(StringComparer.OrdinalIgnoreCase) { "Consolas", "Courier New", "Lucida Console" };
    static readonly HashSet<string> kinds = new(StringComparer.OrdinalIgnoreCase) { "serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui" };
#if CHECKS
    /// <summary>Fonts this PC has or lacks for the length of a check.</summary>
    internal static readonly Dictionary<string, bool> Pretend = new(StringComparer.OrdinalIgnoreCase);
#endif

    /// <summary>Asked anew each time, so a font that was just installed is in the next list that opens.</summary>
    public static string[] Offered => [.. known.Where(Has)];
    /// <summary>What a new Correspo writes in: Outlook's font of today where it is installed, and otherwise the one before it.</summary>
    public static string Usual => Has(Aptos) ? Aptos : Has("Calibri") ? "Calibri" : "Segoe UI";
    /// <summary>
    /// The font with what stands in for it on a PC that lacks it, the reader's or this one. A name on its own would leave that to the program that shows the email, and most take Times New Roman.
    /// </summary>
    public static string With(string font)
    {
        font = font.Trim().Trim('"', '\''); if (font.Contains(',')) return font;
        return string.Join(", ", (serifs.Contains(font) ? [font, "Times New Roman", "serif"] : even.Contains(font) ? [font, "Courier New", "monospace"] : new[] { font, "Calibri", "Segoe UI", "sans-serif" }).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether Windows has a font of this name, for everybody on this PC or only for this person. The answer takes a fraction of a millisecond.</summary>
    public static bool Has(string font)
    {
        if (font.Length == 0) return false; if (kinds.Contains(font)) return true;
#if CHECKS
        if (Pretend.TryGetValue(font, out bool pretend)) return pretend;
#endif
        nint screen = GetDC(0); if (screen == 0) return true;
        // Windows keeps no more than 31 letters of such a name.
        try { var ask = new Face { Set = 1, Name = font.Length > 31 ? font[..31] : font }; bool found = false; Found stop = (_, _, _, _) => { found = true; return 0; }; EnumFontFamiliesEx(screen, ref ask, stop, 0, 0); GC.KeepAlive(stop); return found; }
        finally { ReleaseDC(0, screen); }
    }

    delegate int Found(nint font, nint size, uint type, nint own);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Face { public int Height, Width, Escapement, Orientation, Weight; public byte Italic, Underline, StrikeOut, Set, Precision, Clip, Quality, Pitch; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }
    [DllImport("gdi32.dll", EntryPoint = "EnumFontFamiliesExW", CharSet = CharSet.Unicode)] static extern int EnumFontFamiliesEx(nint screen, ref Face ask, Found each, nint own, uint none);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint screen);
}
