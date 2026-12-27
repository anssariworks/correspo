using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The program as Windows sees it: its icon, and the way a build brings the folder in use up to date.</summary>
sealed class ProgramFileChecks : IChecks
{
    public string Area => "Program file";
    public int Minimum => 16;
    /// <summary>The folder of the source, where the build scripts are.</summary>
    public static string Source { get { var at = new DirectoryInfo(AppContext.BaseDirectory); while (at != null && !File.Exists(Path.Combine(at.FullName, "Build.ps1"))) at = at.Parent; return at?.FullName ?? throw new InvalidOperationException("The build scripts are not above this program"); } }

    public async Task RunAsync(Suite suite) { Icon(suite); await InPlaceAsync(suite); }

    // ---- The icon ----------------------------------------------------------------------------------------------------

    static void Icon(Suite suite)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Correspo.exe");
        nint module = LoadLibraryEx(exe, 0, 0x22); suite.Check(module != 0, "the program's file can be read for its icon");
        try
        {
            var groups = new List<nint>(); EnumResourceNames(module, 14, (_, _, name, _) => { groups.Add(name); return true; }, 0);
            suite.Equal(1, groups.Count, "it holds one icon, so Windows can't pick another as the first");
            byte[] group = Resource(module, 14, groups[0]); int count = BitConverter.ToUInt16(group, 4); var sizes = new List<int>(); var bad = new List<string>();
            for (int i = 0; i < count; i++)
            {
                int at = 6 + 14 * i, size = group[at] == 0 ? 256 : group[at]; byte[] picture = Resource(module, 3, BitConverter.ToUInt16(group, at + 12)); sizes.Add(size);
                bool png = picture.Length > 24 && picture[0] == 0x89 && picture[1] == 'P'; if (size == 256 && !png) bad.Add("256 is no PNG");
                if (picture.Length != BitConverter.ToInt32(group, at + 8)) bad.Add($"{size} has the wrong length");
                nint icon = CreateIconFromResourceEx(picture, picture.Length, true, 0x30000, size, size, 0);
                if (icon == 0) { bad.Add($"{size} can't be read"); continue; }
                if (Coverage(icon, size) is var c && (c < .3 || c > .98)) bad.Add($"{size} covers {c:P0}");
                DestroyIcon(icon);
            }
            suite.Equal("16, 20, 24, 28, 32, 36, 40, 44, 48, 60, 64, 80, 96, 128, 256", string.Join(", ", sizes.Order()), "with every size Explorer and the taskbar ask for");
            suite.Equal("", string.Join(", ", bad), "and Windows can read and draw each of them");
        }
        finally { FreeLibrary(module); }
        // The same service of Windows that Explorer asks.
        foreach (int size in new[] { 16, 32, 48, 256 })
        {
            int answer = SHDefExtractIcon(exe, 0, 0, out nint icon, 0, (uint)size); double cover = icon == 0 ? 0 : Coverage(icon, size); if (icon != 0) DestroyIcon(icon);
            suite.Check(answer == 0 && cover is > .3 and < .98, $"Windows shows the program's icon at {size}", $"{answer:X} {cover:P0}");
        }
    }
    /// <summary>How much of the square is painted. An empty or a solid square is not the icon.</summary>
    static double Coverage(nint icon, int size)
    {
        var s = new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(size, size)), PixelFormats.Bgra32, null, 0);
        var pixels = new byte[size * size * 4]; s.CopyPixels(pixels, size * 4, 0); int full = 0; for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] > 127) full++; return full / (double)(size * size);
    }
    static byte[] Resource(nint module, int type, nint name) { nint found = FindResource(module, name, type); var bytes = new byte[SizeofResource(module, found)]; Marshal.Copy(LockResource(LoadResource(module, found)), bytes, 0, bytes.Length); return bytes; }

    // ---- Bringing the folder up to date ------------------------------------------------------------------------------

    static async Task InPlaceAsync(Suite suite)
    {
        string root = suite.Folder("place"), app = Path.Combine(root, "app"), fresh = Path.Combine(root, "app.new"), exe = Path.Combine(app, "Correspo.exe");
        var random = new Random(7); byte[] Bytes(int n) { var b = new byte[n]; random.NextBytes(b); return b; }
        void Put(string folder, string name, byte[] bytes) { var at = Path.Combine(folder, name); Directory.CreateDirectory(Path.GetDirectoryName(at)!); File.WriteAllBytes(at, bytes); }
        string Print(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))[..12]).Order());
        byte[] same = Bytes(9000);
        Put(app, "Correspo.exe", Bytes(400000)); Put(app, "Correspo.dll", Bytes(900000)); Put(app, "Same.dll", same); Put(app, "Left.dll", Bytes(500)); Put(app, "gone\\deep\\Old.dll", Bytes(500));
        Put(fresh, "Correspo.exe", Bytes(410000)); Put(fresh, "Correspo.dll", Bytes(880000)); Put(fresh, "Same.dll", same); Put(fresh, "en\\New.dll", Bytes(700));
        string was = Print(app), wanted = Print(fresh), number = Number(exe); var made = File.GetCreationTimeUtc(exe); File.SetLastWriteTimeUtc(Path.Combine(app, "Same.dll"), new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // A file in use, like a library of a program that is still open, stops the update in the middle.
        (int Code, string Text) broken; using (File.Open(Path.Combine(app, "Left.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) broken = await UpdateAsync();
        suite.Check(broken.Code != 0 && broken.Text.Contains("the version you had is back in place", StringComparison.Ordinal), "an update that can't be finished says so", broken.Text);
        suite.Equal(was, Print(app), "and puts every old file back"); suite.Check(Directory.GetDirectories(root).Length == 2 && !Directory.Exists(Path.Combine(app, "en")), "with nothing left beside it", string.Join(", ", Directory.GetDirectories(root)));

        bool stop = false; long looks = 0, missing = 0; var watch = Task.Run(() => { while (!Volatile.Read(ref stop)) { looks++; if (!File.Exists(exe)) missing++; } });
        var done = await UpdateAsync(); stop = true; await watch;
        suite.Check(done.Code == 0 && Print(app) == wanted, "an update leaves exactly what the fresh build holds", done.Text + Print(app));
        suite.Check(missing == 0 && looks > 1000, "the program is there at every moment", $"{missing} of {looks}");
        suite.Check(Number(exe) == number && File.GetCreationTimeUtc(exe) == made, "and stays the same file to Windows, which a pin on the taskbar needs", $"{number} {Number(exe)}");
        suite.Check(File.GetLastWriteTimeUtc(Path.Combine(app, "Same.dll")).Year == 2020 && !Directory.Exists(Path.Combine(app, "gone")), "files that didn't change are not touched, and empty folders go");

        // The PC lost power halfway: the old files stand complete beside a folder that is half new.
        Put(root, "app.old\\Correspo.dll", Bytes(100)); File.WriteAllBytes(Path.Combine(app, "Correspo.dll"), Bytes(50)); done = await UpdateAsync();
        suite.Check(done.Code == 0 && Print(app) == wanted && !Directory.Exists(Path.Combine(root, "app.old")), "an update that was cut off is made good by the next one", done.Text);

        async Task<(int Code, string Text)> UpdateAsync()
        {
            var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $"$ErrorActionPreference='Stop'; . '{Path.Combine(Source, "InPlace.ps1")}'; try {{ Update-Folder '{fresh}' '{app}' }} catch {{ $_.Exception.Message; exit 3 }}"]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(start)!; var error = p.StandardError.ReadToEndAsync(); string text = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync(); return (p.ExitCode, text.Trim() + (await error).Trim());
        }
    }
    /// <summary>The number the disk knows a file by. It survives new contents, and not a new file under the old name.</summary>
    static string Number(string file) { using var f = File.OpenHandle(file, share: FileShare.ReadWrite); return GetFileInformationByHandle(f, out var i) ? $"{i.High:X}{i.Low:X8}" : "none"; }

    [StructLayout(LayoutKind.Sequential)] struct FileFacts { public uint Attributes; public long Created, Read, Written; public uint Volume, SizeHigh, SizeLow, Links, High, Low; }
    [DllImport("kernel32")] static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileFacts facts);
    delegate bool Named(nint module, nint type, nint name, nint with);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint LoadLibraryEx(string file, nint none, uint how);
    [DllImport("kernel32")] static extern bool FreeLibrary(nint module);
    [DllImport("kernel32", EntryPoint = "EnumResourceNamesW")] static extern bool EnumResourceNames(nint module, nint type, Named each, nint with);
    [DllImport("kernel32", EntryPoint = "FindResourceW")] static extern nint FindResource(nint module, nint name, nint type);
    [DllImport("kernel32")] static extern nint LoadResource(nint module, nint found);
    [DllImport("kernel32")] static extern nint LockResource(nint loaded);
    [DllImport("kernel32")] static extern int SizeofResource(nint module, nint found);
    [DllImport("user32")] static extern nint CreateIconFromResourceEx(byte[] bits, int size, bool icon, int version, int width, int height, uint how);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHDefExtractIcon(string file, int index, uint how, out nint large, nint small, uint size);
}
