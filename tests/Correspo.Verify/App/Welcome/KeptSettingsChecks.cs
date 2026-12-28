using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>The settings file: that it writes itself, holds no secret, and brings everything back on another PC.</summary>
sealed class KeptSettingsChecks : IChecks
{
    public string Area => "Settings file";
    public int Minimum => 45;
    public int Order => 66;
    const string Work = "sam@northwind.example", Home = "sam@homebox.example", Word = "s3cret-pw-Kestrel";
    static readonly byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    static string Sample { get { var at = new DirectoryInfo(AppContext.BaseDirectory); while (at != null && !File.Exists(Path.Combine(at.FullName, "docs", "company-signature-sample.json"))) at = at.Parent; return Path.Combine(at!.FullName, "docs", "company-signature-sample.json"); } }

    public async Task RunAsync(Suite suite)
    {
        string documents = suite.Folder("documents"), lent = suite.Folder("lent"); Lent.Sent.Clear(); Lent.Whole.Clear(); var wait = KeptSettings.Wait;
        AccountSetup.Provider = (box, _, clock) => box.Address.Address == Work ? Lent.For(box, clock, lent, Mail.Sam) : Lent.For(box, clock, lent, "sam@letterbox.example", plain: true); AccountSetup.Probe = (_, _) => Task.FromResult<string?>(null);
        try
        {
            PracticeWorldSwitch.Personal = true; World.Prepare(); KeptSettings.Wait = TimeSpan.FromMilliseconds(250); KeptSettings.Documents = null;
            string file = await WrittenAsync(suite, documents); byte[] good = File.ReadAllBytes(file); await DamagedAsync(suite, good); await MovedAsync(suite, good); await FreshAsync(suite, good); await IntoAsync(suite, good);
        }
        finally { PracticeWorldSwitch.Personal = false; AccountSetup.Provider = null; AccountSetup.Probe = null; Dialog.Answer = null; KeptSettings.Documents = null; KeptSettings.Wait = wait; PreferencesWindow.Brought = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static Task<MailAccount> AddAsync(Desk desk, string address) { var usual = MailServices.Servers(address, MailService.Other); return new AccountSetup(desk).PasswordAsync(MailService.Other, address, "Sam Haddad", address, Word, usual.Incoming, usual.Outgoing, null, default); }
    /// <summary>The file can be on its way to being replaced, and then it is looked at a moment later.</summary>
    static string Text(string file) { for (int i = 0; ; i++) try { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(s); return r.ReadToEnd(); } catch (IOException) when (i < 20) { Thread.Sleep(20); } }
    static JsonObject Node(byte[] bytes) => JsonNode.Parse(bytes)!.AsObject();

    static async Task<string> WrittenAsync(Suite suite, string documents)
    {
        await using var w = await World.OpenAsync(suite, "old", prefs: p => { p.Theme = "Light"; p.Palette = "Custom"; p.Custom = "#33AA88"; p.QuietDays = [DayOfWeek.Friday]; }); var (main, desk) = (w.Main, w.Desk);
        desk.SavePreferences(); suite.Check(desk.Kept.Place == null && !await desk.Kept.WriteAsync(), "A build with checks in it writes no such file by itself"); KeptSettings.Documents = documents; string file = desk.Kept.Place!;
        desk.SavePreferences(); await World.SettleAsync(600); suite.Check(!File.Exists(file), "The practice mailbox leaves no settings file"); var p = await w.OpenPreferencesAsync(Preferences.Accounts); suite.Check(!World.ById<Button>(p, "Accounts.KeptShow").IsEnabled && World.ById<TextBlock>(p, "Accounts.KeptPlace").Text.Contains("once you have added an account"), "and the page says when there will be one"); p.Close();
        var a = await AddAsync(desk, Work); await main.SwitchAsync(Workspace.KindOf(a.Id)); await main.Ready; await World.UntilAsync(() => File.Exists(file), "the file"); suite.Check(true, "It makes itself a moment after the first account");
        var b = await AddAsync(desk, Home); await main.SwitchAsync(Workspace.KindOf(b.Id)); await main.Ready; await w.IndexedAsync(); await World.UntilAsync(() => Text(file).Contains(Home), "the second account"); suite.Equal(Workspace.Together, desk.Work.Kind, "and again after the second");
        var image = await desk.Work.Drafts.AttachBytesAsync("logo.png", "image/png", png, true, "logo-1@correspo.invalid", default); await desk.Work.Drafts.SaveSignatureAsync(new("sign-one", "Work, long", "<p>Sam Haddad</p><p><img src=\"cid:logo-1@correspo.invalid\"></p>", [image]), default); await desk.Work.Drafts.SaveSignatureAsync(new("sign-two", "توقيع", "<p dir=\"rtl\">سام حداد</p>", []), default);
        desk.Company.Add(Sample); desk.Pref.Signatures[Workspace.Together + "|" + a.Id] = new("sign-one", "sign-two"); desk.Pref.AccountNames[b.Id] = "Home"; desk.Pref.QuietAccounts = [b.Id]; desk.Pref.PausedUntil = desk.Work.Now.AddHours(1); CalendarBook.For(desk).State.Remind = false; CalendarBook.For(desk).Keep(); desk.SavePreferences();
        await World.UntilAsync(() => Text(file).Contains("sign-two"), "the signatures"); await World.SettleAsync(500); string text = Text(file); var node = Node(Encoding.UTF8.GetBytes(text));
        suite.Check(text.Contains("توقيع") && text.Contains("سام حداد") && node["Company"]!.AsArray().Count == 1 && node["Signatures"]!.AsArray().Count == 2 && node["Accounts"]!.AsArray().Count == 2, "The settings, both signatures, the company's and both accounts are in it");
        suite.Check(!text.Contains(Word) && !text.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(Word))) && !text.Contains("Secret", StringComparison.OrdinalIgnoreCase) && !text.Contains("Refresh", StringComparison.Ordinal), "No password, token or secret is in it");
        var subjects = main.Rows.Select(r => r.Header.Subject).Where(s => s.Length > 8).Distinct().ToList(); suite.Check(subjects.Count > 5 && subjects.All(s => !text.Contains(s)), "and nothing of the mail", string.Join(" | ", subjects.Where(text.Contains).Take(3)));
        suite.Check(!node["Settings"]!.AsObject().Any(x => x.Key is "W" or "H" or "Places" or "OpenDrafts" or "PausedUntil" or "Mailbox" or "Welcomed"), "What belongs to this window and this moment stays out");
        var stamp = File.GetLastWriteTimeUtc(file); desk.SavePreferences(); await World.SettleAsync(700); suite.Check(File.GetLastWriteTimeUtc(file) == stamp && !await desk.Kept.WriteAsync(), "Saving the same again doesn't write it again");
        for (int i = 0; i < 20; i++) { desk.Pref.ReaderZoom = 1 + i / 100d; desk.SavePreferences(); } int written = 0; using (var watch = new FileSystemWatcher(documents, "*.json") { EnableRaisingEvents = true }) { watch.Renamed += (_, _) => written++; await World.SettleAsync(900); } suite.Equal(1, written, "Twenty changes in a row are written once"); suite.Check(Text(file).Contains("\"ReaderZoom\": 1.19"), "with the last of them");
        suite.Check(Directory.GetFiles(documents).Length == 1, "and nothing else lies beside it", string.Join(", ", Directory.GetFiles(documents).Select(Path.GetFileName)));
        // The place can't be written to.
        desk.Pref.ReaderZoom = 1.5; using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) { suite.Check(!await desk.Kept.WriteAsync() && desk.Kept.Problem != null, "A file somebody holds open is left as it is, and the reason is kept", desk.Kept.Problem); p = await w.OpenPreferencesAsync(Preferences.Accounts); suite.Check(World.ById<TextBlock>(p, "Accounts.KeptPlace").Text.StartsWith("The file could not be written"), "and the page says so"); p.Close(); }
        suite.Check(await desk.Kept.WriteAsync() && desk.Kept.Problem == null, "The next time it works again"); desk.Pref.ReaderZoom = 1.55; using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) await desk.Kept.WriteAsync(); await World.UntilAsync(() => Text(file).Contains("\"ReaderZoom\": 1.55"), "another try", 8); suite.Check(desk.Kept.Problem == null, "A file that was held for a moment is written soon after, without another change"); desk.Pref.ReaderZoom = 1.5; await desk.Kept.WriteAsync(); desk.Pref.KeepSettings = false; desk.Pref.ReaderZoom = 1.6; suite.Check(!await desk.Kept.WriteAsync() && Text(file).Contains("\"ReaderZoom\": 1.5"), "Switched off, the file stays as it is"); desk.Pref.KeepSettings = true; desk.Pref.ReaderZoom = 1.5;
        var clock = System.Diagnostics.Stopwatch.StartNew(); desk.Pref.ReaderZoom = 1.51; await desk.Kept.WriteAsync(); suite.Metric("writing the settings file", $"{clock.ElapsedMilliseconds} ms, {new FileInfo(file).Length / 1024} KB");
        p = await w.OpenPreferencesAsync(Preferences.Accounts); World.ById<Button>(p, "Accounts.KeptBring").BringIntoView(new Rect(0, -260, 10, 330)); await World.SettleAsync(250); await World.ShotAsync(p, Path.Combine(suite.Evidence, "settings-file-light.png")); Palette.Apply(new Settings { Theme = "Dark" }); await World.SettleAsync(100); await World.ShotAsync(p, Path.Combine(suite.Evidence, "settings-file-dark.png")); p.Close(); Palette.Apply(desk.Pref);
        return file;
    }

    static async Task DamagedAsync(Suite suite, byte[] good)
    {
        string folder = suite.Folder("damaged"), file = Path.Combine(folder, "x.json"); async Task<string> Try(byte[] bytes) { await File.WriteAllBytesAsync(file, bytes); try { var k = await KeptSettings.ReadAsync(file); return "read " + k.Accounts.Count; } catch (MailException ex) { return ex.Message; } catch (Exception ex) { return "WRONG " + ex.GetType().Name; } }
        suite.Equal("read 2", await Try(good), "The file can be read"); foreach (var (bytes, what) in new (byte[], string)[] { ([], "An empty file"), ("[]"u8.ToArray(), "A list"), ("null"u8.ToArray(), "Nothing"), ("{}"u8.ToArray(), "Another program's settings"), (good[..(good.Length / 2)], "Half a file"), (png, "A picture"), ("{\"Id\":\"x\",\"Settings\":7}"u8.ToArray(), "Settings that are a number") }) { string said = await Try(bytes); suite.Check(said.StartsWith("This"), what + " is refused in words", said); }
        var random = new Random(7); var wrong = new List<string>(); for (int i = 0; i < 300; i++) { var copy = (byte[])good.Clone(); for (int n = random.Next(1, 12); n > 0; n--) copy[random.Next(copy.Length)] = (byte)random.Next(256); if (await Try(copy) is { } s && s.StartsWith("WRONG")) wrong.Add(s); } suite.Equal("", string.Join(" ", wrong.Distinct()), "300 files with damage in them are read or refused, and nothing else happens");
        var odd = Node(good); foreach (var x in new[] { "../../evil", "0123456789AB", "", "0123456789abc" }) { var c = odd["Accounts"]![0]!.DeepClone(); c["Id"] = x; odd["Accounts"]!.AsArray().Add(c); } var no = odd["Accounts"]![0]!.DeepClone(); no["Id"] = "0123456789ab"; no["Address"] = "no address"; odd["Accounts"]!.AsArray().Add(no); odd["Signatures"]!.AsArray().Add(null); suite.Equal("read 2", await Try(Encoding.UTF8.GetBytes(odd.ToJsonString())), "Accounts that can't be ones are left out");
        using (var f = File.Create(file)) f.SetLength(KeptSettings.Largest + 1); string large; try { await KeptSettings.ReadAsync(file); large = "read"; } catch (MailException ex) { large = ex.Message; } suite.Check(large.Contains("too large"), "A file of any size isn't swallowed", large); File.Delete(file);
    }

    /// <summary>A PC on which Correspo never ran, with the file in its documents.</summary>
    static async Task MovedAsync(Suite suite, byte[] good)
    {
        string documents = suite.Folder("new-documents"), profile = suite.Folder("new"); KeptSettings.Documents = documents; var from = Node(good); from["Pc"] = "OLD-PC"; from["Written"] = "2026-12-20T10:00:00+04:00"; File.WriteAllText(Path.Combine(documents, "Correspo settings (OLD-PC).json"), from.ToJsonString()); File.WriteAllText(Path.Combine(documents, "Correspo settings (BROKEN).json"), "{ half"); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0;
        var (main, start) = await WelcomeChecks.FirstAsync(profile, "Dark"); await start; await main.Ready; await World.SettleAsync(400); var desk = main.Desk; suite.Check(desk.Work.Own, "The mailbox opens without a sign-in", main.StatusText); string asked = Dialog.Asked.FirstOrDefault() ?? "";
        suite.Check(asked.StartsWith("Bring your settings back?") && asked.Contains("2 accounts") && asked.Contains("3 signatures") && asked.Contains("20 December 2026") && asked.Contains("OLD-PC") && asked.Contains(Work) && asked.Contains("sign in once"), "A first start finds the file and says what is in it", asked); suite.Check(asked.Contains("on the server"), "A server Correspo doesn't know is named, because it gets the password");
        suite.Check(main.Welcome == null && desk.Work.Kind == Workspace.Together && desk.Accounts.All.Select(x => x.Address).Order().SequenceEqual([Home, Work]), "Both accounts are back, without the introduction"); suite.Check(desk.Accounts.All.All(x => !desk.Accounts.Vault.Has(x.Id) && x.Incoming != null), "each with its servers, and waiting for its password");
        suite.Check(desk.Pref is { Palette: "Custom", Custom: "#33AA88", Theme: "Light", ReaderZoom: 1.51, Welcomed: true, PausedUntil: null } && desk.Pref.QuietDays.SequenceEqual([DayOfWeek.Friday]), "Correspo looks and works as before"); var a = desk.Accounts.ByAddress(Work)!; var b = desk.Accounts.ByAddress(Home)!; suite.Check(desk.Pref.AccountNames[b.Id] == "Home" && desk.Pref.QuietAccounts.Contains(b.Id) && desk.Pref.Signatures[Workspace.Together + "|" + a.Id] == new SignatureDefaults("sign-one", "sign-two"), "with what was chosen for each account");
        var signs = await desk.Work.Drafts.SignaturesAsync(default); var one = signs.FirstOrDefault(s => s.Id == "sign-one"); suite.Check(signs.Count == 2 && signs.Any(s => s.Name == "توقيع") && one?.Images.Count == 1 && (await desk.Work.Drafts.ReadAsync(one.Images[0], default)).SequenceEqual(png), "Both signatures are back, one with its picture"); suite.Check(desk.Company.All.Count == 1 && !CalendarBook.For(desk).State.Remind, "and the company's signature, and the choices of the calendar"); suite.Check(!File.Exists(Path.Combine(profile, "settings-to-bring.json")), "Nothing of the move is left lying");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "moved.png"));
        var real = await KeptSettings.ReadAsync(Path.Combine(documents, "Correspo settings (OLD-PC).json")); Dialog.Answer = null; bool brought = true; await CalendarKit.WithAsync<Dialog>(() => brought = desk.Kept.OfferAsync(main, real).GetAwaiter().GetResult(), async d => { await World.ShotAsync(d, Path.Combine(suite.Evidence, "settings-question.png")); World.Click(World.All<Button>(d).First(b => World.All<TextBlock>(b).Any(t => t.Text == "Start fresh"))); }); suite.Check(!brought, "The question can be answered with no"); Dialog.Answer = (_, _) => 0; await World.SettleAsync(500); suite.Check(Node(File.ReadAllBytes(desk.Kept.Place!))["Pc"]!.GetValue<string>() == Environment.MachineName && File.ReadAllText(Path.Combine(documents, "Correspo settings (OLD-PC).json")) == from.ToJsonString(), "This PC writes a file of its own and leaves the other alone"); main.Close(); await World.SettleAsync(400);
        // Cut off in the middle of it: the rest is done at the next start.
        string late = suite.Folder("late"); Dialog.Asked.Clear(); var half = new Desk(late, new ShiftedClock()); await half.Kept.BringAsync(await KeptSettings.ReadAsync(Path.Combine(documents, "Correspo settings (OLD-PC).json"))); half.Surface.Dispose(); (main, start) = await WelcomeChecks.FirstAsync(late, "Light"); await start; await main.Ready; suite.Check(Dialog.Asked.Count == 0 && (await main.Desk.Work.Drafts.SignaturesAsync(default)).Count == 2, "A move that was cut off is finished at the next start, without asking again"); main.Close(); await World.SettleAsync(300);
    }

    /// <summary>Windows was set up again, and the user would rather begin anew.</summary>
    static async Task FreshAsync(Suite suite, byte[] good)
    {
        string documents = suite.Folder("fresh-documents"); KeptSettings.Documents = documents; var probe = new Desk(suite.Folder("probe"), new ShiftedClock()); string place = probe.Kept.Place!; probe.Surface.Dispose(); File.WriteAllBytes(place, good); Dialog.Answer = (_, _) => 1; var (main, start) = await WelcomeChecks.FirstAsync(suite.Folder("fresh"), "Light"); await World.UntilAsync(() => main.Welcome != null, "the introduction");
        suite.Check(!start.IsCompleted && main.Desk.Accounts.All.Count == 0 && main.Desk.Pref.Palette != "Custom", "Start fresh leads to the introduction, with nothing taken over"); await World.SettleAsync(600); suite.Check(File.ReadAllBytes(place).SequenceEqual(good), "and leaves the file as it is"); main.Close(); await World.SettleAsync(300); Dialog.Answer = (_, _) => 0;
        await using var w = await World.OpenAsync(suite, "again", prefs: p => p.Theme = "Light"); var a = await AddAsync(w.Desk, Work); await w.Main.SwitchAsync(Workspace.KindOf(a.Id)); await w.Main.Ready; await World.UntilAsync(() => File.Exists(place) && Directory.GetFiles(documents, "*.json").Length == 2, "the new file beside the old one"); string old = Directory.GetFiles(documents, "*.json").Single(f => f != place);
        suite.Check(Path.GetFileName(old).Contains(", kept ") && File.ReadAllBytes(old).SequenceEqual(good), "Once there is something new to keep, the old file gets a date in its name and stays whole", Path.GetFileName(old)); w.Desk.Pref.ReaderZoom = 1.3; w.Desk.SavePreferences(); await World.SettleAsync(700); suite.Equal(2, Directory.GetFiles(documents, "*.json").Length, "and that happens once");
    }

    /// <summary>Into a Correspo that is in use, by the button in the preferences.</summary>
    static async Task IntoAsync(Suite suite, byte[] good)
    {
        KeptSettings.Documents = suite.Folder("into-documents"); await using var w = await World.OpenAsync(suite, "into", prefs: p => p.Theme = "Dark"); var desk = w.Desk; var a = await AddAsync(desk, Work); await w.Main.SwitchAsync(Workspace.KindOf(a.Id)); await w.Main.Ready; await desk.Work.Drafts.SaveSignatureAsync(new("mine", "Mine", "<p>Here</p>", []), default);
        // The same account has another number here, and somebody has put more into the file than a signature.
        var node = Node(good); node["Signatures"]![1]!["Html"] = "<p onclick=\"x()\">Hello<script>alert(1)</script><iframe src=\"https://evil.example\"></iframe></p>"; string file = Path.Combine(suite.Folder("into-file"), "from elsewhere.json"); File.WriteAllText(file, node.ToJsonString()); PreferencesWindow.Brought = file;
        int answer = 1; Dialog.Answer = (_, _) => answer; var p = await w.OpenPreferencesAsync(Preferences.Accounts); World.Click(World.ById<Button>(p, "Accounts.KeptBring")); await World.SettleAsync(500); suite.Check(p.IsVisible && desk.Accounts.All.Count == 1 && desk.Pref.Theme == "Dark", "Cancel changes nothing"); answer = 0; World.Click(World.ById<Button>(p, "Accounts.KeptBring")); await World.UntilAsync(() => desk.Connected && desk.Work.Kind == Workspace.Together && desk.Accounts.All.Count == 2, "both accounts", 40); await w.Main.Ready; await World.SettleAsync(500);
        suite.Check(desk.Accounts.ByAddress(Work)!.Id == a.Id && desk.Accounts.Vault.Has(a.Id), "An account that is here already stays as it is, signed in"); suite.Check(desk.Pref.Signatures.GetValueOrDefault(Workspace.Together + "|" + a.Id) == new SignatureDefaults("sign-one", "sign-two") && desk.Pref.Theme == "Light", "and gets the choices from the file"); var signs = await desk.Work.Drafts.SignaturesAsync(default); suite.Check(signs.Any(s => s.Id == "mine") && signs.Count == 3, "Signatures from here and from the file are together");
        string html = signs.First(s => s.Id == "sign-two").Html; suite.Check(html.Contains("Hello") && !html.Contains("script", StringComparison.OrdinalIgnoreCase) && !html.Contains("onclick") && !html.Contains("iframe"), "What a signature may not hold is taken out of it", html);
        File.WriteAllText(file, "{ no"); p = await w.OpenPreferencesAsync(Preferences.Accounts); World.Click(World.ById<Button>(p, "Accounts.KeptBring")); await World.SettleAsync(300); suite.Check(p.IsVisible && p.MessageText.StartsWith("This file isn't complete"), "A file that can't be read is said on the page", p.MessageText); p.Close();
    }
}
