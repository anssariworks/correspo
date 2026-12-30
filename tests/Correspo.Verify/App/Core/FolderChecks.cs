using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Microsoft.Win32;

namespace Correspo.Verify;

/// <summary>
/// Section 7 of the design: a folder opens in Foldera when it is on the PC and in File Explorer otherwise, once, and never on the UI thread.
/// A stand-in takes the place of both programs, so no window opens on the PC the checks run on.
/// </summary>
sealed class FolderChecks : IChecks
{
    public string Area => "Foldera";
    public int Minimum => 42;
    public int Order => 18;

    /// <summary>The same-folder pause of <see cref="FileManager"/>, and a little more.</summary>
    const int Later = 1150;
    sealed record Started(string Program, string Arguments, string Folder);

    public async Task RunAsync(Suite suite)
    {
        string? ended = null;
        try { Found(suite); ended = Launched(suite); await RoutedAsync(suite); }
        finally { FileManager.FolderaPlace = null; FileManager.ProgramStart = null; FileManager.AboveStand = null; AttachmentStrip.SavePath = null; FrameWindow.ForcedTextScale = null; }
        // The stand-in that stays open is this area's own process. It ends by itself, and the area waits until it is gone,
        // because it holds the files this run writes its log to.
        if (ended != null) await suite.Until(() => Gone(ended), "the stand-in that stays open to end", 60);
    }
    /// <summary>The stand-in writes its process number as the last thing it does.</summary>
    static bool Gone(string marker)
    {
        try { if (!File.Exists(marker) || !int.TryParse(File.ReadAllText(marker).Trim(), out int id)) return false; using var p = Process.GetProcessById(id); return p.HasExited; }
        catch (ArgumentException) { return true; }
        catch (IOException) { return false; }
    }

    /// <summary>The two ways to Foldera, against a scratch registry key and real processes. Nothing that belongs to the PC is changed.</summary>
    static void Found(Suite suite)
    {
        string home = suite.Folder("Foldera registered"), program = Path.Combine(home, "Foldera.exe"), scratch = "Software\\Correspo checks " + Guid.NewGuid().ToString("N");
        File.WriteAllText(program, "A stand-in, not a program.");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            suite.Equal<string?>(null, FileManager.Registered(root, "Classes"), "a PC without Foldera's folder command has no Foldera there");
            using var verb = root.CreateSubKey(@"Classes\Directory\shell\Foldera.Open");
            verb.SetValue("FolderaExecutable", program);
            suite.Equal<string?>(program, FileManager.Registered(root, "Classes"), "Foldera is found through its own folder command");
            verb.SetValue("FolderaExecutable", "Foldera.exe"); var bare = FileManager.Registered(root, "Classes");
            verb.SetValue("FolderaExecutable", 1); var number = FileManager.Registered(root, "Classes");
            suite.Check(bare == null && number == null, "a name without a place, or a value that is no text, is not taken for it", bare + " / " + number);
            verb.SetValue("FolderaExecutable", program); File.Delete(program);
            suite.Equal<string?>(null, FileManager.Registered(root, "Classes"), "a Foldera that was moved or deleted since is not found");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(scratch, false); }
        using (var gone = Registry.CurrentUser.OpenSubKey(scratch)) suite.Check(gone == null, "the scratch registry key is removed again");

        using var me = Process.GetCurrentProcess();
        var mine = FileManager.Running(me.ProcessName);
        suite.Check(mine != null && File.Exists(mine) && Path.GetFileNameWithoutExtension(mine).Equals(me.ProcessName, StringComparison.OrdinalIgnoreCase), "a running program is found by its name", mine == null ? "nothing" : Path.GetFileName(mine));
        suite.Equal<string?>(null, FileManager.Running("Correspo no such program"), "and nothing is found when none runs");
        var real = FileManager.Find();
        suite.Check(real == null || Path.IsPathFullyQualified(real) && File.Exists(real), "looking on this PC gives a program that exists, or nothing");
        suite.Metric("Foldera on this PC", real == null ? "not found" : "found");
    }

    /// <summary>What counts as started, with real programs that show no window. Returns a file that appears when the last of them has ended.</summary>
    static string? Launched(Suite suite)
    {
        string home = suite.Folder("Foldera broken"), broken = Path.Combine(home, "Foldera.exe"), ended = Path.Combine(home, "ended.txt");
        File.WriteAllText(broken, "A stand-in, not a program.");
        static ProcessStartInfo Quiet(string file, params string[] arguments) { var s = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true }; foreach (var a in arguments) s.ArgumentList.Add(a); return s; }
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe"), shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        suite.Check(!FileManager.Launch(Quiet(broken, "--folder", home), true), "a Foldera that is no program does not count as started");
        suite.Check(!FileManager.Launch(Quiet(Path.Combine(home, "gone", "Foldera.exe"), "--folder", home), true), "nor one that is no longer there");
        suite.Check(!FileManager.Launch(Quiet(cmd, "/c", "exit 3"), true), "nor one that ends with an error straight away");
        suite.Check(FileManager.Launch(Quiet(cmd, "/c", "exit 0"), true), "one that hands the folder over and leaves has started");
        suite.Check(FileManager.Launch(Quiet(cmd, "/c", "exit 1"), false), "File Explorer isn't judged by how it ends, because it always ends at once");
        bool stays = FileManager.Launch(Quiet(shell, "-NoProfile", "-NonInteractive", "-Command", $"Start-Sleep -Seconds 3; Set-Content -LiteralPath '{ended}' -Value $PID"), true);
        suite.Check(stays && !File.Exists(ended), "one that stays open has started, and Correspo doesn't wait for it to close");
        return stays ? ended : null;
    }

    static async Task RoutedAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "folders", prefs: p => p.Theme = "Light"); var main = w.Main; var desk = w.Desk; await w.IndexedAsync();
        string home = suite.Folder("Foldera here"), standIn = Path.Combine(home, "Foldera.exe"), explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        File.WriteAllText(standIn, "A stand-in, not a program.");
        string saved = suite.Folder("Saved files é"), every = suite.Folder("Saved all");
        var starts = new List<Started>(); string? foldera = standIn; bool onUi = false; Func<ProcessStartInfo, bool> answer = _ => true;
        FileManager.FolderaPlace = () => { onUi |= Application.Current.Dispatcher.CheckAccess(); return foldera; };
        FileManager.ProgramStart = s =>
        {
            onUi |= Application.Current.Dispatcher.CheckAccess();
            lock (starts) starts.Add(new(s.FileName, s.ArgumentList.Count > 0 ? string.Join("|", s.ArgumentList) : s.Arguments, s.WorkingDirectory));
            return answer(s);
        };
        string Log() { lock (starts) return string.Join("\n", starts.Select(s => s.Program + " " + s.Arguments)); }
        int Count() { lock (starts) return starts.Count; }
        void Clear() { lock (starts) starts.Clear(); }
        string Make(string name) { var path = Path.Combine(saved, name); File.WriteAllText(path, name); return path; }

        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Drawings to keep", "<p>Two files</p>", [("Site plan.pdf", [37, 80, 68, 70]), ("Cost summary.xlsx", [80, 75, 3, 4])]);
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Drawings to keep"), "the mail with files", 20);
        await main.OpenAsync(main.Row(h => h.Subject == "Drawings to keep", "the mail with files")); var files = main.Reader.Files;
        async Task<string> SaveAsync(string folder, string name) { string target = Path.Combine(folder, name); AttachmentStrip.SavePath = _ => target; try { await files.SaveAsync(files.Items[0]); } finally { AttachmentStrip.SavePath = null; } return target; }
        async Task ShowAsync() { World.Click(main.Saved!.Cards[^1].Show); await World.UntilAsync(() => Count() > 0, "the folder to open"); await World.SettleAsync(200); }
        // The browser can refuse a capture while it repaints. A picture is evidence and not a check, so it gets a second try.
        async Task PictureAsync(FrameWindow window, string name)
        {
            string file = Path.Combine(suite.Evidence, name + ".png");
            try { await World.ShotAsync(window, file); }
            catch (System.Runtime.InteropServices.COMException) { await World.SettleAsync(800); await World.ShotAsync(window, file); }
        }
        async Task LookAsync(string theme) { desk.Pref.Theme = theme; desk.Restyle(); await World.SettleAsync(200); }

        // Foldera is on the PC.
        string first = await SaveAsync(saved, "Site plan.pdf"); await World.SettleAsync(100);
        suite.Check(File.Exists(first) && main.Saved?.Cards is [{ File.Title: "Site plan.pdf" } card] && Writing.Words(card.Show) == "Show in folder" && !main.StatusText.StartsWith("Saved", StringComparison.Ordinal) && Count() == 0, "saving a file offers its folder and opens nothing by itself", $"{main.Saved?.Cards.Count} / {main.StatusText} / {Log()}");
        await ShowAsync();
        suite.Equal($"{standIn} --folder|{saved}", Log(), "with Foldera on the PC, Show in folder starts Foldera with the file's folder, and nothing else");
        suite.Equal(home, starts[0].Folder, "Foldera starts in its own folder, not in Correspo's");
        Clear(); AttachmentStrip.SavePath = _ => every; try { await files.SaveAllAsync(); } finally { AttachmentStrip.SavePath = null; }
        suite.Check(main.Saved?.Cards[^1].File.Title == "2 attachments" && Directory.GetFiles(every).Length == 2 && Count() == 0, "saving all offers the folder too", main.Saved?.Cards[^1].File.Title);
        await ShowAsync();
        suite.Equal($"{standIn} --folder|{every}", Log(), "and shows it in Foldera");
        Clear(); var p = await w.OpenPreferencesAsync(Preferences.Accounts); var open = World.ById<Button>(p, "Mailbox.OpenFolder");
        World.Click(open); World.Click(open); await World.UntilAsync(() => Count() > 0, "the data folder to open"); await World.SettleAsync(300);
        suite.Equal($"{standIn} --folder|{w.Profile}", Log(), "Open folder in Preferences opens the data folder in Foldera, once for a double click");

        // No Foldera on the PC.
        foldera = null; Clear(); string second = await SaveAsync(saved, "Site plan (2).pdf"); await ShowAsync();
        suite.Equal($"{explorer} /select,\"{second}\"", Log(), "without Foldera, Show in folder selects the file in File Explorer, and nothing else starts");
        Clear(); await Task.Delay(Later); World.Click(open); await World.UntilAsync(() => Count() > 0, "the data folder to open"); await World.SettleAsync(200);
        suite.Equal($"{explorer} \"{w.Profile}\"", Log(), "and Open folder opens the data folder in File Explorer");

        // Foldera is there and does not start.
        foldera = standIn; answer = s => s.FileName != standIn; Clear(); string third = Make("Third.pdf");
        var result = await FileManager.ShowAsync(desk, third);
        suite.Check(result == FolderResult.Windows && Log() == $"{standIn} --folder|{saved}\n{explorer} /select,\"{third}\"", "a Foldera that doesn't start is followed by File Explorer at once, each tried once", result + "\n" + Log());
        answer = s => s.FileName == explorer || FileManager.Launch(s, true); Clear(); string fourth = Make("Fourth.pdf");
        result = await FileManager.ShowAsync(desk, fourth);
        suite.Check(result == FolderResult.Windows && Log() == $"{standIn} --folder|{saved}\n{explorer} /select,\"{fourth}\"", "a stand-in that Windows really refuses to start falls back the same way", result + "\n" + Log());
        // Foldera is there and out of reach. Starting it a second time would only end with its error window.
        answer = _ => true; FileManager.AboveStand = true; Clear(); string higher = Make("Above.pdf"); result = await FileManager.ShowAsync(desk, higher); FileManager.AboveStand = null;
        suite.Check(result == FolderResult.Apart && Log() == $"{explorer} /select,\"{higher}\"" && main.StatusText == FileManager.Away, "a Foldera with administrator rights isn't started a second time: File Explorer shows the file, and Correspo says why", result + "\n" + Log() + "\n" + main.StatusText);
        suite.Equal(Environment.IsPrivilegedProcess, FileManager.Privileged(Environment.ProcessId), "whether a program has administrator rights is read from Windows");
        answer = _ => false; Clear(); string fifth = Make("Fifth.pdf");
        result = await FileManager.ShowAsync(desk, fifth);
        suite.Check(result == FolderResult.Failed && Log() == $"{standIn} --folder|{saved}\n{explorer} /select,\"{fifth}\"" && main.StatusText == "Windows could not open the folder.", "when neither starts, each was tried once and the status bar says so", result + "\n" + Log() + "\n" + main.StatusText);
        Clear(); await Task.Delay(Later); World.Click(open); await World.UntilAsync(() => Count() > 1, "both programs to be tried"); await World.SettleAsync(200);
        suite.Check(Writing.Words(p).Contains("Windows could not open the folder.", StringComparison.Ordinal), "and so does Preferences, where the user is looking", Log());
        suite.Equal("", string.Join(", ", PreferencesDriver.Clipped(p).Where(t => t.Contains("could not open", StringComparison.Ordinal))), "that line fits in the Preferences window");
        await PictureAsync(p, "foldera-preferences-failed-light"); await p.CloseAsync("Cancel");
        // Preferences keeps the look it was opened with, so the dark picture needs a window opened in the dark.
        await LookAsync("Dark"); p = await w.OpenPreferencesAsync(Preferences.Accounts); await Task.Delay(Later); World.Click(World.ById<Button>(p, "Mailbox.OpenFolder"));
        await World.UntilAsync(() => Writing.Words(p).Contains("Windows could not open the folder.", StringComparison.Ordinal), "the line in Preferences");
        await PictureAsync(p, "foldera-preferences-failed-dark"); await p.CloseAsync("Cancel"); await LookAsync("Light");

        // Twice the same.
        using var hold = new ManualResetEventSlim(); answer = _ => { hold.Wait((int)(8000 * Suite.Patience)); return true; }; Clear(); string sixth = Make("Sixth.pdf");
        Task<FolderResult> one = FileManager.ShowAsync(desk, sixth), two = FileManager.ShowAsync(desk, sixth.ToUpperInvariant()), other = FileManager.ShowAsync(desk, every);
        await World.UntilAsync(() => Count() > 1, "both folders to be asked for"); await World.SettleAsync(200); int during = Count(); hold.Set(); await Task.WhenAll(one, two, other);
        suite.Check(during == 2 && Count() == 2 && one.Result == FolderResult.Foldera && two.Result == FolderResult.Foldera && other.Result == FolderResult.Foldera, "asking twice for the same folder starts one program, and another folder isn't held back", Log());
        answer = _ => true; Clear(); string again = Make("Again.pdf");
        await FileManager.ShowAsync(desk, again); await FileManager.ShowAsync(desk, again); int quick = Count(); await Task.Delay(Later); await FileManager.ShowAsync(desk, again);
        suite.Check(quick == 1 && Count() == 2, "a second click just after the folder opened opens nothing more, and a later one opens it again", $"{quick}, then {Count()}");

        // Folders and files that are gone.
        Clear(); string doomed = suite.Folder("Saved then removed"), lost = await SaveAsync(doomed, "Site plan.pdf"); Directory.Delete(doomed, true);
        World.Click(main.Saved!.Cards[^1].Show); await World.UntilAsync(() => main.StatusText == "That folder is no longer there.", "the notice about the folder"); await World.SettleAsync(200);
        suite.Check(!File.Exists(lost) && Count() == 0, "a folder that is gone opens nothing, and the status bar says so", Log());
        {
            // And it offers the next step: the nearest folder that is still there.
            string above = Path.GetDirectoryName(doomed)!, offer = main.StatusAction.IsVisible ? World.All<TextBlock>(main.StatusAction).FirstOrDefault()?.Text ?? "" : "";
            if (main.StatusAction.IsVisible) { World.Click(main.StatusAction); await World.UntilAsync(() => Count() > 0, "the folder above to open", 5); await World.SettleAsync(200); }
            suite.Check(offer == "Open " + Path.GetFileName(above) && Count() == 1 && Log().Contains(above, StringComparison.OrdinalIgnoreCase) && !Log().Contains(doomed, StringComparison.OrdinalIgnoreCase), "and it offers to open the nearest folder that is still there, which opens that folder", $"offer “{offer}”; {Log()}");
            Clear();
        }
        // A notice leaves after some seconds, so every picture asks again, each time for another file in the folder that is gone.
        async Task<string> GoneAsync(string name)
        {
            await FileManager.ShowAsync(desk, Path.Combine(doomed, name)); await World.SettleAsync(250);
            return main.StatusText == "That folder is no longer there." ? string.Join(", ", PreferencesDriver.Clipped(main).Where(t => t.Contains("no longer there", StringComparison.Ordinal))) : "no notice: " + main.StatusText;
        }
        await LookAsync("Dark"); await GoneAsync("dark.pdf"); await PictureAsync(main, "foldera-gone-dark"); await LookAsync("Light"); await GoneAsync("light.pdf"); await PictureAsync(main, "foldera-gone-light");
        main.Width = 960; await World.SettleAsync(300);
        suite.Equal("", await GoneAsync("narrow.pdf"), "the notice fits at 960 wide"); await PictureAsync(main, "foldera-gone-960-light");
        FrameWindow.ForcedTextScale = 1.5; main.Rescale(); main.Width = 1440; await World.SettleAsync(350);
        suite.Equal("", await GoneAsync("large.pdf"), "and with large text"); await PictureAsync(main, "foldera-gone-large-light");
        FrameWindow.ForcedTextScale = null; main.Rescale(); await World.SettleAsync(150);
        suite.Equal(0, Count(), "none of that opened anything");
        string seventh = Make("Seventh.pdf"), eighth = Make("Eighth.pdf"); File.Delete(seventh); File.Delete(eighth);
        result = await FileManager.ShowAsync(desk, seventh); foldera = null; var plain = await FileManager.ShowAsync(desk, eighth);
        suite.Check(result == FolderResult.Foldera && plain == FolderResult.Windows && Log() == $"{standIn} --folder|{saved}\n{explorer} \"{saved}\"", "a file that was moved since still leads to its folder, in either program", Log());

        // What Foldera can and can't take.
        foldera = standIn; Clear(); result = await FileManager.ShowAsync(desk, @"\\.\" + every);
        suite.Check(result == FolderResult.Windows && Log() == $"{explorer} \"\\\\.\\{every}\"", "a device path, which Foldera ignores, goes to File Explorer", result + "\n" + Log());
        Clear(); string drive = Path.GetPathRoot(saved)!; result = await FileManager.ShowAsync(desk, drive);
        suite.Check(result == FolderResult.Foldera && Log() == $"{standIn} --folder|{drive}", "a whole drive is handed over as it is", result + "\n" + Log());
        suite.Check(!onUi, "looking for Foldera and starting a program never happen on the UI thread");

        Clear(); FileManager.ProgramStart = null; result = await FileManager.ShowAsync(desk, Make("Ninth.pdf"));
        suite.Check(result == FolderResult.Failed && Count() == 0, "a check that forgets the stand-in opens no window", result.ToString());
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");

        // What the offer looks like. Nothing is clicked, so nothing opens.
        await LookAsync("Dark"); await SaveAsync(saved, "Site plan (3).pdf"); await World.SettleAsync(150); await PictureAsync(main, "foldera-saved-dark");
        await LookAsync("Light"); await SaveAsync(saved, "Site plan (4).pdf"); await World.SettleAsync(150); await PictureAsync(main, "foldera-saved-light");
    }
}
