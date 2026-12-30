using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Correspo.Shell;

/// <summary>A file this person used not long ago. At is when it was opened or saved, whichever came later.</summary>
sealed record RecentFile(string Path, DateTimeOffset At) { public string Name => System.IO.Path.GetFileName(Path); }

/// <summary>
/// The files used last on this PC. Windows and Office note what was opened, so nothing has to be watched or remembered here: their lists are read when somebody asks.
/// The folder "Recent" has a shortcut for each file that was opened from a folder. Office opens a file that OneDrive keeps by its address on the web, and notes it only in the list
/// behind its button in the taskbar. OneDrive says which folder of this PC such an address belongs to.
/// Neither list hears of a file being saved. The file does, so a file opened this morning and saved a minute ago comes first. Only files from these lists count:
/// what a colleague saved into a shared folder arrives with a new time as well, and nobody here has used it.
/// </summary>
static class RecentFiles
{
    /// <summary>How many shortcuts to files are followed. Some lead to files that are gone.</summary>
    const int Deep = 40;
    /// <summary>A menu doesn't wait longer than this for a drive that is slow to answer. It then shows what was found by then.</summary>
    static readonly TimeSpan patience = TimeSpan.FromMilliseconds(400);
    /// <summary>The names under which Office's programs keep their lists. They have been the same since Office 2013.</summary>
    static readonly string[] office = ["Microsoft.Office.WINWORD.EXE.15", "Microsoft.Office.EXCEL.EXE.15", "Microsoft.Office.POWERPNT.EXE.15", "Microsoft.Office.VISIO.EXE.15"];
    /// <summary>Where the shortcuts lead. Following one costs a few milliseconds, and it never changes without a new time.</summary>
    internal static readonly Dictionary<(string Link, long Written), string> followed = [];
#if CHECKS
    internal static string? Folder; internal static Func<IEnumerable<IReadOnlyList<Noted>>>? Lists; internal static IReadOnlyList<(string Address, string Folder)>? Kept;
    static string Place => Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.Recent);
    static string Passing => Folder != null ? Path.Combine(Folder, "Temp") : Path.GetTempPath();
    static IEnumerable<IReadOnlyList<Noted>> Programs() => Lists?.Invoke() ?? (Folder != null ? [] : office.Select(Listed));
    static IReadOnlyList<(string Address, string Folder)> Synced() => Kept ?? OneDrive();
#else
    static string Place => Environment.GetFolderPath(Environment.SpecialFolder.Recent);
    static string Passing => Path.GetTempPath();
    static IEnumerable<IReadOnlyList<Noted>> Programs() => office.Select(Listed);
    static IReadOnlyList<(string Address, string Folder)> Synced() => OneDrive();
#endif
    /// <summary>One line of a program's list, newest first: a file with the time it was opened, or an address on the web without one.</summary>
    internal readonly record struct Noted(string Where, DateTime? Opened);

    public static async Task<IReadOnlyList<RecentFile>> ListAsync(int most, IReadOnlyCollection<string> without)
    {
        var found = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var work = new[] { Task.Run(() => Shortcuts(found)), Task.Run(() => Office(found)) };
        try { await Task.WhenAll(work).WaitAsync(patience); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or COMException or InvalidCastException or System.Security.SecurityException) { }
        foreach (var late in work) _ = late.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        lock (found) return [.. found.Where(f => !without.Contains(f.Key, StringComparer.OrdinalIgnoreCase)).OrderByDescending(f => f.Value).Take(most).Select(f => new RecentFile(f.Key, f.Value))];
    }
    /// <summary>Takes a file that can be attached. What Correspo itself opened from an email lies among the temporary files: attaching that again is rarely meant, and it may be gone in a moment.</summary>
    static void Take(Dictionary<string, DateTime> found, string path, DateTime opened)
    {
        if (Files.Blocked(path) || path.StartsWith(Path.TrimEndingDirectorySeparator(Passing) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        var file = new FileInfo(path); if (!file.Exists) return; var at = file.LastWriteTime > opened ? file.LastWriteTime : opened;
        // A clock that ran ahead elsewhere would keep its file at the top for good.
        if (at > DateTime.Now.AddMinutes(5)) at = opened;
        lock (found) if (!found.TryGetValue(path, out var known) || known < at) found[path] = at;
    }
    static void Shortcuts(Dictionary<string, DateTime> found)
    {
        var place = new DirectoryInfo(Place); if (!place.Exists) return; int named = 0, others = 0;
        foreach (var link in place.EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (named > Deep) return; if (OfFile(link) ? ++named > Deep : ++others > Deep / 2) continue; var key = (link.Name, link.LastWriteTimeUtc.Ticks); string? path;
            lock (followed) followed.TryGetValue(key, out path);
            if (path == null) { path = Target(link.FullName) ?? ""; lock (followed) { if (followed.Count > Deep * 4) followed.Clear(); followed[key] = path; } }
            if (path.Length > 0) Take(found, path, link.LastWriteTime);
        }
        // Windows names a shortcut after the file, with its ending. Folders have none, and neither have the screen clips and web pages noted in the same place, which would crowd the files out.
        // Fewer of those without one are followed, and not none: a file may have been noted without its ending.
        static bool OfFile(FileInfo link)
        {
            string name = Path.GetFileNameWithoutExtension(link.Name); if (name.EndsWith(')') && name.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var at) name = name[..at];
            return Path.GetExtension(name) is { Length: > 1 and < 14 } end && end.AsSpan(1).IndexOfAnyExcept(plain) < 0;
        }
    }
    static readonly System.Buffers.SearchValues<char> plain = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-");
    static void Office(Dictionary<string, DateTime> found)
    {
        IReadOnlyList<(string Address, string Folder)>? synced = null;
        foreach (var list in Programs())
            for (int i = 0; i < list.Count; i++)
            {
                var (where, opened) = list[i]; string? path = where;
                if (where.StartsWith("http", StringComparison.OrdinalIgnoreCase)) path = OnThisPc(where, synced ??= Synced());
                // An address has no time of its own. It was opened after everything that stands below it, so it gets a moment more than the next one that has a time.
                for (int next = i; opened == null && ++next < list.Count;) opened = list[next].Opened?.AddMilliseconds(next - i);
                if (path != null) Take(found, path, opened ?? default);
            }
    }
    /// <summary>The copy OneDrive keeps of a file on the web, if it keeps one.</summary>
    internal static string? OnThisPc(string address, IReadOnlyList<(string Address, string Folder)> synced)
    {
        string plain = Uri.UnescapeDataString(address.Split('?', '#')[0]);
        foreach (var (from, folder) in synced)
        {
            if (!plain.StartsWith(from, StringComparison.OrdinalIgnoreCase)) continue;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, path = Path.GetFullPath(Path.Combine(root, plain[from.Length..].Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar)));
            // An address is somebody else's text. It never leads out of OneDrive's folder.
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path)) return path;
        }
        return null;
    }
    static List<(string Address, string Folder)> OneDrive()
    {
        List<(string Address, string Folder)> all = [];
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\SyncEngines\Providers\OneDrive"); if (root == null) return all;
        foreach (var name in root.GetSubKeyNames())
        {
            using var one = root.OpenSubKey(name); if (one?.GetValue("MountPoint") is not string { Length: > 0 } folder || one.GetValue("UrlNamespace") is not string { Length: > 0 } library) continue;
            // Where only one folder of a library is kept on this PC, its own address stands beside that of the library.
            if (one.GetValue("FullRemotePath") is string { Length: > 0 } part && part.StartsWith("http", StringComparison.OrdinalIgnoreCase)) all.Add((Whole(part), folder));
            all.Add((Whole(library), folder));
        }
        return [.. all.Distinct().OrderByDescending(a => a.Address.Length)];
        static string Whole(string address) => Uri.UnescapeDataString(address).TrimEnd('/') + "/";
    }

    // ---- Asking Windows ----------------------------------------------------------------------------------------------

    static string? Target(string link)
    {
        var shell = (IShellLink)new ShellLink();
        try { ((IPersistFile)shell).Load(link, 0); var path = new StringBuilder(1024); return shell.GetPath(path, path.Capacity, IntPtr.Zero, 0) == 0 ? path.ToString() : null; }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        finally { Marshal.ReleaseComObject(shell); }
    }
    static List<Noted> Listed(string program)
    {
        List<Noted> all = []; object? lists = null, array = null;
        try
        {
            lists = new DocumentLists(); var of = (IDocumentLists)lists; var kind = typeof(IObjectArray).GUID;
            if (of.SetAppID(program) != 0 || of.GetList(0, 20, ref kind, out array) != 0 || array is not IObjectArray items) return all;
            var any = new Guid("00000000-0000-0000-C000-000000000046"); var (visited, words) = (new Key { Set = new("B725F130-47EF-101A-A5F1-02608C9EEBAC"), Id = 16 }, new StringBuilder(4096));
            for (uint i = 0, n = items.GetCount(); i < n; i++)
            {
                items.GetAt(i, ref any, out var item);
                try
                {
                    if (item is IShellItem2 file) { if (file.GetDisplayName(0x80058000, out var path) == 0 && path is { Length: > 0 }) all.Add(new(path, file.GetFileTime(ref visited, out long at) == 0 && at > 0 ? DateTime.FromFileTime(at) : null)); }
                    else if (item is IShellLink link && link.GetArguments(words.Clear(), words.Capacity) == 0 && words.ToString().Trim(' ', '"') is var address && address.StartsWith("http", StringComparison.OrdinalIgnoreCase)) all.Add(new(address, null));
                }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException) { }
        finally { if (array != null) Marshal.ReleaseComObject(array); if (lists != null) Marshal.ReleaseComObject(lists); }
        return all;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink;
    [ComImport, Guid("86bec222-30f2-47e0-9f25-60d11cd75c28")] class DocumentLists;
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int room, IntPtr data, uint flags);
        void Skip1(); void Skip2(); void Skip3(); void Skip4(); void Skip5(); void Skip6();
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder words, int room);
    }
    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistFile { void GetClassID(out Guid id); [PreserveSig] int IsDirty(); void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode); }
    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDocumentLists { [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id); [PreserveSig] int GetList(int recentOrFrequent, uint most, ref Guid kind, [MarshalAs(UnmanagedType.IUnknown)] out object list); }
    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectArray { uint GetCount(); void GetAt(uint index, ref Guid kind, [MarshalAs(UnmanagedType.IUnknown)] out object item); }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Key { public Guid Set; public uint Id; }
    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem2
    {
        void Skip1(); void Skip2(); [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name); void Skip3(); void Skip4();
        void Skip5(); void Skip6(); void Skip7(); void Skip8(); void Skip9(); void Skip10(); void Skip11(); [PreserveSig] int GetFileTime(ref Key key, out long time);
    }
}

/// <summary>What the Attach button offers: the files opened last, a file from anywhere, and what the place it stands in has to add.</summary>
static class AttachMenu
{
    internal const int Most = 6;
    /// <param name="there">Where files on the message came from, so none is offered twice.</param>
    /// <param name="more">What else can be attached here.</param>
    public static async Task ShowAsync(FrameworkElement at, IReadOnlyCollection<string> there, Action choose, Action<string> attach, Func<Task<IReadOnlyList<Control>>>? more = null)
    {
        var others = more?.Invoke(); var recent = await RecentFiles.ListAsync(Most, there); var rest = others == null ? [] : await others; if (!at.IsVisible) return;
        List<Control> items = [];
        foreach (var file in recent)
        {
            var (glyph, colour) = MailIcons.ForFile(file.Name, AttachmentKind.File); var icon = Symbol(glyph); icon.Foreground = ColorOf(colour);
            var row = Option(Brief(file.Name), () => attach(file.Path), When.Brief(file.At, DateTimeOffset.Now)).Id("Attach.Recent"); row.Icon = icon; row.ToolTip = file.Path; items.Add(row);
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(Option("Choose files…", choose, icon: Symbol(Icons.FolderOpen)).Id("Attach.Choose")); items.AddRange(rest);
        Pop(at, items);
    }
    /// <summary>A long name keeps its beginning and its end, where the version and the kind of file stand.</summary>
    internal static string Brief(string name) { name = PlainMarks.Strip(name); return name.Length <= 46 ? name : name[..27].TrimEnd() + "…" + name[^18..]; }
}
