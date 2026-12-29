namespace Correspo;

/// <summary>One rule for the names of files, whoever gave them: what is taken out of a name, how long it may be, and where it is cut.</summary>
public static class FileNames
{
    /// <summary>Windows takes no longer name.</summary>
    public const int Longest = 255;
    /// <summary>Further apart than this, the end of a name is out of sight, and the end is what says what a file is.</summary>
    const int WidestGap = 8;

    /// <summary>Keeps the name the user knows, minus path separators and characters that could break a header or a saved path.</summary>
    public static string Clean(string? name)
    {
        var clean = Readable(name).Replace('/', '_').Replace('\\', '_').Trim();
        return clean.Length == 0 ? "attachment" : Cut(clean, Longest);
    }

    /// <summary>The name without what nobody can see in it: controls, marks that turn the direction or take no room, half characters, and gaps that push its end out of sight.</summary>
    public static string Readable(string? name)
    {
        name ??= "";
        var kept = new System.Text.StringBuilder(name.Length); int gap = 0;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsControl(c) || PlainMarks.Steers(c) || Unseen(c)) continue;
            // Persian spelling and joined signs such as a family need these two. Between plain letters they only disguise a name.
            if (c is '\u200C' or '\u200D' && (i == 0 || i + 1 == name.Length || name[i - 1] < '\u0080' || name[i + 1] < '\u0080')) continue;
            if (char.IsHighSurrogate(c) ? i + 1 == name.Length || !char.IsLowSurrogate(name[i + 1]) : char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(name[i - 1]))) continue;
            if (char.IsWhiteSpace(c) || c is '\u2800' or '\u3164') { gap++; kept.Append(c); continue; }
            if (gap > WidestGap) { kept.Length -= gap; kept.Append(' '); }
            gap = 0; kept.Append(c);
        }
        return kept.ToString();
    }
    static bool Unseen(char c) => c is '\u00AD' or '\u034F' or '\u061C' or '\u180E' or '\u200B' or '\u200E' or '\u200F' or (>= '\u2060' and <= '\u2064') or (>= '\u206A' and <= '\u206F') or '\uFEFF';

    /// <summary>A name of at most so many letters that still ends the way it did.</summary>
    public static string Cut(string name, int longest)
    {
        if (name.Length <= longest) return name;
        var extension = Path.GetExtension(name) is { Length: <= 20 } e ? e : "";
        return Head(name, longest - extension.Length) + extension;
    }

    /// <summary>The beginning of a text. A character made of two halves stays whole or goes as a whole.</summary>
    public static string Head(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];

    public static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".doc" => "application/msword",
        ".xls" => "application/vnd.ms-excel",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".tif" or ".tiff" => "image/tiff",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".htm" or ".html" => "text/html",
        ".rtf" => "application/rtf",
        ".ics" => "text/calendar",
        ".eml" => "message/rfc822",
        ".msg" => "application/vnd.ms-outlook",
        ".zip" => "application/zip",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        _ => "application/octet-stream"
    };
}
