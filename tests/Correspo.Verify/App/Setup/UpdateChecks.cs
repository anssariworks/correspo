using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Correspo.Shell;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Correspo.Verify;

/// <summary>A place where releases are published, inside this process. It counts who asks and can be out of reach or hand over a damaged file.</summary>
sealed class ReleasePage : IUpdateSource
{
    public string? Newest; public bool Away, Damaged; public int Asked, Fetched; public TaskCompletionSource? Slow;
    readonly byte[] package = Package();
    static byte[] Package()
    {
        using var s = new MemoryStream();
        using (var zip = new ZipArchive(s, ZipArchiveMode.Create, true)) using (var w = new StreamWriter(zip.CreateEntry("CorrespoTest.nuspec").Open()))
            w.Write("""<?xml version="1.0"?><package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"><metadata><id>CorrespoTest</id><version>9.1.0</version><title>Correspo</title><channel>win</channel><mainExe>Correspo.exe</mainExe></metadata></package>""");
        return s.ToArray();
    }
    public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId, VelopackAsset? latest)
    {
        Asked++; if (Away) throw new HttpRequestException("no such host");
        return Task.FromResult(new VelopackAssetFeed { Assets = Newest == null ? [] : [new() { PackageId = "CorrespoTest", Version = SemanticVersion.Parse(Newest), Type = VelopackAssetType.Full, FileName = $"CorrespoTest-{Newest}-full.nupkg", Size = package.Length, SHA1 = Convert.ToHexString(SHA1.HashData(package)), SHA256 = Convert.ToHexString(SHA256.HashData(package)) }] });
    }
    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset entry, string file, Action<int> progress, CancellationToken cancel)
    {
        Fetched++; progress(40); if (Slow != null) await Slow.Task;
        var bytes = package.ToArray(); if (Damaged) bytes[^30] ^= 1;
        await File.WriteAllBytesAsync(file, bytes, cancel); progress(100);
    }
}

/// <summary>Finding, fetching and starting a newer version, with the updater's own code behind it and nothing published anywhere.</summary>
sealed class UpdateChecks : IChecks
{
    public string Area => "Updates";
    public int Minimum => 39;
    sealed class Portable(string packages) : TestVelopackLocator("CorrespoTest", "9.0.0", packages, null) { public override bool IsPortable => true; }
    sealed class Loose(string packages) : TestVelopackLocator("CorrespoTest", "9.0.0", packages, null) { public override SemanticVersion? CurrentlyInstalledVersion => null; }

    public async Task RunAsync(Suite suite)
    {
        World.Prepare();
        Where(suite); await AskingAsync(suite); await LookingAsync(suite); await WindowAsync(suite);
        suite.Check(World.Unhandled.Count == 0, "no unhandled exceptions", World.Unhandled.FirstOrDefault()?.ToString());
    }

    static void Where(Suite suite)
    {
        suite.Equal("", Updates.Feed, "nothing is published yet, so the program knows no feed");
        suite.Check(Updates.Source("https://github.com/northline-example/correspo") is GithubSource, "a page on GitHub is taken as the feed");
        var wrong = new[] { "", "http://github.com/a/b", "https://github.com.cove.example/a/b", "https://cove.example/correspo", "https://github.com:8443/a/b", "ftp://github.com/a/b", "github.com/a/b" };
        suite.Equal("", string.Join(", ", wrong.Where(w => Updates.Source(w) != null)), "and nothing else is, least of all without encryption");
        string root = Path.Combine(suite.Folder("place"), "CorrespoMail");
        suite.Check(Updates.Endangers(root, root) && Updates.Endangers(Path.Combine(root, "current", "mail"), root + "\\") && Updates.Endangers(Path.Combine(root.ToUpperInvariant(), "..", "correspomail", "x"), root), "mail may not be kept in the folder an update replaces");
        suite.Check(!Updates.Endangers(Path.Combine(Path.GetDirectoryName(root)!, "Correspo"), root) && !Updates.Endangers(root + "2", root) && !Updates.Endangers(root, null), "but anywhere else, and a copy nobody installed has no such folder");
        string script = File.ReadAllText(Path.Combine(ProgramFileChecks.Source, "Build.ps1"));
        var id = System.Text.RegularExpressions.Regex.Match(script, @"\$packId='(\w+)'").Groups[1].Value;
        suite.Check(id.Length > 0 && !Updates.Endangers(StartOptions.DefaultProfile, Path.Combine(Path.GetDirectoryName(StartOptions.DefaultProfile)!, id)), "the installer's own folder is not the one mail is kept in", id);
        suite.Check(!Updates.FromStore, "a copy that didn't come from the Store knows it");
        suite.Check(!Updates.Packed && Updates.Root == null && !Updates.Install(), "a copy that nobody installed has nothing to put in place at its start");
    }

    /// <summary>What GitHub would be asked, written down instead of sent.</summary>
    sealed class Wire : IFileDownloader
    {
        public readonly List<string> Asked = [];
        string Note(string url, IDictionary<string, string>? headers) { Asked.Add(url + string.Concat((headers ?? new Dictionary<string, string>()).Select(h => $" [{h.Key}: {h.Value}]"))); return url; }
        public Task DownloadFile(string url, string file, Action<int> progress, IDictionary<string, string>? headers, double timeout, CancellationToken cancel) { Note(url, headers); throw new HttpRequestException("not here"); }
        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) { Note(url, headers); return Task.FromResult(System.Text.Encoding.UTF8.GetBytes("""{"Assets":[{"PackageId":"CorrespoTest","Version":"9.1.0","Type":"Full","FileName":"CorrespoTest-9.1.0-full.nupkg","SHA1":"00","SHA256":"00","Size":9}]}""")); }
        public Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout) { Note(url, headers); return Task.FromResult("""[{"name":"9.1.0","prerelease":false,"published_at":"2026-12-25T00:00:00Z","assets":[{"url":"https://api.github.com/a/1","browser_download_url":"https://github.com/northline-example/correspo/releases/download/9.1.0/releases.win.json","name":"releases.win.json","content_type":"application/json"},{"url":"https://api.github.com/a/2","browser_download_url":"https://github.com/northline-example/correspo/releases/download/9.1.0/CorrespoTest-9.1.0-full.nupkg","name":"CorrespoTest-9.1.0-full.nupkg","content_type":"application/zip"}]}]"""); }
    }
    /// <summary>The privacy policy says what an update check tells. This is the whole of it.</summary>
    static async Task AskingAsync(Suite suite)
    {
        var wire = new Wire(); var u = new Updates(new ShiftedClock(), () => true, _ => { }, new GithubSource("https://github.com/northline-example/correspo", null, false, wire), new TestVelopackLocator("CorrespoTest", "9.0.0", suite.Folder("packages"), null)); await u.LookAsync();
        string all = string.Join("\n", wire.Asked); suite.Check(wire.Asked.Count >= 3 && wire.Asked.All(a => a.StartsWith("https://api.github.com/", StringComparison.Ordinal) || a.StartsWith("https://github.com/northline-example/correspo/", StringComparison.Ordinal)), "GitHub alone is asked, and only over an encrypted connection", all);
        suite.Check(!all.Contains('@') && !all.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && !all.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(all, "[0-9a-f]{8}-[0-9a-f]{4}|9\\.0\\.0|Authorization", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "and hears nothing about the person, this PC or the version in use", all);
    }

    static async Task LookingAsync(Suite suite)
    {
        var clock = new ShiftedClock(); var page = new ReleasePage(); bool on = true; var noted = new List<Exception>(); string packages = suite.Folder("packages");
        Updates Make(IVelopackLocator? place = null) => new(clock, () => on, noted.Add, page, place ?? new TestVelopackLocator("CorrespoTest", "9.0.0", packages, null));
        var none = new Updates(clock, () => true, noted.Add, null); await none.TickAsync(); await none.LookAsync();
        suite.Check(none is { Stage: UpdateStage.Unpublished, Works: false, Text: "Updates begin once Correspo is published." }, "without a feed Correspo says that updates begin later", none.Text);
        foreach (var (place, name) in new (IVelopackLocator, string)[] { (new Loose(packages), "a copy from a folder"), (new Portable(packages), "the portable package") })
        {
            var hand = Make(place); await hand.TickAsync(); await hand.LookAsync();
            suite.Check(hand is { Stage: UpdateStage.ByHand, Works: false, Text: "This copy is updated by hand." } && page.Asked == 0, name + " is updated by hand and asks nobody", $"{hand.Text} {page.Asked}");
        }
        var u = Make(); suite.Check(u is { Stage: UpdateStage.Unasked, Works: true }, "an installed copy can update itself");
        await u.TickAsync(); suite.Check(page.Asked == 1 && u.Stage == UpdateStage.Current && u.Text.StartsWith("Correspo is up to date.", StringComparison.Ordinal), "it looks after the start and says that it is up to date", $"{page.Asked} {u.Text}");
        string full = u.Text; DayClock.Use(Hours.Twelve); string half = u.Text; DayClock.Use(Hours.TwentyFour); suite.Check(HourKit.Right(full, Hours.TwentyFour) && !HourKit.Wrong(full, Hours.TwentyFour) && HourKit.Right(half, Hours.Twelve) && !HourKit.Wrong(half, Hours.Twelve), "the time of the last look is said on the clock that is chosen now", $"{full} {half}");
        clock.Advance(TimeSpan.FromHours(23)); await u.TickAsync(); int early = page.Asked; clock.Advance(TimeSpan.FromHours(2)); await u.TickAsync();
        suite.Check(early == 1 && page.Asked == 2, "and again a day later, not sooner", $"{early}, {page.Asked}");
        clock.Advance(TimeSpan.FromDays(-400)); await u.TickAsync(); suite.Equal(3, page.Asked, "a clock that was set back doesn't stop it");
        on = false; clock.Advance(TimeSpan.FromDays(30)); await u.TickAsync(); suite.Equal(3, page.Asked, "switched off, it never looks by itself");
        await u.LookAsync(); suite.Equal(4, page.Asked, "but it does when somebody asks"); on = true;
        page.Away = true; await u.LookAsync(); suite.Check(u.Stage == UpdateStage.Failed && u.Text == "Correspo could not look for a newer version. Try again later." && noted.Count == 0, "being offline is said on the page and stays out of the log", u.Text);
        await u.TickAsync(); early = page.Asked; clock.Advance(TimeSpan.FromMinutes(61)); page.Away = false; await u.TickAsync(); suite.Check(early == 5 && page.Asked == 6 && u.Stage == UpdateStage.Current, "it tries again after an hour", $"{early}, {page.Asked}");
        page.Newest = "8.9.0"; await u.LookAsync(); suite.Check(u.Stage == UpdateStage.Current && page.Fetched == 0, "an older version is never taken", u.Text);

        page.Newest = "9.1.0"; page.Damaged = true; await u.LookAsync();
        suite.Check(u.Stage == UpdateStage.Failed && u.Text == "The download was damaged, so Correspo did not use it. Try again later." && u.Version == "", "a file that doesn't match its checksum is refused", $"{u.Text} {string.Join(" | ", noted.Select(n => n.GetType().Name))}");
        suite.Check(!Directory.EnumerateFiles(packages, "*.nupkg").Any() && Make().Stage == UpdateStage.Unasked, "and none of it waits for the next start", string.Join(", ", Directory.EnumerateFiles(packages).Select(Path.GetFileName)));
        page.Damaged = false; page.Slow = new(); var seen = new List<string>(); u.Changed += () => seen.Add(u.Text); var look = u.LookAsync(); await World.UntilAsync(() => u.Text.Contains('%'), "the download");
        int asked = page.Asked; var second = u.LookAsync(); suite.Check(u.Stage == UpdateStage.Fetching && u.Text == "Correspo 9.1.0 is downloading: 40%." && page.Asked == asked && second == look, "a download shows how far it is, and a second look joins it", u.Text);
        page.Slow.SetResult(); await look; await World.SettleAsync(60);
        suite.Check(u.Stage == UpdateStage.Ready && u.Text == "Correspo 9.1.0 is ready. It starts the next time you open Correspo.", "then the newer version is ready", u.Text);
        suite.Check(seen[0] == "Looking for a newer version…" && Make() is { Stage: UpdateStage.Ready, Version: "9.1.0" }, "and still is after a start that couldn't use it", string.Join(" | ", seen));
        asked = page.Asked; clock.Advance(TimeSpan.FromDays(3)); await u.TickAsync(); suite.Equal(asked, page.Asked, "nothing more is fetched before it has been used");
    }

    static async Task WindowAsync(Suite suite)
    {
        string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "updates", prefs: p => { p.Theme = "Light"; p.HoldSeconds = 60; });
        var p = await w.OpenPreferencesAsync("About"); await World.SettleAsync(100);
        string Said() => World.ById<TextBlock>(p, "About.Updates").Text; bool There(string id) => World.All<ButtonBase>(p).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id && b.IsVisible);
        suite.Check(Said() == "Updates begin once Correspo is published." && !There("About.Check") && !There("About.Restart") && !There("About.Auto"), "before anything is published the page only says so", Said());
        await p.CloseAsync("Cancel");

        var page = new ReleasePage(); w.Desk.Updates = new(w.Clock, () => w.Desk.Pref.AutoUpdates, w.Desk.Record, page, new TestVelopackLocator("CorrespoTest", "9.0.0", suite.Folder("packages"), null));
        p = await w.OpenPreferencesAsync("About"); await World.SettleAsync(100);
        suite.Check(There("About.Check") && There("About.Auto") && !There("About.Restart") && World.ById<CheckBox>(p, "About.Auto").IsChecked == true, "an installed copy offers to look, and does it by itself unless told otherwise");
        World.Click(World.ById<Button>(p, "About.Check")); await World.UntilAsync(() => w.Desk.Updates.Stage == UpdateStage.Current, "the look"); suite.Check(Said().StartsWith("Correspo is up to date.", StringComparison.Ordinal), "Check now looks at once", Said());
        await World.ShotAsync(p, Shot("updates-current-light"));
        PreferencesDriver.Pick(p, "About.Auto"); await p.CloseAsync("Save"); suite.Check(!w.Desk.Pref.AutoUpdates && !Settings.Load(w.Settings()).AutoUpdates, "the switch is saved with the other preferences");
        int asked = page.Asked; w.Clock.Advance(TimeSpan.FromDays(9)); await w.Desk.Updates.TickAsync(); suite.Equal(asked, page.Asked, "and then nobody is asked"); w.Desk.Pref.AutoUpdates = true; w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle();

        p = await w.OpenPreferencesAsync("About"); page.Newest = "9.1.0"; page.Slow = new(); World.Click(World.ById<Button>(p, "About.Check")); await World.UntilAsync(() => Said().Contains('%'), "the download");
        suite.Check(!World.ById<Button>(p, "About.Check").IsEnabled, "while it downloads there is nothing to press", Said()); page.Slow.SetResult(); await World.UntilAsync(() => w.Desk.Updates.Stage == UpdateStage.Ready, "the newer version"); await World.SettleAsync(60);
        suite.Check(Said().StartsWith("Correspo 9.1.0 is ready.", StringComparison.Ordinal) && There("About.Restart") && !There("About.Check"), "a version that is ready can be started now", Said());
        await World.ShotAsync(p, Shot("updates-ready-dark"));

        var started = new List<string>(); Updates.HandedOver = a => { started.Add(a.Version.ToString()); return true; };
        try
        {
            var c = await w.Main.WriteAsync("On its way"); var id = c.Id; World.Click(c.SendButton); await World.UntilAsync(() => w.State(id) == DraftState.Queued, "the pause before sending");
            World.Click(World.ById<Button>(p, "About.Restart")); await World.UntilAsync(() => Said().StartsWith("A message", StringComparison.Ordinal), "the answer");
            suite.Check(Said() == "A message is still on its way. Restart once it has gone." && started.Count == 0 && w.Main.IsVisible && World.ById<Button>(p, "About.Restart").IsEnabled, "with mail on its way Correspo doesn't restart, and says why", Said());
            await World.ShotAsync(p, Shot("updates-refused-dark"));
            await w.Desk.DiscardAsync(id); await World.UntilAsync(() => !MainWindow.OnItsWay(w.Desk.Work).Any(), "the Outbox to be empty"); c = await w.Main.WriteAsync("Written until the last moment"); id = c.Id;
            bool closed = false; w.Main.Closed += (_, _) => closed = true; string profile = w.Profile;
            World.Click(World.ById<Button>(p, "About.Restart")); await World.UntilAsync(() => closed, "the window to close");
            suite.Check(started is ["9.1.0"], "Restart now hands over to the updater once", string.Join(", ", started));
            await using var again = await Workspace.OpenAsync(profile, Workspace.Practice, w.Clock);
            suite.Equal("Written until the last moment", (await again.Drafts.GetAsync(id, default))?.Subject ?? "", "after the draft was saved");
        }
        finally { Updates.HandedOver = null; }
    }
}
