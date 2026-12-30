using System.Runtime.InteropServices;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Documents;
using System.Windows.Interop;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>Foldera's colour system: one main shade and one accent, with every surface and text colour derived at a readable contrast.</summary>
public static class Palette
{
    /// <summary>What Correspo starts with: black or white as Windows is, and a strong blue. The owner chose them on 26 December 2026.</summary>
    public const string FirstAccent = "Cobalt", FirstLight = "Light", FirstDark = "Coal";
    public static readonly Dictionary<string, string> Choices = new()
    {
        ["Cobalt"] = "#002EE3", ["Ocean"] = "#1976D2", ["Lagoon"] = "#008B8B", ["Forest"] = "#259157", ["Olive"] = "#829324", ["Amber"] = "#C77A0E",
        ["Coral"] = "#DC6048", ["Rose"] = "#CB4477", ["Orchid"] = "#AB52C8", ["Iris"] = "#6957DF", ["Slate"] = "#637998",
        ["Chalk"] = "#F3F2ED", ["Ink"] = "#111111"
    };
    public static readonly Dictionary<string, string> Bases = new()
    {
        ["Light"] = "#FFFFFF", ["Mist"] = "#EFF2F5", ["Sand"] = "#F7F2E9", ["Ice"] = "#E8EFF8", ["Sage"] = "#E7EFEA",
        ["Pearl"] = "#F6F4FA", ["Blush"] = "#F9E8EA", ["Peach"] = "#FCEEDF", ["Mint"] = "#DDF3EE", ["Cloud"] = "#DBE2EA",
        ["Coal"] = "#050403", ["Black"] = "#101113", ["Dark"] = "#1D1F23", ["Graphite"] = "#292C31", ["Navy"] = "#172233", ["Dusk"] = "#34333F",
        ["Pine"] = "#102521", ["Plum"] = "#29192C", ["Mocha"] = "#2C221F", ["Steel"] = "#303C49"
    };
    public static bool Valid(string? value) => value != null && Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$");
    static Color Mix(Color a, Color b, double f)
    {
        byte Part(double x, double y) => (byte)Math.Round(x + (y - x) * f);
        return Color.FromRgb(Part(a.R, b.R), Part(a.G, b.G), Part(a.B, b.B));
    }
    static double L(Color c)
    {
        double Channel(double v) => v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        return .2126 * Channel(c.R / 255d) + .7152 * Channel(c.G / 255d) + .0722 * Channel(c.B / 255d);
    }
    /// <summary>
    /// A colour made lighter or darker until it stands out from every ground, with its own hue and as much of its strength as a screen can show at that lightness.
    /// Mixing in white or black does the same for the contrast and bleaches the colour: a deep blue became a pale lilac.
    /// </summary>
    internal static Color Lift(Color seed, IEnumerable<Color> grounds, double least, bool dark)
    {
        var all = grounds.ToArray(); double r = Lin(seed.R), g = Lin(seed.G), b = Lin(seed.B);
        double l = Math.Cbrt(.4122214708 * r + .5363325363 * g + .0514459929 * b), m = Math.Cbrt(.2119034982 * r + .6806995451 * g + .1073969566 * b), s = Math.Cbrt(.0883024619 * r + .2817188376 * g + .6299787005 * b);
        double light = .2104542553 * l + .793617785 * m - .0040720468 * s, x = 1.9779984951 * l - 2.428592205 * m + .4505937099 * s, y = .0259040371 * l + .7827717662 * m - .808675766 * s, strength = Math.Sqrt(x * x + y * y), hue = Math.Atan2(y, x);
        for (int i = 0; i <= 100; i++)
        {
            var now = i == 0 ? seed : Shown(light + (dark ? 1 - light : -light) * i / 100, strength, hue);
            if (all.All(ground => Ratio(ground, now) >= least)) return now;
        }
        return dark ? Colors.White : Colors.Black;
        static double Lin(byte part) { double v = part / 255d; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
        static double[] Parts(double light, double strength, double hue)
        {
            double a = strength * Math.Cos(hue), b = strength * Math.Sin(hue), l = Math.Pow(light + .3963377774 * a + .2158037573 * b, 3), m = Math.Pow(light - .1055613458 * a - .0638541728 * b, 3), s = Math.Pow(light - .0894841775 * a - 1.291485548 * b, 3);
            return [4.0767416621 * l - 3.3077115913 * m + .2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - .3413193965 * s, -.0041960863 * l - .7034186147 * m + 1.707614701 * s];
        }
        static Color Shown(double light, double strength, double hue)
        {
            double low = 0, high = strength; bool Fits(double c) => Parts(light, c, hue).All(v => v is >= -.0005 and <= 1.0005);
            if (Fits(strength)) low = strength; else for (int i = 0; i < 22; i++) { double middle = (low + high) / 2; if (Fits(middle)) low = middle; else high = middle; }
            var p = Parts(light, low, hue); byte To(double v) => (byte)Math.Round(255 * Math.Clamp(v <= .0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - .055, 0, 1)); return Color.FromRgb(To(p[0]), To(p[1]), To(p[2]));
        }
    }
    /// <summary>The yellow behind a flagged email: a full one on a light page, and a warmer one that only glows on a dark page.</summary>
    internal static readonly Color Sun = Color.FromRgb(0xFF, 0xCB, 0x05), Amber = Color.FromRgb(0xFF, 0xB1, 0x0F);
    public static double Ratio(Color a, Color b) => (Math.Max(L(a), L(b)) + .05) / (Math.Min(L(a), L(b)) + .05);
    public static bool Dark(Color bg) => Ratio(bg, Colors.White) > Ratio(bg, Colors.Black);
    public static Color MainColor(string choice, string? custom)
    {
        if (choice == "System") choice = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 ? FirstDark : FirstLight;
        return ColorOf(choice == "Custom" && Valid(custom) ? custom! : Bases.GetValueOrDefault(choice, Bases["Light"])).Color;
    }
    /// <summary>A colour of one's own that is one of Correspo's becomes that one, so it is marked in the list. Onyx was one shade away from Coal and is gone.</summary>
    public static (string Name, string Custom) Named(IReadOnlyDictionary<string, string> list, string name, string custom) =>
        name == "Onyx" ? (FirstDark, custom) : name == "Custom" && list.FirstOrDefault(c => c.Value.Equals(custom, StringComparison.OrdinalIgnoreCase)).Key is { } known ? (known, custom) : (name, custom);
    public static Dictionary<string, Color> ColorsFor(string name, string? custom, Color bg)
    {
        var seed = ColorOf(name == "Custom" && Valid(custom) ? custom! : Choices.GetValueOrDefault(name, Choices[FirstAccent])).Color;
        bool dark = Dark(bg);
        var fg = dark ? Colors.White : Colors.Black;
        var reverse = dark ? Colors.Black : Colors.White;
        Color Surface(Color target, double amount)
        {
            var c = Mix(bg, target, amount);
            for (int i = 1; i <= 100 && Ratio(c, fg) < 4.55; i++) c = Mix(c, reverse, .012);
            return c;
        }
        var map = new Dictionary<string, Color>
        {
            ["Bar"] = Surface(fg, dark ? .04 : .033),
            ["Tabs"] = Surface(dark ? reverse : fg, dark ? .19 : .08),
            ["Paper"] = bg,
            ["Line"] = Mix(bg, fg, dark ? .155 : .135),
            ["Swatch"] = seed,
            // The accent exactly as picked, for filled things, and the black or white that reads on it. At least one of the two always reaches 4.5.
            ["AccentFill"] = seed,
            ["OnAccent"] = Ratio(seed, Colors.White) >= Ratio(seed, Colors.Black) ? Colors.White : Colors.Black
        };
        // A colour is found by its hue, however pale. Black on a black page or chalk on a white one has none and would be a button nobody finds, so a grey moves as far as it takes to be seen.
        bool grey = Math.Max(seed.R, Math.Max(seed.G, seed.B)) - Math.Min(seed.R, Math.Min(seed.G, seed.B)) < 14; var fill = grey ? Lift(seed, [map["Paper"], map["Bar"], map["Tabs"]], 1.35, dark) : seed;
        map["AccentFill"] = fill; map["OnAccent"] = Ratio(fill, Colors.White) >= Ratio(fill, Colors.Black) ? Colors.White : Colors.Black;
        string[] plain = ["Swatch", "Line", "MenuLine", "MenuEdge", "Accent", "Sub", "Ink", "AccentFill", "OnAccent"];
        Color Readable(Color start)
        {
            var c = start;
            for (int i = 1; i <= 100 && map.Where(x => !plain.Contains(x.Key)).Any(x => Ratio(x.Value, c) < 4.5); i++) c = Mix(start, fg, i / 100d);
            return c;
        }
        map["Canvas"] = Surface(dark ? reverse : fg, dark ? .32 : .060);
        // A part of the window at rest, and the one under the pointer. The part in use has the page colour itself. The strengths are Foldera's.
        map["Parent"] = Surface(fg, dark ? .018 : .012);
        map["ColumnHover"] = Surface(fg, dark ? .027 : .020);
        // Hover and selection are shades of the page's own grey, in Foldera's strengths. The accent never colours a ground: it marks, it fills what is the one thing to press, and it draws the line around the chosen message.
        map["Pick"] = Surface(fg, dark ? .145 : .108);
        map["Hover"] = Surface(fg, dark ? .088 : .062);
        // An email under the pointer is gentler than the one that is open, on a light page and on a dark one.
        map["RowHover"] = Surface(fg, dark ? .045 : .030);
        map["Field"] = Surface(fg, dark ? .070 : .048);
        // Something chosen that already lies on a shade at rest, such as a name among the recipients.
        map["Chosen"] = Surface(fg, dark ? .26 : .19);
        // A search field has no outline, so its shade alone says where it is. It gets one step stronger under the pointer and one more while it is written in.
        // The field in the title band lies on the band's colour and takes its steps from there.
        foreach (var (step, more) in new[] { ("", 0d), ("Over", .035), ("On", .06) })
        {
            map["Search" + step] = Surface(fg, (dark ? .105 : .066) + more * (dark ? 1 : .7));
            var top = Mix(map["Tabs"], fg, (dark ? .135 : .070) + more * (dark ? 1 : .7)); for (int i = 1; i <= 100 && Ratio(top, fg) < 4.55; i++) top = Mix(top, reverse, .012);
            map["Top" + step] = top;
        }
        // Menus, lists that drop down, tips and every other small window that opens over the page. Nothing here casts a shadow. They have no outline either, so on every page their own shade sets them apart.
        map["Menu"] = Surface(fg, dark ? .094 : .072); map["MenuLine"] = Mix(map["Menu"], fg, dark ? .11 : .15); map["MenuEdge"] = map["Menu"];
        // The card that tells of a saved file. In a dark theme it has the grey of the attachments (the owner, 29 December 2026: "It should match the file attachment gray"), in a light one it is a step stronger, because it lies over a text.
        map["Card"] = dark ? map["Field"] : map["Tabs"];
        // Behind a flagged row in a list. Everything written there keeps its contrast, because it is one of the grounds that the words are fitted to.
        // Under the pointer and when it is chosen the same yellow gets as much grey as other rows get there, and stays yellow.
        map["FlagTint"] = dark ? Mix(bg, Amber, .11) : Mix(bg, Sun, .62); map["FlagOver"] = Mix(map["FlagTint"], fg, dark ? .055 : .040); map["FlagOpen"] = Mix(map["FlagTint"], fg, dark ? .125 : .085);
        var grounds = map.Where(x => !plain.Contains(x.Key)).Select(x => x.Value).ToArray();
        var texts = new Dictionary<string, Color>
        {
            // Words in the accent stand on the page and its light shades. On the strongest greys there are only short, strong ones such as a count, and asking the same there would bleach the colour everywhere.
            ["Accent"] = Lift(Lift(seed, new[] { "Paper", "Bar", "Tabs", "Canvas", "Parent", "ColumnHover", "Hover", "Field", "FlagTint" }.Select(k => map[k]), 4.5, dark), [map["Pick"], map["FlagOver"], map["FlagOpen"], map["Search"], map["SearchOver"], map["SearchOn"]], 3, dark),
            ["Sub"] = Readable(Mix(bg, fg, dark ? .70 : .62)),
            ["Ink"] = Readable(Mix(bg, fg, dark ? .94 : .87)),
            // Action colours an Outlook user already recognises.
            ["ReplyPurple"] = Readable(ColorOf(dark ? "#C48AF0" : "#8A35B5").Color),
            ["ForwardBlue"] = Readable(ColorOf(dark ? "#6CB2F2" : "#1468BE").Color),
            ["Problem"] = Lift(ColorOf(dark ? "#FF3B30" : "#D3121C").Color, grounds, 4.5, dark),
            ["ArchiveGreen"] = Readable(ColorOf(dark ? "#69CD9A" : "#187D4D").Color),
            ["Warn"] = Readable(ColorOf(dark ? "#F1BC69" : "#8F5207").Color)
        };
        foreach (var (key, value) in texts) map[key] = value;
        // Rings and bars are thin, so they need 3 to 1 against what they lie on. The exact accent where it has that, and otherwise the nearest that has.
        map["AccentMark"] = Lift(seed, [map["Paper"], map["Bar"], map["Tabs"], map["Canvas"], map["Field"]], 3, dark);
        map["Flag"] = Lift(ColorOf(dark ? "#FF3B30" : "#E4101C").Color, [map["Paper"], map["Bar"], map["Tabs"], map["FlagTint"], map["FlagOver"], map["FlagOpen"]], 3, dark);
        // The open email filled with the accent: what is written on it, and what stands back.
        map["OpenInk"] = map["OnAccent"]; var quiet = map["OnAccent"]; for (int i = 24; i > 0; i--) if (Ratio(Mix(map["OnAccent"], fill, i / 100d), fill) >= 4.6) { quiet = Mix(map["OnAccent"], fill, i / 100d); break; }
        map["OpenSub"] = quiet; 
        // The flag stays red there too, in the red that stands out more. Only on an accent that is that red itself it would be gone.
        map["OpenFlag"] = new[] { map["Flag"], Color.FromRgb(0xFF, 0x3B, 0x30) }.MaxBy(r => Ratio(r, fill)); if (Math.Abs(map["OpenFlag"].R - fill.R) + Math.Abs(map["OpenFlag"].G - fill.G) + Math.Abs(map["OpenFlag"].B - fill.B) < 130) map["OpenFlag"] = map["OnAccent"];
        map["Notice"] = map["Field"];
        map["NoticeWarn"] = Mix(bg, map["Warn"], dark ? .16 : .10);
        // The same two shades as a veil. What reacts to the pointer may lie on a row or a field that has a shade already, and a veil shows there too.
        // On the accent itself the veil is made of what is written there.
        map["PartHover"] = Color.FromArgb(33, map["OnAccent"].R, map["OnAccent"].G, map["OnAccent"].B); map["PartDown"] = Color.FromArgb(61, map["OnAccent"].R, map["OnAccent"].G, map["OnAccent"].B);
        map["HoverVeil"] = Veil(dark ? .088 : .062); map["PickVeil"] = Veil(dark ? .145 : .108);
        // An event somebody has chosen, one step above the strongest of the greys that events have. Only the page's text colour stands on it.
        map["EventOn"] = Surface(fg, dark ? .34 : .26);
        // One that is tentative, free or not answered yet. It is faint, and still not lost on the shade of a day off.
        map["EventSoft"] = Surface(fg, dark ? .115 : .082);
        // An invitation without an answer is woven from two of these: at rest, under the pointer and chosen.
        // Shaded all over like every other event, and striped on top of that.
        map["StripeA"] = Surface(fg, dark ? .19 : .145); map["StripeB"] = Surface(fg, dark ? .115 : .082);
        map["StripeOverA"] = Surface(fg, dark ? .24 : .185); map["StripeOverB"] = Surface(fg, dark ? .16 : .12);
        map["StripeOnA"] = Surface(fg, dark ? .34 : .26); map["StripeOnB"] = Surface(fg, dark ? .24 : .18);
        // Closing a window is the one thing that is red, in every theme.
        map["CloseRed"] = ColorOf("#E81123").Color; map["CloseRedDown"] = ColorOf("#B50D1B").Color;
        return map;
        Color Veil(double strength) => Color.FromArgb((byte)Math.Round(255 * strength), fg.R, fg.G, fg.B);
    }
    public static bool IsDark { get; private set; }
    internal static bool OpenFilled { get; private set; }
    public static Color Of(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;
    public static string Hex(string key) { var c = Of(key); return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }

    public static void Apply(Settings s)
    {
        var app = Application.Current;
        var main = MainColor(s.Theme, s.CustomMain);
        IsDark = Dark(main);
        Metric.Apply(s.Compact);
        Scrolling.Motion = s.Animations && SystemParameters.ClientAreaAnimation; Wheel.Speed = () => s.ScrollSpeed; Wheel.Smooth = () => s.SmoothScrolling && Scrolling.Motion;
        var mode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
        if (app.ThemeMode != mode) app.ThemeMode = mode;
        foreach (var pair in ColorsFor(s.Palette, s.Custom, main))
        {
            var b = new SolidColorBrush(pair.Value); b.Freeze();
            app.Resources[pair.Key] = b;
        }
        Theme(app.Resources);
        Pieces(app);
        Dress(app);
        app.Resources["ControlRadius"] = new CornerRadius(s.Rounded ? 10 : 5);
        app.Resources["SegmentRadius"] = new CornerRadius(s.Rounded ? 7 : 4);
        foreach (string of in new[] { "", "Over", "On" }) app.Resources["Stripes" + of] = Stripes(Of("Stripe" + of + "A"), Of("Stripe" + of + "B"));
        // How the open email stands out: the page's own grey with a line in the accent, filled with the accent, or a stronger grey and nothing else.
        OpenFilled = s.Open == OpenLook.Filled; app.Resources["OpenShade"] = app.Resources[s.Open switch { OpenLook.Filled => "AccentFill", OpenLook.Shaded => "Pick", _ => "Hover" }]; app.Resources["OpenEdge"] = s.Open == OpenLook.Outlined ? app.Resources["AccentMark"] : Brushes.Transparent;
        // The last of all, for the rows wait for it before they take the new colours.
        var last = new SolidColorBrush(Of("OpenInk")); last.Freeze(); app.Resources["OpenReady"] = last;
        string Veil(string key) { var c = Of(key); return string.Create(CultureInfo.InvariantCulture, $"rgba({c.R},{c.G},{c.B},{c.A / 255d:0.###})"); }
        SurfaceTones.Current = new(Hex("Paper"), Hex("Ink"), Hex("Sub"), Hex("Line"), Hex("Hover"), Hex("Pick"), Hex("AccentMark"), Veil("PickVeil"), Hex("Menu"), Veil("HoverVeil"));
    }

    /// <summary>Slanted stripes of one width, five units each. Their edges are a little soft, so they are calm at every size. A gradient that repeats costs no picture in the graphics memory.</summary>
    static LinearGradientBrush Stripes(Color a, Color b)
    {
        const double across = 7.0711, soft = .045; var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat, StartPoint = new(0, 0), EndPoint = new(across, across) };
        foreach (var (color, at) in new[] { (a, 0), (a, .5 - soft), (b, .5 + soft), (b, 1 - soft * 2), (a, 1d) }) brush.GradientStops.Add(new(color, at));
        brush.Freeze(); return brush;
    }

    static readonly string[] fills =
    [
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed",
        "RadioButtonOuterEllipseCheckedFill", "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonCheckOuterEllipseCheckedFillPressed",
        "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "ComboBoxItemPillFillBrush", "TextControlSelectionHighlightColor", "ProgressBarForeground",
        "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed"
    ];
    static readonly string[] marks =
    [
        "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
        "RadioButtonOuterEllipseCheckedStroke", "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonCheckOuterEllipseCheckedStrokePressed",
        "TextControlBorderBrushFocused", "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver", "ToggleButtonBorderBrushCheckedPressed"
    ];
    static readonly string[] onFills = ["CheckBoxCheckGlyphForeground", "CheckBoxCheckGlyphForegroundPressed", "RadioButtonCheckGlyphFill",
        "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed"];
    /// <summary>Windows' own menus, drop-down lists and tips know a light and a dark look and nothing between. These are their colours, by the shade of Correspo's that each of them takes.</summary>
    static readonly (string Shade, string[] Theirs)[] menus =
    [
        ("Menu", ["FlyoutBackground", "ContextMenuBackground", "MenuPopupBrush", "ComboBoxDropDownBackground", "DatePickerPopupBackground", "CalendarViewBackground", "ToolTipBackground", "ToolTipBackgroundBrush"]),
        ("MenuEdge", ["FlyoutBorderBrush", "ContextMenuBorderBrush", "MenuBorderColorDefaultBrush", "ComboBoxDropDownBorderBrush", "CalendarViewBorderBrush", "ToolTipBorderBrush", "SurfaceStrokeColorFlyoutBrush"]),
        ("MenuLine", ["DividerStrokeColorDefaultBrush"]),
        ("Ink", ["ContextMenuForeground", "MenuBarForeground", "ComboBoxDropDownForeground", "ComboBoxForeground", "ComboBoxItemForeground", "ComboBoxItemForegroundSelected", "ToolTipForeground", "ToolTipForegroundBrush", "TextFillColorPrimaryBrush"]),
        ("HoverVeil", ["MenuBarItemBackgroundSelected", "MenuBarItemBackgroundPointerOver", "MenuBarItemBackgroundMousePointer", "ComboBoxDropDownBackgroundPointerOver", "ComboBoxItemBackgroundSelected", "SubtleFillColorSecondaryBrush"]),
        ("PickVeil", ["ComboBoxDropDownBackgroundPointerPressed", "SubtleFillColorTertiaryBrush"]),
        ("Sub", ["TextFillColorSecondaryBrush"])
    ];
    /// <summary>Windows' own check boxes, sliders and text boxes take their accent from Windows. Here they follow the chosen one: fills exact, what lies on them black or white.</summary>
    public static void Theme(ResourceDictionary r)
    {
        foreach (var (shade, theirs) in menus) foreach (var key in theirs) r[key] = Res(shade);
        foreach (var key in fills) r[key] = Res("AccentFill");
        foreach (var key in marks) r[key] = Res("AccentMark");
        foreach (var key in onFills) r[key] = Res("OnAccent");
        r["TextControlBackgroundFocused"] = Res("Paper");
    }
    static readonly System.Type[] pieces =
    [
        typeof(FlowDocument), typeof(Section), typeof(Paragraph), typeof(List), typeof(ListItem), typeof(Table), typeof(TableColumn), typeof(TableRowGroup), typeof(TableRow), typeof(TableCell), typeof(BlockUIContainer),
        typeof(Span), typeof(Run), typeof(Bold), typeof(Italic), typeof(Underline), typeof(Hyperlink), typeof(LineBreak), typeof(InlineUIContainer), typeof(Figure), typeof(Floater)
    ];
    static bool pieced;
    /// <summary>
    /// The styles of a theme are read from its file when they are first asked for, and WPF breaks when two threads do that at once: a page of Preferences then can't be built, or an email loses its formatting.
    /// Rich text is converted on a thread of its own, where WPF looks for a style for every piece of the text. So the pieces have styles of their own here, empty and finished, which are found before the theme's.
    /// Those that Windows' own theme has for them are read here, on the window's thread, before anybody else needs them.
    /// </summary>
    static void Pieces(Application app)
    {
        if (!pieced) foreach (var piece in pieces) app.Resources[piece] = new Style(piece);
        pieced = true; _ = new FlowDocument(new List(new ListItem(new Paragraph(new Hyperlink()))));
    }
    /// <summary>Menus and tool tips open in windows of their own and inherit nothing from the one they belong to. The theme's styles for them are extended with the shell's type and row height.</summary>
    static void Dress(Application app)
    {
        var theme = app.Resources.MergedDictionaries.LastOrDefault(d => d.Source?.OriginalString.Contains("Fluent", StringComparison.OrdinalIgnoreCase) == true);
        void Extend(System.Type type, double size, double height = 0)
        {
            if (theme?[type] is not Style basis) return;
            var style = new Style(type, basis);
            style.Setters.Add(new Setter(Control.FontFamilyProperty, Type.For(size))); style.Setters.Add(new Setter(Control.FontSizeProperty, size));
            if (height > 0) style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, height));
            // The theme writes a row's shortcut in the colour of disabled text, too pale to read. It carries information, so it has the secondary text role.
            if (type == typeof(MenuItem)) style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(Shortcut)));
            // Without the theme's slide, see App.xaml.
            if (type == typeof(ContextMenu)) style.Setters.Add(new Setter(Control.TemplateProperty, app.Resources["MenuFrame"]));
            if (type == typeof(MenuItem)) style.Triggers.Add(new Trigger { Property = MenuItem.RoleProperty, Value = MenuItemRole.SubmenuHeader, Setters = { new Setter(Control.TemplateProperty, app.Resources["MenuGroup"]) } });
            app.Resources[type] = style;
        }
        Extend(typeof(ContextMenu), Type.Body); Extend(typeof(MenuItem), Type.Body, Metric.MenuRow); Extend(typeof(ToolTip), Type.Caption);
    }

    static void Shortcut(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { IsEnabled: true } item && item.Template?.FindName("InputGestureText", item) is TextBlock keys) keys.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ColorDialog { public int Size; public nint Owner, Instance; public int Rgb; public nint Colors; public int Flags; public nint Data, Hook, Template; }
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)] static extern bool ChooseColor(ref ColorDialog info);
    public static string? Pick(Window owner, Color seed)
    {
        var custom = Marshal.AllocHGlobal(64);
        try
        {
            Marshal.Copy(Enumerable.Repeat(0xffffff, 16).ToArray(), 0, custom, 16);
            var info = new ColorDialog { Size = Marshal.SizeOf<ColorDialog>(), Owner = new WindowInteropHelper(owner).Handle, Rgb = seed.R | seed.G << 8 | seed.B << 16, Colors = custom, Flags = 3 };
            return ChooseColor(ref info) ? $"#{info.Rgb & 255:X2}{(info.Rgb >> 8) & 255:X2}{(info.Rgb >> 16) & 255:X2}" : null;
        }
        finally { Marshal.FreeHGlobal(custom); }
    }
}
