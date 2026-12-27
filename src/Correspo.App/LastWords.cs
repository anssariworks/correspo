using System.Runtime.InteropServices;
using System.Text;

namespace Correspo.Shell;

/// <summary>
/// Some faults end a program before it can write anything down, such as two functions that call each other without end. .NET then says which functions were running, but only on the error output,
/// which a program with windows doesn't have. Here it gets a file for that. The next start takes from it the names of the functions and nothing else: a message can quote an email.
/// </summary>
static class LastWords
{
    const int Most = 160;
    static string FileIn(string profile) => Path.Combine(profile, "last-words.txt");

    /// <summary>What an earlier run left behind, or null. From now on this run's last words go to the same place.</summary>
    public static string? Begin(string profile)
    {
        try
        {
            string file = FileIn(profile), log = Path.Combine(profile, "problems.log"); string? found = null; Directory.CreateDirectory(profile);
            if (new FileInfo(file) is { Exists: true, Length: > 0 } left)
            {
                var when = left.LastWriteTime; found = Functions(ReadStart(file));
                using (new FileStream(file, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { } if (found.Length == 0) found = null; else File.AppendAllText(log, $"{new DateTimeOffset(when):O}\nCorrespo ended by itself\n{found}\n\n");
            }
            // Never closed: it belongs to the program until its very end.
            nint handle = CreateFile(file, 4 /* add at the end */, 7, 0, 4 /* open or make */, 0x80, 0); if (handle != -1) SetStdHandle(-12, handle);
            // .NET writes a fault without end through the C library, which looked for an error output when the program began and found none.
            _ = _wfreopen(file, "a", __acrt_iob_func(2));
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }
    /// <summary>A fault without end can be written down at great length. What repeats is said at its beginning.</summary>
    static string ReadStart(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var bytes = new byte[Math.Min(s.Length, 512 * 1024)]; s.ReadExactly(bytes); return Encoding.UTF8.GetString(bytes);
    }
    /// <summary>The kind of fault, the functions and how often they repeat. Every message is left out.</summary>
    internal static string Functions(string text)
    {
        var lines = new List<string>();
        foreach (string line in text.Split('\n').Select(l => l.TrimEnd()))
        {
            string bare = line.TrimStart();
            if (bare.StartsWith("at ", StringComparison.Ordinal) || bare.StartsWith("--", StringComparison.Ordinal) || bare.StartsWith("Stack overflow", StringComparison.Ordinal) || bare.StartsWith("Repeat", StringComparison.Ordinal)) lines.Add(Placeless(line));
            else if (bare.StartsWith("Unhandled exception. ", StringComparison.Ordinal) || bare.StartsWith("Fatal error", StringComparison.Ordinal) || bare.StartsWith("---> ", StringComparison.Ordinal)) lines.Add(bare.Split(':')[0]);
        }
        return string.Join("\n", lines.Count <= Most ? lines : [.. lines.Take(Most / 2), "   …", .. lines.TakeLast(Most / 2)]);
    }
    /// <summary>Without the place of the source on the PC it was built on.</summary>
    static string Placeless(string line) { int at = line.IndexOf(" in ", StringComparison.Ordinal); return at > 0 && line.LastIndexOf(":line ", StringComparison.Ordinal) > at ? line[..at] : line; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateFile(string file, uint access, uint share, nint security, uint how, uint flags, nint like);
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)] static extern nint __acrt_iob_func(int which);
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern nint _wfreopen(string file, string how, nint stream);
    [DllImport("kernel32.dll")] static extern bool SetStdHandle(int which, nint handle);
}
