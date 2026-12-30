using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Correspo.Verify;

/// <summary>One area of the suite. Discovered by reflection, so a new class can't be forgotten in a list.</summary>
public interface IChecks
{
    string Area { get; }
    /// <summary>Fewer recorded outcomes than this fails the run. Raise it as checks are added.</summary>
    int Minimum { get; }
    TimeSpan Limit => TimeSpan.FromMinutes(3);
    int Order => 100;
    /// <summary>Measures speed or memory, so nothing else may run beside it.</summary>
    bool Alone => Area.Contains("performance", StringComparison.OrdinalIgnoreCase);
    Task RunAsync(Suite suite);
}

public sealed record Outcome(string Area, string Id, string State, string? Detail, double Ms);

public sealed class Suite(string workspace, string evidence)
{
    readonly List<Outcome> outcomes = [];
    readonly Dictionary<string, string> metrics = [];
    readonly HashSet<string> ids = [];
    readonly Stopwatch since = Stopwatch.StartNew();
    string area = "";
    public IReadOnlyList<Outcome> Outcomes { get { lock (outcomes) return outcomes.ToArray(); } }
    public IReadOnlyDictionary<string, string> Metrics => metrics;
    public string Evidence => evidence;

    /// <summary>A fresh disposable directory for one test world.</summary>
    public string Folder(string name)
    {
        var path = Path.Combine(workspace, name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }
    internal void Begin(string name) { area = name; since.Restart(); }

    /// <summary>Records one distinct outcome. Ids are unique, so repeating a check can't inflate the count.</summary>
    public void Check(bool ok, string id, string? detail = null)
    {
        lock (outcomes)
        {
            if (!ids.Add(area + "/" + id)) { outcomes.Add(new(area, id, "FAIL", "Duplicate check id", 0)); return; }
            outcomes.Add(new(area, id, ok ? "PASS" : "FAIL", detail, since.Elapsed.TotalMilliseconds));
            since.Restart();
        }
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {area} · {id}{(!ok && detail != null ? "  — " + detail : "")}");
    }
    public void Equal<T>(T expected, T actual, string id) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), id, $"expected «{Clip(expected)}», got «{Clip(actual)}»");
    static string Clip(object? value) => value?.ToString() is { } s ? s.Length > 300 ? s[..300] + "…" : s : "null";

    /// <summary>For something that can't run on this machine. Reported separately and never counted as a pass.</summary>
    public void Untested(string id, string why)
    {
        lock (outcomes) outcomes.Add(new(area, id, "UNTESTED", why, 0));
        Console.WriteLine($"UNTESTED  {area} · {id}  — {why}");
    }
    public void Metric(string name, string value)
    {
        lock (outcomes) metrics[area + " · " + name] = value;
        Console.WriteLine($"METRIC  {area} · {name} = {value}");
    }
    /// <summary>A PC that is short of memory can be several times slower. Waiting longer costs nothing where the thing happens, and what has to be quick is timed by checks of its own.</summary>
    public const double Patience = 3;
    public async Task Until(Func<bool> done, string what, double seconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds * Patience) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(8);
        }
    }

    static readonly List<string> unheard = [], hidden = [], late = [];
    /// <summary>What went wrong while a test world was put away. Said beside the reason a check stopped, never in its place.</summary>
    internal static void Late(string what) { lock (late) late.Add(what); }
    /// <summary>A button that nobody can see was pressed. A person couldn't have done that, so the check proves less than it says.</summary>
    internal static void Hidden(string button, string by) { button += " by " + by; lock (hidden) if (!hidden.Contains(button)) hidden.Add(button); }
    internal static void Listen() => TaskScheduler.UnobservedTaskException += (_, e) => { lock (unheard) foreach (var ex in e.Exception.InnerExceptions) unheard.Add(ex.GetType().Name + ": " + ex.Message + " " + string.Join(" < ", (ex.StackTrace ?? "").Split('\n').Where(l => l.Contains("Correspo", StringComparison.Ordinal)).Take(5).Select(l => l.Trim()))); };
    /// <summary>What went wrong without any check noticing: errors that nobody waited for, and buttons pressed that weren't there to be pressed.</summary>
    void Overlooked(string area)
    {
        // An error that nobody waits for is only told when its task is cleared away.
        for (int i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Say(unheard, "no error goes unheard"); Say(hidden, "only buttons that can be seen are pressed"); Say(late, "everything closes at the end");
        void Say(List<string> what, string id)
        {
            string detail; lock (what) { if (what.Count == 0) return; detail = $"{what.Count}: {string.Join("; ", what.Distinct().Take(12))}"; what.Clear(); }
            lock (outcomes) outcomes.Add(new(area, id, "FAIL", detail, 0)); Console.WriteLine($"FAIL  {area} · {id}  — {detail}");
        }
    }

    internal async Task<int> RunAsync(IReadOnlyList<IChecks> areas)
    {
        var total = Stopwatch.StartNew();
        foreach (var item in areas)
        {
            Begin(item.Area);
            int before = Outcomes.Count;
            try { await item.RunAsync(this).WaitAsync(item.Limit); }
            catch (Exception ex)
            {
                lock (outcomes) outcomes.Add(new(item.Area, "completes", "FAIL", ex.ToString(), 0));
                Console.WriteLine($"FAIL  {item.Area} · stopped early — {ex}");
            }
            Overlooked(item.Area);
            int counted = Outcomes.Skip(before).Count(o => o.State != "UNTESTED");
            if (counted < item.Minimum)
            {
                lock (outcomes) outcomes.Add(new(item.Area, "runs every check", "FAIL", $"{counted} of at least {item.Minimum} checks ran", 0));
                Console.WriteLine($"FAIL  {item.Area} · only {counted} of at least {item.Minimum} checks ran");
            }
        }
        var all = Outcomes;
        int passed = all.Count(o => o.State == "PASS"), failed = all.Count(o => o.State == "FAIL"), untested = all.Count(o => o.State == "UNTESTED");
        Directory.CreateDirectory(evidence);
        var log = new StringBuilder();
        foreach (var o in all) log.AppendLine($"{o.State}  {o.Area} · {o.Id}{(o.State != "PASS" && o.Detail != null ? "  — " + o.Detail : "")}");
        foreach (var m in metrics) log.AppendLine($"METRIC  {m.Key} = {m.Value}");
        log.AppendLine($"{passed} passed, {failed} failed, {untested} untested in {total.Elapsed.TotalSeconds:N1} s");
        await File.WriteAllTextAsync(Path.Combine(evidence, "results.txt"), log.ToString());
        await File.WriteAllTextAsync(Path.Combine(evidence, "results.json"), JsonSerializer.Serialize(new
        {
            finished = DateTimeOffset.Now, version = typeof(Suite).Assembly.GetName().Version?.ToString(3),
            architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            seconds = total.Elapsed.TotalSeconds, passed, failed, untested, metrics, outcomes = all
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"\n{passed} passed, {failed} failed, {untested} untested in {total.Elapsed.TotalSeconds:N1} s");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}

public static class Program
{
    static IChecks[] Areas() => typeof(Program).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IChecks).IsAssignableFrom(t))
        .Select(t => (IChecks)Activator.CreateInstance(t)!).OrderBy(a => a.Order).ThenBy(a => a.Area, StringComparer.Ordinal).ToArray();

    /// <summary>Verify --list | [--area NAME]... [--workspace DIR] [--evidence DIR]</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--fall", var folder, var how]) return LastWordsChecks.Fall(folder, how);
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--list"])
        {
            foreach (var a in Areas().Where(a => a.Minimum > 0)) Console.WriteLine($"{a.Area}|{a.Minimum}|{a.Alone}");
            return 0;
        }
        List<string> only = [];
        string workspace = Path.GetFullPath("TestData"), evidence = Path.GetFullPath("evidence");
        for (int i = 0; i + 1 < args.Length; i += 2)
            switch (args[i])
            {
                case "--area": only.Add(args[i + 1]); break;
                case "--workspace": workspace = Path.GetFullPath(args[i + 1]); break;
                case "--evidence": evidence = Path.GetFullPath(args[i + 1]); break;
                default: Console.Error.WriteLine("Unknown option " + args[i]); return 2;
            }
        var areas = Areas();
        if (only.Count > 0) areas = areas.Where(a => only.Contains(a.Area, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (areas.Length == 0) { Console.Error.WriteLine("No checks selected"); return 2; }
        // Checks that count mail were written for two accounts. The third has an area of its own.
        Correspo.Controlled.PracticeWorld.WithPersonal = false;
        // As in the program itself, before WPF begins. Days and months have English names here on a PC of any region.
        Correspo.Shell.DayClock.Begin(System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        var suite = new Suite(workspace, evidence); Suite.Listen();
        return Host.Run(() => suite.RunAsync(areas));
    }
}
