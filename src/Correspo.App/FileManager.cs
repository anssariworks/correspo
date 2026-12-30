using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Correspo.Shell;

/// <summary>What showed the folder, or why nothing did.</summary>
internal enum FolderResult { Foldera, Windows, Apart, Missing, Failed }

/// <summary>
/// Every folder Correspo shows opens through here: in Foldera when it is on this PC, in File Explorer otherwise.
/// Foldera is started the way its own "Open in Foldera" command starts it. Correspo never reads its files, never changes it and never needs it.
/// </summary>
internal static class FileManager
{
    /// <summary>How long a started Foldera is watched. A copy that can't run ends with an error well within this.</summary>
    const int Settle = 1500;
    /// <summary>A second request for the same folder this soon after the first is a double click.</summary>
    const int Twice = 1000;
    static readonly object gate = new();
    static (string Path, long At, Task<FolderResult> Task)? last;
#if CHECKS
    /// <summary>Stands in for looking for Foldera on this PC.</summary>
    internal static Func<string?>? FolderaPlace;
    /// <summary>Stands in for starting a program and says whether it started, so no check opens a real window.</summary>
    internal static Func<ProcessStartInfo, bool>? ProgramStart;
    /// <summary>Stands in for a Foldera that runs with administrator rights.</summary>
    internal static bool? AboveStand;
#endif

    /// <summary>Tells of what was saved, with the two things people do next: open it, or see where it lies.</summary>
    /// <param name="paths">All in one folder.</param>
    /// <param name="thing">What one of several is called.</param>
    public static void Saved(Desk desk, FrameWindow window, IReadOnlyList<string> paths, string thing = "file")
    {
        string path = paths[^1]; bool one = paths.Count == 1; var kinds = paths.Select(p => MailIcons.ForFile(p, AttachedMessage.IsFile(p) ? AttachmentKind.Message : AttachmentKind.File)).Distinct().ToList();
        TextBlock Icon(double size) { var icon = Symbol(kinds.Count == 1 ? kinds[0].Glyph : Icons.Folder, "Accent", size); if (kinds.Count == 1) icon.Foreground = ColorOf(kinds[0].Color); return icon; }
        SavedCards.Show(window, new(path, one ? Path.GetFileName(path) : Plural(paths.Count, thing), Icon, one && !Files.Blocked(path) ? () => _ = OpenAsync(desk, window, path) : null, () => _ = ShowAsync(desk, path))
            { Names = one ? null : string.Join('\n', paths.Take(12).Select(Path.GetFileName)) + (paths.Count > 12 ? $"\nand {paths.Count - 12} more" : "") });
    }
    /// <summary>Opens a saved file in the program Windows has for it. A saved email opens in Correspo, whichever program is set for those.</summary>
    static Task<bool> OpenAsync(Desk desk, FrameWindow window, string path) => desk.Guard(async () =>
    {
        if (!await Task.Run(() => File.Exists(path))) { desk.Say(Path.GetFileName(path) + " is no longer there.", problem: true); return; }
        if (AttachedMessage.IsFile(path)) { await new AttachedMessage(desk, window).OpenAsync(path); return; }
#if CHECKS
        if (AttachmentStrip.Launched != null) { AttachmentStrip.Launched(path); return; }
#endif
        try { await Task.Run(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose()); }
        catch (Win32Exception ex) { throw new MailException(MailError.NotSupported, "No app on this PC opens this file type.", ex); }
    }, $"Could not open {Path.GetFileName(path)}.");

    /// <summary>Shows a folder, or the folder a file is in, and says so when that can't be done. The work happens off the UI thread.</summary>
    public static async Task<FolderResult> ShowAsync(Desk desk, string path)
    {
        var result = FolderResult.Failed;
        if (!await desk.Guard(async () => result = await Once(path), "The folder could not be opened.")) return FolderResult.Failed;
        if (result == FolderResult.Missing)
        {
            // The next step is the nearest folder that is still there: what was looked for may have moved within it.
            string? near = await Task.Run(() => Nearest(path));
            if (near != null) desk.Say("That folder is no longer there.", "Open " + Named(near), () => _ = ShowAsync(desk, near), true);
            else desk.Say("That folder is no longer there.", problem: true);
        }
        else if (result == FolderResult.Failed) desk.Say("Windows could not open the folder.", problem: true);
        else if (result == FolderResult.Apart) desk.Say(Away, problem: true);
        return result;
    }
    /// <summary>The closest folder above a path that still exists, or null when not even its drive answers.</summary>
    internal static string? Nearest(string path)
    {
        try
        {
            for (string? at = Path.GetDirectoryName(Path.GetFullPath(path)); at != null; at = Path.GetDirectoryName(at)) if (Directory.Exists(at)) return at;
            return Path.GetPathRoot(Path.GetFullPath(path)) is { Length: > 0 } root && Directory.Exists(root) ? root : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return null; }
    }
    /// <summary>A folder by its own name, a drive by its letter.</summary>
    static string Named(string folder) => Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : folder;
    static Task<FolderResult> Once(string path)
    {
        lock (gate)
        {
            long now = App.Clock.ElapsedMilliseconds;
            if (last is { } before && before.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && (!before.Task.IsCompleted || now - before.At < Twice)) return before.Task;
            var task = Task.Run(() => Show(path));
            last = (path, now, task);
            return task;
        }
    }
    internal const string Away = "Foldera is running as administrator, so Correspo can't reach it. Close Foldera and open it normally.";
    static FolderResult Show(string path)
    {
        string? file = null, folder;
        try
        {
            path = Path.GetFullPath(path);
            if (File.Exists(path)) file = path;
            // A saved file may have been moved since. Its folder is still the place to look.
            folder = file == null && Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (!Directory.Exists(folder)) return FolderResult.Missing;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return FolderResult.Missing; }
        // Foldera opens a folder and can't be told which file to select. It ignores device paths, so those go to Windows.
        bool apart = false;
        if (!folder!.StartsWith(@"\\.\", StringComparison.Ordinal) && Find() is { } foldera && !(apart = Above()))
        {
            // Its own folder as the working directory, so a Foldera that stays open doesn't keep Correspo's folder in use.
            var start = new ProcessStartInfo(foldera) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(foldera) };
            start.ArgumentList.Add("--folder"); start.ArgumentList.Add(folder);
            if (Start(start, true)) return FolderResult.Foldera;
        }
        // Explorer by its full name: the default program for folders may be the Foldera that just failed.
        // It isn't watched: it hands the folder to the open desktop and ends at once, and its exit code says nothing.
        var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), file != null ? $"/select,\"{file}\"" : $"\"{folder}\"") { UseShellExecute = false };
        return Start(explorer, false) ? apart ? FolderResult.Apart : FolderResult.Windows : FolderResult.Failed;
    }

    /// <summary>
    /// Whether Foldera is open with administrator rights while Correspo has ordinary ones. Windows then keeps everything Correspo sends away from it, the request for its picker as well as a folder to show,
    /// and tells nobody. It happens when Foldera was started by a program that had those rights itself.
    /// </summary>
    internal static bool Above()
    {
#if CHECKS
        if (AboveStand is { } said) return said;
        if (App.Embedded) return false;
#endif
        if (Environment.IsPrivilegedProcess) return false;
        using var me = Process.GetCurrentProcess(); var all = Process.GetProcessesByName("Foldera");
        try { return all.Any(p => p.SessionId == me.SessionId && Privileged(p.Id)); }
        catch (InvalidOperationException) { return false; }
        finally { foreach (var p in all) p.Dispose(); }
    }
    /// <summary>A program Windows doesn't let this one ask is above it.</summary>
    internal static bool Privileged(int id)
    {
        const int denied = 5, limited = 0x1000, query = 8, elevation = 20;
        nint process = OpenProcess(limited, false, id); if (process == 0) return Marshal.GetLastPInvokeError() == denied;
        try
        {
            if (!OpenProcessToken(process, query, out nint token)) return Marshal.GetLastPInvokeError() == denied;
            try { return GetTokenInformation(token, elevation, out int on, sizeof(int), out _) && on != 0; } finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(nint process, int access, out nint token);
    [DllImport("advapi32.dll")] static extern bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);

    /// <summary>
    /// Foldera is a portable program with no fixed place. Two things lead to it: the "Open in Foldera" command it adds for folders
    /// names the program, and a Foldera that is running is the program.
    /// </summary>
    internal static string? Find()
    {
#if CHECKS
        if (FolderaPlace != null) return FolderaPlace();
#endif
        return Registered(Registry.CurrentUser, @"Software\Classes") ?? Running("Foldera");
    }
    internal static string? Registered(RegistryKey root, string classes)
    {
        try { using var key = root.OpenSubKey(classes + @"\Directory\shell\Foldera.Open"); return Usable(key?.GetValue("FolderaExecutable") as string); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }
    /// <summary>The program file of a process with this name in the user's own session.</summary>
    internal static string? Running(string name)
    {
        using var me = Process.GetCurrentProcess(); var all = Process.GetProcessesByName(name);
        try
        {
            foreach (var p in all)
                try { if (p.SessionId == me.SessionId && Usable(p.MainModule?.FileName) is { } exe) return exe; }
                // A process that just ended, or one Windows doesn't let this one look at.
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            return null;
        }
        finally { foreach (var p in all) p.Dispose(); }
    }
    /// <summary>A registration outlives a Foldera that was moved or deleted, so the file has to be there.</summary>
    static string? Usable(string? exe) => exe != null && Path.IsPathFullyQualified(exe) && File.Exists(exe) ? exe : null;

    static bool Start(ProcessStartInfo start, bool watch)
    {
#if CHECKS
        if (ProgramStart != null) return ProgramStart(start);
        // A check that forgets the stand-in must not open a window on the PC it runs on.
        if (App.Embedded) return false;
#endif
        return Launch(start, watch);
    }
    /// <summary>True when the program started. A watched one that ends with an error straight away did not.</summary>
    internal static bool Launch(ProcessStartInfo start, bool watch)
    {
        try
        {
            using var program = Process.Start(start);
            // A second Foldera hands the folder to the open window and ends with 0. A copy that can't run ends with an error.
            return program != null && !(watch && program.WaitForExit(Settle) && program.ExitCode != 0);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { return false; }
    }
}
