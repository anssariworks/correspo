namespace Correspo.Outgoing;

static class FileNames
{
    const int Longest = 255;

    /// <summary>Keeps the name the user knows, minus path separators and control characters that could break a header or a saved path.</summary>
    public static string Clean(string? name)
    {
        var clean = string.Concat((name ?? "").Where(c => !char.IsControl(c)).Select(c => c is '/' or '\\' ? '_' : c)).Trim();
        if (clean.Length == 0) return "attachment";
        if (clean.Length <= Longest) return clean;
        var extension = Path.GetExtension(clean) is { Length: <= 20 } e ? e : "";
        int keep = Longest - extension.Length;
        if (char.IsHighSurrogate(clean[keep - 1])) keep--;
        return clean[..keep] + extension;
    }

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
