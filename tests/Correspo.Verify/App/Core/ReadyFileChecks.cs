using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>What the Attach button offers, and files made ready before they are sent. Whatever happens to the copy in the draft, the file on the PC stays as it is, bit for bit.</summary>
public sealed class ReadyFileChecks : IChecks
{
    public string Area => "Files before they are sent";
    public int Minimum => 56;
    public int Order => 44;
    Suite suite = null!; string place = "";

    public async Task RunAsync(Suite s)
    {
        suite = s; place = suite.Folder("ready-files"); await RecentAsync(); Pictures(); Papers(); await PdfsAsync(); await InDraftAsync();
    }

    // ---- Made for the checks -----------------------------------------------------------------------------------------

    static readonly Random dice = new(5);
    /// <summary>A photograph as far as its weight goes: soft shapes with grain.</summary>
    static BitmapSource Photo(int wide, int tall, bool clear = false)
    {
        int stride = wide * 4; var all = new byte[stride * tall];
        for (int y = 0; y < tall; y++) for (int x = 0; x < wide; x++) { int i = y * stride + x * 4, grain = dice.Next(26); all[i] = (byte)(x * 200 / wide + grain); all[i + 1] = (byte)(y * 200 / tall + grain); all[i + 2] = (byte)((x + y) * 180 / (wide + tall) + grain); all[i + 3] = (byte)(clear && x < wide / 4 ? 0 : 255); }
        var b = BitmapSource.Create(wide, tall, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, all, stride); b.Freeze(); return b;
    }
    static byte[] Jpeg(BitmapSource image, int quality = 97, ushort turn = 1)
    {
        var e = new JpegBitmapEncoder { QualityLevel = quality }; var about = new BitmapMetadata("jpg"); if (turn != 1) about.SetQuery("/app1/ifd/{ushort=274}", turn);
        e.Frames.Add(BitmapFrame.Create(image, null, about, null)); var m = new MemoryStream(); e.Save(m); return m.ToArray();
    }
    static byte[] Png(BitmapSource image) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(image)); var m = new MemoryStream(); e.Save(m); return m.ToArray(); }
    static BitmapFrame Seen(byte[] file) => BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    static byte[] Packed(params (string Name, byte[] Bytes)[] parts) { var m = new MemoryStream(); using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var (n, b) in parts) { using var t = z.CreateEntry(n).Open(); t.Write(b); } return m.ToArray(); }
    static Dictionary<string, byte[]> Parts(byte[] file) { using var z = new ZipArchive(new MemoryStream(file)); return z.Entries.ToDictionary(e => e.FullName, e => { using var from = e.Open(); var m = new MemoryStream(); from.CopyTo(m); return m.ToArray(); }); }
    static byte[] Text(string t) => System.Text.Encoding.UTF8.GetBytes(t);
    static string Sum(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    /// <summary>What a file is on the disk: its contents, its times, its marks and everything that hangs beside it.</summary>
    static string Whole(string path) { var f = new FileInfo(path); return $"{Sum(File.ReadAllBytes(path))} {f.Length} {f.LastWriteTimeUtc.Ticks} {f.CreationTimeUtc.Ticks} {f.Attributes}"; }
    static string Kb(long n) => $"{n / 1024:N0} KB";

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink;
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink { void a(); void b(); void c(); void d(); void e(); void f(); void g(); void h(); void i(); void j(); void k(); void l(); void m(); void n(); void o(); void p(); void q(); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path); }
    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistFile { void a(); void b(); void c(); void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember); }
    internal static void Shortcut(string folder, string target, int minutesAgo)
    {
        var link = (IShellLink)new ShellLink(); link.SetPath(target); string at = Path.Combine(folder, Path.GetFileName(target) + "-" + minutesAgo + ".lnk");
        ((IPersistFile)link).Save(at, false); Marshal.ReleaseComObject(link); File.SetLastWriteTime(at, DateTime.Now.AddMinutes(-minutesAgo));
    }

    // ---- The files opened last ---------------------------------------------------------------------------------------

    string links = "";
    async Task RecentAsync()
    {
        links = Path.Combine(place, "Recent"); Directory.CreateDirectory(links); string docs = Path.Combine(place, "Documents"); Directory.CreateDirectory(docs);
        // Written long ago, so that only the opening counts until something is saved.
        string Made(string name, string? where = null) { string p = Path.Combine(where ?? docs, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, name); File.SetLastWriteTime(p, DateTime.Now.AddDays(-3)); return p; }
        string plan = Made("Route plan.docx"), list = Made("Prices.xlsx"), photo = Made("Harbour.jpg"), old = Made("Older.pdf"), oldest = Made("Oldest.pdf"), gone = Made("Gone.pdf"), tool = Made("setup.exe"), arabic = Made("خطة العمل.docx");
        Directory.CreateDirectory(Path.Combine(links, "Temp")); string passing = Path.Combine(links, "Temp", "From an email.pdf"); File.WriteAllText(passing, "x"); Shortcut(links, passing, 0); File.Move(Path.Combine(links, "From an email.pdf-0.lnk"), Path.Combine(links, "passing.lnk"));
        Shortcut(links, plan, 1); Shortcut(links, docs, 2); Shortcut(links, gone, 3); File.Delete(gone); Shortcut(links, tool, 4); Shortcut(links, list, 5); Shortcut(links, plan, 6); Shortcut(links, photo, 7); Shortcut(links, old, 8); Shortcut(links, oldest, 9);
        File.WriteAllText(Path.Combine(links, "broken.lnk"), "not a shortcut"); File.WriteAllBytes(Path.Combine(links, "empty.lnk"), []);
        RecentFiles.Folder = links; try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew(); var all = await RecentFiles.ListAsync(4, []); long took = watch.ElapsedMilliseconds;
            suite.Equal("Route plan.docx, Prices.xlsx, Harbour.jpg, Older.pdf", string.Join(", ", all.Select(f => f.Name)), "The four files opened last, newest first: no folder, no program, nothing that is gone or only passing through, and none twice");
            // Another program may be at the disk at that moment, so the better of two first looks counts.
            lock (RecentFiles.followed) RecentFiles.followed.Clear(); watch.Restart(); await RecentFiles.ListAsync(4, []); took = Math.Min(took, watch.ElapsedMilliseconds); suite.Check(took < 300, "They are there at once", $"{took} ms for {Directory.GetFiles(links).Length} shortcuts");
            suite.Equal("Prices.xlsx, Harbour.jpg, Older.pdf, Oldest.pdf", string.Join(", ", (await RecentFiles.ListAsync(4, [plan.ToUpperInvariant()])).Select(f => f.Name)), "A file that is on the message already isn't offered again");
            Shortcut(links, arabic, 0); suite.Equal("خطة العمل.docx", (await RecentFiles.ListAsync(1, [])).SingleOrDefault()?.Name, "A name in Arabic letters is read whole"); File.Delete(Directory.GetFiles(links, "*-0.lnk").Single());
            // Saved and closed, without being opened again.
            File.SetLastWriteTime(oldest, DateTime.Now); suite.Equal("Oldest.pdf, Route plan.docx", Names(await RecentFiles.ListAsync(2, [])), "A file that was opened first and saved last comes first"); File.SetLastWriteTime(oldest, DateTime.Now.AddDays(2)); suite.Equal("Route plan.docx", Names(await RecentFiles.ListAsync(1, [])), "A file from a clock that runs ahead doesn't stay at the top"); File.SetLastWriteTime(oldest, DateTime.Now.AddDays(-3));
            // What Windows notes beside the files.
            for (int i = 0; i < 60; i++) { string junk = Path.Combine(links, $"ms-screenclip---source=HotKey ({i}).lnk"); File.WriteAllText(junk, "no file"); } suite.Equal(4, (await RecentFiles.ListAsync(4, [])).Count, "Sixty newer entries that are no files don't push the files out"); foreach (var junk in Directory.GetFiles(links, "ms-screenclip*")) File.Delete(junk);
            // Office opens a file that OneDrive keeps by its address on the web.
            string cloud = Path.Combine(place, "OneDrive", "Shared"), deck = Made("Harbour deck & plan.pptx", Path.Combine(cloud, "Clients", "Year 1")), theirs = Made("By a colleague.docx", cloud), secret = Made("Outside.docx", place); File.SetLastWriteTime(theirs, DateTime.Now); var now = DateTime.Now;
            RecentFiles.Kept = [("https://northline.example/sites/work/Shared Documents/", cloud)]; const string there = "https://northline.example/sites/work/Shared%20Documents/";
            RecentFiles.Lists = () => [[new(there + "Clients/Year%201/Harbour%20deck%20%26%20plan.pptx?web=1", null), new(there + "Not%20here.pptx", null), new(photo, now.AddSeconds(-30)), new(there + "../../Outside.docx", null), new(there + "%2e%2e/%2e%2e/Outside.docx", null), new("https://elsewhere.example/a.docx", null), new(tool, now)]];
            var office = await RecentFiles.ListAsync(9, []); suite.Equal("Harbour deck & plan.pptx, Harbour.jpg, Route plan.docx", Names(office.Take(3)), "A file that Office opened by its address on the web is found in OneDrive's folder, in its turn"); suite.Equal(deck, office[0].Path, "and it is the file on this PC");
            suite.Check(office.All(f => f.Path != theirs), "What a colleague saved into the shared folder isn't offered", Names(office)); suite.Check(office.All(f => f.Path != secret && f.Path != tool), "No address leads out of that folder, and a program is not offered either", Names(office)); File.SetLastWriteTime(deck, now.AddDays(-3));
            // A list that doesn't answer in time.
            RecentFiles.Lists = () => { Thread.Sleep(1500); return []; }; watch.Restart(); suite.Check((await RecentFiles.ListAsync(4, [])).Count == 4 && watch.ElapsedMilliseconds < 900, "When one list is slow, the menu comes with what the other has", $"{watch.ElapsedMilliseconds} ms"); RecentFiles.Lists = null; RecentFiles.Kept = null;
            // The lists of this PC, whose names are nobody's business.
            RecentFiles.Folder = null; watch.Restart(); int real = (await RecentFiles.ListAsync(4, [])).Count; suite.Metric("this PC's own recent files", $"{real} in {watch.ElapsedMilliseconds} ms"); watch.Restart(); await RecentFiles.ListAsync(4, []); suite.Metric("asked again", $"{watch.ElapsedMilliseconds} ms");
            RecentFiles.Folder = Path.Combine(place, "nowhere"); suite.Equal(0, (await RecentFiles.ListAsync(4, [])).Count, "Without that folder nothing is offered, and nothing fails");
            suite.Equal("A very long name of a study…d figures v12.xlsx", AttachMenu.Brief("A very long name of a study with many words and figures v12.xlsx"), "A long name keeps its beginning, its version and its kind");
        }
        finally { RecentFiles.Folder = null; RecentFiles.Lists = null; RecentFiles.Kept = null; }
        static string Names(IEnumerable<RecentFile> files) => string.Join(", ", files.Select(f => f.Name));
    }

    // ---- Lighter pictures --------------------------------------------------------------------------------------------

    void Pictures()
    {
        byte[] big = Jpeg(Photo(3600, 2400)); var made = Smaller.Make("Harbour.JPG", big, default); suite.Check(made is { Name: "Harbour.jpg" } or { Name: "Harbour.JPG" } && made.Value.Bytes.Length < big.Length / 2, "A large photograph gets much lighter", $"{Kb(big.Length)} to {Kb(made?.Bytes.Length ?? 0)}");
        var seen = Seen(made!.Value.Bytes); suite.Equal("1920 x 1280", $"{seen.PixelWidth} x {seen.PixelHeight}", "and keeps its shape");
        var turned = Seen(Smaller.Make("Held upright.jpg", Jpeg(Photo(3000, 2000), turn: 6), default)!.Value.Bytes); suite.Equal("1280 x 1920", $"{turned.PixelWidth} x {turned.PixelHeight}", "One that was taken upright stays upright");
        byte[] through = Png(Photo(2600, 1300, clear: true)); var clear = Smaller.Make("Logo.png", through, default)!.Value; suite.Check(clear.Name == "Logo.png" && Pixel(clear.Bytes, 5, 5)[3] == 0 && Pixel(clear.Bytes, 1900, 5)[3] == 255, "What is see-through stays a PNG and see-through", $"{Kb(through.Length)} to {Kb(clear.Bytes.Length)}");
        byte[] solid = Png(Photo(1600, 1000)); var photo = Smaller.Make("Scan.png", solid, default)!.Value; suite.Check(photo.Name == "Scan.jpg" && photo.Bytes.Length < solid.Length / 2 && photo.Bytes[0] == 0xFF, "A photograph saved as a PNG becomes a JPEG, and its name says so", $"{Kb(solid.Length)} to {Kb(photo.Bytes.Length)}");
        byte[] small = Jpeg(Photo(900, 600), 60); suite.Check(Smaller.Make("Small.jpg", small, default) == null, "One that is small already is left alone", Kb(small.Length));
        suite.Check(!Smaller.Can("Report.txt", 5 << 20) && !Smaller.Can("Tiny.jpg", 5000) && !Smaller.Can("Moving.gif", 5 << 20) && !Smaller.Can("Huge.png", 300L << 20) && Smaller.Can("Deck.PPTX", 5 << 20), "It is only offered where it can work: not for plain text, a moving picture, a tiny file or one beyond 200 MB");
        foreach (var (what, bytes) in new (string, byte[])[] { ("cut off in the middle", big[..(big.Length / 3)]), ("empty", []), ("that is something else", Text(string.Concat(Enumerable.Repeat("not a picture ", 20000)))), ("with a false size in its head", Bent(solid)) })
            suite.Check(Whole(() => Smaller.Make("Damaged.png", bytes, default)), $"A picture {what} is left as it is, without an error");
        byte[] Bent(byte[] png) { var b = (byte[])png.Clone(); b[16] = 0x7F; b[20] = 0x7F; return b; }
        bool Whole(Func<(string, byte[])?> make) { var r = make(); if (r == null) return true; try { return Seen(r.Value.Item2).PixelWidth > 0; } catch { return false; } }
        static byte[] Pixel(byte[] file, int x, int y) { var f = new FormatConvertedBitmap(Seen(file), System.Windows.Media.PixelFormats.Bgra32, null, 0); var p = new byte[4]; f.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0); return p; }
    }

    // ---- Lighter documents -------------------------------------------------------------------------------------------

    void Papers()
    {
        byte[] photo = Jpeg(Photo(3000, 2000)), screen = Png(Photo(2400, 1200)), icon = Png(Photo(40, 40)); string types = "<Types><Default Extension=\"png\"/><Default Extension=\"jpeg\"/></Types>", body = "<w:document>" + string.Concat(Enumerable.Repeat("<w:t>Every word stays. كل كلمة تبقى.</w:t>", 4000)) + "</w:document>";
        byte[] deck = Packed(("[Content_Types].xml", Text(types)), ("word/document.xml", Text(body)), ("word/media/image1.jpeg", photo), ("word/media/image2.png", screen), ("word/media/image3.png", icon), ("word/media/image4.emf", photo[..50000]), ("customXml/item1.jpeg", photo));
        var made = Smaller.Make("Report v2.docx", deck, default); suite.Check(made is { Name: "Report v2.docx" } && made.Value.Bytes.Length < deck.Length * .7, "A document with large pictures gets lighter and keeps its name", $"{Kb(deck.Length)} to {Kb(made?.Bytes.Length ?? 0)}");
        var before = Parts(deck); var after = Parts(made!.Value.Bytes); suite.Equal(string.Join("|", before.Keys), string.Join("|", after.Keys), "Every part of it is still there, in the same order");
        suite.Check(new[] { "[Content_Types].xml", "word/document.xml", "word/media/image3.png", "word/media/image4.emf", "customXml/item1.jpeg" }.All(p => before[p].AsSpan().SequenceEqual(after[p])), "Text, small pictures, drawings and everything that isn't one of its pictures are the same, bit for bit");
        suite.Check(after["word/media/image1.jpeg"].Length < photo.Length / 2 && Seen(after["word/media/image1.jpeg"]).PixelWidth == 1920 && after["word/media/image2.png"][1] == (byte)'P' && Seen(after["word/media/image2.png"]).PixelWidth == 1920, "The large pictures are lighter, and each is still of its kind");
        try { Smaller.Make("Signed.docx", Packed(("[Content_Types].xml", Text(types)), ("_xmlsignatures/sig1.xml", Text("<s/>")), ("word/media/image1.jpeg", photo)), default); suite.Check(false, "A signed document is refused", "It was changed"); }
        catch (MailException ex) { suite.Check(ex.Message.Contains("signed"), "A signed document is refused, because its signature would break", ex.Message); }
        suite.Check(Smaller.Make("Words only.docx", Packed(("[Content_Types].xml", Text(types)), ("word/document.xml", RandomNumberGenerator.GetBytes(400000))), default) == null, "One without pictures says that there is nothing to gain");
        foreach (var (what, bytes) in new (string, byte[])[] { ("cut off", deck[..(deck.Length / 2)]), ("that is locked with a password", [0xD0, 0xCF, 0x11, 0xE0, .. RandomNumberGenerator.GetBytes(300000)]), ("empty", []) })
            try { Smaller.Make("Damaged.xlsx", bytes, default); suite.Check(false, $"A document {what} is refused", "It was taken"); } catch (MailException ex) { suite.Check(true, $"A document {what} is refused in words", ex.Message); }
        using var stop = new CancellationTokenSource(); stop.Cancel(); try { Smaller.Make("Stopped.docx", deck, stop.Token); suite.Check(false, "It can be stopped on the way", "It went on"); } catch (OperationCanceledException) { suite.Check(true, "It can be stopped on the way"); }
    }
    // ---- PDF ---------------------------------------------------------------------------------------------------------

    /// <summary>A PDF as a program writes one: each part by its number, then the list of where they are.</summary>
    static byte[] Pdf(IReadOnlyList<(string Head, byte[]? Data)> parts, bool streamed = false, string extra = "", bool wrong = false, int[]? boxed = null)
    {
        var m = new MemoryStream(); void Put(string t) => m.Write(System.Text.Encoding.Latin1.GetBytes(t)); Put("%PDF-1.6\n%\u00e2\u00e3\u00cf\u00d3\n"); var at = new long[parts.Count + 1]; boxed ??= [];
        for (int i = 1; i <= parts.Count; i++)
        {
            if (boxed.Contains(i)) continue; at[i] = m.Position; var (head, data) = parts[i - 1]; if (data == null) { Put($"{i} 0 obj\n{head}\nendobj\n"); continue; }
            Put($"{i} 0 obj\n<<{head}/Length {data.Length}>>\nstream\r\n"); m.Write(data); Put("\nendstream\nendobj\n");
        }
        int box = parts.Count + 1; long boxAt = 0;
        if (boxed.Length > 0) { string list = "", body = ""; foreach (int i in boxed) { list += $"{i} {body.Length} "; body += parts[i - 1].Head + " "; } boxAt = m.Position; var z = Zipped(Text(list + body)); Put($"{box} 0 obj\n<</Type/ObjStm/N {boxed.Length}/First {list.Length}/Filter/FlateDecode/Length {z.Length}>>\nstream\n"); m.Write(z); Put("\nendstream\nendobj\n"); }
        long start = m.Position; if (wrong) at[2] += 7;
        if (!streamed) { Put($"xref\n0 {parts.Count + 1}\n0000000000 65535 f \n"); for (int i = 1; i <= parts.Count; i++) Put($"{at[i]:D10} 00000 n \n"); Put($"trailer\n<</Size {parts.Count + 1}/Root 1 0 R{extra}>>\nstartxref\n{start}\n%%EOF\n"); return m.ToArray(); }
        // The way newer programs keep that list, with every row written as what changed since the row above.
        int self = box + 1; var rows = new MemoryStream(); var before = new byte[6]; for (int i = 0; i <= self; i++)
        {
            int order = Array.IndexOf(boxed, i); long a = i == self ? start : i == box ? boxAt : i == 0 ? 0 : at[Math.Min(i, parts.Count)]; byte[] row = order >= 0 ? [2, 0, 0, 0, (byte)box, (byte)order] : [(byte)(i == 0 || i == box && boxAt == 0 ? 0 : 1), (byte)(a >> 24), (byte)(a >> 16), (byte)(a >> 8), (byte)a, 0]; if (order >= 0) { row[3] = (byte)(box >> 8); }
            rows.WriteByte(2); for (int k = 0; k < 6; k++) rows.WriteByte((byte)(row[k] - before[k])); before = row;
        }
        var packed = Zipped(rows.ToArray()); Put($"{self} 0 obj\n<</Type/XRef/Size {self + 1}/W[1 4 1]/Root 1 0 R{extra}/Filter/FlateDecode/DecodeParms<</Predictor 12/Columns 6>>/Length {packed.Length}>>\nstream\n"); m.Write(packed); Put($"\nendstream\nendobj\nstartxref\n{start}\n%%EOF\n"); return m.ToArray();
    }
    static byte[] Zipped(byte[] b) { var m = new MemoryStream(); using (var z = new ZLibStream(m, CompressionLevel.Fastest, true)) z.Write(b); return m.ToArray(); }
    static byte[] Rows(BitmapSource image) { var f = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Rgb24, null, 0); var b = new byte[f.PixelWidth * f.PixelHeight * 3]; f.CopyPixels(b, f.PixelWidth * 3, 0); return b; }
    /// <summary>Two pages: a photograph kept as a JPEG with words over it, and one kept as rows of colours beside a logo.</summary>
    static List<(string, byte[]?)> Report(byte[] jpeg, int wide, int tall, byte[] rows, int across, int down, string words = "Every word stays", string space = "/DeviceRGB")
    {
        string page = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F 5 0 R>>/XObject<</P 6 0 R/Q 7 0 R/L 8 0 R>>>>/Contents "; var logo = new byte[120 * 60 * 3]; for (int i = 0; i < logo.Length; i++) logo[i] = (byte)(i / 60 % 2 == 0 ? 20 : 235);
        return [("<</Type/Catalog/Pages 2 0 R>>", null), ("<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>", null), (page + "9 0 R>>", null), (page + "10 0 R>>", null), ("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>", null),
            ($"/Type/XObject/Subtype/Image/Width {wide}/Height {tall}/ColorSpace {space}/BitsPerComponent 8/Interpolate true/Filter/DCTDecode", jpeg), ($"/Type/XObject/Subtype/Image/Width {across}/Height {down}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter[/FlateDecode]", Zipped(rows)), ("/Type/XObject/Subtype/Image/Width 120/Height 60/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/FlateDecode", Zipped(logo)),
            ("", Text($"q 515 0 0 343 40 440 cm /P Do Q BT /F 28 Tf 60 400 Td ({words}) Tj ET")), ("", Text($"q 515 0 0 322 40 460 cm /Q Do Q q 120 0 0 60 40 380 cm /L Do Q BT /F 18 Tf 60 340 Td ({words} (too)) Tj ET"))];
    }
    static string Letters(byte[] b) => System.Text.Encoding.Latin1.GetString(b);
    static async Task<uint> PagesAsync(byte[] pdf) => (await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(pdf).AsRandomAccessStream())).PageCount;
    async Task PdfsAsync()
    {
        byte[] jpeg = Jpeg(Photo(3000, 2000)), rows = Rows(Photo(1600, 1000)); var parts = Report(jpeg, 3000, 2000, rows, 1600, 1000); byte[] plain = Pdf(parts, extra: "/ID[<0102><0304>]"); suite.Equal(2u, await PagesAsync(plain), "The PDF made for these checks is one that Windows opens");
        await Task.Run(async () =>
        {
            foreach (var (what, file) in new[] { ("of the older kind", plain), ("of the newer kind", Pdf(parts, true)), ("with parts packed inside another", Pdf(parts, true, boxed: [1, 2, 3, 5])) })
            {
                string was = Sum(file); var watch = System.Diagnostics.Stopwatch.StartNew(); var made = Smaller.Make("Report.pdf", file, default); suite.Check(made is { Name: "Report.pdf" } && made.Value.Bytes.Length < file.Length / 2, $"A PDF {what} gets much lighter", $"{Kb(file.Length)} to {Kb(made?.Bytes.Length ?? 0)} in {watch.ElapsedMilliseconds} ms"); if (made == null) continue; string text = Letters(made.Value.Bytes), before = Letters(file);
                suite.Equal(2u, await PagesAsync(made.Value.Bytes), $"and still opens with both pages, {what}"); suite.Check(Sum(file) == was && new[] { "(Every word stays) Tj", "(Every word stays (too)) Tj", "/Type/XObject/Subtype/Image/Width 120/Height 60/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/FlateDecode" }.All(text.Contains), $"Words, layout and the small logo are the same in it, {what}"); suite.Check(text.Contains("/Width 1920/Height 1280") && text.Contains("/Interpolate true"), $"The photograph keeps its shape and its other settings, {what}"); suite.Check(Smaller.Make("Report.pdf", made.Value.Bytes, default) == null, $"Done twice there is nothing more to gain, {what}");
            }
            var flat = new byte[1800 * 1200 * 3]; for (int i = 0; i < flat.Length; i++) flat[i] = (byte)(i / 5400 % 90 < 45 ? 250 : 30); byte[] small = Jpeg(Photo(500, 330), 60);
            suite.Check(Smaller.Make("Drawings.pdf", Pdf(Report(small, 500, 330, flat, 1800, 1200)), default) == null, "A PDF with drawings and small pictures is left alone, because it would only get worse"); suite.Check(Smaller.Make("Words.pdf", Pdf([.. parts.Take(5), ("", RandomNumberGenerator.GetBytes(400000)), ("", RandomNumberGenerator.GetBytes(10)), ("", RandomNumberGenerator.GetBytes(10)), ("", Text("BT ET")), ("", Text("BT ET"))]), default) == null, "and so is one of nothing but words");
            var edited = plain.Concat(Text($"9 0 obj\n<</Length 48>>\nstream\nBT /F 28 Tf 60 400 Td (A later correction) Tj ET   \nendstream\nendobj\nxref\n9 1\n{plain.Length:D10} 00000 n \ntrailer\n<</Size 11/Root 1 0 R/Prev {Letters(plain).LastIndexOf("\nxref") + 1}>>\nstartxref\n{plain.Length + 87}\n%%EOF\n")).ToArray(); int xref = Letters(edited).LastIndexOf("\nxref") + 1; edited = Text2(Letters(edited)[..(Letters(edited).LastIndexOf("startxref") + 10)] + xref + "\n%%EOF\n");
            var latest = Smaller.Make("Edited.pdf", edited, default); suite.Check(latest != null && Letters(latest.Value.Bytes).Contains("A later correction") && !Letters(latest.Value.Bytes).Contains("(Every word stays) Tj"), "One that was corrected and saved again keeps the correction");
            foreach (var (what, file, says) in new[] { ("that is signed", Pdf([.. parts, ("<</Type/Sig/ByteRange[0 10 20 30]/Contents<00>>>", null)]), "signed"), ("with a password", Pdf(parts, extra: "/Encrypt 5 0 R"), "protected"), ("whose list of parts is wrong", Pdf(parts, wrong: true), "damaged"), ("cut off in the middle", plain[..(plain.Length / 2)], "damaged"), ("that is nothing of the kind", Text(string.Concat(Enumerable.Repeat("no pdf ", 50000))), "damaged"), ("that is empty", [], "damaged"), ("that runs in circles", Text2(Letters(plain).Replace("/Length " + jpeg.Length + ">>", "/Length 6 0 R" + new string(' ', ("/Length " + jpeg.Length).Length - 13) + ">>")), "") })
                try { var r = Smaller.Make("Odd.pdf", file, default); suite.Check(says.Length == 0 && (r == null || r.Value.Bytes.Length > 0), $"A PDF {what} is refused in words", "It was taken"); } catch (MailException ex) { suite.Check(says.Length == 0 || ex.Message.Contains(says), $"A PDF {what} is refused in words", ex.Message); }
            int odd = 0, fine = 0; var dice = new Random(11); byte[] tiny = Pdf(Report(small, 500, 330, Rows(Photo(300, 200)), 300, 200), true); for (int i = 0; i < 400; i++) { var bent = (byte[])tiny.Clone(); for (int k = 0; k < 6; k++) bent[dice.Next(bent.Length)] = (byte)dice.Next(256); try { Smaller.Make("Bent.pdf", bent, default); fine++; } catch (MailException) { fine++; } catch (Exception ex) { odd++; suite.Check(false, "A bent PDF never leads to an error", ex.ToString()); if (odd > 2) break; } } suite.Check(odd == 0, "Four hundred PDFs with random damage never lead to an error", $"{fine} answered");
            // What a printer gets, and what only the PDF knows how to read, stays.
            var print = Report(jpeg, 3000, 2000, Rows(Photo(300, 200)), 300, 200); int adobe = 2; var four = (byte[])jpeg.Clone(); for (int i = adobe; i < four.Length - 9; i++) if (four[i] == 0xFF && four[i + 1] == 0xC0) { four[i + 9] = 4; break; } print[5] = (print[5].Item1, four); suite.Check(Smaller.Make("Print.pdf", Pdf(print), default) == null, "Pictures in the four colours of print stay as they are");
            using var stop = new CancellationTokenSource(); stop.Cancel(); try { Smaller.Make("Stopped.pdf", plain, stop.Token); suite.Check(false, "A PDF can be stopped on the way"); } catch (OperationCanceledException) { suite.Check(true, "A PDF can be stopped on the way"); }
        });
        static byte[] Text2(string t) => System.Text.Encoding.Latin1.GetBytes(t);
        // The colours of a telephone's photograph.
        var profile = new System.Windows.Media.ColorContext(System.Windows.Media.PixelFormats.Bgr24); var e = new JpegBitmapEncoder { QualityLevel = 97 }; e.Frames.Add(BitmapFrame.Create(Photo(3000, 2000), null, null, new([profile]))); var with = new MemoryStream(); e.Save(with); suite.Check(Seen(with.ToArray()).ColorContexts?.Count > 0 && Seen(Smaller.Make("Phone.jpg", with.ToArray(), default)!.Value.Bytes).ColorContexts?.Count > 0, "A photograph keeps the note on what its colours mean");
    }

    // ---- In a draft --------------------------------------------------------------------------------------------------

    async Task InDraftAsync()
    {
        string photo = Path.Combine(place, "Harbour at noon.jpg"), notes = Path.Combine(place, "Notes.txt"); File.WriteAllBytes(photo, Jpeg(Photo(3200, 2000))); File.WriteAllText(notes, "Two lines\nof notes"); // Both are older than their shortcuts, as they are in life.
        foreach (var old in new[] { photo, notes }) File.SetLastWriteTime(old, DateTime.Now.AddDays(-2)); File.SetAttributes(photo, FileAttributes.ReadOnly | FileAttributes.Archive); string wasPhoto = Whole(photo), wasNotes = Whole(notes);
        links = Path.Combine(place, "Recent two"); Directory.CreateDirectory(links); Shortcut(links, photo, 3); Shortcut(links, notes, 90); RecentFiles.Folder = links;
        await using var w = await World.OpenAsync(suite, "ready-files", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); var main = w.Main; string said = ""; Action? undo = null; w.Desk.Noticed += n => { said = n.Text; undo = n.Run; };
        try
        {
            World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(); await World.SettleAsync(300); v.SubjectBox.Text = "Harbour pictures"; var attach = World.ById<Button>(v, "Compose.Attach");
            async Task<List<Control>> Offer() { World.Click(attach); await World.UntilAsync(() => World.Menus().Count > 0, "the menu of Attach"); await World.SettleAsync(120); return [.. World.Menus().Last().Items.OfType<Control>()]; }
            static string Line(Control c) => c is MenuItem m ? $"{m.Header}{(m.InputGestureText.Length > 0 ? " [" + m.InputGestureText + "]" : "")}" : "-"; void Shut() { foreach (var m in World.Menus()) m.IsOpen = false; }
            var offered = await Offer(); suite.Check(offered.Select(Line).Select(l => l.Split(" [")[0]).SequenceEqual(["Harbour at noon.jpg", "Notes.txt", "-", "Choose files…", "Attach an email…"]), "Attach offers the files opened last, a file from anywhere and an email", string.Join(" | ", offered.Select(Line)));
            suite.Check(offered.OfType<MenuItem>().All(m => m.Icon != null) && offered.OfType<MenuItem>().Take(2).All(m => m.InputGestureText.Length > 0 && m.ToolTip is string), "each with its icon, when it was opened, and where it lies"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "attach-menu.png"));
            World.Click((MenuItem)offered[0]); await World.UntilAsync(() => v.Files.Items.Count == 1, "the photograph on the draft"); Shut(); await World.SettleAsync(200); suite.Equal("Harbour at noon.jpg", v.Files.Items[0].Name, "One click attaches it");
            offered = await Offer(); suite.Check(!offered.Select(Line).Any(l => l.StartsWith("Harbour")), "and it isn't offered a second time", string.Join(" | ", offered.Select(Line))); World.Click(offered.OfType<MenuItem>().First()); await World.UntilAsync(() => v.Files.Items.Count == 2, "the notes"); Shut(); await World.SettleAsync(150);
            // Six of them, however many Windows has noted.
            string many = Path.Combine(place, "Recent many"); Directory.CreateDirectory(many); for (int i = 1; i <= 9; i++) { string p = Path.Combine(place, $"Sketch {i}.pdf"); File.WriteAllText(p, "x"); File.SetLastWriteTime(p, DateTime.Now.AddDays(-2)); Shortcut(many, p, i); }
            RecentFiles.Folder = many; offered = await Offer(); suite.Equal("Sketch 1.pdf, Sketch 2.pdf, Sketch 3.pdf, Sketch 4.pdf, Sketch 5.pdf, Sketch 6.pdf, -", string.Join(", ", offered.Take(7).Select(Line).Select(l => l.Split(" [")[0])), "Of nine files opened lately it offers the last six"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "attach-menu-six.png")); Shut(); await World.SettleAsync(150); RecentFiles.Folder = links;

            List<MenuItem> Menu(int i) => [.. v.Files.Options(v.Files.Items[i]).OfType<MenuItem>()]; string Names() => string.Join(", ", v.Files.Items.Select(i => i.Name)); async Task<string> Held(int i) => Sum(await v.Files.Items[i].Bytes(default));
            suite.Equal("Preview, Open, Save as…, Copy, Rename…, Compress, Remove", string.Join(", ", Menu(0).Select(m => m.Header)), "The menu of a file has what makes it ready"); suite.Check(Menu(0).All(m => m.Icon != null), "each with an icon", string.Join(", ", Menu(0).Where(m => m.Icon == null).Select(m => m.Header)));
            suite.Check(Menu(1).All(m => (string)m.Header != "Compress"), "Notes can't be compressed, so it isn't offered there");
            string first = await Held(0); long heavy = v.Files.Items[0].Size; World.Click(Menu(0).Single(m => (string)m.Header == "Compress")); await World.UntilAsync(() => v.Files.Items[0].Size < heavy, "the lighter picture"); await World.SettleAsync(80);
            suite.Check(v.Files.Items[0].Size < heavy / 2 && said.Contains(" went from ") && said.Contains("unchanged"), "Compress says what it did", said); suite.Equal(wasPhoto, Whole(photo), "The file on the PC is the same: contents, times and marks");
            undo!(); suite.Check(await Held(0) == first && Names() == "Harbour at noon.jpg, Notes.txt", "Undo brings the first one back, to the last bit and in its place", Names());
            async Task Rename(string to, bool wrong = false)
            {
                Dialog? ask = null; var open = main.Dispatcher.InvokeAsync(() => World.Click(Menu(1).Single(m => (string)m.Header == "Rename…"))); await World.UntilAsync(() => (ask = Application.Current.Windows.OfType<Dialog>().FirstOrDefault(d => d.IsVisible)) != null, "the question"); await World.SettleAsync(80);
                World.ById<TextBox>(ask!, "Dialog.Input").Text = to; World.Click(World.All<Button>(ask!).Single(b => AutomationProperties.GetName(b) == "Rename" || b.Content is string t && t == "Rename" || World.All<TextBlock>(b).Any(t => t.Text == "Rename"))); await World.SettleAsync(80);
                if (wrong) { suite.Check(ask!.IsVisible && Names() == "Harbour at noon.jpg, Notes.txt", $"“{to}” is no name for a file, and it says so"); ask.Close(); } await open;
            }
            await Rename("a/b", true); await Rename("  ", true); await Rename("Minutes 28 Dec"); suite.Equal("Harbour at noon.jpg, Minutes 28 Dec.txt", Names(), "A new name keeps the kind of file"); undo!(); suite.Equal("Harbour at noon.jpg, Notes.txt", Names(), "and can be taken back"); await Rename("Minutes.TXT"); suite.Equal("Harbour at noon.jpg, Minutes.TXT", Names(), "Writing the kind as well doesn't double it");
            await v.SaveAsync(); var kept = (await w.Desk.Work.Drafts.AllAsync(default)).Single(d => d.Subject == "Harbour pictures"); suite.Equal("Harbour at noon.jpg, Minutes.TXT", string.Join(", ", kept.Attachments.Select(a => a.Name)), "What was made ready is what is kept in the draft");
            suite.Equal($"{wasPhoto} {wasNotes}", $"{Whole(photo)} {Whole(notes)}", "After all of it both files on the PC are as they were");
            await v.Enclosed.ShrinkAsync(kept.Attachments[0] with { Sha256 = new string('0', 64) }); await World.SettleAsync(80); suite.Check(said.Contains("stays as it was") && Names() == "Harbour at noon.jpg, Minutes.TXT", "Something that goes wrong on the way leaves the draft as it is, and says so", said);
            await main.CloseDraftAsync(main.Drafts.Single()); await World.SettleAsync(200);

            // An answer can send a file of the email back.
            var mail = main.Rows.First(r => !r.Key.IsLocalDraft && !r.Header.Outgoing && r.Header.AttachmentNames.Count > 0); await main.OpenAsync(mail); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); v = await main.ComposerAsync(); await World.SettleAsync(400); attach = World.ById<Button>(v, "Compose.Attach");
            offered = await Offer(); var under = offered.OfType<MenuItem>().SingleOrDefault(m => (string)m.Header == "From the email you're answering"); suite.Check(under != null && under.Items.OfType<MenuItem>().Any(m => (string)m.Header == AttachMenu.Brief(mail.Header.AttachmentNames[0])), "An answer offers the files of the email it answers", string.Join(" | ", offered.Select(Line)));
            if (under != null) { int had = v.Files.Items.Count; World.Click(under.Items.OfType<MenuItem>().First()); suite.Check(await World.SoonAsync(() => v.Files.Items.Count == had + 1), "and one click brings one back", Names()); } Shut();
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors with files made ready");
        }
        finally { RecentFiles.Folder = null; File.SetAttributes(photo, FileAttributes.Normal); foreach (var m in World.Menus()) m.IsOpen = false; }
    }
}
