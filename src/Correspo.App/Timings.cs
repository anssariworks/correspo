using System.IO;

namespace Correspo.Shell;

/// <summary>
/// How long opening took, for finding out what is slow on this PC with this mailbox. Milliseconds, sizes and where the text came from, and nothing else:
/// no name, no address, no subject and no word of any email. The file stays on this PC, and starts again when it has grown.
/// </summary>
sealed class Timings(string profile)
{
    const int Most = 256 * 1024;
    readonly object gate = new();
    string File => Path.Combine(profile, "timings.log");

    /// <summary>Never in the way: it is written later, elsewhere, and given up when the disk says no.</summary>
    public void Note(string line)
    {
        string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}\n";
        _ = Task.Run(() =>
        {
            lock (gate)
                try
                {
                    if (System.IO.File.Exists(File) && new FileInfo(File).Length > Most) System.IO.File.Move(File, File + ".old", true);
                    System.IO.File.AppendAllText(File, text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
    }
}
