using System.Diagnostics;
using System.Reflection;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace Correspo.Shell;

public enum UpdateStage { Unpublished, ByHand, Unasked, Looking, Current, Fetching, Ready, Failed }

/// <summary>
/// Newer versions of an installed Correspo. They are found, fetched and verified in the background, and take their place only when Correspo starts or the person asks for it.
/// A copy that runs from a folder of its own is never touched, and without a feed nobody is asked.
/// </summary>
public sealed class Updates
{
    static readonly TimeSpan day = TimeSpan.FromDays(1), soon = TimeSpan.FromHours(1);
    /// <summary>Where releases are published. Written into the program when it is built, and empty until there is such a place.</summary>
    internal static readonly string Feed = typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateFeed")?.Value ?? "";
    /// <summary>The updater has just started this copy. If its work failed, trying again at once would never end.</summary>
    internal static bool Returned;
    /// <summary>What the next start has to be told: the data folder, when it isn't the usual one.</summary>
    internal static string[] Again = [];

    readonly TimeProvider clock;
    readonly Func<bool> automatic;
    readonly Action<Exception> record;
    readonly UpdateManager? manager;
    readonly string packages = "";
    VelopackAsset? next;
    Task job = Task.CompletedTask;
    DateTimeOffset looked, due;

    public UpdateStage Stage { get; private set; }
    /// <summary>The newer version, once one was found.</summary>
    public string Version => next?.Version.ToString() ?? "";
    /// <summary>What is so right now, in one sentence.</summary>
    public string Text => Stage == UpdateStage.Current ? $"Correspo is up to date. Last look: {When.Long(looked)}." : text;
    string text = "";
    public bool Works => manager != null;
    /// <summary>Raised on the UI thread.</summary>
    public event Action? Changed;

    /// <param name="automatic">Whether the person wants Correspo to look by itself.</param>
    public Updates(TimeProvider clock, Func<bool> automatic, Action<Exception> record) : this(clock, automatic, record, Source(Feed)) { }
    internal Updates(TimeProvider clock, Func<bool> automatic, Action<Exception> record, IUpdateSource? source, IVelopackLocator? place = null)
    {
        this.clock = clock; this.automatic = automatic; this.record = record;
        if (FromStore) { Now(UpdateStage.ByHand, "Newer versions come through the Microsoft Store."); return; }
        if (source == null) { Now(UpdateStage.Unpublished, "Updates begin once Correspo is published."); return; }
        if (Installed(source, place) is not { } found) { Now(UpdateStage.ByHand, "This copy is updated by hand."); return; }
        manager = found; packages = (place ?? VelopackLocator.Current).PackagesDir ?? "";
        if ((next = manager.UpdatePendingRestart) != null) Now(UpdateStage.Ready, Waiting); else Now(UpdateStage.Unasked, "Correspo has not looked for a newer version yet.");
    }
    /// <summary>Only a page on GitHub, and only over an encrypted connection.</summary>
    internal static IUpdateSource? Source(string feed)
    {
#if CHECKS
        if (Path.IsPathRooted(feed)) return new SimpleFileSource(new(feed));
#endif
        return Uri.TryCreate(feed, UriKind.Absolute, out var at) && at is { Scheme: "https", Host: "github.com", IsDefaultPort: true } ? new GithubSource(feed, null, false) : null;
    }
    /// <summary>Whether Windows runs this copy as a package, as it comes from the Microsoft Store. The Store brings newer versions then, and nothing else may.</summary>
#if CHECKS
    internal static bool FromStore = InPackage();
#else
    internal static readonly bool FromStore = InPackage();
#endif
    static bool InPackage() { const int none = 15700; uint length = 0; return GetCurrentPackageFullName(ref length, null) != none; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref uint length, char[]? name);
    /// <summary>The installer's own note lies beside the program.</summary>
    internal static readonly bool Packed = File.Exists(Path.Combine(AppContext.BaseDirectory, "sq.version"));
    static UpdateManager? Installed(IUpdateSource source, IVelopackLocator? place = null) => (Packed || place != null) && new UpdateManager(source, null, place) is { IsInstalled: true, IsPortable: false } m ? m : null;

    // ---- Looking and fetching ----------------------------------------------------------------------------------------

    /// <summary>Looks shortly after the start, when the mailbox has had its turn, and then once a day.</summary>
    public void Start()
    {
        if (manager == null) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) => { timer.Interval = TimeSpan.FromMinutes(30); _ = TickAsync(); };
        timer.Start();
    }
    /// <remarks>A clock that was set back must not put the next look off for longer than a day.</remarks>
    internal Task TickAsync() => automatic() && clock.GetUtcNow() is var now && (now >= due || due - now > day) ? LookAsync() : Task.CompletedTask;
    /// <summary>One look at a time. A version that is ready stays the one to start next, so nothing more is fetched before that.</summary>
    public Task LookAsync() => manager == null || Stage == UpdateStage.Ready || !job.IsCompleted ? job : job = LookAsync(manager);
    async Task LookAsync(UpdateManager from)
    {
        Now(UpdateStage.Looking, "Looking for a newer version…");
        try
        {
            var found = await Task.Run(from.CheckForUpdatesAsync);
            looked = clock.GetUtcNow(); due = looked + day; next = found?.TargetFullRelease;
            if (found == null) { Now(UpdateStage.Current); return; }
            var percent = new Progress<int>(p => { if (Stage == UpdateStage.Fetching) Now(UpdateStage.Fetching, $"Correspo {Version} is downloading: {p}%."); });
            Now(UpdateStage.Fetching, $"Correspo {Version} is downloading.");
            // A file of that name that is there already would be taken as it is. It was not good enough to be ready, so it is fetched anew.
            File.Delete(Path.Combine(packages, next!.FileName));
            await Task.Run(() => from.DownloadUpdatesAsync(found, ((IProgress<int>)percent).Report));
            Now(UpdateStage.Ready, Waiting);
        }
        catch (Exception ex)
        {
            due = clock.GetUtcNow() + soon; next = null;
            // Being offline is no fault of the program and stays out of its log.
            if (ex is not (System.Net.Http.HttpRequestException or OperationCanceledException)) record(ex);
            Now(UpdateStage.Failed, ex is ChecksumFailedException ? "The download was damaged, so Correspo did not use it. Try again later." : "Correspo could not look for a newer version. Try again later.");
        }
    }
    string Waiting => $"Correspo {Version} is ready. It starts the next time you open Correspo.";
    void Now(UpdateStage stage, string words = "") { Stage = stage; text = words; Changed?.Invoke(); }

    // ---- Putting it in place -----------------------------------------------------------------------------------------

    /// <summary>At the start, before any window: hands over to the updater when a newer version waits, and says so. It ends every running copy, so this happens only when there is none.</summary>
    internal static bool Install()
    {
        if (Source(Feed) is not { } source || Installed(source) is not { UpdatePendingRestart: { } asset } found) return false;
        if (Returned)
        {
            // It was tried a moment ago and is still waiting, so it can't be used. Without it, a good copy is fetched instead.
            try { File.Delete(Path.Combine(VelopackLocator.Current.PackagesDir!, asset.FileName)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.GetType()); }
            return false;
        }
        return Alone() && Go(found, asset, _ => { });
    }
    /// <summary>Saves everything, closes and starts the newer version. The answer says why Correspo stays, and is empty when it doesn't or when the person chose to stay.</summary>
    internal async Task<string> RestartAsync(MainWindow main)
    {
        if (manager == null || next is not { } asset) return "";
        if (main.Desk.Connected && MainWindow.OnItsWay(main.Desk.Work).Any(p => !p.Scheduled)) return "A message is still on its way. Restart once it has gone.";
        if (!Alone()) return "Correspo is open a second time with another data folder. Close that one first.";
        if (!await main.CloseAsync()) return "";
        if (!Go(manager, asset, record)) MessageBox.Show("Correspo could not start again by itself. Your drafts are saved. Open it once more.", "Correspo");
        main.Close(); return "";
    }
#if CHECKS
    internal static Func<VelopackAsset, bool>? HandedOver;
#endif
    static bool Go(UpdateManager from, VelopackAsset asset, Action<Exception> record)
    {
#if CHECKS
        if (HandedOver != null) return HandedOver(asset);
#endif
        try { from.WaitExitThenApplyUpdates(asset, silent: false, restart: true, Again); return true; }
        catch (Exception ex) { record(ex); return false; }
    }
    /// <summary>No other Correspo runs from this folder, for example one with a data folder of its own.</summary>
    static bool Alone()
    {
#if CHECKS
        if (HandedOver != null) return true; // other checks run from the same folder at the same time
#endif
        int others = 0;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)))
            using (p)
                // Another person's Correspo can't be looked into, and it isn't this one either: each installs a copy of their own.
                try { if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) others++; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Debug.WriteLine(ex.GetType()); }
        return others == 0;
    }
    /// <summary>The folder that belongs to the installer. Null for a copy that nobody installed.</summary>
    internal static string? Root => Packed && VelopackLocator.Current is { CurrentlyInstalledVersion: not null } here ? here.IsPortable ? here.AppContentDir : here.RootAppDir : null;
    /// <summary>An update replaces the program's folder whole, and removing Correspo deletes it. Mail kept in there would go with it.</summary>
    internal static bool Endangers(string profile, string? root)
    {
        static string Whole(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return root != null && Whole(profile).StartsWith(Whole(root), StringComparison.OrdinalIgnoreCase);
    }
}
