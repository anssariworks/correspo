using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

static class PreferencesDriver
{
    public static async Task<PreferencesWindow> OpenPreferencesAsync(this World w, string? page = null)
    {
        Preferences.Open(w.Main, page); var p = Preferences.Current(w.Desk)!;
        await World.UntilAsync(() => p.IsLoaded, "the preferences window"); if (p.Signatures is { } s) await s.Ready;
        await World.SettleAsync(80); return p;
    }
    public static async Task PageAsync(this PreferencesWindow p, string page) { World.Click(World.ById<Button>(p, "Page." + page)); if (p.Signatures is { } s) await s.Ready; await World.SettleAsync(60); }
    /// <summary>Chooses a radio button or toggles a check box the way assistive technology does.</summary>
    public static void Pick(DependencyObject root, string id)
    {
        var b = World.ById<ToggleButton>(root, id); if (!b.IsEnabled) throw new InvalidOperationException(id + " is disabled");
        var peer = UIElementAutomationPeer.CreatePeerForElement(b);
        if (peer is ISelectionItemProvider radio) radio.Select(); else ((IToggleProvider)peer).Toggle();
    }
    public static void Choose(DependencyObject root, string id, string text)
    {
        var box = World.ById<ComboBox>(root, id); box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == text);
    }
    public static string Settings(this World w) => Path.Combine(w.Profile, "settings.json");
    public static async Task CloseAsync(this PreferencesWindow p, string button, [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        World.Click(World.ById<Button>(p, "Preferences." + button), file, line);
        // A cancel button closes through WPF's own handling, which a raised event doesn't reach for a window that isn't modal.
        await World.UntilAsync(() => Application.Current.Windows.OfType<PreferencesWindow>().All(x => x != p), "the preferences window to close");
    }
    public static int Count(this string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;
    public static byte[] Png(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4]; for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255; }
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var s = new MemoryStream(); encoder.Save(s); return s.ToArray();
    }
    /// <summary>Every colour and radius the application draws with.</summary>
    public static string Look() => string.Join("\n", Application.Current.Resources.Keys.OfType<string>().Order().Select(k => k + "=" + Application.Current.Resources[k]).Where(k => k.Contains("=#") || k.Contains("Radius"))) + Application.Current.ThemeMode + Palette.IsDark;
    /// <summary>Text that is cut off or runs outside the window.</summary>
    public static List<string> Clipped(FrameWindow p)
    {
        var root = (FrameworkElement)p.Content; var bad = new List<string>();
        foreach (var t in World.All<TextBlock>(root).Where(t => t.IsVisible && t.Text.Length > 0 && World.All<VirtualList>(root).All(l => !l.IsAncestorOf(t))))
        {
            var at = t.TransformToAncestor(root).TransformBounds(new Rect(t.RenderSize));
            if (at.Left < -1 || at.Right > root.ActualWidth + 1) bad.Add($"outside: {t.Text}");
            var full = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight }; full.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            if (t.TextWrapping == TextWrapping.NoWrap && full.DesiredSize.Width > t.ActualWidth + 1.5) bad.Add($"cut: {t.Text}");
            // A wrapping line that was measured with more width than it got loses its end.
            for (DependencyObject? v = t; v is FrameworkElement e && v != root; v = VisualTreeHelper.GetParent(v))
                if (LayoutInformation.GetLayoutClip(e) is { } clip && clip.Bounds.Width < e.ActualWidth - 1.5 && VisualTreeHelper.GetParent(e) is not ScrollContentPresenter) { bad.Add($"clipped: {t.Text} by {e.GetType().Name}"); break; }
        }
        return bad.Distinct().ToList();
    }
}

/// <summary>Appearance, reading, writing, saving and cancelling.</summary>
sealed class PreferencesChecks : IChecks
{
    public string Area => "Preferences";
    public int Minimum => 135;
    public int Order => 60;
    public TimeSpan Limit => TimeSpan.FromMinutes(9);

    public async Task RunAsync(Suite suite)
    {
        Contrast(suite);
        await PreviewAsync(suite);
        await AccentAsync(suite);
        await RoundTripAsync(suite);
        await FactsAsync(suite);
        await SearchAsync(suite);
        await ServiceSignatureAsync(suite);
        await ReadOnlyAsync(suite);
        await ShapesAsync(suite);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static void Contrast(Suite suite)
    {
        var bases = Palette.Bases.Values.Append("#242830").Append("#7F7F7F").Append("#FFE000").Append("#0000FF").ToList(); var accents = Palette.Choices.Keys.Select(k => (k, "#0D7497")).Append(("Custom", "#0D7497")).Append(("Custom", "#FFFF00")).Append(("Custom", "#000000")).ToList();
        var worst = new Dictionary<string, (double Ratio, string Where)>();
        foreach (var b in bases) foreach (var (name, custom) in accents)
            {
                var map = Palette.ColorsFor(name, custom, UI.ColorOf(b).Color);
                foreach (var text in new[] { "Ink", "Sub", "Accent" }) foreach (var surface in new[] { "Paper", "Bar", "Pick", "Hover" })
                        if ((text != "Accent" || surface != "Pick") && Palette.Ratio(map[text], map[surface]) is var r && (!worst.TryGetValue(text, out var w) || r < w.Ratio)) worst[text] = (r, $"{b} {name} {surface}");
            }
        foreach (var (text, (ratio, where)) in worst) suite.Check(ratio >= 4.5, $"{text} is readable on every surface of all {bases.Count * accents.Count} colour combinations", $"{ratio:0.00} on {where}");
        suite.Metric("lowest contrast", string.Join(", ", worst.Select(x => $"{x.Key} {x.Value.Ratio:0.00}")));
    }

    static async Task PreviewAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "preview", prefs: p => { p.Theme = "Light"; p.Palette = "Ocean"; p.CustomMain = "#202A35"; p.AutoPictures = false; p.TrustedImages = ["news@harbour.example", "studio@weberstudio.example"]; });
        w.Desk.SavePreferences();
        string look = PreferencesDriver.Look(), file = await File.ReadAllTextAsync(w.Settings()), pref = JsonSerializer.Serialize(w.Desk.Pref);
        await w.IndexedAsync(); w.Main.List.ScrollTo(300); await World.SettleAsync(80); double at = w.Main.List.Offset;
        World.Click(World.ById<Button>(w.Main, "Command.Settings"));
        var p = Preferences.Current(w.Desk)!; await World.SettleAsync(100);
        suite.Equal("Appearance", p.Page, "the settings button opens preferences at Appearance");
        Preferences.Open(w.Main, "Reading"); await World.SettleAsync(40);
        suite.Equal(1, Application.Current.Windows.OfType<PreferencesWindow>().Count(), "opening again reuses the window");
        suite.Equal("Reading", p.Page, "and goes to the page asked for");
        suite.Check(!p.IsActive || w.Main.IsActive, "a window opened in the background doesn't take the keyboard");
        await p.PageAsync("Appearance");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "appearance-light.png"));
        {
            // The buttons at the foot stand in the order every dialog has: what the window is for first, Cancel last, at the right.
            Button keep = World.ById<Button>(p, "Preferences.Save"), leave = World.ById<Button>(p, "Preferences.Cancel"); var root = (FrameworkElement)p.Content;
            double Left(FrameworkElement e) => e.TransformToAncestor(root).Transform(new(0, 0)).X;
            suite.Check(Left(keep) + keep.ActualWidth + Space.X3 - .5 <= Left(leave) && Left(leave) + leave.ActualWidth <= root.ActualWidth && Left(leave) + leave.ActualWidth >= root.ActualWidth - 64, "Save changes stands before Cancel, as the first button does in every dialog, and Cancel ends the row at the right", $"Save {Left(keep):0}-{Left(keep) + keep.ActualWidth:0}, Cancel {Left(leave):0}-{Left(leave) + leave.ActualWidth:0} of {root.ActualWidth:0}");
        }
        World.All<PreferenceForm>(p).First().Scroll.ScrollToEnd(); await World.SettleAsync(80); await World.ShotAsync(p, Path.Combine(suite.Evidence, "appearance-light-end.png"));

        PreferencesDriver.Pick(p, "Base.Graphite"); await World.SettleAsync(60);
        suite.Equal("#292C31", Palette.Hex("Paper"), "choosing a base recolours the application at once");
        suite.Check(Palette.IsDark && Application.Current.ThemeMode == ThemeMode.Dark, "and turns Windows' own controls dark");
        suite.Equal("Light", w.Desk.Pref.Theme, "without changing the preference");
        suite.Check(Math.Abs(w.Main.List.Offset - at) < 1 && at > 200, "the message list behind keeps its place", $"{at} then {w.Main.List.Offset}");
        // The wheel must still reach the list after Windows' controls were rebuilt.
        double before = UI.Child<ScrollViewer>(w.Main.List)!.VerticalOffset;
        w.Main.List.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent }); await World.SettleAsync(60);
        suite.Check(UI.Child<ScrollViewer>(w.Main.List)!.VerticalOffset > before, "and still scrolls after the switch to dark", $"{before} then {UI.Child<ScrollViewer>(w.Main.List)!.VerticalOffset}");
        PreferencesDriver.Pick(p, "Accent.Rose"); await World.SettleAsync(40);
        suite.Equal(Palette.ColorsFor("Rose", null, UI.ColorOf("#292C31").Color)["Accent"], Palette.Of("Accent"), "choosing an accent recolours it at once");
        World.Click(World.ById<RadioButton>(p, "Appearance.Straight")); await World.SettleAsync(40);
        suite.Equal(new CornerRadius(5), (CornerRadius)Application.Current.Resources["ControlRadius"], "straight corners show at once");
        var messages = World.All<PreferenceSample>(p).Single().Messages; double tall = World.All<MessageRowView>(messages).First().ActualHeight;
        World.Click(World.ById<RadioButton>(p, "Appearance.Compact")); await World.SettleAsync(40);
        suite.Check(World.All<MessageRowView>(messages).First().ActualHeight < tall, "the sample's rows become compact at once");
        w.Desk.Restyle(); await World.SettleAsync(40);
        suite.Equal("#292C31", Palette.Hex("Paper"), "the preview survives a restyle from elsewhere");
        var hex = World.ById<TextBox>(p, "Base.Hex"); hex.Text = "#103040"; await World.SettleAsync(40);
        suite.Equal("#103040", Palette.Hex("Paper"), "typing a custom base previews it");
        suite.Check(World.ById<RadioButton>(p, "Base.Custom").IsChecked == true, "and selects Custom");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "appearance-custom-dark.png"));
        hex.Text = "#10304"; World.Click(p.SaveButton); await World.SettleAsync(60);
        suite.Check(p.IsVisible && p.MessageText.Contains("#0D7497", StringComparison.Ordinal), "an unfinished colour stops Save and says what is wrong", p.MessageText);
        await p.PageAsync("Reading"); World.Click(World.ById<Button>(p, "Reading.Remove.news@harbour.example"));
        double place = UI.Child<ScrollViewer>(w.Main.List)!.VerticalOffset; await p.CloseAsync("Cancel"); await World.SettleAsync(80);
        suite.Equal(look, PreferencesDriver.Look(), "Cancel restores every colour and corner exactly");
        suite.Equal(pref, JsonSerializer.Serialize(w.Desk.Pref), "Cancel leaves every preference as it was");
        suite.Equal(file, await File.ReadAllTextAsync(w.Settings()), "and the file untouched");
        suite.Equal(place, UI.Child<ScrollViewer>(w.Main.List)!.VerticalOffset, "and the list where it was");

        // Closing with the window's own button is a cancel too.
        p = await w.OpenPreferencesAsync(); PreferencesDriver.Pick(p, "Base.Plum"); await World.SettleAsync(40); p.Close(); await World.SettleAsync(60);
        suite.Equal(look, PreferencesDriver.Look(), "closing the window also restores the colours");

        p = await w.OpenPreferencesAsync("Reading"); await p.PageAsync("Appearance"); suite.Check(World.All<MessageRowView>(World.All<PreferenceSample>(p).Single()).Any(r => r.IsVisible && r.ActualHeight == 92), "the sample shows its rows when another page came first"); await p.CloseAsync("Cancel");

        // Something else changes while the window is open.
        p = await w.OpenPreferencesAsync("Reading");
        w.Desk.Pref.ReaderZoom = 1.4; w.Desk.Pref.TrustedImages.Add("late@arrival.example");
        World.Click(World.ById<Button>(p, "Reading.Remove.news@harbour.example")); PreferencesDriver.Pick(p, "Reading.Never");
        await p.CloseAsync("Save");
        suite.Equal(1.4, w.Desk.Pref.ReaderZoom, "saving keeps a zoom chosen in the main window meanwhile");
        suite.Equal("late@arrival.example,studio@weberstudio.example", string.Join(",", w.Desk.Pref.TrustedImages.Order()), "and a sender trusted meanwhile, and removes only the one I removed");
        suite.Equal(MarkRead.Never, w.Desk.Pref.MarkRead, "together with what I changed here");
    }

    /// <summary>A custom accent has to show as the very colour that was picked, wherever it fills something, in a light and in a dark theme.</summary>
    static async Task AccentAsync(Suite suite)
    {
        var picked = UI.ColorOf("#1F35E0").Color;
        foreach (var theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "accent", prefs: p => { p.Theme = theme; p.Palette = "Ocean"; p.Open = OpenLook.Filled; });
            var p = await w.OpenPreferencesAsync(); World.ById<TextBox>(p, "Accent.Hex").Text = "#1f35e0"; await World.SettleAsync(100);
            var sample = World.All<PreferenceSample>(p).Single();
            bool Filled(DependencyObject at) => World.All<Border>(at).Any(b => b.IsVisible && b.Background is SolidColorBrush { Color: var c } && c == picked);
            suite.Check(Palette.Of("AccentFill") == picked && p.SaveButton.Background is SolidColorBrush { Color: var button } && button == picked && Filled(sample.Filter),
                $"a custom accent fills the Save button and the sample's chosen filter with exactly the colour picked, {theme}", $"{Palette.Hex("AccentFill")}, button {(p.SaveButton.Background as SolidColorBrush)?.Color}");
            Border Box() => World.All<Border>(World.All<ListBoxItem>(sample.Messages).Single(i => i.IsSelected)).First(b => b.Name == "box");
            suite.Check(Box().Background is SolidColorBrush { Color: var ground } && ground == picked, $"the open email in the sample is filled with it too, as the open email in the list is, {theme}", $"{Box().Background}");
            suite.Check(World.ById<RadioButton>(p, "Accent.Custom") is Swatch { IsChecked: true } own && own.Colour == picked && World.ById<TextBox>(p, "Accent.Hex").Text.Equals("#1F35E0", StringComparison.OrdinalIgnoreCase), $"and its own swatch shows that colour, {theme}");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, $"accent-custom-{theme.ToLowerInvariant()}.png"));
            p.Draft.Open = OpenLook.Outlined; typeof(PreferencesWindow).GetMethod("Preview", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(p, null); await World.SettleAsync(100);
            suite.Check(Box() is { Background: SolidColorBrush { Color: var plain }, BorderBrush: SolidColorBrush { Color: var edge } } && plain == Palette.Of("Hover") && edge == Palette.Of("AccentMark"), $"and has the line around it once Outlined is chosen, {theme}"); p.Draft.Open = OpenLook.Filled;
            await p.CloseAsync("Save"); await World.SettleAsync(100);
            suite.Check(w.Desk.Pref is { Palette: "Custom", Custom: "#1F35E0" } && Palette.Of("AccentFill") == picked, $"which is what is saved and what the main window then fills with, {theme}", $"{w.Desk.Pref.Palette} {w.Desk.Pref.Custom} {Palette.Hex("AccentFill")}");
        }
    }

    /// <summary>The search above the list of pages, by keyboard and by pointer, in a wide and in a narrow window.</summary>
    static async Task SearchAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "search", prefs: p => p.Theme = "Light");
        var p = await w.OpenPreferencesAsync();
        // The window may not be the active one while checks run, so the place the keyboard would go is asked of the window itself.
        IInputElement? Focus() => FocusManager.GetFocusedElement(p);
        List<string> Names() => p.Hits.Select(AutomationProperties.GetName).ToList();
        async Task Ask(string text) { p.Query.Text = text; await World.SettleAsync(80); }
        Button Hit(string start) => p.Hits.First(h => AutomationProperties.GetName(h).StartsWith(start, StringComparison.Ordinal));
        bool Listed() => World.ById<Button>(p, "Page.Appearance").IsVisible;
        PreferenceForm Form() => World.All<PreferenceForm>(p).First(f => f.IsVisible);
        bool Shown(FrameworkElement e) { var view = Form().Scroll; var at = e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize)); return at.Top >= -1 && at.Bottom <= view.ViewportHeight + 1; }

        suite.Check(p.Query.IsVisible && p.Hits.Count == 0 && Listed() && p.Pages.SequenceEqual(["Accounts", "Appearance", "Reading", "Writing", "Signatures", "Notifications", "Rules", "Automatic replies", "Keyboard", "Storage", "About"]), "the search field sits above the list of pages, which has Automatic replies", string.Join(", ", p.Pages));
        World.Key(World.ById<Button>(p, "Page.Appearance"), Key.F3); await World.SettleAsync(60);
        suite.Check(ReferenceEquals(Focus(), p.Query), "F3 puts the keyboard in the search field", Focus()?.ToString());
        await Ask("out of office");
        suite.Check(Names() is ["Automatic replies, page", .. var rest] && rest.Count > 0 && rest.All(n => n.EndsWith(", Automatic replies", StringComparison.Ordinal)), "“out of office” finds Automatic replies and what is on that page", string.Join(" | ", Names()));
        await Ask("dark");
        suite.Check(Names().Contains("Theme, Appearance") && Names().Contains("Show emails with a dark background in a dark theme, Reading · Message text"), "“dark” finds the theme and the dark-email setting", string.Join(" | ", Names()));
        suite.Equal("", string.Join(" | ", PreferencesDriver.Clipped(p)), "no result is cut short in the list");
        await Ask("font");
        suite.Check(Names().Contains("Font, Writing · Font for new messages") && Names().Contains("Size, Writing · Font for new messages"), "“font” finds both font settings", string.Join(" | ", Names()));
        suite.Equal(UI.Plural(p.Hits.Count, "result"), p.FoundText, "the results are counted in words");
        await Ask("reply"); bool many = Names().Contains("Signature for replies and forwards, Signatures"); await Ask("fonts");
        suite.Check(many && Names().Contains("Font, Writing · Font for new messages"), "one finds many and many find one: “reply” the replies, “fonts” the font", string.Join(" | ", Names()));
        await Ask("font");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-results-light.png"));

        // By keyboard alone.
        p.Select("Keyboard"); await Ask("back forward"); World.Key(p.Query, Key.Down); await World.SettleAsync(40); var first = p.Hits[0];
        suite.Check(ReferenceEquals(Focus(), first) && AutomationProperties.GetName(first) == "Show Back and Forward buttons, Appearance · Window", "Down goes from the field to the first result", AutomationProperties.GetName(first));
        World.Key(first, Key.Up); await World.SettleAsync(40);
        suite.Check(ReferenceEquals(Focus(), p.Query), "and Up goes back to the field");
        var began = DateTime.UtcNow; World.Key(p.Query, Key.Enter); await World.SettleAsync(200);
        var box = World.ById<CheckBox>(p, "Appearance.BackForward");
        suite.Check(p.Page == "Appearance" && box.IsVisible && Shown(box) && Form().Scroll.VerticalOffset > 0, "Enter opens the page of the first result and scrolls to the setting", $"{p.Page} at {Form().Scroll.VerticalOffset:0}");
        suite.Check(p.Marked is { } marked && marked.IsAncestorOf(box), "the setting is marked");
        suite.Check(ReferenceEquals(Focus(), box), "and has the keyboard", Focus()?.ToString());
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-highlight-light.png"));
        await World.UntilAsync(() => p.Marked == null, "the mark to go", 8); double lasted = (DateTime.UtcNow - began).TotalSeconds;
        suite.Check(lasted < 4 && p.IsVisible && p.Hits.Count > 0, "the mark goes by itself after a moment, and the results stay for another look", $"{lasted:0.0} s");
        suite.Check(box.IsChecked == false && !p.Draft.ShowBackForward, "finding a setting changes nothing");
        World.Key(p.Query, Key.Escape); await World.SettleAsync(60);
        suite.Check(p.Query.Text.Length == 0 && p.IsVisible && p.Hits.Count == 0 && Listed(), "Esc clears the search and leaves the window open");

        await Ask("zzgrk");
        suite.Check(p.Hits.Count == 0 && p.FoundText == "No setting matches “zzgrk”. Try another word." && !Listed() && World.All<ButtonBase>(World.ById<StackPanel>(p, "Preferences.Results")).Count() == 0, "a word that matches nothing says so and offers nothing", p.FoundText);
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-none-light.png"));
        World.Key(p.Query, Key.Enter); await World.SettleAsync(80);
        suite.Check(p.IsVisible && Preferences.Current(w.Desk) == p, "Enter in the search never presses Save changes");
        await Ask("ctrl"); int every = KeyList.All.SelectMany(g => g.Keys).Count(k => System.Text.RegularExpressions.Regex.IsMatch(k.Label, @"(^|[ ,])Ctrl\b"));
        // A setting or two have Ctrl in their own words, so the shortcuts are the least the count can be.
        var counted = System.Text.RegularExpressions.Regex.Match(p.FoundText, @"^The first 24 of (\d+) results\. Another word narrows them down\.$");
        suite.Check(p.Hits.Count == 24 && every > 24 && counted.Success && int.Parse(counted.Groups[1].Value) >= every, "a word that matches a great many shows the first of them and says how many there are", $"{p.FoundText} ({every} shortcuts with Ctrl)");
        await Ask("plain"); World.Click(Hit("Paste as plain text")); await World.SettleAsync(200);
        suite.Check(p.Page == "Keyboard" && p.Marked is { } row && World.All<TextBlock>(row).Any(t => t.Text == "Ctrl+Shift+V"), "a shortcut is found too, and its row is marked");
        await Ask("import"); World.Click(Hit("Import a signature")); await World.UntilAsync(() => p.Signatures != null, "the page of signatures"); await p.Signatures!.Ready; await World.SettleAsync(250);
        suite.Check(p.Page == "Signatures" && ReferenceEquals(Focus(), World.ById<Button>(p, "Signatures.Import")), "a setting on a page that had not been opened is found and gets the keyboard", Focus()?.ToString());

        p.Draft.Theme = "Dark"; w.Desk.Restyle(); await Ask("dark"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-results-dark.png"));
        World.Click(Hit("Show emails with a dark background")); await World.SettleAsync(150);
        suite.Check(p.Page == "Reading" && p.Marked is { } night && night.IsAncestorOf(World.ById<CheckBox>(p, "Reading.Dark")) && Shown(World.ById<CheckBox>(p, "Reading.Dark")), "the dark-email setting is one step from the search");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-highlight-dark.png"));
        await Ask("zzgrk"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "search-none-dark.png"));
        p.Draft.Theme = "Light"; w.Desk.Restyle(); await Ask("");

        // The narrowest window.
        p.Width = 560; p.Height = 440; await World.SettleAsync(150); var seek = World.ById<Button>(p, "Preferences.Seek");
        suite.Check(p.IsSlim && seek.IsVisible && !p.Query.IsVisible && !p.Expanded, "in a narrow window the search is a button above the rail of pages");
        World.Click(seek); await World.SettleAsync(120);
        suite.Check(p.Expanded && p.Query.IsVisible && ReferenceEquals(Focus(), p.Query) && !World.ById<TextBlock>(p, "Preferences.Heading").IsVisible && Listed(), "which opens the field and the list of pages in place of the page");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "narrow-search-open.png"));
        await Ask("zoom"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "narrow-search-results.png")); World.Click(Hit("Zoom")); await World.SettleAsync(250);
        suite.Check(!p.Expanded && p.Query.Text.Length == 0 && p.Page == "Reading" && p.Marked is { } zoom && zoom.IsAncestorOf(World.ById<Slider>(p, "Reading.Zoom")) && Shown(World.ById<Slider>(p, "Reading.Zoom")), "choosing a result there goes back to the page with the setting marked");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "narrow-search-highlight.png"));
        World.Click(seek); await World.SettleAsync(80); World.Key(p.Query, Key.Escape); await World.SettleAsync(80);
        suite.Check(!p.Expanded && p.IsVisible && seek.IsVisible, "Esc closes the open list and nothing else");

        double width = p.Width, height = p.Height; FrameWindow.ForcedTextScale = 2; p.Rescale();
        try
        {
            var area = SystemParameters.WorkArea; p.Width = Math.Min(1180, area.Width); p.Height = Math.Min(940, area.Height); await World.SettleAsync(150);
            p.Seek(); await Ask("reply"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "text200-search.png"));
            suite.Check(p.Hits.Count > 1 && PreferencesDriver.Clipped(p).Count == 0, "the results are whole at 200% text", string.Join(" | ", PreferencesDriver.Clipped(p)));
        }
        finally { FrameWindow.ForcedTextScale = null; p.Rescale(); p.Width = width; p.Height = height; }
        // In a slim window the list of hits lies over the page and its buttons, so it is left first.
        await Ask(""); if (p.Expanded) { World.Key(p.Query, Key.Escape); await World.SettleAsync(80); } await p.CloseAsync("Cancel");
    }

    static async Task RoundTripAsync(Suite suite)
    {
        string profile; Settings wanted;
        var w = await World.OpenAsync(suite, "roundtrip", prefs: p => p.Theme = "Light");
        await using (w)
        {
            profile = w.Profile; var p = await w.OpenPreferencesAsync();
            PreferencesDriver.Pick(p, "Base.Navy"); await World.SettleAsync(60); World.ById<TextBox>(p, "Accent.Hex").Text = "#33AA88";
            World.Click(World.ById<RadioButton>(p, "Appearance.Straight")); World.Click(World.ById<RadioButton>(p, "Appearance.Compact"));
            PreferencesDriver.Pick(p, "Appearance.Outlines"); PreferencesDriver.Pick(p, "Appearance.Animations");
            World.ById<Slider>(p, "Appearance.Scroll").Value = 1.75;
            var arrows = World.ById<CheckBox>(p, "Appearance.BackForward");
            suite.Check(arrows.IsChecked == false && AutomationProperties.GetName(arrows) == "Show Back and Forward buttons" && AutomationProperties.GetHelpText(arrows).Length > 0, "the Back and Forward buttons are a setting with an explanation, and start off", AutomationProperties.GetName(arrows));
            PreferencesDriver.Pick(p, "Appearance.BackForward");
            await p.PageAsync("Reading");
            var dark = World.ById<CheckBox>(p, "Reading.Dark");
            suite.Check(dark.IsChecked == true && AutomationProperties.GetName(dark) == "Show emails with a dark background in a dark theme" && AutomationProperties.GetHelpText(dark).Contains("original", StringComparison.Ordinal), "dark emails are a setting with an explanation, and start on", AutomationProperties.GetName(dark));
            World.ById<TextBox>(p, "Reading.Seconds").Text = "9"; World.ById<Slider>(p, "Reading.Zoom").Value = 1.25;
            suite.Check(World.ById<RadioButton>(p, "Reading.AfterDelay").IsChecked == true, "typing the seconds chooses that option");
            PreferencesDriver.Pick(p, "Reading.Dark"); PreferencesDriver.Pick(p, "Reading.Confirm");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "reading-dark.png")); await p.PageAsync(Preferences.Notices); PreferencesDriver.Pick(p, "Notices.Mail");
            await p.PageAsync("Writing");
            PreferencesDriver.Choose(p, "Writing.Font", "Georgia"); PreferencesDriver.Choose(p, "Writing.Size", "14 pt");
            suite.Check(World.ById<RadioButton>(p, "Writing.NextLine").IsChecked == true, "Enter goes to the next line until the user wants it otherwise"); PreferencesDriver.Pick(p, "Writing.ParagraphGap");
            PreferencesDriver.Pick(p, "Writing.Merge"); World.ById<TextBox>(p, "Writing.Hold").Text = "130"; World.Click(p.SaveButton); await World.SettleAsync(40);
            suite.Check(p.IsVisible && p.Page == "Writing", "a hold of 130 seconds is refused", p.MessageText);
            World.ById<TextBox>(p, "Writing.Hold").Text = "20"; PreferencesDriver.Pick(p, "Writing.EnterNothing");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "writing-dark.png")); World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll.ScrollToEnd(); await World.SettleAsync(60); await World.ShotAsync(p, Path.Combine(suite.Evidence, "writing-dark-end.png"));
            await p.CloseAsync("Save"); await World.SettleAsync(100); wanted = w.Desk.Pref.Clone();
            suite.Equal(Palette.Hex("Paper"), "#172233", "Save keeps the previewed colours");
            suite.Equal(52d, World.All<MessageRowView>(w.Main.List).First().ActualHeight, "and the main window uses the compact rows");
        }
        var s = Settings.Load(Path.Combine(profile, "settings.json"));
        void Kept<T>(string name, T expected, T actual) => suite.Equal(expected, actual, name + " survives a restart");
        Kept("base", "Navy", s.Theme); Kept("accent", "Custom #33AA88", s.Palette + " " + s.Custom); Kept("corners", false, s.Rounded); Kept("density", true, s.Compact); Kept("outlines", true, s.PanelOutlines);
        Kept("animations", !new Settings().Animations || wanted.Animations, s.Animations); Kept("scrolling speed", 1.75, s.ScrollSpeed); Kept("mark as read", $"{MarkRead.AfterDelay} 9", $"{s.MarkRead} {s.MarkReadSeconds}"); Kept("zoom", 1.25, s.ReaderZoom);
        Kept("dark messages", false, s.DarkMessages); Kept("new mail notice", true, s.Notifications); Kept("asking before permanent deletion", false, s.ConfirmPermanentDelete); Kept("font", "Georgia 14", $"{s.Font} {s.FontSize}");
        Kept("pasting", PasteMode.Merge, s.Paste); Kept("the space after Enter", true, s.ParagraphGap); Kept("hold", 20, s.HoldSeconds); Kept("Ctrl+Enter", (bool?)false, s.CtrlEnterSends); Kept("showing Back and Forward", true, s.ShowBackForward);

        w = await World.OpenAsync(suite, "roundtrip", profile);
        await using (w)
        {
            var p = await w.OpenPreferencesAsync();
            suite.Check(World.ById<RadioButton>(p, "Base.Navy").IsChecked == true && World.ById<RadioButton>(p, "Accent.Custom").IsChecked == true && World.ById<TextBox>(p, "Accent.Hex").Text == "#33AA88", "the window shows the saved colours after a restart");
            await p.PageAsync("Writing"); suite.Equal("Georgia", (string)((ComboBoxItem)World.ById<ComboBox>(p, "Writing.Font").SelectedItem).Content, "and the saved font");
            await p.CloseAsync("Save");
        }
    }

    static async Task FactsAsync(Suite suite)
    {
        var notices = suite.Folder("notices"); var root = new DirectoryInfo(AppContext.BaseDirectory); while (root != null && !File.Exists(Path.Combine(root.FullName, "THIRD-PARTY-NOTICES.txt"))) root = root.Parent;
        if (root != null) File.Copy(Path.Combine(root.FullName, "THIRD-PARTY-NOTICES.txt"), Path.Combine(notices, "THIRD-PARTY-NOTICES.txt"));
        await using var w = await World.OpenAsync(suite, "facts", prefs: p => p.Theme = "Light");
        string? opened = null; FileManager.FolderaPlace = () => null; FileManager.ProgramStart = start => { opened = start.Arguments.Trim('"'); return true; }; PreferencesWindow.NoticesFolder = notices;
        try
        {
            var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(200);
            string Text(DependencyObject at) => string.Join("\n", World.All<TextBlock>(at).Where(t => t.IsVisible).Select(t => t.Text));
            string all = Text(p);
            suite.Check(all.Contains("Practice mailbox", StringComparison.Ordinal) && w.Desk.Work.Mailbox.Accounts.All(a => all.Contains(a.Address.Address, StringComparison.Ordinal)), "Accounts names the open mailbox and every address");
            var can = Text(World.ById<WrapPanel>(p, "Mailbox.Can"));
            suite.Check(w.Desk.Work.Can(Capability.Send) && can.Contains("Send, reply and forward", StringComparison.Ordinal), "and what it can do", can);
            World.Click(World.ById<Button>(p, "Mailbox.OpenFolder")); await World.UntilAsync(() => opened != null, "the folder to open"); suite.Equal(w.Profile, opened, "Open folder opens this profile's folder");
            suite.Equal(Correspo.Live.OutlookProvider.Check().Message, World.ById<TextBlock>(p, "Mailbox.Outlook").Text, "Outlook's availability is what the provider reports");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "mailbox-light.png"));

            await p.PageAsync("Keyboard");
            var wrong = KeyList.All.SelectMany(g => g.Keys).Where(k => k.Command != null && Shortcuts.For(k.Key, k.Mods, true) != k.Command).Select(k => k.Label).ToList();
            suite.Equal("", string.Join(", ", wrong), "every listed mail shortcut does what the list says");
            var listed = KeyList.All.SelectMany(g => g.Keys).Select(k => k.Command).OfType<MailCommand>().ToHashSet();
            var bound = Enum.GetValues<Key>().Distinct().SelectMany(k => Enumerable.Range(0, 8).Select(m => Shortcuts.For(k, (ModifierKeys)m, true))).OfType<MailCommand>().ToHashSet();
            suite.Equal("", string.Join(", ", bound.Except(listed)), "and every mail command with a shortcut is listed");
            var keys = KeyList.All.SelectMany(g => g.Keys.Select(k => (Group: g.Title, k.Label, k.Text))).ToList();
            suite.Equal("Alt+Left, Alt+Right", string.Join(", ", keys.Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Label, @"(?<!Ctrl\+)(?<!Shift\+)\bAlt\+")).Select(k => k.Label)), "back and forward are listed, and no other shortcut needs Alt on its own");
            suite.Check(keys.Contains(("Writing", "Ctrl+Shift+V", "Paste as plain text")) && keys.Contains(("Writing", "Ctrl+H", "Highlight the selected text")) && keys.Any(k => k.Label == MainWindow.ListSearchKeys && k.Group == "Getting around"),
                "the list has pasting as plain text, highlighting and the search of the list on screen", string.Join(", ", keys.Where(k => k.Group == "Writing").Select(k => k.Label)));
            suite.Equal(keys.Count, World.All<PreferenceForm>(p).First(f => f.IsVisible).Finds.Count(f => f.Rank == 2), "and the page shows a row for every one of them");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "keyboard-light.png"));

            await p.PageAsync("Storage"); await World.UntilAsync(() => World.ById<TextBlock>(p, "Storage.Mail").Text != "…", "the sizes"); var clear = World.ById<Button>(p, "Storage.Clear"); string held = World.ById<TextBlock>(p, "Storage.Mail").Text;
            await World.ShotAsync(p, Path.Combine(suite.Evidence, $"storage-{Environment.TickCount64 % 1000}.png")); suite.Check(clear.IsEnabled ? held != "0 B" || World.ById<TextBlock>(p, "Storage.Files").Text != "0 B" : held == "0 B", "Storage shows how much the copies take", held);
            var files = Directory.GetFiles(w.Desk.Work.Root, "*", SearchOption.AllDirectories).Where(f => f.Contains("drafts") || f.Contains("outbox")).Order().ToArray(); int subjects = w.Main.Rows.Count;
            if (clear.IsEnabled) { World.Click(clear); await World.UntilAsync(() => World.ById<TextBlock>(p, "Storage.Said").Text.StartsWith("Cleared", StringComparison.Ordinal), "the copies to be cleared"); }
            suite.Check(World.ById<TextBlock>(p, "Storage.Mail").Text == "0 B" && !clear.IsEnabled && w.Main.Rows.Count == subjects && files.All(File.Exists), "one click clears them, and the list and the drafts stay", World.ById<TextBlock>(p, "Storage.Said").Text);
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "storage-cleared.png"));
            await p.PageAsync("About"); var about = World.All<AboutPage>(p).Single(); await about.Loading; await World.SettleAsync(100);
            suite.Check(about.Version == typeof(PreferencesWindow).Assembly.GetName().Version!.ToString(3), "About shows the program's version", about.Version);
            suite.Equal("Running natively on ARM64", AboutPage.Describe(System.Runtime.InteropServices.Architecture.Arm64, System.Runtime.InteropServices.Architecture.Arm64), "a native build says so");
            suite.Check(AboutPage.Describe(System.Runtime.InteropServices.Architecture.X64, System.Runtime.InteropServices.Architecture.Arm64).Contains("emulation", StringComparison.Ordinal), "and an emulated one says that");
            var missing = Shipped().Where(n => !about.Notices.Text.Contains(n, StringComparison.OrdinalIgnoreCase)).ToList();
            suite.Equal("", string.Join(", ", missing), "the notices name every library beside the program");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "about-light.png"));
            await p.CloseAsync("Cancel");

            // Windows deletes what a copy from the Store wrote when it is uninstalled. The person has to learn that before.
            bool Warns(PreferencesWindow window) => World.All<TextBlock>(window).Any(t => t.IsVisible && t.Text.Contains("when you uninstall it", StringComparison.Ordinal));
            p = await w.OpenPreferencesAsync("Storage"); bool ordinary = Warns(p); await p.CloseAsync("Cancel");
            Updates.FromStore = true; p = await w.OpenPreferencesAsync("Storage"); await World.SettleAsync(100); await World.ShotAsync(p, Path.Combine(suite.Evidence, "storage-store.png"));
            suite.Check(!ordinary && Warns(p), "a copy from the Store says on the Storage page what uninstalling deletes, and no other copy does"); await p.CloseAsync("Cancel");
            var store = new Updates(TimeProvider.System, () => true, _ => { }); suite.Check(!store.Works && store.Text == "Newer versions come through the Microsoft Store.", "and it leaves newer versions to the Store", store.Text);
        }
        finally { FileManager.FolderaPlace = null; FileManager.ProgramStart = null; PreferencesWindow.NoticesFolder = null; Updates.FromStore = false; }

        static IEnumerable<string> Shipped()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Ical.Net"] = "Ical.Net", ["NodaTime"] = "Noda Time", ["MimeKit.Core"] = "MimeKit", ["Microsoft.Windows.SDK.NET"] = "Windows SDK for .NET", ["WinRT.Runtime"] = "C#/WinRT" };
            foreach (var f in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(n => !n.StartsWith("Correspo", StringComparison.Ordinal)))
                yield return names.TryGetValue(f, out var known) ? known : f.StartsWith("SQLitePCLRaw", StringComparison.Ordinal) ? "SQLitePCLRaw" : f.StartsWith("Microsoft.Web.WebView2", StringComparison.Ordinal) ? "WebView2" : f;
        }
    }

    /// <summary>The practice service never adds a signature of its own, so this provider reports that one account's service does.</summary>
    static async Task ServiceSignatureAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "service", prefs: p => p.Theme = "Light", wrap: ServiceSigns.Around);
        await w.Desk.Work.Drafts.SaveSignatureAsync(new("own", "Own", "<p>Sam from Correspo</p>", []), default);
        w.Desk.Pref.Signatures["practice|"] = new("own", "own");
        var p = await w.OpenPreferencesAsync("Signatures");
        suite.Check(World.All<TextBlock>(World.ById<Border>(p, "Signatures.Service")).Any(t => t.Text.Contains(Post.Sam, StringComparison.Ordinal)), "Signatures says which account's service adds its own");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "signatures-service.png")); await p.CloseAsync("Cancel");
        await w.Desk.ComposeAsync(w.Main, ComposeMode.New, null, Post.Sam); var c = await w.Main.ComposedAsync();
        suite.Check(!(await c.Editor.HtmlAsync()).Contains("Sam from Correspo", StringComparison.Ordinal), "and Correspo adds none there");
    }

    static async Task ReadOnlyAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "readonly", prefs: p => p.Theme = "Light", wrap: p => ServiceSigns.Around(p, true));
        var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(150);
        string Text(string id) => string.Join("|", World.All<TextBlock>(World.ById<WrapPanel>(p, id)).Select(t => t.Text));
        suite.Equal("Outlook, read-only", World.ById<TextBlock>(p, "Mailbox.Name").Text, "a live mailbox is named as read-only");
        suite.Check(Text("Mailbox.Can").Contains("Read and search mail", StringComparison.Ordinal) && !Text("Mailbox.Can").Contains("Send", StringComparison.Ordinal), "it lists only reading as possible", Text("Mailbox.Can"));
        suite.Check(new[] { "Send, reply and forward", "Move and archive", "Delete", "Rules" }.All(t => Text("Mailbox.Cannot").Contains(t, StringComparison.Ordinal)), "and says what it can't do", Text("Mailbox.Cannot"));
        World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll.ScrollToEnd(); await World.SettleAsync(60); await World.ShotAsync(p, Path.Combine(suite.Evidence, "mailbox-readonly.png"));
        await p.PageAsync(Preferences.Replies); await p.Replies!.Ready; await World.SettleAsync(100);
        suite.Check(p.Replies.WhyText == "Outlook is connected read-only, so Correspo can't change anything in it." && !p.Replies.Mode.IsVisible && World.All<Correspo.Surface.MailEditorView>(p.Replies).All(e => !e.IsVisible),
            "in the read-only mailbox the page of automatic replies says why nothing can be changed, and offers nothing", p.Replies.WhyText);
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "replies-readonly-outlook.png")); await p.CloseAsync("Cancel");
    }

    static async Task ShapesAsync(Suite suite)
    {
        foreach (var (theme, name, scale, width, height) in new[] { ("Light", "narrow", 1.0, 560d, 440d), ("Dark", "text200", 2.0, 1180d, 940d), ("Light", "text150", 1.5, 1440d, 1140d), ("Dark", "default", 1.0, 960d, 760d) })
        {
            FrameWindow.ForcedTextScale = scale;
            try
            {
                await using var w = await World.OpenAsync(suite, "shape", prefs: p => { p.Theme = theme; p.Palette = "Lagoon"; });
                await w.Desk.Work.Drafts.SaveSignatureAsync(new("a", "Northline", "<p><b>Sam Haddad</b><br>Senior designer, Northline Studio</p><p style=\"color:#595959\">+44 20 7946 0102</p>", []), default);
                await w.Desk.Work.Drafts.SaveSignatureAsync(new("b", "توقيع عربي", "<p dir=\"rtl\">سام حداد<br>مصمم أول</p>", []), default);
                w.Desk.Pref.Signatures["practice|"] = new("a");
                var p = await w.OpenPreferencesAsync(); var area = SystemParameters.WorkArea; p.Width = Math.Min(width, area.Width); p.Height = Math.Min(height, area.Height);
                var bad = new List<string>(); var nameless = new List<string>(); double signature = 0, reply = 0; bool inSight = false;
                // Entirely inside the part that scrolls, as it stands when the page opens.
                bool Shown(FrameworkElement e) { var view = UI.Ancestor<ScrollViewer>(e)!; var at = e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize)); return e.IsVisible && at.Top >= -1 && at.Bottom <= view.ActualHeight + 1; }
                foreach (var page in p.Pages.ToArray())
                {
                    await p.PageAsync(page); if (page == "Signatures") await World.UntilAsync(() => p.Signatures!.Editor.Ready, "the signature editor");
                    if (page == Preferences.Replies) await World.UntilAsync(() => p.Replies!.EditorReady(0), "the reply text", 25);
                    await World.SettleAsync(120);
                    if (page == "Signatures") signature = p.Signatures!.Editor.ActualHeight;
                    if (page == Preferences.Replies) { reply = p.Replies!.EditorOf(0)!.ActualHeight; inSight = Shown(World.ById<TextBlock>(p, "Replies.Statement")) && Shown(p.Replies.Mode); }
                    bad.AddRange(PreferencesDriver.Clipped(p).Select(b => page + " " + b));
                    nameless.AddRange(World.All<Control>(p).Where(c => c.IsVisible && c.Focusable && c.IsTabStop && c is ButtonBase or TextBox or ComboBox or Slider or ListBox && c.TemplatedParent == null && string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(c)?.GetName())).Select(c => $"{page} {c.GetType().Name} {AutomationProperties.GetAutomationId(c)}"));
                    await World.ShotAsync(p, Path.Combine(suite.Evidence, $"{name}-{page.ToLowerInvariant().Replace(' ', '-')}.png"));
                }
                suite.Check(reply >= 100, $"the reply text keeps a height worth typing in, {name}", $"{reply:0}");
                suite.Check(inSight, $"what the mailbox does now and the switch for it are in sight without scrolling, {name}");
                suite.Check(signature >= 100, $"the signature keeps a height worth typing in, {name}", $"{signature:0}");
                suite.Equal(scale, p.Signatures!.Editor.Zoom, $"the signature editor follows the text size, {name}"); suite.Check(World.All<Border>(p.Signatures).Any(b => b.Child == p.Signatures.Editor && b.BorderThickness.Left > 0), $"and has its outline, {name}");
                suite.Equal("", string.Join(" | ", bad), $"nothing is cut off, {name}");
                suite.Equal("", string.Join(" | ", nameless.Distinct()), $"every control has a name, {name}");
                await p.CloseAsync("Cancel");
            }
            finally { FrameWindow.ForcedTextScale = null; }
        }
    }
}

/// <summary>Passes everything through, except that the first account's service signs its mail.</summary>
class ServiceSigns : DispatchProxy
{
    IMailProvider inner = null!; bool readOnly;
    public static IMailProvider Around(IMailProvider provider) => Around(provider, false);
    /// <param name="readOnly">Describes itself as a live mailbox that can only be read, instead of signing.</param>
    public static IMailProvider Around(IMailProvider provider, bool readOnly) { var p = Create<IMailProvider, ServiceSigns>(); var s = (ServiceSigns)(object)p; s.inner = provider; s.readOnly = readOnly; return p; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var result = method!.Invoke(inner, args);
        if (readOnly) return method.Name is "get_Info" or nameof(IMailProvider.InfoOf) ? (ProviderInfo)result! with { Live = true, Name = "Outlook", Capabilities = Capability.Read } : result;
        return method.Name == nameof(IMailProvider.AccountsAsync) ? Mark((Task<IReadOnlyList<Account>>)result!) : result;
        static async Task<IReadOnlyList<Account>> Mark(Task<IReadOnlyList<Account>> all) => (await all).Select(a => a.Id == Post.Sam ? a with { ServiceSignature = true } : a).ToList();
    }
}
