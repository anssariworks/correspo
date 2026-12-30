using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>What happens to settings, accounts and signatures when a file is damaged, held by another program, or written by another version.</summary>
sealed class SafeSettingsChecks : IChecks
{
    public string Area => "Settings stay safe";
    public int Minimum => 26;
    public int Order => 67;
    const string Work = "sam@northwind.example", Word = "s3cret-pw-Kestrel";

    public async Task RunAsync(Suite s)
    {
        string documents = s.Folder("safe-documents"), lent = s.Folder("safe-lent"); var wait = KeptSettings.Wait; Lent.Sent.Clear(); Lent.Whole.Clear();
        AccountSetup.Provider = (box, _, clock) => Lent.For(box, clock, lent, Mail.Sam); AccountSetup.Probe = (_, _) => Task.FromResult<string?>(null);
        try { PracticeWorldSwitch.Personal = true; World.Prepare(); KeptSettings.Wait = TimeSpan.FromMilliseconds(200); KeptSettings.Documents = documents; await FilesAsync(s); await StartsAsync(s, documents); }
        finally { PracticeWorldSwitch.Personal = false; AccountSetup.Provider = null; AccountSetup.Probe = null; Dialog.Answer = null; KeptSettings.Documents = null; KeptSettings.Wait = wait; }
        s.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static async Task FilesAsync(Suite s)
    {
        string file = Path.Combine(s.Folder("safe-files"), "settings.json");
        new Settings { Theme = "Dark", Welcomed = true, FontSize = 14 }.Save(file);
        var node = JsonNode.Parse(File.ReadAllText(file))!.AsObject(); node["FromTheFuture"] = new JsonObject { ["Colour"] = "red" }; node["Another"] = 7; File.WriteAllText(file, node.ToJsonString());
        var read = Settings.Load(file); read.FontSize = 15; read.Clone().Save(file); var after = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        s.Check((string?)after["FromTheFuture"]?["Colour"] == "red" && (int?)after["Another"] == 7 && (double?)after["FontSize"] == 15, "a choice of a newer version stays in the file when an older one saves", after.ToJsonString()[..Math.Min(300, after.ToJsonString().Length)]);

        byte[] good = File.ReadAllBytes(file); var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); _ = Task.Run(async () => { await Task.Delay(250); held.Dispose(); });
        var patient = await Task.Run(() => Settings.Load(file)); s.Check(patient is { Theme: "Dark", FontSize: 15, Locked: false }, "a file that is held for a moment is read when it is free");
        Settings locked; using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) locked = await Task.Run(() => Settings.Load(file));
        string said = ""; try { locked.Save(file); } catch (IOException ex) { said = ex.Message; }
        s.Check(locked is { Locked: true, Welcomed: true } && said.Contains("leaves it as it is", StringComparison.Ordinal) && File.ReadAllBytes(file).SequenceEqual(good), "one that stays held is never written over with the usual settings", said);
        said = ""; try { var copy = locked.Clone(); copy.Theme = "Light"; copy.Save(file); } catch (IOException ex) { said = ex.Message; }
        s.Check(said.Length > 0 && File.ReadAllBytes(file).SequenceEqual(good), "nor by a copy of them, which is what Preferences saves", said);

        // The calendar's own file.
        string days = Path.Combine(s.Folder("safe-calendar"), "calendar.json"); new CalendarState { Remind = false }.Save(days); byte[] first = File.ReadAllBytes(days);
        CalendarState shut; using (new FileStream(days, FileMode.Open, FileAccess.Read, FileShare.None)) shut = await Task.Run(() => CalendarState.Load(days));
        said = ""; try { shut.Save(days); } catch (IOException ex) { said = ex.Message; }
        s.Check(shut.Locked && said.Length > 0 && File.ReadAllBytes(days).SequenceEqual(first), "the choices for the calendar are treated the same way", said);
        File.WriteAllText(days, "{ \"Remind\": "); CalendarState.Load(days).Save(days); s.Check(File.Exists(days + ".unreadable") && File.ReadAllText(days + ".unreadable") == "{ \"Remind\": ", "and a damaged file of the calendar is kept beside the new one");
        s.Check(Settings.Load(Path.Combine(s.Folder("safe-none"), "settings.json")) is { Welcomed: false, Locked: false }, "no file at all is a first start");

        // A name proves nothing about where the password goes.
        KeptSettings.Box Named(string host) => new("0123456789ab", MailService.Other, "a@gmx.net", "A", "a@gmx.net", false, "yahoo", new(host, 993, Security.Tls), new(host, 465, Security.Tls), null);
        string Told(KeptSettings.Box b) => KeptSettings.Describe(new("", DateTimeOffset.Now, "", "", "x", "", [], [b], [], [], null, null, null));
        s.Check(Told(Named("mail.evil.example")).Contains("mail.evil.example", StringComparison.Ordinal), "a server is named although the file claims a well known service"); var yahoo = KnownServices.All.First(k => k.Id == "yahoo");
        s.Check(!Told(Named("x") with { Incoming = yahoo.Incoming, Outgoing = yahoo.Outgoing }).Contains("on the server", StringComparison.Ordinal), "and the real servers of that service are not made a fuss of", Told(Named("x") with { Incoming = yahoo.Incoming, Outgoing = yahoo.Outgoing }));
    }

    static async Task StartsAsync(Suite s, string documents)
    {
        string profile, list; Guid draft; Border? Bar(MainWindow m) => World.ById<Decorator>(m, "StandIn") is { IsVisible: true } d ? World.All<Border>(d).FirstOrDefault() : null; string Said(MainWindow m) => Bar(m) is { } b ? string.Join(" ", World.All<TextBlock>(b).Select(t => t.Text)) : "";
        await using (var w = await World.OpenAsync(s, "safe", prefs: p => (p.Theme, p.KeepSettings) = ("Light", true)))
        {
            profile = w.Profile; var a = await AddAsync(w.Desk); await w.Main.SwitchAsync(Workspace.KindOf(a.Id)); await w.Main.Ready; await w.Desk.Work.Drafts.SaveSignatureAsync(new("mine", "Mine", "<p>Here</p>", []), default); w.Desk.Kept.Soon();
            await World.UntilAsync(() => Directory.GetFiles(documents, "*.json").Length == 1 && Read(Directory.GetFiles(documents, "*.json")[0]).Contains("\"mine\"", StringComparison.Ordinal), "the settings file");
            // ---- Windows shuts down while I write ----
            var v = await w.Main.WriteAsync("Shutdown"); draft = v.Id; await v.SaveAsync(); await v.HurryAsync(" LASTWORDS"); await Task.Delay(120); var clock = System.Diagnostics.Stopwatch.StartNew(); w.Main.Hasten();
            s.Check((await w.Desk.Work.Drafts.GetAsync(draft, default))!.Html.Contains("LASTWORDS", StringComparison.Ordinal) && clock.ElapsedMilliseconds < 4500, "when Windows shuts down, the open draft is saved at once", $"{clock.ElapsedMilliseconds} ms");
            s.Check(Settings.Load(Path.Combine(profile, "settings.json")).OpenDrafts.Values.Any(d => d.Contains(draft)), "and Correspo knows which drafts were open"); await w.Main.CloseDraftAsync(w.Main.Drafts.First(d => d.Id == draft));
        }
        string kind = Workspace.KindOf(new AccountBook(profile).All.Single().Id); list = Path.Combine(profile, "accounts", "accounts.json"); string whole = File.ReadAllText(list);

        // ---- The mailbox can't be opened ----
        string index = Directory.GetFiles(Path.Combine(profile, "accounts"), "*.db", SearchOption.AllDirectories).First(f => f.Contains("drafts", StringComparison.OrdinalIgnoreCase)); Dialog.Answer = (_, _) => 1;
        var held = new FileStream(index, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _ = Task.Run(async () => { await Task.Delay(900); held.Dispose(); }); var (main, start) = await WelcomeChecks.FirstAsync(profile, "Light"); await start; await main.Ready;
        s.Check(main.Desk.Work.Kind == kind && Bar(main) == null, "a file that is held for a second doesn't keep the mailbox closed", main.StatusText); await EndAsync(main);

        held = new FileStream(index, FileMode.Open, FileAccess.ReadWrite, FileShare.None); (main, start) = await WelcomeChecks.FirstAsync(profile, "Light"); await start; await main.Ready; await World.SettleAsync(300);
        s.Check(main.Desk.Work.Kind == Workspace.Practice && Said(main).Contains("this is the practice mailbox", StringComparison.Ordinal), "a mailbox that can't be opened is said for as long as the practice mailbox stands in for it", Said(main)); s.Equal(kind, main.Desk.Pref.Mailbox, "and stays the one that Correspo opens");
        await World.ShotAsync(main, Path.Combine(s.Evidence, "stand-in.png")); held.Dispose(); main.Desk.SavePreferences(); s.Equal(kind, Settings.Load(Path.Combine(profile, "settings.json")).Mailbox, "also in the settings file");
        World.Click(World.All<Button>(Bar(main)!).First(b => World.All<TextBlock>(b).Any(t => t.Text == "Open my mailbox"))); await World.UntilAsync(() => main.Desk.Work.Kind == kind, "my mailbox", 20); await main.Ready; await World.SettleAsync(200); s.Check(Bar(main) == null, "one click opens it, and the line is gone"); await EndAsync(main);

        // ---- The settings are held, or damaged ----
        string settings = Path.Combine(profile, "settings.json"); byte[] mine = File.ReadAllBytes(settings); held = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None); (main, start) = await WelcomeChecks.FirstAsync(profile, "Light"); held.Dispose(); await start; await main.Ready; await World.SettleAsync(300);
        s.Check(main.Desk.Pref.Locked && main.Desk.Work.Kind != Workspace.Practice, "while the settings can't be read, Correspo still opens the person's own mailbox", main.Desk.Work.Kind);
        var chosen = main.Desk.Pref.Clone(); chosen.Theme = "Dark"; main.Desk.ApplyPreferences(chosen); await World.SettleAsync(500); await EndAsync(main); s.Check(File.ReadAllBytes(settings).SequenceEqual(mine), "and nothing done in that window is written over them");
        File.WriteAllBytes(settings, mine[..(mine.Length / 2)]); (main, start) = await WelcomeChecks.FirstAsync(profile, "Light"); await start; await main.Ready; await World.SettleAsync(300);
        s.Check(main.Desk.Work.Kind != Workspace.Practice && File.ReadAllBytes(settings + ".unreadable").SequenceEqual(mine[..(mine.Length / 2)]), "with damaged settings too, and the damaged file is kept", main.Desk.Work.Kind); await EndAsync(main); File.WriteAllBytes(settings, mine);

        // ---- The list of accounts is damaged ----
        string[] Offers(MainWindow m) => [.. World.All<Button>(Bar(m)!).Select(b => string.Join(" ", World.All<TextBlock>(b).Select(t => t.Text))).Where(t => t.Length > 0)];
        File.WriteAllText(list, whole[..(whole.Length / 2)]); KeptSettings.Documents = s.Folder("safe-nothing"); (main, start) = await WelcomeChecks.FirstAsync(profile, "Light"); await start; await main.Ready; await World.SettleAsync(300);
        s.Equal("Accounts", string.Join(", ", Offers(main)), "without a settings file, a damaged list of accounts leads to the accounts and nowhere else"); await World.ShotAsync(main, Path.Combine(s.Evidence, "stand-in-no-file.png")); await EndAsync(main); KeptSettings.Documents = documents;
        File.WriteAllText(list, whole[..(whole.Length / 2)]); (main, start) = await WelcomeChecks.FirstAsync(profile, "Dark"); await start; await main.Ready; await World.SettleAsync(300);
        s.Check(main.Desk.Work.Kind == Workspace.Practice && Said(main).Contains("can't read its list of accounts", StringComparison.Ordinal), "a damaged list of accounts is said at the start", Said(main)); s.Equal("Bring my settings back, Accounts", string.Join(", ", Offers(main)), "and with a settings file, that is offered first"); s.Equal(kind, main.Desk.Pref.Mailbox, "and the mailbox is not forgotten");
        await World.ShotAsync(main, Path.Combine(s.Evidence, "stand-in-dark.png")); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; World.Click(World.All<Button>(Bar(main)!).First(b => World.All<TextBlock>(b).Any(t => t.Text == "Bring my settings back")));
        await World.UntilAsync(() => main.Desk.Work.Kind != Workspace.Practice, "the settings to be back", 20); await main.Ready; await World.SettleAsync(300); var one = main.Desk.Accounts.All.Single();
        s.Check(Dialog.Asked.Count > 0 && one.Address == Work && Workspace.KindOf(one.Id) == kind && Bar(main) == null, "one click brings the account back from the settings file", Dialog.Asked.FirstOrDefault()); s.Check(File.Exists(list + ".unreadable") && main.Desk.Accounts.Vault.Has(one.Id), "the damaged list is kept, and the password is still there");
        s.Check((await main.Desk.Work.Drafts.GetAsync(draft, default))?.Html.Contains("LASTWORDS", StringComparison.Ordinal) == true, "and so is everything I wrote");

        // ---- Signatures I changed in the meantime ----
        var desk = main.Desk; await desk.Work.Drafts.SaveSignatureAsync(new("mine", "Mine", "<p>Changed here</p>", []), default); var kept = await KeptSettings.ReadAsync(Directory.GetFiles(documents, "*.json").First()); kept = kept with { Signatures = [new("mine", "Mine", "<p>Here</p>", null)] };
        for (int i = 0; i < 2; i++) { await desk.Kept.BringAsync(kept); await desk.Kept.TakeInAsync(desk.Work); } var signs = await desk.Work.Drafts.SignaturesAsync(default);
        s.Check(signs.Count == 2 && signs.First(x => x.Id == "mine").Html.Contains("Changed here", StringComparison.Ordinal) && signs.Any(x => x.Name == "Mine (from the file)" && x.Html.Contains(">Here<", StringComparison.Ordinal)), "a signature I changed here stays, and the one from the file stands beside it, once", string.Join(" | ", signs.Select(x => x.Name + ": " + x.Html)));
        await EndAsync(main);
    }
    static string Read(string file) { for (int i = 0; ; i++) try { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(f, Encoding.UTF8); return r.ReadToEnd(); } catch (IOException) when (i < 20) { Thread.Sleep(20); } }
    static Task<MailAccount> AddAsync(Desk desk) { var usual = MailServices.Servers(Work, MailService.Other); return new AccountSetup(desk).PasswordAsync(MailService.Other, Work, "Sam Haddad", Work, Word, usual.Incoming, usual.Outgoing, null, default); }
    static async Task EndAsync(MainWindow main) { bool gone = false; main.Closed += (_, _) => gone = true; main.Close(); await World.UntilAsync(() => gone, "the window to close", 20); await World.SettleAsync(400); }
}
