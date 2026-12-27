using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Correspo.Outgoing;

/// <summary>Attachment bytes stored under their own SHA-256, so a stored file can never be altered by a later one.</summary>
sealed class BlobFolder(string path)
{
    /// <summary>Base64 adds a third, so anything larger could not leave in a message of the size mail services accept.</summary>
    public const long Limit = 100L << 20;
    const string Unfinished = ".tmp";
    readonly ConcurrentDictionary<string, bool> writing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A copy that is complete and flushed but has no permanent name yet. Disposing it before then removes it.</summary>
    internal sealed class Copy(BlobFolder owner, string file) : IDisposable
    {
        public string File { get; } = file;
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
        public void Dispose()
        {
            TryDelete(File);
            owner.writing.TryRemove(File, out _);
        }
    }

    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    string PathOf(string sha) => Path.Combine(path, sha);

    public async Task<Copy> CopyAsync(Stream source, CancellationToken cancel)
    {
        var copy = new Copy(this, Path.Combine(path, Guid.NewGuid().ToString("N") + Unfinished));
        writing[copy.File] = true;
        try
        {
            Directory.CreateDirectory(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var target = new FileStream(copy.File, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
            var buffer = new byte[128 * 1024];
            while (true)
            {
                int read;
                try { read = await source.ReadAsync(buffer, cancel).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new MailException(MailError.AccessDenied, "The file couldn't be read to the end, so it wasn't attached.");
                }
                if (read == 0) break;
                copy.Size += read;
                if (copy.Size > Limit) throw TooLarge();
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            }
            target.Flush(flushToDisk: true);
            copy.Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            return copy;
        }
        catch (Exception ex)
        {
            copy.Dispose();
            if (ex is IOException or UnauthorizedAccessException)
                throw new MailException(MailError.AccessDenied, "The attachment couldn't be stored. Check that this computer has free disk space.", ex);
            throw;
        }
    }

    public static MailException TooLarge() =>
        new(MailError.TooLarge, $"Files over {Limit >> 20} MB can't be sent by email. Share a link to the file instead.");

    /// <summary>Gives a finished copy its permanent name. Replacing an equal file also repairs one that was damaged on disk.</summary>
    public void Keep(Copy copy)
    {
        try { File.Move(copy.File, PathOf(copy.Sha256), overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Holds(copy.Sha256, copy.Size)) { } // The same bytes are there and being read.
    }

    public bool Holds(string sha, long size) => IsHash(sha) && new FileInfo(PathOf(sha)) is { Exists: true } file && file.Length == size;

    public async Task<byte[]> ReadAsync(string sha, CancellationToken cancel)
    {
        if (!IsHash(sha)) throw new MailException(MailError.Invalid, "This attachment has no stored file.");
        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(PathOf(sha), cancel).ConfigureAwait(false); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new MailException(MailError.NotFound, "The stored copy of an attachment is missing. Attach the file again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MailException(MailError.AccessDenied, "The stored copy of an attachment can't be read.", ex);
        }
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha)
            throw new MailException(MailError.Invalid, "The stored copy of an attachment is damaged. Attach the file again.");
        return bytes;
    }

    /// <summary>Permanent names on disk. Leftovers of copies that a crash interrupted are removed on the way.</summary>
    public List<string> Names()
    {
        var names = new List<string>();
        if (!Directory.Exists(path)) return names;
        foreach (var file in Directory.EnumerateFiles(path))
            if (IsHash(Path.GetFileName(file))) names.Add(Path.GetFileName(file));
            else if (file.EndsWith(Unfinished, StringComparison.Ordinal) && !writing.ContainsKey(file)) TryDelete(file);
        return names;
    }

    public bool Remove(string sha) => TryDelete(PathOf(sha));

    static bool TryDelete(string file)
    {
        try { File.Delete(file); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // In use. The next sweep tries again.
    }
}
