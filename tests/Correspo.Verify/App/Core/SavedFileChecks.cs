using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;
using Microsoft.Win32;

namespace Correspo.Verify;

/// <summary>From a saved file back to its email. Above all: what is in a file never changes, whatever becomes of the mark, the list or the drive.</summary>
sealed class SavedFileChecks : IChecks
{
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern nint CommandLineToArgvW(string line, out int count);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);
    /// <summary>Takes a command apart the way Windows does, the program first.</summary>
    internal static string[] Split(string line)
    {
        nint all = CommandLineToArgvW(line, out int count);
        try { return [.. Enumerable.Range(0, count).Select(i => System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(all, i * nint.Size))!)]; } finally { LocalFree(all); }
    }
    public string Area => "From a file to its email";
    public int Minimum => 60;
    public int Order => 45;
    Suite suite = null!; string place = ""; readonly List<string> problems = [];

    public async Task RunAsync(Suite s)
    {
        World.Prepare(); suite = s; place = suite.Folder("saved-files"); Names(); Dates(); Asked(); Menu(); await CluesAsync(place, "on this PC"); await NetworkAsync(); await ListAsync(); await InAppAsync();
    }

    // ---- Tools -------------------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Stream { public long Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint FindFirstStreamW(string file, int level, out Stream data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool FindNextStreamW(nint find, out Stream data);
    [DllImport("kernel32.dll")] static extern bool FindClose(nint find);
    /// <summary>Everything that hangs on a file, by Windows' own count.</summary>
    static string Streams(string path)
    {
        var all = new List<string>(); nint f = FindFirstStreamW(path, 0, out var s, 0); if (f == -1) return "none";
        do all.Add(s.Name); while (FindNextStreamW(f, out s)); FindClose(f); return string.Join(" ", all);
    }
    static string Sum(string path) { using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexString(SHA256.HashData(f)); }
    static string Whole(string path) { var f = new FileInfo(path); return $"{Sum(path)} {f.Length} {f.LastWriteTimeUtc.Ticks} {f.CreationTimeUtc.Ticks} {f.Attributes} {Streams(path)}"; }
    static string Mark(string path) => File.Exists(path + ":Zone.Identifier") ? File.ReadAllText(path + ":Zone.Identifier") : "";
    static byte[] Some(int size) => RandomNumberGenerator.GetBytes(size);
    static MessageHeader Email(string id, string account = "nora") => new() { Key = new(account, id), FolderId = "inbox", InternetMessageId = $"<{id}@northline.example>", Subject = "Route plan " + id, From = new("Nora Haddad", "nora@northline.example") };
    SavedFiles Of(string folder, Func<bool>? on = null) { Directory.CreateDirectory(folder); return new(folder, TimeProvider.System, on ?? (() => true), ex => problems.Add(ex.GetType().Name)); }
    /// <summary>Saves as Correspo does: the file, the mark, the line in the list.</summary>
    static async Task<string?> SaveAsync(SavedFiles saved, string path, byte[] bytes, MessageHeader email) { await File.WriteAllBytesAsync(path, bytes); var code = saved.Code(); await Files.MarkFromInternetAsync(path, code); await saved.NoteAsync(code, path, bytes, email); return code; }

    // ---- Names -------------------------------------------------------------------------------------------------------

    void Names()
    {
        var n = new Naming(new(2026, 3, 9, 23, 50, 0), "Nora Haddad", new() { NameDate = "yyyy-MM-dd" });
        suite.Equal("2026-03-09 Plan.pdf | Plan - Nora Haddad.pdf | 2026-03-09 Plan - Nora Haddad.pdf", $"{n.TurnDate("Plan.pdf")} | {n.TurnSender("Plan.pdf")} | {n.TurnSender(n.TurnDate("Plan.pdf"))}", "The date goes in front of a name and the sender behind it, before its end");
        suite.Check(new[] { "Plan.pdf", "Cover v1.2", "a", "archive.tar.gz", "خطة العمل.docx", "2026-03-09.txt" }.All(x => n.TurnDate(n.TurnDate(x)) == x && n.TurnSender(n.TurnSender(x)) == x), "Pressing again takes each out, and the name is as it was, also one without an end and one in Arabic letters");
        suite.Equal("Cover v1.2 - Nora Haddad", n.TurnSender("Cover v1.2"), "The number of a version isn't taken for the end of a name"); n.Dated = n.Signed = true; suite.Equal("2026-03-09 Plan - Nora Haddad.pdf", n.Apply(n.Apply("Plan.pdf")), "Nothing is added twice");
        suite.Equal("Plan - Finance team.pdf", new Naming(new(2026, 3, 9), "Finance: \"team\".").TurnSender("Plan.pdf"), "A sender whose name can't stand in a file name is tidied"); suite.Check(new Naming(new(2026, 3, 9), new string('x', 300)).Sender.Length <= 48, "and a very long one is cut");
    }
    void Dates()
    {
        var day = new DateTime(2026, 3, 9); string Of(Settings? s) => new Naming(day, "Nora Haddad", s) { Dated = true, Signed = true }.Apply("Plan.pdf");
        suite.Equal("20260309 Plan - Nora Haddad.pdf", Of(null), "The date has no dashes until somebody chooses otherwise");
        foreach (var (choices, want) in new (Settings, string)[] { (new() { NameDate = "ddMMyyyy" }, "09032026 Plan - Nora Haddad.pdf"), (new() { NameDate = "d MMM yyyy", NameDateLast = true }, "Plan 9 Mar 2026 - Nora Haddad.pdf"), (new() { NameDate = "yyMMdd", NameGap = NameGap.Underscore }, "260309_Plan_Nora Haddad.pdf"), (new() { NameDate = "yyyy.MM", NameGap = NameGap.Dash }, "2026.03 - Plan - Nora Haddad.pdf"), (new() { NameDate = "yyyyMMdd", NameGap = NameGap.Space, NameDateLast = true }, "Plan 20260309 Nora Haddad.pdf"), (new() { NameDate = "d" }, "9 Plan - Nora Haddad.pdf") })
        {
            suite.Equal(want, Of(choices), "A date as it was chosen: " + want); var n = new Naming(day, "Nora Haddad", choices); suite.Check(new[] { "Plan.pdf", "Cover v1.2", "a", "archive.tar.gz", "خطة العمل.docx" }.All(x => n.TurnDate(n.TurnSender(n.TurnDate(n.TurnSender(x)))) == x), "and it goes out again in any order: " + want);
        }
        suite.Equal("", string.Join(" ", new[] { "", "   ", "HH:mm", "yyyy/MM/dd", "yyyy\\MM", "dd'x'", "-", "yyyy.", "tt", new string('y', 25), "%d", "yyyyMMdd\n", null }.Where(Naming.Fits)), "What isn't a date, or can't stand in the name of a file, isn't taken");
        string file = Path.Combine(place, "names.json"); File.WriteAllText(file, "{\"NameDate\":\"yyyy/MM\",\"QuietFrom\":null,\"QuietDays\":null,\"QuietAccounts\":null}"); var s = Settings.Load(file); suite.Check(s is { NameDate: Naming.Usual, QuietFrom: "18:00", QuietDays.Count: 0, QuietAccounts.Count: 0 }, "Settings that can't be used go back to the usual ones");
    }
    void Asked()
    {
        string file = Path.Combine(place, "Some file.pdf"); var o = StartOptions.Parse(["--email-of", file]); suite.Check(o.EmailOf == file && StartOptions.Parse([o.Handover!]).EmailOf == file && o is { File: null, MailTo: null }, "Asking for the email of a file reaches a Correspo that is open already", o.Handover);
        suite.Check(StartOptions.Parse(["--email-of", "plan.pdf"]).EmailOf == null && StartOptions.Parse(["--email-of", "C:\\a\0b"]).EmailOf == null && StartOptions.Parse(["email-of:"]).EmailOf == null && StartOptions.Parse(["--email-of"]).EmailOf == null, "Something that is no place of a file is passed over");
    }
    void Menu()
    {
        const string root = @"Software\Correspo checks\Classes"; var ours = new List<string>();
        try
        {
            static string Real() { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\*\shell\" + FileMenu.Name + @"\command"); return k?.GetValue(null) as string ?? ""; }
            FileMenu.Root = null; string real = Real(); FileMenu.Put(e => ours.Add(e.Message)); suite.Check(Real() == real, "The checks leave the menus of this PC alone"); FileMenu.Root = root; string key = root + @"\*\shell\" + FileMenu.Name; string? Of(string sub, string? name) { using var k = Registry.CurrentUser.OpenSubKey(key + sub); return k?.GetValue(name) as string; }
            suite.Check(Of("", null) == null, "Without the switch there is no entry in the menu of files"); FileMenu.Put(e => ours.Add(e.Message)); FileMenu.Put(e => ours.Add(e.Message));
            suite.Equal($"Show its email | Single | \"{Environment.ProcessPath}\" --email-of \"%1\"", $"{Of("", null)} | {Of("", "MultiSelectModel")} | {Of(@"\command", null)}", "The entry has its words, is for one file at a time, and starts Correspo with that file");
            using (var k = Registry.CurrentUser.CreateSubKey(key + @"\command")) k.SetValue(null, "\"C:\\Old place\\Correspo.exe\" --email-of \"%1\""); FileMenu.Put(e => ours.Add(e.Message)); suite.Check(Of(@"\command", null)!.Contains(Environment.ProcessPath!), "A Correspo that was moved puts it right");
            // A copy to try out has data of its own. A click in Explorer has to come back to that, and never to the real mail.
            var usual = Updates.Again; string file = @"D:\Client files\Report 100% final.pdf";
            try
            {
                foreach (var own in new[] { @"C:\Correspo to test\Data", @"C:\Correspo to test\Data\" })
                {
                    Updates.Again = ["--profile", own]; FileMenu.Put(e => ours.Add(e.Message)); var asked = StartOptions.Parse(Split(Of(@"\command", null)!.Replace("%1", file))[1..]);
                    suite.Equal(@"C:\Correspo to test\Data | " + file, asked.Profile + " | " + asked.EmailOf, "The entry of a copy with data of its own opens that data" + (own.EndsWith('\\') ? ", also when its folder ends in a backslash" : ""));
                }
            }
            finally { Updates.Again = usual; }
            FileMenu.Put(e => ours.Add(e.Message)); suite.Equal(StartOptions.DefaultProfile + " | " + file, StartOptions.Parse(Split(Of(@"\command", null)!.Replace("%1", file))[1..]) is var plain ? plain.Profile + " | " + plain.EmailOf : "", "The usual Correspo takes the entry back when it starts, and opens the usual data");
            FileMenu.Remove(e => ours.Add(e.Message)); suite.Check(Of("", null) == null && Of(@"\command", null) == null, "Switching it off leaves nothing behind"); FileMenu.Remove(e => ours.Add(e.Message)); suite.Equal(0, ours.Count, "Taking away what isn't there is no error");
        }
        finally { FileMenu.Root = null; Registry.CurrentUser.DeleteSubKeyTree(@"Software\Correspo checks", false); }
    }

    // ---- The clues ---------------------------------------------------------------------------------------------------

    /// <summary>The same checks run in more than one place, so each says where.</summary>
    sealed class Told(Suite to, string where)
    {
        string At(string id) => id.Contains(where) ? id : $"{id}, {where}";
        public void Equal<T>(T want, T got, string id) => to.Equal(want, got, At(id));
        public void Check(bool ok, string id, string? detail = null) => to.Check(ok, At(id), detail ?? "");
    }
    async Task CluesAsync(string root, string where)
    {
        var suite = new Told(this.suite, where);
        string at = Path.Combine(root, "Clues"), other = Path.Combine(root, "Elsewhere"); Directory.CreateDirectory(at); Directory.CreateDirectory(other); var saved = Of(Path.Combine(place, "profile " + where)); problems.Clear(); int n = 0;
        async Task<(string Path, string? Code, byte[] Bytes)> New(string name) { var b = Some(3000 + ++n); string p = Path.Combine(at, name); return (p, await SaveAsync(saved, p, b, Email("m" + n)), b); }
        async Task<string> Asked(string path) { string was = Whole(path); var f = await saved.FindAsync(path); string now = Whole(path); if (was != now) suite.Check(false, $"Asking {where} leaves the file as it is", was + " / " + now); return f is { } x ? $"{x.Entry.Id} {x.By}" : "nothing"; }

        var a = await New("Plan.pdf"); suite.Check(File.ReadAllBytes(a.Path).AsSpan().SequenceEqual(a.Bytes) && Mark(a.Path) == $"[ZoneTransfer]\r\nZoneId=3\r\nCorrespoId={a.Code}\r\n", $"A file saved {where} has its contents to the last bit, and Windows' mark with one line more", Mark(a.Path).ReplaceLineEndings(" "));
        suite.Equal("::$DATA :Zone.Identifier:$DATA", Streams(a.Path), $"Nothing else hangs on it {where}: only what every file from the internet has"); suite.Equal("m1 Code", await Asked(a.Path), $"It is known by its code {where}");
        string moved = Path.Combine(other, "A new name.txt"); File.Move(a.Path, moved); suite.Equal("m1 Code", await Asked(moved), "also with a new name, another end and in another folder"); File.AppendAllText(moved, "worked on"); suite.Equal("m1 Code", await Asked(moved), "and after somebody worked in it");
        string twin = Path.Combine(at, "Twin.txt"); File.Copy(moved, twin); suite.Equal("m1 Code", await Asked(twin), "A copy made by Windows is known too"); File.Delete(twin + ":Zone.Identifier"); suite.Equal("m1 Number", await Asked(twin), "and stays known without its mark");
        File.Delete(moved + ":Zone.Identifier"); suite.Equal("m1 Number", await Asked(moved), "Once the mark is gone, as after “Unblock”, Windows' own number for the file tells"); File.Move(moved, a.Path); File.WriteAllBytes(a.Path, Some(500)); suite.Equal("m1 Number", await Asked(a.Path), "also moved again and with other contents");

        // Word, Excel and most others write a new file and put it in the place of the old one.
        var b = await New("Report.docx"); string fresh = Path.Combine(at, "~tmp.docx"); File.WriteAllBytes(fresh, Some(900)); File.Replace(fresh, b.Path, null); suite.Check(await Asked(b.Path) is "m2 Code" or "m2 Number" or "m2 Place", "A program that saves by replacing the file, as Word does, doesn't break it", await Asked(b.Path));
        var c = await New("Sheet.xlsx"); fresh = Path.Combine(at, "~tmp.xlsx"); File.WriteAllBytes(fresh, Some(900)); var born = File.GetCreationTimeUtc(c.Path); File.Delete(c.Path); File.Move(fresh, c.Path); File.SetCreationTimeUtc(c.Path, born); suite.Equal("m3 Place", await Asked(c.Path), "Nor one that deletes the old file first: the place and the moment it was made tell"); suite.Equal("m3 Number", await Asked(c.Path), "and from then on it is known by its new number");
        var d = await New("Invoice.pdf"); string bare = Path.Combine(other, "Invoice from a stick.pdf"); File.WriteAllBytes(bare, d.Bytes); suite.Equal("m4 Contents", await Asked(bare), "A copy that lost its mark on a stick, in a ZIP or in the cloud is known by its contents"); File.AppendAllText(bare, "signed"); suite.Equal("m4 Number", await Asked(bare), "and stays known when it is worked on after that"); suite.Equal("m4 Code", await Asked(d.Path), "while the first one is still known by its own code");

        // It would be worse to show the wrong email than none.
        var e = await New("Same name.pdf"); File.Delete(e.Path); await Task.Delay(30); File.WriteAllBytes(e.Path, Some(700)); await Files.MarkFromInternetAsync(e.Path); suite.Equal("nothing", await Asked(e.Path), "Another download that took the name isn't taken for the old file");
        File.Delete(e.Path); File.WriteAllBytes(e.Path, Some(700)); File.SetCreationTimeUtc(e.Path, DateTime.UtcNow.AddMinutes(5)); suite.Equal("nothing", await Asked(e.Path), "nor is a file made there later"); string never = Path.Combine(at, "Never seen.pdf"); File.WriteAllBytes(never, Some(3001)); suite.Equal("nothing", await Asked(never), "nor one that only has the same size");
        File.WriteAllText(never + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nCorrespoId={new string('a', 32)}\r\n"); suite.Equal("nothing", await Asked(never), "A code nobody gave leads nowhere"); File.WriteAllText(never + ":Zone.Identifier", "CorrespoId=../../x\r\nCorrespoId=" + new string('9', 90000)); suite.Equal("nothing", await Asked(never), "and neither does nonsense in the mark, however long");

        // Limits.
        string empty = Path.Combine(at, "Empty.txt"); await SaveAsync(saved, empty, [], Email("zero")); suite.Equal("zero Code 0", await Asked(empty) + " " + new FileInfo(empty).Length, "A file without contents is known, and stays empty"); string blank = Path.Combine(at, "Another empty.txt"); File.WriteAllText(blank, ""); suite.Equal("nothing", await Asked(blank), "but not every empty file is taken for it");
        string deep = at; while (deep.Length < 330) deep = Path.Combine(deep, "a folder with a rather long name"); Directory.CreateDirectory(deep); string far = Path.Combine(deep, "خطة العمل & final (2) 100%.docx"); await SaveAsync(saved, far, Some(4000), Email("deep")); suite.Equal("deep Code", await Asked(far), $"A path of {far.Length} letters with Arabic, brackets and signs works"); File.Delete(far + ":Zone.Identifier"); suite.Equal("deep Number", await Asked(far), "also by its number");
        var g = await New("Locked.pdf"); File.SetAttributes(g.Path, FileAttributes.ReadOnly | FileAttributes.Hidden); suite.Equal($"m{n} Code", await Asked(g.Path), "One that is read-only and hidden is known"); File.SetAttributes(g.Path, FileAttributes.Normal);
        using (new FileStream(g.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { var f = await saved.FindAsync(g.Path); suite.Check(f?.Entry.Id == "m" + n, "One that another program holds for itself is known", f?.By.ToString()); }
        using (var gone = new CancellationTokenSource()) { string missing = Path.Combine(at, "Gone.pdf"); try { await saved.FindAsync(missing); suite.Check(false, "A file that is gone says so"); } catch (FileNotFoundException ex) { suite.Check(true, "A file that is gone says so", ex.Message); } }
        suite.Equal(0, problems.Count, $"None of it {where} was a problem to be written down");
    }
    async Task NetworkAsync()
    {
        string full = Path.GetFullPath(place), net = @"\\localhost\" + full[0] + "$" + full[2..]; if (!Directory.Exists(net)) { suite.Untested("Files on a network drive", "This PC has no share to test with."); return; }
        net = Path.Combine(net, "Over the network"); Directory.CreateDirectory(net); await CluesAsync(net, "on a network drive");
    }

    // ---- The list ----------------------------------------------------------------------------------------------------

    async Task ListAsync()
    {
        string folder = Path.Combine(place, "profile list"), files = Path.Combine(place, "List"); Directory.CreateDirectory(files); bool on = false; var saved = Of(folder, () => on); string one = Path.Combine(files, "One.pdf"); problems.Clear();
        await SaveAsync(saved, one, Some(100), Email("off")); suite.Check(!File.Exists(saved.Place) && Mark(one) == "[ZoneTransfer]\r\nZoneId=3\r\n", "While it is switched off there is no list, and no code in the mark");
        on = true; await SaveAsync(saved, one, Some(100), Email("first")); File.AppendAllText(saved.Place, "{\"Code\":\"cut off in the mid\n\n[]\nnull\n{}\n"); string two = Path.Combine(files, "Two.pdf"); await SaveAsync(saved, two, Some(100), Email("second")); suite.Check((await saved.FindAsync(one))?.Entry.Id == "first" && (await saved.FindAsync(two))?.Entry.Id == "second", "A list with lines that were cut off still answers");
        suite.Check(!File.ReadAllText(saved.Place).Contains("Route plan") && !File.ReadAllText(saved.Place).Contains("nora@"), "The list has no subject, no sender and no text of an email");

        // Many of them, and all at once.
        var clock = System.Diagnostics.Stopwatch.StartNew(); await Task.WhenAll(Enumerable.Range(0, 60).Select(i => SaveAsync(saved, Path.Combine(files, $"Many {i}.txt"), Some(50 + i), Email("many" + i)))); long wrote = clock.ElapsedMilliseconds;
        var seen = await Task.WhenAll(Enumerable.Range(0, 60).Select(async i => (await saved.FindAsync(Path.Combine(files, $"Many {i}.txt")))?.Entry.Id == "many" + i)); suite.Check(seen.All(x => x), "Sixty files saved at the same moment are all known", $"{wrote} ms to save them");
        var second = (await saved.FindAsync(two))!.Value.Entry; var line = JsonSerializer.Serialize(second); using (var w = new StreamWriter(saved.Place, true)) for (int i = 0; w.BaseStream.Position < SavedFiles.Room + 50000; i++) w.WriteLine(line.Replace(second.Code, i.ToString("x32")).Replace("\"Size\":100", "\"Size\":7"));
        clock.Restart(); string last = Path.Combine(files, "Last.pdf"); await SaveAsync(saved, last, Some(100), Email("last")); long trimmed = clock.ElapsedMilliseconds; suite.Check(new FileInfo(saved.Place).Length < SavedFiles.Room && saved.Read().Count <= SavedFiles.Most, "A list that has grown too long loses its oldest lines", $"{new FileInfo(saved.Place).Length / 1024:N0} KB, {saved.Read().Count:N0} files, {trimmed} ms");
        clock.Restart(); var found = await saved.FindAsync(last); suite.Check(found?.Entry.Id == "last" && clock.ElapsedMilliseconds < 400, "Asking a full list takes a moment", $"{clock.ElapsedMilliseconds} ms");
        string large = Path.Combine(files, "Large.bin"); var much = new byte[150 << 20]; Random.Shared.NextBytes(much.AsSpan(0, 5000)); clock.Restart(); await SaveAsync(saved, large, much, Email("large")); long with = clock.ElapsedMilliseconds; suite.Check(Sum(large) == Convert.ToHexString(SHA256.HashData(much)) && (await saved.FindAsync(large))?.Entry.Id == "large", "A file of 150 MB is whole and known", $"{with} ms with writing it"); File.Delete(large);

        await SaveAsync(saved, one, Some(100), Email("theirs", "otis")); saved.Forget("otis"); suite.Check(await saved.FindAsync(one) == null && (await saved.FindAsync(last))?.Entry.Id == "last", "What belongs to an account that is removed goes, and the rest stays"); saved.Clear(); suite.Check(!File.Exists(saved.Place) && await saved.FindAsync(last) == null, "Switching off deletes the list"); saved.Clear();
        // The list can't be written: a full or locked drive.
        Directory.CreateDirectory(saved.Place); problems.Clear(); var kept = Some(2000); await SaveAsync(saved, one, kept, Email("nowhere")); suite.Check(File.ReadAllBytes(one).AsSpan().SequenceEqual(kept) && problems.Count == 1, "When the list can't be written, the file is saved all the same", string.Join(", ", problems)); Directory.Delete(saved.Place);
        using (var hold = new FileStream(saved.Place, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) { await SaveAsync(saved, one, kept, Email("nowhere")); suite.Check(File.ReadAllBytes(one).AsSpan().SequenceEqual(kept), "also while another program holds it"); }
    }

    // ---- In the app --------------------------------------------------------------------------------------------------

    async Task InAppAsync()
    {
        await using var w = await World.OpenAsync(suite, "saved-files-app", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); var main = w.Main; string said = ""; w.Desk.Noticed += n => said = n.Text; string folder = Path.Combine(place, "From the app"); Directory.CreateDirectory(folder);
        try
        {
            var mail = main.Rows.First(r => !r.Key.IsLocalDraft && !r.Header.Outgoing && r.Header.AttachmentNames.Count > 1); await main.OpenAsync(mail); var files = main.Reader.Files; var item = files.Items[0]; byte[] real = await item.Bytes(default);
            string plain = Path.Combine(folder, "Plain.pdf"); AttachmentStrip.SavePath = _ => plain; await files.SaveAsync(item); suite.Check(File.ReadAllBytes(plain).AsSpan().SequenceEqual(real) && !Mark(plain).Contains("Correspo") && !File.Exists(w.Desk.Saved.Place), "As Correspo comes, a saved file gets no code and nothing is remembered");
            string older = Path.Combine(folder, "Older.pdf"); AttachmentStrip.SavePath = _ => older; await files.SaveAsync(files.Items[1]); await FileMenu.ShowEmailAsync(main, plain); suite.Check(said.Contains("switch that on"), "Asking while it is off says how to switch it on", said);
            var next = w.Desk.Pref.Clone(); next.FindEmails = true; w.Desk.ApplyPreferences(next); string offered = ""; string known = Path.Combine(folder, "Known.pdf"); AttachmentStrip.SavePath = n => { offered = n; return known; }; await files.SaveAsync(item, true);
            suite.Check(File.ReadAllBytes(known).AsSpan().SequenceEqual(real) && Mark(known).Contains("CorrespoId="), "Switched on, the file still has its contents to the last bit"); suite.Check(offered.StartsWith(mail.Header.Received.LocalDateTime.ToString("yyyyMMdd ")) && offered.Contains(" - " + mail.Header.From.Display), "Its name can be offered with the date and the sender", offered);
            await FileMenu.ShowEmailAsync(main, older); suite.Check(said.Contains("doesn't know which email Older.pdf"), "A file from before that is not guessed at", said);
            await FileMenu.ShowEmailAsync(main, plain); await World.SettleAsync(300); suite.Check(main.Aside?.Row.Key == mail.Key || main.Chosen[0].Key == mail.Key, "unless it is the very same file that was saved again since, to the last bit", said);
            await main.OpenAsync(main.Rows.First(r => r.Key != mail.Key && !r.Key.IsLocalDraft)); var list = main.Chosen[0].Key; await FileMenu.ShowEmailAsync(main, known); await World.SettleAsync(300); suite.Check(main.Aside?.Row.Key == mail.Key && main.Mails.Count == 1, "Show its email opens it in a tab", main.Aside?.Row.Header.Subject); await FileMenu.ShowEmailAsync(main, known); suite.Equal(1, main.Mails.Count, "Asked twice, there is still one tab");
            string all = Path.Combine(folder, "All"); Directory.CreateDirectory(all); main.CloseTab(main.Mails[0]); await main.OpenAsync(mail); AttachmentStrip.SavePath = _ => all; await files.SaveAllAsync(); var many = Directory.GetFiles(all); suite.Check(many.Length == files.Items.Count(i => i.Kind != AttachmentKind.CloudLink) && many.All(f => Mark(f).Contains("CorrespoId=")) && many.Select(Mark).Distinct().Count() == many.Length, "Save all remembers each of them, with a code of its own", $"{many.Length} files");
            DataObject? given = null; AttachmentStrip.Dragged = d => given = d; await files.DragAsync(files, item); string passing = given!.GetFileDropList()[0]!, dropped = Path.Combine(folder, "Dropped.pdf"); File.Copy(passing, dropped); File.SetAttributes(dropped, FileAttributes.Normal); suite.Check((await w.Desk.Saved.FindAsync(dropped))?.Entry.Id == mail.Key.Id && File.ReadAllBytes(dropped).AsSpan().SequenceEqual(real), "A file that is dragged into a folder is known there");
            string letter = Path.Combine(folder, "The email.eml"); AttachmentStrip.SavePath = _ => letter; await Commands.SaveAsync(main, main.Chosen); suite.Check((await w.Desk.Saved.FindAsync(letter))?.Entry.Id == mail.Key.Id && Streams(letter) == "::$DATA", "An email saved as a file is known without any mark on it", Streams(letter));

            var gone = (await w.Desk.Saved.FindAsync(known))!.Value.Entry; suite.Equal(mail.Key, (await w.Desk.Work.Mailbox.SameAsync(mail.Key.Account, mail.Header.InternetMessageId, default))?.Key ?? default, "An email that was moved is found by the number its sender gave it");
            await w.Desk.Saved.NoteAsync(new string('b', 32), letter, null, mail.Header with { Key = new(mail.Key.Account, "renumbered") }); File.WriteAllText(letter + ":Zone.Identifier", "CorrespoId=" + new string('b', 32)); foreach (var t in main.Mails.ToList()) main.CloseTab(t); await FileMenu.ShowEmailAsync(main, letter); suite.Check(main.Aside?.Row.Key == mail.Key, "also through the menu", main.Aside?.Row.Header.Subject ?? said);
            await w.Desk.Saved.NoteAsync(new string('c', 32), letter, null, mail.Header with { Key = new(mail.Key.Account, "deleted"), InternetMessageId = "<gone@northline.example>" }); File.WriteAllText(letter + ":Zone.Identifier", "CorrespoId=" + new string('c', 32)); await FileMenu.ShowEmailAsync(main, letter); suite.Check(said.Contains("no longer in your mailbox"), "One that was deleted says so", said);
            await FileMenu.ShowEmailAsync(main, Path.Combine(folder, "nothing here.pdf")); suite.Check(said.Contains("Could not find the email") && said.Contains("no longer there"), "and so does a file that is gone", said);
            next = w.Desk.Pref.Clone(); next.FindEmails = false; w.Desk.ApplyPreferences(next); suite.Check(!File.Exists(w.Desk.Saved.Place) && File.ReadAllBytes(known).AsSpan().SequenceEqual(real), "Switched off again the list is gone, and the files are as they were"); suite.Equal(0, World.Unhandled.Count, "no unhandled errors with saved files");
        }
        finally { AttachmentStrip.SavePath = null; AttachmentStrip.Dragged = null; }
    }
}
