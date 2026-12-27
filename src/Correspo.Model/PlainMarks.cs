namespace Correspo;

/// <summary>
/// Text that strangers choose, such as names and subjects, may not steer the text around it. Embedding, override and isolate marks can make
/// "exe.gnp" read as "png.exe" or swap a name with an address. Arabic and Hebrew don't need them: letters carry their own direction.
/// </summary>
public static class PlainMarks
{
    public static bool Steers(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';
    public static string Strip(string text) => text.Any(Steers) ? string.Concat(text.Where(c => !Steers(c))) : text;
}
