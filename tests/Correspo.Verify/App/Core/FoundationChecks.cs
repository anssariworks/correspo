using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>What every screen of 0.2 is built from: the type, the sizes, the accent as picked, icon buttons, scroll bars that stay out of the way, an Alt key that does nothing, and the settings that changed their default.</summary>
sealed class FoundationChecks : IChecks
{
    public string Area => "Foundations";
    public int Minimum => 136;
    public int Order => 23;

    const string Blue = "#1F35E0", Yellow = "#FFF3A0", Grey = "#808080";

    public async Task RunAsync(Suite suite)
    {
        Kept(suite);
        Colours(suite);
        Names(suite);
        await using var w = await World.OpenAsync(suite, "foundations", prefs: p => p.MarkRead = MarkRead.Never); var main = w.Main; await w.IndexedAsync();
        Fonts(suite, main);
        Sizes(suite, w);
        await ControlsAsync(suite, w);
        await QuestionsAsync(suite, w);
        await WordingAsync(suite, w);
        await ScrollBarsAsync(suite, w);
        await SurfacesAsync(suite, w);
        Alt(suite, w);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    // ---- Settings -----------------------------------------------------------------------------------------------------

    /// <summary>The few settings 0.1.0 reads here, in the shape it had them. Anything else in the file must not trouble it.</summary>
    sealed class Earlier { public string Theme { get; set; } = "System"; public bool Compact { get; set; } public bool DarkMessages { get; set; } public double SidebarWidth { get; set; } = 300; }

    static void Kept(Suite suite)
    {
        string folder = suite.Folder("settings"), file = Path.Combine(folder, "settings.json");
        var fresh = new Settings();
        suite.Check(fresh.DarkMessages && !fresh.ShowBackForward, "a new profile shows emails dark in a dark theme and has no Back and Forward buttons");
        File.WriteAllText(file, """{ "Theme": "Navy", "Compact": true, "DarkMessages": false, "SidebarWidth": 333 }""");
        var moved = Correspo.Shell.Settings.Load(file);
        suite.Check(moved.DarkMessages, "a 0.1.0 file had dark messages off only as its default, so 0.2 turns them on");
        suite.Check(moved is { Theme: "Navy", Compact: true, SidebarWidth: 333, ShowBackForward: false }, "and keeps everything that was chosen", $"{moved.Theme} {moved.Compact} {moved.SidebarWidth}");
        moved.DarkMessages = false; moved.ShowBackForward = true; moved.Save(file);
        var again = Correspo.Shell.Settings.Load(file);
        suite.Check(!again.DarkMessages, "turned off in 0.2, dark messages stay off: the change of default happens once");
        suite.Check(again.ShowBackForward, "the Back and Forward choice is kept");
        suite.Equal(Correspo.Shell.Settings.Current, again.Version, "the file says which defaults it was written with");
        Earlier? old = null; string problem = "";
        try { old = JsonSerializer.Deserialize<Earlier>(File.ReadAllText(file), new JsonSerializerOptions { WriteIndented = true }); } catch (JsonException ex) { problem = ex.Message; }
        suite.Check(old is { Theme: "Navy", Compact: true, DarkMessages: false, SidebarWidth: 333 }, "0.1.0 still reads a file that 0.2 wrote", problem);
        File.WriteAllText(file, JsonSerializer.Serialize(old));
        suite.Check(Correspo.Shell.Settings.Load(file) is { Theme: "Navy", Compact: true }, "and 0.2 reads it again after 0.1.0 wrote it back");
    }

    // ---- Names that hide WPF's own ------------------------------------------------------------------------------------

    /// <summary>Members that take the name of a member their class inherits from WPF, which then is out of reach under that name. The compiler says so in warning CS0108,
    /// and the suite builds with warnings out of sight. A method with other parameters is an overload and hides nothing; a member of the shell's own base classes is the shell's business.</summary>
    internal static List<string> Hiding(Assembly assembly)
    {
        const BindingFlags own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly, every = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        static bool Reach(MethodBase? m) => m is { IsPublic: true } or { IsFamily: true } or { IsFamilyOrAssembly: true };
        static bool Seen(MemberInfo m) => m switch
        {
            MethodBase method => Reach(method), FieldInfo f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly, PropertyInfo p => Reach(p.GetMethod) || Reach(p.SetMethod), EventInfo e => Reach(e.AddMethod),
            System.Type t => t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem, _ => false
        };
        static bool Overrides(MethodInfo? m) => m != null && m.GetBaseDefinition() != m;
        static string Shape(MethodInfo m) => m.GetGenericArguments().Length + ":" + string.Join(',', m.GetParameters().Select(p => p.ParameterType.ToString()));
        var found = new List<string>();
        foreach (var type in assembly.GetTypes().Where(t => t.IsClass && !t.Name.Contains('<') && t.BaseType is { } b && b != typeof(object)))
            foreach (var m in type.GetMembers(own))
            {
                if (m is ConstructorInfo or MethodInfo { IsSpecialName: true } || m.Name.Contains('<') || m.Name.Contains('.')) continue;
                if (m is MethodInfo o && Overrides(o) || m is PropertyInfo p && (Overrides(p.GetMethod) || Overrides(p.SetMethod)) || m is EventInfo e && Overrides(e.AddMethod)) continue;
                var hidden = type.BaseType!.GetMember(m.Name, every).Where(h => h.DeclaringType?.Assembly != assembly && Seen(h)).ToList();
                if (hidden.Count == 0 || m is MethodInfo method && hidden.All(h => h is MethodInfo i && Shape(i) != Shape(method))) continue;
                found.Add($"{type.Name}.{m.Name} hides {hidden[0].DeclaringType!.Name}.{m.Name}");
            }
        return [.. found.Distinct()];
    }
    static void Names(Suite suite)
    {
        var shell = Hiding(typeof(MainWindow).Assembly);
        suite.Check(shell.Count == 0, "no member of the shell takes the name of a member it inherits from WPF, so the build has no warning of that kind to hide", string.Join(", ", shell));
        // The detector at work on a class that does it on purpose.
        suite.Check(Hiding(typeof(FoundationChecks).Assembly).Order().SequenceEqual(["Hider.Clip hides UIElement.Clip", "Hider.Drop hides UIElement.Drop"]), "a method called Drop and a nested type called Clip in a WPF element are both found, an overload and an override are not", string.Join(", ", Hiding(typeof(FoundationChecks).Assembly)));
        var others = new[] { typeof(MailEditorView).Assembly }.SelectMany(Hiding).ToList();
        suite.Metric("Names that hide WPF's own outside the shell", others.Count == 0 ? "none" : string.Join(", ", others));
    }
#pragma warning disable CS0108, CS0067, CA1822
    /// <summary>What <see cref="Hiding"/> must find, and what it must leave alone.</summary>
    sealed class Hider : FrameworkElement
    {
        internal void Drop() { }
        internal sealed record Clip(int Width);
        internal void Measure(int width, int height) { }
        protected override Size MeasureOverride(Size room) => room;
    }
#pragma warning restore CS0108, CS0067, CA1822

    // ---- Colour -------------------------------------------------------------------------------------------------------

    static void Colours(Suite suite)
    {
        foreach (var (theme, page) in new[] { ("light", "#FFFFFF"), ("dark", "#1D1F23") })
            foreach (var (name, hex) in new[] { ("deep blue", Blue), ("pale yellow", Yellow), ("mid grey", Grey) })
            {
                var seed = UI.ColorOf(hex).Color; var c = Palette.ColorsFor("Custom", hex, UI.ColorOf(page).Color); string what = $"{name} on {theme}";
                suite.Equal(seed, c["AccentFill"], $"{what}: fills take the accent exactly as picked");
                suite.Check(Palette.Ratio(c["OnAccent"], seed) >= 4.5 && (c["OnAccent"] == Colors.White || c["OnAccent"] == Colors.Black), $"{what}: black or white reads on the fill", Palette.Ratio(c["OnAccent"], seed).ToString("0.00"));
                var worst = (from text in new[] { "Ink", "Sub", "Accent" } from surface in new[] { "Paper", "Parent", "ColumnHover", "Bar", "Pick", "Hover", "Field", "Search" } where text != "Accent" || surface is not ("Pick" or "Search") select (Pair: text + " on " + surface, Ratio: Palette.Ratio(c[text], c[surface]))).MinBy(x => x.Ratio);
                suite.Check(worst.Ratio >= 4.5, $"{what}: text and accent text read on every surface, the shaded ones included", $"{worst.Pair} {worst.Ratio:0.00}");
                double count = Math.Min(Palette.Ratio(c["Accent"], c["Pick"]), Palette.Ratio(c["Accent"], c["SearchOn"])); suite.Check(count >= 3, $"{what}: a strong count in the accent is found on the strongest greys too (the owner wants the accent unbleached, 26 December 2026)", count.ToString("0.00"));
                double mark = new[] { "Paper", "Bar", "Tabs", "Canvas", "Field" }.Min(s => Palette.Ratio(c["AccentMark"], c[s]));
                suite.Check(mark >= 3, $"{what}: rings and bars can be found", mark.ToString("0.00"));
                double pick = Palette.Ratio(c["Pick"], c["Paper"]), hover = Palette.Ratio(c["Hover"], c["Paper"]);
                suite.Check(pick >= 1.15 && hover >= 1.06 && pick > hover, $"{what}: selection and hover show against the page", $"{pick:0.00} {hover:0.00}");
            }
        // The owner's own pair. White mixed into a deep blue made a pale lilac of it: the hue has to stay, and nearly all of the strength.
        {
            var c = Palette.ColorsFor("Custom", "#002EE3", UI.ColorOf("#171513").Color); static double Strength(Color x) { double top = Math.Max(x.R, Math.Max(x.G, x.B)), low = Math.Min(x.R, Math.Min(x.G, x.B)); return (top - low) / 255; }
            suite.Check(Strength(c["Accent"]) >= .62 && Strength(c["AccentMark"]) >= .75 && c["Accent"].B > 240 && c["AccentMark"].B > 240, "a deep blue on black stays blue in words, lines and rings", $"{c["Accent"]} {c["AccentMark"]}");
        }
        foreach (string page in new[] { "#FFFFFF", "#171513" }) foreach (string pick in new[] { "Chalk", "Ink", "Ocean" })
        {
            var c = Palette.ColorsFor(pick, null, UI.ColorOf(page).Color); double seen = Math.Min(Palette.Ratio(c["AccentFill"], c["Paper"]), Palette.Ratio(c["AccentFill"], c["Bar"]));
            suite.Check(seen >= 1.35 && Palette.Ratio(c["OnAccent"], c["AccentFill"]) >= 4.5 && Palette.Ratio(c["OpenSub"], c["AccentFill"]) >= 4.5 && (c["OpenFlag"] is { R: > 200, G: < 90, B: < 90 } || c["AccentFill"] is { R: > 170, G: < 130, B: < 130 } && c["OpenFlag"] == c["OnAccent"]), $"{pick} on {page}: a filled button is seen and read, and so is an open email", $"{c["AccentFill"]} {seen:0.00}");
        }
        // A shade is the page with some of its text colour in it, as in Foldera. The accent has no part in it, whatever it is.
        var greys = new[] { "Pick", "Hover", "Chosen", "Search", "Field", "Line", "Parent", "ColumnHover", "Bar", "HoverVeil", "PickVeil" };
        foreach (string page in new[] { "#FFFFFF", "#1B1B1D" })
        {
            var maps = new[] { Blue, "#C2185B", "#2E7D32" }.Select(a => Palette.ColorsFor("Custom", a, UI.ColorOf(page).Color)).ToList();
            var tinted = greys.Where(g => maps.Select(m => m[g]).Distinct().Count() > 1 || maps[0][g] is var c && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 6).ToList();
            suite.Check(tinted.Count == 0, $"on {page} every shade for hovering, pressing, choosing and searching is a neutral grey, the same with any accent", string.Join(", ", tinted.Select(g => g + " " + maps[0][g])));
            suite.Check(Palette.Ratio(maps[0]["Pick"], maps[0]["Paper"]) > Palette.Ratio(maps[0]["Hover"], maps[0]["Paper"]) && Palette.Ratio(maps[0]["Chosen"], maps[0]["Paper"]) > Palette.Ratio(maps[0]["Pick"], maps[0]["Paper"]), $"and on {page} hover, pressed and chosen are three steps of it");
        }
    }

    // ---- Type ---------------------------------------------------------------------------------------------------------

    static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "src", "Correspo.App", "UI.cs"))) return d.FullName;
        return "";
    }

    static void Fonts(Suite suite, MainWindow main)
    {
        var found = new List<string>();
        foreach (var family in new[] { Correspo.Shell.Type.Text, Correspo.Shell.Type.Display, Correspo.Shell.Type.Small, Correspo.Shell.Type.Icons, Correspo.Shell.Type.Mono })
            found.Add(new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal).TryGetGlyphTypeface(out var face) ? face.Win32FamilyNames.Values.First() : "MISSING " + family.Source);
        suite.Check(found.Take(3).All(f => f.StartsWith("Segoe UI", StringComparison.Ordinal)) && !found.Any(f => f.StartsWith("MISSING", StringComparison.Ordinal)), "every font of the shell resolves to a real face, and the text face is Segoe UI", string.Join(", ", found));
        suite.Metric("fonts", string.Join(", ", found));
        suite.Check(ReferenceEquals(main.FontFamily, Correspo.Shell.Type.Text) && main.FontSize == Correspo.Shell.Type.Body, "the window's text is the body size of the shell's font");
        suite.Check(Correspo.Shell.Type.Text.Source == "Segoe UI" && TextOptions.GetTextFormattingMode(main) == TextFormattingMode.Ideal && TextOptions.GetTextRenderingMode(main) == TextRenderingMode.Auto && TextOptions.GetTextHintingMode(main) == TextHintingMode.Auto,
            "text is Segoe UI with Windows' own smoothing, as Foldera draws it (the owner's decision of 22 December 2026; it was Segoe UI Variable with grey smoothing)");
        var deep = main.CommandButton(MailCommand.New);
        suite.Check(TextOptions.GetTextFormattingMode(deep) == TextFormattingMode.Ideal && TextOptions.GetTextRenderingMode(deep) == TextRenderingMode.Auto, "and so is everything inside the window");
        suite.Check(ReferenceEquals(UI.LabelText("x", size: 20).FontFamily, Correspo.Shell.Type.Display) && ReferenceEquals(UI.LabelText("x", size: 12).FontFamily, Correspo.Shell.Type.Small) && ReferenceEquals(UI.LabelText("x").FontFamily, Correspo.Shell.Type.Text),
            "large, small and body text all take the shell's font from the one place that names it");
        var menu = new ContextMenu(); var option = UI.Option("Sample", () => { }); menu.Items.Add(option); var tip = new ToolTip { Content = "Sample" };
        menu.Style = (Style)Application.Current.FindResource(typeof(ContextMenu)); option.Style = (Style)Application.Current.FindResource(typeof(MenuItem)); tip.Style = (Style)Application.Current.FindResource(typeof(ToolTip));
        suite.Check(ReferenceEquals(menu.FontFamily, Correspo.Shell.Type.Text) && TextOptions.GetTextRenderingMode(menu) == TextRenderingMode.Auto, "menus, which open in a window of their own, use the same type");
        suite.Check(ReferenceEquals(tip.FontFamily, Correspo.Shell.Type.Small) && tip.FontSize == Correspo.Shell.Type.Caption, "tool tips too, at caption size");
        suite.Equal(Metric.MenuRow, option.MinHeight, "a menu row has the height of the spec");

        string root = Root(); var literals = new List<string>();
        if (root.Length > 0)
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Correspo.App")).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal)))
            {
                if (Path.GetFileName(file) == "UI.cs") continue;
                int n = 0;
                foreach (var line in File.ReadLines(file)) { n++; if (Regex.IsMatch(line, """(FontFamily\s*=\s*(new\s*(FontFamily)?\()?|new\s+FontFamily\(|new\s+Typeface\()\s*"[^"{]""")) literals.Add($"{Path.GetFileName(file)}:{n}"); }
            }
        suite.Check(root.Length > 0 && literals.Count == 0, "no font is named anywhere in the shell but in Type", root.Length == 0 ? "the source was not found" : string.Join(", ", literals));
    }

    // ---- Sizes --------------------------------------------------------------------------------------------------------

    static void Sizes(Suite suite, World w)
    {
        var main = w.Main; var command = UI.Tool("Sample", Icons.Clock, () => { }, "Sample");
        var d = new Dialog(main, "Sizes") { ShowActivated = false }; d.Put(command); d.Show(); d.UpdateLayout();
        suite.Equal("48 36 38 52 92 32 34 34 12 16", $"{Metric.TitleBar} {Metric.SidebarRow} {Metric.SubjectRow} {Metric.RowTwo} {Metric.MessageRow} {Metric.IconButton} {Metric.MenuRow} {Metric.Field} {Metric.IconLabel} {Metric.Group}", "the sizes are those of the spec");
        suite.Equal("48 36 12 4 16 20 24 20 28", $"{Metric.CommandBar} {Metric.Command} {Metric.ButtonPad} {Metric.ButtonGap} {Metric.Pane} {Metric.PaneWide} {Metric.ReaderSide} {Metric.ReaderTop} {Metric.ReaderText}", "for the command bar, the panes and the reader too");
        suite.Equal("4 8 12 16 20 24 32", $"{Space.X1} {Space.X2} {Space.X3} {Space.X4} {Space.X5} {Space.X6} {Space.X8}", "the grid is 4 px");
        suite.Equal(48d, main.BandHeight, "the title bar is 48 high");
        suite.Equal(12d, command.Padding.Left, "a button has 12 at its sides");
        var label = ((StackPanel)command.Content).Children.OfType<TextBlock>().Last();
        suite.Equal(12d, label.Margin.Left, "and 12 between its icon and its label");
        static double Field() => new TextBox { Style = (Style)Application.Current.FindResource(typeof(TextBox)) }.MinHeight;
        suite.Equal(34d, Field(), "a field is 34 high");
        w.Desk.Pref.Compact = true; w.Desk.Restyle(); main.UpdateLayout(); d.UpdateLayout();
        suite.Equal("42 9 8 28 28", $"{main.BandHeight} {command.Padding.Left} {label.Margin.Left} {Field()} {Metric.IconButton}", "Compact brings the tighter sizes back at once, in windows that are already open");
        suite.Equal("42 28 30 52 26", $"{Metric.TitleBar} {Metric.SidebarRow} {Metric.SubjectRow} {Metric.MessageRow} {Metric.MenuRow}", "and every size has its compact value");
        w.Desk.Pref.Compact = false; w.Desk.Restyle(); main.UpdateLayout(); d.UpdateLayout();
        suite.Equal("48 12 12 34", $"{main.BandHeight} {command.Padding.Left} {label.Margin.Left} {Field()}", "and roomy again without a restart");
        d.Close();
    }

    // ---- Icon buttons, fills --------------------------------------------------------------------------------------------

    static Color? Fill(Brush? b) => (b as SolidColorBrush)?.Color;

    async Task ControlsAsync(Suite suite, World w)
    {
        var main = w.Main; int clicks = 0; var opened = new List<bool>();
        w.Desk.Pref.Palette = "Custom"; w.Desk.Pref.Custom = Blue; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle();
        var blue = UI.ColorOf(Blue).Color;
        var d = new Dialog(main, "Foundations", 520);
        var clock = UI.IconButton("Latest mail", Icons.Clock, () => clicks++); var search = UI.IconButton("Search subjects  Ctrl+E", Icons.Search, () => { }); var mail = UI.IconButton("New mail", MailIcons.NewMail(), () => { });
        var chevron = UI.Chevron("Show recipients", false, opened.Add);
        var row = UI.Line(clock, search, mail, UI.IconButton("Sort", Icons.Sort, () => { }), UI.IconButton("Light or dark", Icons.Sun, () => { }), UI.IconButton("Dark", Icons.Moon, () => { }), UI.IconButton("Folder", Icons.Folder, () => { }),
            UI.IconButton("Flagged", Icons.FlagFilled, () => { }, "Problem"), UI.IconButton("Done", Icons.Tick, () => { }), chevron);
        d.Put(row);
        // "they are not matching the other buttons' language. Especially the new events one looks misaligned with new online meeting."
        {
            var signs = new (string Name, Button Button)[] { ("New mail", Command(MailCommand.New)), ("New event", Command(MailCommand.NewMeeting)), ("New online meeting", Command(MailCommand.NewOnline)), ("Move", Command(MailCommand.Move)) }; Button Command(MailCommand c) => main.CommandButton(c);
            var sizes = signs.Select(x => { var icon = ((Panel)x.Button.Content).Children.OfType<FrameworkElement>().First(); return (x.Name, Size: icon is TextBlock t ? t.FontSize : icon.Width, Centred: icon.VerticalAlignment == VerticalAlignment.Center); }).ToList();
            suite.Check(sizes.All(x => x.Size == Metric.Glyph && x.Centred), "New mail and New event are as large as the icons beside them and stand on the same line", string.Join(", ", sizes));
            foreach (var (made, from) in new[] { (MailIcons.NewMail(), Icons.Mail), (MailIcons.NewEvent(), Icons.Calendar), (MailIcons.Accounts(), Icons.Menu) })
            {
                var shape = World.All<System.Windows.Shapes.Path>(((Viewbox)made).Child).Single().Data.Bounds; var plain = new FormattedText(from, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Correspo.Shell.Type.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Metric.Glyph, Brushes.Black, 1).BuildGeometry(new()).Bounds;
                suite.Check(Math.Abs(shape.Left - plain.Left) < .1 && Math.Abs(shape.Top - plain.Top) < .1 && shape.Right <= Metric.Glyph + .1 && shape.Bottom <= Metric.Glyph + .1, $"the outline under {(from == Icons.Mail ? "the plus of New mail" : from == Icons.Calendar ? "the plus of New event" : "the accounts, beside the three lines,")} is that of the icon font, with nothing above it and nothing beyond its square", $"{shape} for {plain}");
            }
        }
        var toggle = Tools.Switch("Sample switch", true, _ => { }); var box = new CheckBox { Content = "Sample choice", IsChecked = true }; var slider = new Slider { Minimum = 0, Maximum = 10, Value = 6, Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        d.Put(UI.Line(toggle, box), 12); d.Put(slider, 12);
        var lines = new TextBox { Text = string.Join("\n", Enumerable.Range(1, 40).Select(i => "Line " + i)), AcceptsReturn = true, Height = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; UI.Named(lines, "Sample lines"); d.Put(lines, 12);
        var combo = new ComboBox { ItemsSource = Enumerable.Range(1, 60).Select(i => "Choice " + i).ToList(), SelectedIndex = 0, Width = 200, HorizontalAlignment = HorizontalAlignment.Left, MaxDropDownHeight = 180 }; UI.Named(combo, "Sample list"); d.Put(combo, 12);
        T Styled<T>(string style, string words) where T : ContentControl, new() => UI.Named(new T { Style = (Style)Application.Current.FindResource(style), Content = words, MinHeight = 28 }, words); var radio = Tools.Radio("One of them", "sample", true); var picked = new Swatch("sample", "Colour", "Blue", "Blue", Colors.Blue, false);
        var small = new List<Control> { Styled<Button>("Tab", "A tab"), Styled<Button>("Link", "A title that is a link"), Styled<ToggleButton>("Reveal", "A part that opens"), Styled<ToggleButton>("Choice", "Monday"), radio, picked, toggle, clock, chevron }; d.Put(UI.Line([.. small.Take(6)]), 12);
        var day = UI.Named(new DatePicker { SelectedDate = new DateTime(2026, 12, 29), Width = 156, Height = Metric.Field }, "Sample day"); var time = new TimeBox("Sample time") { Value = new(9, 0, 0) }; d.Put(UI.Line(day, time), 12);
        var go = d.Add("Send", 1, primary: true); small.Add(d.Add("Cancel", -1));
        d.ShowActivated = false; d.Show(); await World.SettleAsync(200);
        try
        {
            suite.Equal("32 x 32", $"{clock.ActualWidth} x {clock.ActualHeight}", "an icon button is a 32 px square");
            var glyph = (TextBlock)clock.Content;
            suite.Check(glyph.FontSize == 16 && ReferenceEquals(glyph.FontFamily, Correspo.Shell.Type.Icons), "around a 16 px glyph");
            var ring = (Border)clock.Template.FindName("ring", clock); var back = (Border)clock.Template.FindName("box", clock);
            suite.Check(back.CornerRadius == new CornerRadius(6) && back.BorderThickness == default && Fill(ring.BorderBrush) == Colors.Transparent && Fill(back.Background) == Colors.Transparent, "with round corners and no outline or fill of its own");
            suite.Check(ring.BorderThickness == new Thickness(2), "its focus ring is 2 px");
            // "ill keep your suggestion": one look for the place of the keyboard on everything small, and the short line only where a ring would not be seen.
            string Marked(Control c)
            {
                Ring.SetShown(c, true); c.UpdateLayout(); var mark = Palette.Of("AccentMark"); try { return string.Join("+", World.All<Border>(c).Where(b => b.IsVisible && b.BorderThickness.Left > 0 && b.Name != "track" && Fill(b.BorderBrush) == mark).Select(b => b.BorderThickness.Left).Concat(World.All<System.Windows.Shapes.Ellipse>(c).Where(e => e.Name == "focus" && Fill(e.Stroke) == mark).Select(e => e.StrokeThickness))); } finally { Ring.SetShown(c, false); }
            }
            var odd = small.Select(c => (Name: AutomationProperties.GetName(c) is { Length: > 0 } n ? n : c.ToString(), Ring: Marked(c))).Where(c => c.Ring != "2").ToList(); suite.Check(odd.Count == 0, "everything small has the same ring of 2 where the keyboard is", string.Join(", ", odd.Select(o => $"{o.Name}: {o.Ring}")));
            suite.Check(Marked(go) == "" && go.Template.FindName("here", go) is Border { Width: 16, Height: 2 }, "and a filled button keeps its short line");
            // Fields for a day and a time look like a search field.
            foreach (var (field, what) in new (Control, string)[] { (day, "a day"), (time, "a time") })
            {
                var frame = (Border)field.Template.FindName("frame", field); suite.Check(frame.BorderThickness == default && frame.CornerRadius == new CornerRadius(10) && Fill(frame.Background) == Palette.Of("Search") && field.ActualHeight == Metric.Field, $"a field for {what} is grey, without an outline, with corners of 10", $"{frame.BorderThickness}, {frame.CornerRadius}, {Fill(frame.Background)}, {field.ActualHeight}");
            }
            day.IsDropDownOpen = true; await World.SettleAsync(200); var sheet = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(h => h.RootVisual).OfType<DependencyObject>().SelectMany(World.All<System.Windows.Controls.Primitives.CalendarItem>).FirstOrDefault();
            var ground = sheet == null ? null : World.All<Border>(sheet).FirstOrDefault(b => b.Padding.Left == 12); suite.Check(ground != null && ground.BorderThickness == default && Fill(ground.Background) == Palette.Of("Menu"), "the month that opens has the shade of a menu and no outline", $"{ground?.BorderThickness}"); if (ground != null) ScheduleChecks.Pictures(ground, Path.Combine(suite.Evidence, "date-month-light.png")); day.IsDropDownOpen = false;
            suite.Check(AutomationProperties.GetName(clock) == "Latest mail" && (string)clock.ToolTip == "Latest mail" && AutomationProperties.GetName(search) == "Search subjects" && (string)search.ToolTip == "Search subjects  Ctrl+E", "its name is its tool tip, and the shortcut stays out of the name");
            World.Click(clock); suite.Equal(1, clicks, "and a click runs it");
            suite.Check(mail.Content is Viewbox { Child: Canvas { Children.Count: 1 } } drawn && drawn.Width == Metric.Glyph, "the new mail icon is an envelope with a plus, as large as the other icons");
            suite.Check(chevron.ActualWidth == 32 && chevron.ActualHeight == 32 && chevron.IsChecked == false, "the chevron that opens a part is the same button");
            chevron.IsChecked = true; chevron.IsChecked = false;
            suite.Check(opened.SequenceEqual([true, false]) && AutomationProperties.GetName(chevron) == "Show recipients", "it reports opening and closing");
            var glyphs = typeof(Icons).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);
            new Typeface(Correspo.Shell.Type.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var font);
            var boxes = glyphs.Where(g => g.Value.Length != 1 || font == null || !font.CharacterToGlyphMap.ContainsKey(g.Value[0])).Select(g => g.Key).ToList();
            suite.Check(glyphs.Count >= 20 && boxes.Count == 0, "every named icon exists in the icon font", string.Join(", ", boxes));
            suite.Check(new[] { "Clock", "Search", "Sort", "Sun", "Moon", "Folder", "FlagFilled", "Tick", "ChevronDown", "ChevronRight" }.All(glyphs.ContainsKey), "the icons the spec asks for have names");
            var kinds = Enum.GetValues<FolderKind>().ToDictionary(k => k, Folders.Glyph); var special = new[] { FolderKind.Inbox, FolderKind.Sent, FolderKind.Drafts, FolderKind.Deleted, FolderKind.Junk, FolderKind.Archive, FolderKind.Outbox };
            suite.Check(kinds.Values.All(glyphs.ContainsValue) && kinds[FolderKind.Inbox] == Icons.Inbox && kinds[FolderKind.Junk] == Icons.Junk && kinds[FolderKind.Outbox] == Icons.Outbox && special.Select(k => kinds[k]).Append(Icons.Folder).Distinct().Count() == special.Length + 1,
                "every kind of mail folder shows a named icon, and the inbox, junk and the outbox each have one of their own", string.Join(' ', kinds.Where(k => !glyphs.ContainsValue(k.Value)).Select(k => $"{k.Key} U+{(int)k.Value[0]:X4}")));
            string commands = Root().Length == 0 ? "\\uFFFF" : File.ReadAllText(Path.Combine(Root(), "src", "Correspo.App", "Commands.cs"));
            suite.Check(!Regex.IsMatch(commands, @"\\u[0-9A-Fa-f]{4}"), "and the commands name no glyph by its number", string.Join(' ', Regex.Matches(commands, @"\\u[0-9A-Fa-f]{4}").Select(m => m.Value)));

            suite.Equal(blue, Fill(go.Background), "the primary button is the accent exactly as picked");
            suite.Equal(Colors.White, Fill(go.Foreground), "with white on a deep blue");
            suite.Check(Fill(go.Background) != Palette.Of("Accent") || Palette.Of("Accent") == blue, "never the adjusted shade that is kept for text");
            var track = (Border)toggle.Template.FindName("track", toggle); var dot = (System.Windows.Shapes.Ellipse)toggle.Template.FindName("dot", toggle);
            suite.Check(Fill(track.Background) == blue && Fill(dot.Fill) == Colors.White, "a switch that is on is filled with it");
            suite.Check(Fill((Brush)box.FindResource("CheckBoxCheckBackgroundFillChecked")) == blue && Fill((Brush)box.FindResource("CheckBoxCheckGlyphForeground")) == Colors.White && Fill((Brush)slider.FindResource("SliderThumbBackground")) == blue, "and so are ticked boxes and sliders");
            var thumb = World.All<Border>(main).Where(b => b.IsVisible && Fill(b.Background) == blue).ToList();
            suite.Check(thumb.Count > 0, "the chosen segment of the message filter is filled with it");
            suite.Check(World.All<RadioButton>(main).Any(r => r.IsVisible && r.IsChecked == true && Fill(r.Foreground) == Colors.White), "with its label in white");
            await World.ShotAsync(d, Path.Combine(suite.Evidence, "foundation-controls-light.png")); await World.ShotAsync(main, Path.Combine(suite.Evidence, "foundation-blue-light.png"));
            w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(300);
            suite.Check(Fill(go.Background) == blue && Fill(track.Background) == blue, "a dark theme keeps the same fill");
            suite.Check(Palette.Ratio(Palette.Of("Accent"), Palette.Of("Paper")) >= 4.5 && Palette.Of("Accent") != blue, "while accent text is lightened until it reads", Palette.Hex("Accent"));
            await World.ShotAsync(d, Path.Combine(suite.Evidence, "foundation-controls-dark.png")); await World.ShotAsync(main, Path.Combine(suite.Evidence, "foundation-blue-dark.png"));
            foreach (var (name, hex) in new[] { ("yellow", Yellow), ("grey", Grey) })
            {
                w.Desk.Pref.Custom = hex; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200);
                var on = Palette.Of("OnAccent");
                suite.Check(Fill(go.Background) == UI.ColorOf(hex).Color && Fill(go.Foreground) == on && on == Colors.Black, $"a {name} accent fills the button exactly, with black on it");
                await World.ShotAsync(d, Path.Combine(suite.Evidence, $"foundation-controls-{name}-light.png")); await World.ShotAsync(main, Path.Combine(suite.Evidence, $"foundation-{name}-light.png"));
                w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(200);
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"foundation-{name}-dark.png"));
            }
            w.Desk.Pref.Custom = Blue; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200);

            // Scroll bars inside the theme's own controls.
            var inner = UI.Child<ScrollViewer>(lines)!; var bars = Scrolling.Bars(inner).ToList();
            suite.Check(bars.Count == 2 && bars[0].Visibility == Visibility.Visible && bars[0].Opacity == 0 && !bars[0].IsHitTestVisible, "a text box with more lines than fit has a scroll bar that stays hidden until needed");
            inner.ScrollToVerticalOffset(60); await World.SettleAsync(150);
            suite.Check(bars[0].Opacity == 1 && bars[0].IsHitTestVisible, "and shows while the text scrolls");
            combo.IsDropDownOpen = true; await World.SettleAsync(300);
            var popup = combo.Template.FindName("PART_Popup", combo) as Popup; var list = popup?.Child == null ? null : UI.Child<ScrollViewer>(popup.Child) ?? popup.Child as ScrollViewer;
            var listBars = list == null ? [] : Scrolling.Bars(list).ToList();
            suite.Check(listBars.Count == 2 && listBars[0].ActualWidth == 14 && listBars[0].Opacity == 0, "the list of a combo box has the same hidden bar", list == null ? "no list" : $"{listBars.Count} bars");
            combo.IsDropDownOpen = false;
            var menu = UI.Pop(clock, Enumerable.Range(1, 80).Select(i => (Control)UI.Option("Option " + i, () => { }))); await World.SettleAsync(300);
            var menuView = UI.Child<ScrollViewer>(menu); var menuBars = menuView == null ? [] : Scrolling.Bars(menuView).ToList();
            suite.Check(menuBars.Count == 2 && menuBars[0].Opacity == 0 && !World.All<RepeatButton>(menuBars[0]).Any(r => r.ActualHeight > 0 && World.All<TextBlock>(r).Any()), "and so has a menu too long for the screen", menuView == null ? "no scroll viewer" : $"{menuBars.Count} bars");
            suite.Check(World.All<MenuItem>(menu).First().ActualHeight >= Metric.MenuRow, "whose rows are 34 high", World.All<MenuItem>(menu).First().ActualHeight.ToString("0.#"));
            var first = World.All<MenuItem>(menu).First(); bool open = menu.IsOpen;
            suite.Check(Sys(first, Key.LeftAlt, false, 0x12) && Sys(first, Key.LeftAlt, true) && Sys(first, Key.F10) && menu.IsOpen == open, "Alt does nothing in a menu either: it never reaches the menu, which would close", open ? "open" : "the menu had closed by itself");
            menu.IsOpen = false;
            await TicksAsync(suite, w, clock);
        }
        finally { d.Close(); w.Desk.Pref.Palette = "Ocean"; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); }
        await World.SettleAsync(100);
    }

    // ---- Ticks in menus -----------------------------------------------------------------------------------------------

    /// <summary>An element as it is drawn, whatever window it is in. Menus open in windows of their own, which a picture of the main window leaves out.</summary>
    internal static System.Windows.Media.Imaging.RenderTargetBitmap Drawn(FrameworkElement e, double scale = 1)
    {
        double width = e.ActualWidth, height = e.ActualHeight; var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(e) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); bitmap.Render(visual);
        return bitmap;
    }
    internal static void Save(System.Windows.Media.Imaging.BitmapSource picture, string file)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); using var stream = File.Create(file); encoder.Save(stream);
    }
    internal static int[] Pixels(System.Windows.Media.Imaging.BitmapSource picture) { var all = new int[picture.PixelWidth * picture.PixelHeight]; picture.CopyPixels(all, picture.PixelWidth * 4, 0); return all; }
    /// <summary>What a menu row's tick puts on the screen: the row is drawn as it is and again with its mark turned round. The pixels that differ, and how far from the left the last of them lies.</summary>
    static (int Count, int Right) Tick(MenuItem row)
    {
        bool was = row.IsChecked; row.UpdateLayout(); var with = Drawn(row); row.IsChecked = !was; row.UpdateLayout(); var without = Drawn(row); row.IsChecked = was; row.UpdateLayout();
        if (with.PixelWidth != without.PixelWidth || with.PixelHeight != without.PixelHeight) return (-1, 0);
        int[] a = Pixels(with), b = Pixels(without); int count = 0, right = 0;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) { count++; right = Math.Max(right, i % with.PixelWidth); }
        return (count, right);
    }

    /// <summary>An option that is chosen must show its tick in the menu as it opens on screen. The theme draws one only on an item that says it may carry one.</summary>
    static async Task TicksAsync(Suite suite, World w, Button anchor)
    {
        var main = w.Main; int ran = 0;
        var bare = new MenuItem { Header = "Same words", IsChecked = true };
        var menu = UI.Pop(anchor, [UI.Option("Same words", () => ran++, check: true), UI.Option("Same words", () => ran++, check: false), UI.Option("Same words", () => ran++), bare]); await World.SettleAsync(300);
        var rows = World.All<MenuItem>(menu).ToList(); var (ink, reach) = rows.Count == 4 ? Tick(rows[0]) : (0, 0); var (none, _) = rows.Count == 4 ? Tick(bare) : (0, 0);
        suite.Check(rows.Count == 4 && ink >= 12 && reach < 48 && rows[0].IsChecked && !rows[1].IsChecked, "in an open menu a chosen option shows a tick before its words", $"{rows.Count} rows, the tick is {ink} pixels and ends {reach} from the left; an item that is only marked checked draws {none}");
        Save(Drawn(menu, 2), Path.Combine(suite.Evidence, "foundation-menu-ticks-light.png"));
        var click = typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        click.Invoke(rows[1], null); click.Invoke(rows[0], null); await World.SettleAsync(150);
        suite.Check(ran == 2 && !rows[1].IsChecked && rows[0].IsChecked, "choosing an option runs it and never sets the tick by itself: the tick says what is so", $"{ran} ran, {rows[0].IsChecked} {rows[1].IsChecked}");
        menu.IsOpen = false;

        // The menus of the program itself, opened as a person opens them.
        var row = main.Rows.First(r => !r.Key.IsLocalDraft).Row; string category = Category.Standard[0].Name;
        await w.Desk.SetCategoriesAsync([row], category, true); await World.UntilAsync(() => main.Rows.Any(r => r.Key == row.Key && r.Header.Categories.Contains(category)), "the category"); row = main.Rows.First(r => r.Key == row.Key).Row;
        foreach (string theme in new[] { "Light", "Dark" })
        {
            w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(200);
            menu = UI.Pop(anchor, Commands.CategoryMenu(main, [row])); await World.SettleAsync(300);
            var marked = World.All<MenuItem>(menu).Where(i => i.IsChecked).ToList(); var tick = marked.Count == 1 ? Tick(marked[0]) : (0, 0);
            suite.Check(marked.Count == 1 && marked[0].Header as string == category && tick.Item1 >= 12 && tick.Item2 < 48, $"the Categorise menu ticks the category an email has, {theme.ToLowerInvariant()}", $"{marked.Count} marked, {tick.Item1} pixels ending at {tick.Item2}");
            Save(Drawn(menu, 2), Path.Combine(suite.Evidence, $"foundation-menu-categories-{theme.ToLowerInvariant()}.png"));
            menu.IsOpen = false;
        }
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await w.Desk.SetCategoriesAsync([row], category, false); await World.SettleAsync(200);
        menu = UI.Pop(anchor, main.More()); await World.SettleAsync(300);
        var box = World.All<MenuItem>(menu).First(i => i.Header as string == "Mailbox"); box.IsSubmenuOpen = true; await World.SettleAsync(300);
        var boxes = box.Items.OfType<MenuItem>().ToList(); var open = boxes.Where(i => i.IsChecked).ToList(); var shown = open.Count == 1 && open[0].IsVisible ? Tick(open[0]) : (0, 0);
        suite.Check(boxes.Count == 4 && open.Count == 1 && open[0].Header as string == "Practice mailbox" && shown.Item1 >= 12, "and More, Mailbox ticks the mailbox that is open", $"{open.Count} of {boxes.Count} marked, {shown.Item1} pixels");
        box.IsSubmenuOpen = false; menu.IsOpen = false;
    }

    // ---- Questions ----------------------------------------------------------------------------------------------------

    /// <summary>A plain question with many words in its title and on its buttons, at the normal text size and at the largest. The dialog grows with its words and cuts none of them.</summary>
    static async Task QuestionsAsync(Suite suite, World w)
    {
        var main = w.Main; var area = SystemParameters.WorkArea; var widths = new List<double>();
        const string title = "Delete “Printer proofs and sign-off lists” and all its messages?", text = "The folder holds 214 messages from Cove Energy and Weber Studio. Deleting it moves them to Deleted Items, where they stay for 30 days. Rules that file mail into this folder stop working.";
        string[] options = ["Delete the folder and its messages", "Keep the folder", "Cancel"];
        try
        {
            foreach (double scale in new[] { 1d, 2 })
            {
                FrameWindow.ForcedTextScale = scale == 1 ? null : scale; int choice = -2;
                var d = await ToolBench.OpenAsync<Dialog>(() => choice = Dialog.Ask(main, title, text, options)); var root = d.Root(); widths.Add(root.ActualWidth);
                var cut = ToolBench.Clipped(d).Concat(World.All<TextBlock>(root).Where(t => t.IsVisible && t.Text.Length > 1 && t.TextWrapping == TextWrapping.NoWrap && Frames.Cut(t)).Select(t => "cut short: " + t.Text)).ToList();
                var buttons = options.Select(o => World.ById<Button>(d, "Dialog." + o)).ToList(); var first = buttons[0].In(root); var last = buttons[^1].In(root);
                bool apart = buttons.All(b => b.IsVisible && b.ActualWidth >= 96) && buttons.Zip(buttons.Skip(1)).All(p => p.First.In(root).Right <= p.Second.In(root).Left + .5) && first.Left >= Space.X6 - .5 && last.Right <= root.ActualWidth - Space.X6 + .5;
                bool onScreen = d.ActualWidth <= area.Width + 1 && Math.Abs(d.ActualWidth - root.ActualWidth * scale) <= 2 * scale;
                suite.Check(cut.Count == 0 && apart && onScreen && World.All<TextBlock>(root).Any(t => t.IsVisible && t.Text == title), $"a question with a long title and long buttons at {scale:P0} text: every word is whole and every button has its place",
                    $"{string.Join("; ", cut)} buttons {first.Left:0}–{last.Right:0} in {root.ActualWidth:0}, window {d.ActualWidth:0}");
                await World.ShotAsync(d, Path.Combine(suite.Evidence, $"question-text-{scale * 100:0}-light.png"));
                if (scale == 2) { await Frames.ThemeAsync(w, "Dark"); await World.ShotAsync(d, Path.Combine(suite.Evidence, "question-text-200-dark.png")); await Frames.ThemeAsync(w, "Light"); }
                d.Press("Dialog.Keep the folder"); await ToolBench.ClosedAsync(d);
                suite.Equal(1, choice, $"and its second button answers with the second choice at {scale:P0}");
            }
            suite.Check(widths.Count == 2 && widths[0] > 460 && Math.Abs(widths[0] - widths[1]) <= 1, "the dialog is wider than usual for its long words, and at 200% twice as wide again on screen, so the words have the room they had", string.Join(" and ", widths.Select(x => x.ToString("0"))));
        }
        finally { FrameWindow.ForcedTextScale = null; }
    }

    /// <summary>Words of the preferences that were settled late: Spacing with Roomy and Compact, emails with a dark background, and the keys that took the place of gestures with Alt.</summary>
    static async Task WordingAsync(Suite suite, World w)
    {
        var p = await w.OpenPreferencesAsync("Appearance"); await World.SettleAsync(200);
        List<string> Shown() => [.. World.All<TextBlock>(p).Where(t => t.IsVisible).Select(t => t.Text)];
        async Task EndAsync(string file, string? show = null)
        {
            var page = World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll; page.ScrollToEnd(); await World.SettleAsync(120);
            if (show != null) { var row = World.ById<SlidingSelector>(p, show); page.ScrollToVerticalOffset(Math.Max(0, page.VerticalOffset + row.TransformToAncestor(page).Transform(new(0, 0)).Y - page.ViewportHeight / 2)); await World.SettleAsync(120); }
            await World.ShotAsync(p, Path.Combine(suite.Evidence, file));
        }
        var spacing = World.ById<SlidingSelector>(p, "Appearance.Spacing"); string parts = string.Join(", ", World.All<RadioButton>(spacing).Select(AutomationProperties.GetName)), help = AutomationProperties.GetHelpText(spacing);
        var words = Shown();
        suite.Check(words.Contains("Spacing") && parts == "Spacing: Roomy, Spacing: Compact" && !words.Any(t => t.Contains("Density", StringComparison.OrdinalIgnoreCase) || t.Contains("Comfortable", StringComparison.Ordinal)), "Appearance offers Spacing, Roomy or Compact, and no longer speaks of a density", parts);
        suite.Check(help.StartsWith("Compact makes rows, bars and buttons lower", StringComparison.Ordinal) && help.Contains("preview line", StringComparison.Ordinal) && words.Contains(help), "and the line under it says what Compact does", help);
        await EndAsync("foundation-spacing-light.png", "Appearance.Spacing");
        await p.PageAsync("Reading");
        suite.Check(Shown().Contains("Show emails with a dark background in a dark theme"), "Reading offers to show emails with a dark background in a dark theme");

        await p.PageAsync("Keyboard"); words = Shown();
        var keys = KeyList.All.SelectMany(g => g.Keys.Select(k => (g.Title, k.Label, k.Text))).ToList();
        (string Title, string Label, string Text)[] wanted =
        [
            ("Calendar and meetings", "Ctrl+Up or Ctrl+Down", "Previous or next week"), ("Calendar and meetings", "Ctrl+PageUp or Ctrl+PageDown", "Previous or next month"),
            ("Calendar and meetings", "Ctrl+Shift+1 to Ctrl+Shift+9", "Show that number of days side by side. Ctrl+Shift+0 shows ten"), ("Rules", "Ctrl+Up or Ctrl+Down", "Move the rule up or down, so it runs earlier or later")
        ];
        var missing = wanted.Where(k => !keys.Contains(k) || !words.Contains(k.Text)).Select(k => k.Label).ToList();
        var twice = keys.GroupBy(k => (k.Title, k.Label)).Where(g => g.Count() > 1).Select(g => $"{g.Key.Title}: {g.Key.Label}").ToList();
        suite.Check(missing.Count == 0 && twice.Count == 0, "the list of shortcuts has the calendar's keys for a week, a month and a number of days, and the keys that move a rule, each once", $"missing: {string.Join(", ", missing)}; twice: {string.Join(", ", twice)}");
        // The helper that takes a picture in each theme, pointed at this window. Preferences shows its own unsaved choice over the program's theme,
        // so the picture called dark was a light one.
        World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll.ScrollToEnd(); string before = p.Draft.Theme; await Writing.BothAsync(suite, w, p, "foundation-keys");
        double Lightness(string theme) => Pixels(Frames.Part(Path.Combine(suite.Evidence, $"foundation-keys-{theme}.png"), p, p.Root())).Average(c => (((c >> 16) & 255) * 299 + ((c >> 8) & 255) * 587 + (c & 255) * 114) / 1000d);
        double dark = Lightness("dark"), light = Lightness("light");
        suite.Check(dark < 90 && light > 170 && p.Draft.Theme == before, "pictures of Preferences taken in both themes: the dark one is dark, the light one light, and the unsaved choice is as it was", $"lightness {dark:0} and {light:0} of 255, choice {p.Draft.Theme}");
        p.Draft.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(300); await p.PageAsync("Appearance"); await EndAsync("foundation-spacing-dark.png", "Appearance.Spacing");
        await p.CloseAsync("Cancel"); await Frames.ThemeAsync(w, "Light");
    }

    // ---- Scroll bars --------------------------------------------------------------------------------------------------

    static async Task ScrollBarsAsync(Suite suite, World w)
    {
        var main = w.Main; await main.SubjectAsync("route 03", Mail.Route); await World.SettleAsync(300);
        var view = UI.Child<ScrollViewer>(main.List)!; var bar = Scrolling.Bars(view).First(); var page = (FrameworkElement)view.Template.FindName("PART_ScrollContentPresenter", view);
        await World.SettleAsync((int)Scrolling.Linger.TotalMilliseconds + 500);
        suite.Check(view.ScrollableHeight > 0 && bar.Visibility == Visibility.Visible, "the message list has more than fits");
        suite.Check(bar.Opacity == 0 && !bar.IsHitTestVisible, "at rest its scroll bar is hidden and takes no clicks");
        suite.Equal(view.ActualWidth, page.ActualWidth, "the bar lies over the list and takes no width from it");
        var pill = World.All<Border>(bar).First(b => b.Name == "pill");
        suite.Check(pill.ActualWidth == 4 && bar.ActualWidth == 14 && Fill(bar.Background) == Colors.Transparent, "it is a 4 px thumb with no track", $"{pill.ActualWidth} in {bar.ActualWidth}");
        suite.Check(!World.All<TextBlock>(bar).Any() && !World.All<System.Windows.Shapes.Path>(bar).Any() && World.All<RepeatButton>(bar).All(r => World.All<Border>(r).All(b => Fill(b.Background) == Colors.Transparent)), "and has no arrows");
        view.ScrollToVerticalOffset(view.VerticalOffset + 3); await World.SettleAsync(120);
        suite.Check(bar.Opacity == 1 && bar.IsHitTestVisible, "scrolling shows it");
        await World.SettleAsync((int)Scrolling.Linger.TotalMilliseconds + 500);
        suite.Check(bar.Opacity == 0 && !bar.IsHitTestVisible, "a second after the last movement it is gone again");
        view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent }); await World.SettleAsync(120);
        suite.Check(bar.Opacity == 1, "the pointer moving over the list shows it too");
        await World.SettleAsync((int)Scrolling.Linger.TotalMilliseconds + 500);
        suite.Check(bar.Opacity == 0, "and it goes once the pointer has left");
        double width = main.Width; main.Width = width - 40; await World.SettleAsync(200); main.Width = width; await World.SettleAsync(200);
        suite.Check(bar.Opacity == 0, "a change of size alone does not flash it");
        var all = World.All<ScrollViewer>(main).Where(v => v.IsVisible).ToList(); var shown = all.SelectMany(Scrolling.Bars).Where(b => b.IsVisible && b.Opacity > 0).ToList();
        suite.Check(all.Count >= 3 && shown.Count == 0 && all.All(v => Scrolling.Bars(v).Count() == 2), "no pane of the window shows a scroll bar while nothing moves", $"{all.Count} panes, {shown.Count} bars showing");
    }

    // ---- The reader and the editor ------------------------------------------------------------------------------------

    const string Gutter = """
        (()=>{let g=innerWidth-document.documentElement.clientWidth,over=document.documentElement.scrollHeight>innerHeight+1?1:0;
        for(const e of document.querySelectorAll('*')){const s=getComputedStyle(e);if(!/auto|scroll/.test(s.overflowY))continue;if(e.scrollHeight>e.clientHeight+1)over=1;
        g=Math.max(g,e.offsetWidth-e.clientWidth-parseFloat(s.borderLeftWidth)-parseFloat(s.borderRightWidth));}return[g,over];})()
        """;

    static async Task SurfacesAsync(Suite suite, World w)
    {
        var main = w.Main; var dana = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(dana); await World.SettleAsync(400);
        var reader = World.All<Grid>(main).OfType<MailReaderView>().First(r => r.IsVisible && r.ActualWidth > 0);
        var read = JsonSerializer.Deserialize<double[]>(await reader.CoreWebView2!.ExecuteScriptAsync(Gutter))!;
        suite.Check(read[1] == 1 && read[0] < 1, "a long email scrolls in the reader, and its scroll bar takes no room from the text: it lies over it and fades", $"gutter {read[0]:0.#}");
        World.Click(main.CommandButton(MailCommand.New)); var compose = await main.ComposerAsync(); await World.SettleAsync(300);
        var editor = World.All<Grid>(main).OfType<MailEditorView>().First(e => e.IsVisible && e.ActualWidth > 0);
        await editor.CoreWebView2!.ExecuteScriptAsync("document.querySelector('#editor').insertAdjacentHTML('beforeend','<div style=\"height:4000px\">Tall</div>')"); await World.SettleAsync(200);
        var written = JsonSerializer.Deserialize<double[]>(await editor.CoreWebView2!.ExecuteScriptAsync(Gutter))!;
        suite.Check(written[1] == 1 && written[0] < 1, "the editor's scroll bar behaves the same way", $"gutter {written[0]:0.#}");
        // The bar is the application's own, the same for the page as for every list.
        var own = World.All<ScrollBar>(editor).First(b => b.Orientation == Orientation.Vertical); double moving = 0;
        for (int i = 0; i < 5 && moving < .9; i++) { await editor.CoreWebView2!.ExecuteScriptAsync("scrollBy(0,60)"); await World.SettleAsync(150); moving = Math.Max(moving, own.Opacity); }
        double at = await editor.CoreWebView2!.ExecuteScriptAsync("document.scrollingElement.scrollTop") is var top ? double.Parse(top, System.Globalization.CultureInfo.InvariantCulture) : 0, told = own.Value;
        double rest = 1; for (int i = 0; i < 12 && rest > 0; i++) { await World.SettleAsync(500); rest = own.Opacity; }
        suite.Check(moving >= .9 && rest == 0 && told > 0 && Math.Abs(told - at) <= at * .1 + 2, "the bar shows where the page is while it moves, and is gone once it rests", $"moving {moving:0.##}, at rest {rest:0.##}, page at {at:0}, bar at {told:0}");
        double Pill(ScrollBar b) { b.ApplyTemplate(); return World.All<Thumb>(b).Where(t => t.Template?.FindName("pill", t) != null).Select(t => ((Border)t.Template.FindName("pill", t)).Width).FirstOrDefault(); }
        var pills = new[] { World.All<ScrollBar>(main.List).First(b => b.Orientation == Orientation.Vertical), World.All<ScrollBar>(main.SubjectList).First(b => b.Orientation == Orientation.Vertical), own }.Select(Pill).ToList();
        suite.Check(pills.All(p => p > 0) && pills.Distinct().Count() == 1, "in all three zones its pill has one width", string.Join(" ", pills));
        var id = compose.Id; await main.CloseDraftAsync(main.Drafts.First(x => x.Id == id)); await World.SettleAsync(100);
    }

    // ---- Alt ----------------------------------------------------------------------------------------------------------

    [DllImport("user32")] static extern nint SendMessage(nint window, int message, nint w, nint l);

    /// <summary>A key as Windows reports it while Alt is down, or F10 alone: a system key. Modifiers are held in this thread's key state only, never on the user's keyboard.</summary>
    internal static bool Sys(UIElement target, Key key, bool up = false, params int[] held)
    {
        var before = HeldKeys.Only(held);
        try
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target) ?? PresentationSource.CurrentSources.OfType<PresentationSource>().First(), Environment.TickCount, key) { RoutedEvent = up ? Keyboard.PreviewKeyUpEvent : Keyboard.PreviewKeyDownEvent };
            typeof(KeyEventArgs).GetMethod("MarkSystem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(e, null);
            target.RaiseEvent(e);
            return e.Handled;
        }
        finally { HeldKeys.Put(before); }
    }

    static void Alt(Suite suite, World w)
    {
        const int alt = 0x12, ctrl = 0x11, leftCtrl = 0xA2;
        var main = w.Main; main.List.Focus(); var focus = Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(main); var place = main.ListTitle; int rows = main.Rows.Count;
        suite.Check(Sys(main.List, Key.LeftAlt, false, alt) && Sys(main.List, Key.LeftAlt, true), "Alt alone is swallowed, pressed and released");
        suite.Check(Sys(main.List, Key.RightAlt, false, alt) && Sys(main.List, Key.F10), "and so are the right Alt key and F10");
        // Back and forward have a check of their own, in "Window".
        var dead = new[] { Key.S, Key.Up, Key.Down, Key.Space, Key.D1, Key.F, Key.Enter, Key.Back }.Where(k => !Sys(main.List, k, false, alt)).ToList();
        suite.Check(dead.Count == 0, "Alt with a letter, an arrow up or down, a digit or Space is swallowed", string.Join(", ", dead));
        suite.Check(ReferenceEquals(focus, Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(main)) && !InputManager.Current.IsInMenuMode, "focus stays where it was and no menu mode starts");
        suite.Check(main.ListTitle == place && main.Rows.Count == rows && main.Compose == null, "nothing in the window changes");
        suite.Check(!Sys(main.List, Key.F4, false, alt), "Alt+F4 goes on to Windows, which closes the window");
        suite.Check(!Sys(main.List, Key.NumPad1, false, alt), "Alt with the number pad still types a character code");
        int muted = FrameWindow.Muted; Sys(main.List, Key.E, false, alt, ctrl, leftCtrl); Sys(main.List, Key.OemOpenBrackets, false, alt, ctrl, leftCtrl);
        suite.Equal(0, FrameWindow.Muted - muted, "Ctrl+Alt is AltGr, which types, and the modifier of Correspo's own shortcuts: it passes");
        int refused = FrameWindow.Refused; var handle = new WindowInteropHelper(main).Handle;
        SendMessage(handle, 0x112, 0xF100, 0); SendMessage(handle, 0x112, 0xF100, ' ');
        suite.Equal(2, FrameWindow.Refused - refused, "the window menu that Alt or Alt+Space ask Windows for never opens");
        var answers = Enum.GetValues<Key>().Distinct().Where(k => k is not (Key.Left or Key.Right) && Enum.GetValues<MainWindow.PressFrom>().Any(from => main.Press(k, ModifierKeys.Alt, from))).ToList();
        suite.Check(answers.Count == 0, "and no command of the main window answers to Alt, except back and forward", string.Join(", ", answers));
        string root = Root(); var keys = new List<string>();
        if (root.Length > 0)
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                int n = 0;
                foreach (var line in File.ReadLines(file))
                {
                    n++;
                    // A hint or a gesture with Alt and no Ctrl, or a label with an access key. Alt+Left and Alt+Right are the keys for back and forward everywhere.
                    if (Regex.Matches(line, @"""([^""\\]|\\.)*""").Any(s => Regex.IsMatch(s.Value, """(?<!Ctrl\+)(?<!Shift\+)\bAlt\+(?!Left\b|Right\b)\w""")) || Regex.IsMatch(line, """Content\s*=\s*"_\w|Header\s*=\s*"_\w""") || Regex.IsMatch(line, """,\s*(ModifierKeys\.Alt|alt)\)\s*(when|:|=>)""")) keys.Add($"{Path.GetFileName(file)}:{n}");
                }
            }
        suite.Check(root.Length > 0 && keys.Count == 0, "no other shortcut with Alt alone and no access key is left in the source or in a hint", root.Length == 0 ? "the source was not found" : string.Join(", ", keys));
    }
}
