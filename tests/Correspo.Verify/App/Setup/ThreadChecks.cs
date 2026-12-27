using System.Collections;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Correspo.Formats;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>
/// WPF reads the theme's styles from the program file when they are first asked for, and two threads that do so at once break each other: an error out of nowhere, a window that can't be built.
/// Correspo has two threads beside the window's own that make WPF objects. Neither may read any style.
/// </summary>
sealed class ThreadChecks : IChecks
{
    public string Area => "Threads beside the window";
    public int Minimum => 10;
    public int Order => 29;
    const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Every style that still lies unread in the program files, by the dictionary it belongs to.</summary>
    static HashSet<(object, object)> Unread()
    {
        var all = new HashSet<(object, object)>(); var seen = new HashSet<object>(ReferenceEqualityComparer.Instance); var entries = typeof(ResourceDictionary).GetField("_baseDictionary", Inside)!;
        void Add(ResourceDictionary? d)
        {
            if (d == null || !seen.Add(d)) return;
            foreach (DictionaryEntry e in (Hashtable)entries.GetValue(d)!) if (e.Value?.GetType().Name == "KeyRecord") all.Add((d, e.Key));
            foreach (var m in d.MergedDictionaries) Add(m);
        }
        Add(Application.Current.Resources);
        var system = typeof(FrameworkElement).Assembly.GetType("System.Windows.SystemResources")!.GetField("_dictionaries", Inside)!.GetValue(null) as IDictionary;
        if (system != null) foreach (var owner in system.Values) foreach (var f in owner!.GetType().GetFields(Inside)) if (f.GetValue(owner) is ResourceDictionary d) Add(d);
        return all;
    }
    /// <summary>Stands before the theme and notes who asks the app for the style of a kind of element from another thread. Everybody gets what they would have got.</summary>
    sealed class Watch : ResourceDictionary
    {
        readonly int window = Environment.CurrentManagedThreadId; readonly Dictionary<object, object?> real = [];
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Others = new();
        public Watch(IEnumerable<System.Type> kinds) { foreach (var k in kinds) { real[k] = Application.Current.TryFindResource(k); Add(k, new Style(k)); } }
        protected override void OnGettingValue(object key, ref object value, out bool canCache)
        {
            base.OnGettingValue(key, ref value, out canCache); canCache = false;
            if (Environment.CurrentManagedThreadId != window) Others[((System.Type)key).Name] = true;
            if (real[key] is { } r) value = r;
        }
    }
    const string Rich = @"{\rtf1\ansi{\fonttbl{\f0 Calibri;}}{\colortbl;\red200\green0\blue0;}\pard\f0\fs22 One \b bold\b0  \i slanted\i0  \cf1 red\cf0\par{\field{\*\fldinst HYPERLINK ""https://example.com/""}{\fldrslt a link}}\par\pard{\pntext\f0 1.\tab}{\*\pn\pnlvlbody\pnf0\pnindent0\pnstart1\pndec{\pntxta.}}\fi-360\li720 item\par\pard\trowd\cellx2000\cellx4000\intbl a\cell b\cell\row\pard end\line next\par}";
    static RtfBody Convert() => Rtf.Read(Encoding.Latin1.GetBytes(Rich));

    public async Task RunAsync(Suite suite)
    {
        World.Prepare(); string profile = suite.Folder("no settings"); string first = "";
        async Task<string> Read(Func<Task> work)
        {
            var before = Unread(); await work(); var after = Unread(); return string.Join(", ", before.Where(x => !after.Contains(x)).Select(x => x.Item2 is System.Type t ? t.Name : x.Item2 + "").Distinct());
        }
        async Task Launch() { var l = LaunchWindow.Show(profile); await World.UntilAsync(() => l.Up, "the launch window", 8); await Task.Delay(500); l.Close(); await World.UntilAsync(() => !l.Up, "its end", 6); }
        foreach (string theme in new[] { "Light", "Dark" })
        {
            Palette.Apply(new Settings { Theme = theme }); await World.SettleAsync(50); string low = theme.ToLowerInvariant(); RtfBody? got = null;
            string read = await Read(() => Task.Run(() => got = Convert())); suite.Check(read == "", $"{low}: rich text is converted without reading any style from the program files", read);
            suite.Check(got is { Problem: null } && got.Html.Contains("<b>bold</b>") && got.Html.Contains("<a href=\"https://example.com/\">a link</a>") && got.Html.Contains("<li") && got.Html.Contains("<td"), $"{low}: and it keeps its look", got?.Html);
            if (first == "") first = got?.Html ?? ""; else suite.Equal(first, got?.Html, "which is the same in light and dark");
            read = await Read(Launch); suite.Check(read == "", $"{low}: so is the launch window built", read);
        }
        var watch = new Watch([typeof(Border), typeof(Grid), typeof(Canvas), typeof(Image), typeof(TextBlock), typeof(Button), typeof(System.Windows.Shapes.Path), typeof(LaunchFace), typeof(Apart), typeof(Handwriting), typeof(Laid)]);
        Application.Current.Resources.MergedDictionaries.Add(watch); try { await Launch(); } finally { Application.Current.Resources.MergedDictionaries.Remove(watch); }
        suite.Check(watch.Others.IsEmpty, "the launch window asks the app for no style at all", string.Join(", ", watch.Others.Keys));

        // Everything at once: the window reads the theme anew each time while rich text arrives and launch windows come up.
        int unhandled = World.Unhandled.Count, done = 0, bad = 0; Exception? broke = null; using var stop = new CancellationTokenSource();
        var texts = Enumerable.Range(0, 3).Select(_ => Task.Run(() => { while (!stop.IsCancellationRequested) { if (Convert().Problem != null) Interlocked.Increment(ref bad); Interlocked.Increment(ref done); } })).ToArray();
        int rounds = 0; var until = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < until && broke == null)
        {
            try
            {
                Palette.Apply(new Settings { Theme = rounds++ % 2 == 0 ? "Light" : "Dark" });
                var page = new StackPanel(); foreach (var c in new Control[] { new CheckBox { Content = "a" }, new Button { Content = "b" }, new ComboBox(), new Slider(), new TextBox(), new RadioButton(), new ListBox(), new ProgressBar(), new Expander(), new TabControl() }) page.Children.Add(c);
                var window = new Window { Content = page, Width = 300, Height = 400, ShowActivated = false, ShowInTaskbar = false }; window.Show(); await World.SettleAsync(5); window.Close();
            }
            catch (Exception ex) { broke = ex; }
        }
        stop.Cancel(); await Task.WhenAll(texts); await World.SettleAsync(50);
        suite.Check(broke == null && World.Unhandled.Count == unhandled, "the window reads the theme undisturbed while rich text arrives", $"after {rounds} rounds and {done} texts: {(broke ?? World.Unhandled.LastOrDefault())?.GetType().Name} {(broke ?? World.Unhandled.LastOrDefault())?.Message}");
        suite.Check(bad == 0 && done > 20, "and every one of the texts keeps its look", $"{bad} of {done} did not"); suite.Metric("threads.rounds", $"{rounds} rounds, {done} texts");
    }
}
