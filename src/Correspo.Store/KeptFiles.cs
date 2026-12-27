using System.Security.Cryptography;
using System.Text;

namespace Correspo;

/// <summary>
/// The files of the emails that were opened last, so that opening one is a matter of this PC and not of the line. They lie beside the index, under names that say nothing.
/// All of them can be fetched again, so losing one does no harm. The ones that weren't used for longest make room.
/// </summary>
internal sealed class KeptFiles(string folder, long budget = KeptFiles.Usual)
{
    public const long Usual = 400L << 20;
    /// <summary>Counts from the next file on, and at once when <see cref="Tidy"/> is called.</summary>
    public long Budget { get; set; } = budget;
    const long Largest = 60 << 20;
    readonly Lock gate = new();
    long size = -1;

    static string Name(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    string FolderOf(string account) => Path.Combine(folder, Name(account)[..12]);
    string PathOf(MessageKey key, string file) => Path.Combine(FolderOf(key.Account), Name(key.Id + "\n" + file));

    public bool Has(MessageKey key, string file) => File.Exists(PathOf(key, file));
    public async Task<byte[]?> ReadAsync(MessageKey key, string file)
    {
        string path = PathOf(key, file);
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow); return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
    /// <summary>A full disk or a locked file is no reason to trouble anybody: the file was fetched, and it is only not kept.</summary>
    public async Task SaveAsync(MessageKey key, string file, byte[] bytes)
    {
        if (bytes.Length is 0 || bytes.Length > Largest) return;
        string path = PathOf(key, file), part = path + "." + Guid.NewGuid().ToString("N")[..6];
        try
        {
            Directory.CreateDirectory(FolderOf(key.Account)); await File.WriteAllBytesAsync(part, bytes).ConfigureAwait(false); File.Move(part, path, true); Trim(bytes.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
    void Trim(long more)
    {
        lock (gate)
        {
            if (size >= 0 && more > 0 && (size += more) <= Budget) return;
            var all = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.LastWriteTimeUtc).ToList(); size = all.Sum(f => f.Length);
            foreach (var old in all) { if (size <= Budget * 9 / 10) break; try { long gone = old.Length; old.Delete(); size -= gone; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
    }
    FileInfo[] All() => Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)] : [];
    void Remove(Func<FileInfo, bool> which)
    {
        lock (gate) { foreach (var file in All().Where(which)) try { file.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } size = -1; }
    }
    public long Size() => All().Sum(f => f.Length);
    public void Clear() => Remove(_ => true);
    /// <summary>Takes out what nobody opened since a moment, and what is beyond the room.</summary>
    public void Tidy(DateTime? before) { if (before is { } day) Remove(f => f.LastWriteTimeUtc < day); if (Size() > Budget) Trim(0); }
    /// <summary>The files of accounts that were removed go with them.</summary>
    public static void KeepOnly(string folder, IEnumerable<string> accounts)
    {
        if (!Directory.Exists(folder)) return;
        var stay = accounts.Select(a => Name(a)[..12]).ToHashSet();
        foreach (string there in Directory.GetDirectories(folder)) if (!stay.Contains(Path.GetFileName(there))) try { Directory.Delete(there, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
