using System.IO.Compression;

namespace Correspo.Formats;

/// <summary>A zip file on its way out. Only the emails in it are looked into, and the rest stays packed as it is.</summary>
static class ZipFiles
{
    public static bool Named(string name, string type) => name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || type.ToLowerInvariant() is "application/zip" or "application/x-zip-compressed" or "application/x-zip";
    public static bool Is(string name, string type, byte[] file) => Named(name, type) && file.AsSpan().StartsWith("PK"u8);

    /// <returns>The same array when there was nothing to take out, or when it can't be opened.</returns>
    public static byte[] Without(byte[] file, HiddenRecipients.Effort effort)
    {
        try
        {
            var changes = new List<(int Index, byte[] New)>();
            using (var zip = new ZipArchive(new MemoryStream(file, false), ZipArchiveMode.Read))
                for (int i = 0; i < zip.Entries.Count && effort.Left > 0; i++)
                {
                    var entry = zip.Entries[i]; effort.Left -= 1024;
                    // What a password protects can't be read by anybody without it, Correspo included.
                    if (entry.IsEncrypted || entry.Length > effort.Left || !HiddenRecipients.Concerns(entry.Name, "")) continue;
                    effort.Left -= entry.Length; byte[] bytes;
                    try { bytes = Read(entry); } catch (InvalidDataException) { continue; }
                    var clean = HiddenRecipients.Without(entry.Name, "", bytes, effort); if (!ReferenceEquals(clean, bytes)) changes.Add((i, clean));
                }
            if (changes.Count == 0) return file;
            using var made = new MemoryStream(file.Length); made.Write(file);
            using (var zip = new ZipArchive(made, ZipArchiveMode.Update, leaveOpen: true))
                foreach (var (index, clean) in changes)
                {
                    var entry = zip.Entries[index]; var when = entry.LastWriteTime;
                    using (var stream = entry.Open()) { stream.SetLength(0); stream.Write(clean); }
                    entry.LastWriteTime = when;
                }
            return made.ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException or ArgumentException) { return file; }
    }

    /// <summary>No more than it says it is, because a file can be made to unpack without end.</summary>
    static byte[] Read(ZipArchiveEntry entry)
    {
        var bytes = new byte[entry.Length]; using var stream = entry.Open(); int read = stream.ReadAtLeast(bytes, bytes.Length, false);
        return read == bytes.Length ? bytes : throw new InvalidDataException();
    }
}
