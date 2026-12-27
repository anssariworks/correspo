using System.Globalization;
using System.Windows.Automation;
using System.Runtime.CompilerServices;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>Control helpers shared across the shell. Adapted from Foldera so both apps keep one vocabulary.</summary>
public static class UI
{
    public static SolidColorBrush ColorOf(string s) => new((Color)ColorConverter.ConvertFromString(s));
    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public static T Tint<T>(this T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(element is Border ? Border.BackgroundProperty : element is Panel ? Panel.BackgroundProperty : Control.BackgroundProperty, key);
        return element;
    }
    public static T Named<T>(this T element, string name) where T : FrameworkElement
    {
        AutomationProperties.SetName(element, name);
        return element;
    }
    public static T Id<T>(this T element, string id) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }
    /// <summary>How wide a text wants to be, whatever room it has been given.</summary>
    public static double TextWidth(TextBlock t) { var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight, FontFamily = t.FontFamily }; probe.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); return probe.DesiredSize.Width; }
    public static TextBlock LabelText(string text, string color = "Ink", double size = 14, bool strong = false)
    {
        var b = new TextBlock
        {
            Text = text, FontSize = size, FontFamily = Type.For(size), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal
        };
        b.SetResourceReference(TextBlock.ForegroundProperty, color);
        return b;
    }
    public static TextBlock Wrapped(string text, string color = "Sub", double size = 13)
    {
        var b = LabelText(text, color, size);
        b.TextTrimming = TextTrimming.None; b.TextWrapping = TextWrapping.Wrap;
        return b;
    }
    public static TextBlock Symbol(string icon, string color = "Ink", double size = 16)
    {
        var t = LabelText(icon, color, size);
        t.FontFamily = Type.Icons;
        return t;
    }
    /// <summary>The flag in its own colour. A filled one says that an email is flagged, a drawn one that it can be, and a plain one is only the sign.</summary>
    public static FlagSign FlagOf(FlagShape shape, double size = Metric.Glyph) => new(shape, size);
    public static StackPanel Line(params UIElement[] children)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) line.Children.Add(c);
        return line;
    }
    public static Button Btn(string hint, object content, Action action, string style = "Action")
    {
        var b = new Button { Style = (Style)Application.Current.FindResource(style), ToolTip = hint, Content = content }.Named(hint.Split("  ")[0]);
        b.Click += (_, _) => action();
        return b;
    }
    public static Button Tool(string hint, string icon, Action action, string? caption = null, string color = "Ink", double size = 16) =>
        Tool(hint, Symbol(icon, color, size), action, caption);
    public static Button Tool(string hint, UIElement icon, Action action, string? caption = null)
    {
        var p = Line(icon);
        if (caption != null)
        {
            var t = LabelText(caption); t.SetResourceReference(FrameworkElement.MarginProperty, "IconLabelGap"); p.Children.Add(t);
        }
        return Btn(hint, p, action);
    }
    /// <summary>The icon button: a square target around one glyph, no outline, with its name as the tool tip.</summary>
    public static Button IconButton(string hint, string glyph, Action action, string color = "Ink", double size = Metric.Glyph) => IconButton(hint, Symbol(glyph, color, size), action);
    public static Button IconButton(string hint, UIElement icon, Action action) => Btn(hint, icon, action, "Icon");
    /// <summary>The chevron that opens and closes a part of the window. It points down while the part is open.</summary>
    public static ToggleButton Chevron(string name, bool open, Action<bool> change)
    {
        var b = new ToggleButton { Style = (Style)Application.Current.FindResource("Chevron"), IsChecked = open, ToolTip = name }.Named(name);
        b.Checked += (_, _) => change(true); b.Unchecked += (_, _) => change(false);
        return b;
    }
    public static MenuItem Option(string name, Action action, string shortcut = "", bool? check = null, bool enabled = true, UIElement? icon = null, string? why = null)
    {
        var item = new MenuItem { Header = name.Replace("_", "__"), InputGestureText = shortcut, IsEnabled = enabled, Icon = icon != null ? MenuSigns.Obey(icon) : check == null ? MenuSigns.For(name) : null };
        // A menu draws a tick only on an item that may carry one. The tick says what is so now: a click never sets it, and the menu is built anew when it opens again.
        if (check is { } on) { item.IsCheckable = true; item.IsChecked = on; item.Click += (_, _) => item.IsChecked = on; }
        if (!enabled && why != null) { item.ToolTip = why; ToolTipService.SetShowOnDisabled(item, true); }
        item.Click += (_, _) => action();
        return item;
    }
    public static ContextMenu Pop(FrameworkElement target, IEnumerable<Control> items, PlacementMode placement = PlacementMode.Bottom)
    {
        var m = new ContextMenu { PlacementTarget = target, Placement = placement };
        foreach (var i in items) m.Items.Add(i);
        m.IsOpen = true;
        return m;
    }
    /// <summary>Under a part of the target, such as one file in the text of an email.</summary>
    public static ContextMenu Pop(FrameworkElement target, IEnumerable<Control> items, Rect under)
    {
        var m = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom, PlacementRectangle = under, VerticalOffset = 2 };
        foreach (var i in items) m.Items.Add(i);
        m.IsOpen = true; return m;
    }
    /// <summary>The menu of a button that stands inside a field. It opens under the field and ends where the field ends, so it stays in the pane the field is in.</summary>
    public static ContextMenu PopUnder(FrameworkElement field, IEnumerable<Control> items)
    {
        var m = new ContextMenu { PlacementTarget = field, Placement = PlacementMode.Custom, VerticalOffset = Space.X1 };
        // The menu's own frame stands a little inside its popup, by the room its shadow takes. The frame is what ends with the field.
        m.CustomPopupPlacementCallback = (popup, target, _) =>
        {
            double scale = PresentationSource.FromVisual(field)?.CompositionTarget?.TransformToDevice.M11 ?? 1, shadow = VisualTreeHelper.GetChildrenCount(m) > 0 && VisualTreeHelper.GetChild(m, 0) is FrameworkElement frame ? frame.Margin.Right * scale : 0;
            return [new CustomPopupPlacement(new Point(target.Width - popup.Width + shadow, target.Height), PopupPrimaryAxis.Horizontal)];
        };
        foreach (var i in items) m.Items.Add(i);
        m.IsOpen = true;
        return m;
    }
    public static T? Ancestor<T>(DependencyObject? v) where T : DependencyObject
    {
        while (v != null && v is not T) v = v is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(v) : LogicalTreeHelper.GetParent(v);
        return v as T;
    }
    public static T? Child<T>(DependencyObject v) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(v); i++)
        {
            var x = VisualTreeHelper.GetChild(v, i);
            if (x is T t) return t;
            if (Child<T>(x) is T found) return found;
        }
        return null;
    }
    public static void DockIn(this DockPanel panel, UIElement element, Dock dock = Dock.Left)
    {
        DockPanel.SetDock(element, dock);
        panel.Children.Add(element);
    }
    public static T At<T>(this T element, int row, int column = 0, int columnSpan = 1) where T : UIElement
    {
        Grid.SetRow(element, row); Grid.SetColumn(element, column); Grid.SetColumnSpan(element, columnSpan);
        return element;
    }
    public static Border Rule(bool vertical = false)
    {
        var b = new Border().Tint("Line");
        if (vertical) b.Width = 1; else b.Height = 1;
        return b;
    }
    /// <summary>A text field without its own frame. The theme's padding would push the text away from its hint, and its least height belongs to the frame that is gone.</summary>
    /// <summary>What a field says now is where its writer starts, so Ctrl+Z stops there and never empties a field the app itself filled.</summary>
    public static void Settled(this TextBox box) { box.IsUndoEnabled = false; box.IsUndoEnabled = true; }
    public static TextBox Bare(this TextBox box) { box.Template = (ControlTemplate)Application.Current.FindResource("BareInput"); box.Padding = new(0); box.MinHeight = 0; return box; }
    public static void Show(this UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Lays out Arabic text right-to-left while keeping it at the visual left of the column, so mixed lists stay aligned.</summary>
    public static void Bidi(this TextBlock block, string? text)
    {
        text ??= "";
        if (block.Text == text) return;
        bool rtl = Direction.IsRightToLeft(text);
        block.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        block.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
        block.Text = text;
    }
    public static string Plural(int n, string one, string? many = null) => $"{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? one : many ?? one + "s")}";
    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#") + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1048576d).ToString("0.#") + " MB",
        _ => (bytes / 1073741824d).ToString("0.##") + " GB"
    };
}

/// <summary>The fonts and text sizes of the shell, and the only place a font is named. It is Segoe UI drawn the way Windows and Foldera draw it. The owner compared this with Segoe UI Variable and grey smoothing on 22 December 2026 and found the latter rough; WPF also cannot reach that font's weights and optical sizes.</summary>
public static class Type
{
    /// <summary>One family for every size. Display and Small remain as names so a caller says what the text is for.</summary>
    public static readonly FontFamily Text = new("Segoe UI"), Display = Text, Small = Text,
        Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets"), Mono = new("Cascadia Mono, Consolas"), Symbols = new("Segoe UI Symbol");
    public const double Caption = 12, Secondary = 13, Body = 14, Title = 16, Subject = 20;
    public static FontFamily For(double size) => size >= Subject ? Display : size <= Caption ? Small : Text;
    /// <summary>Family and size only. Smoothing and hinting stay at WPF's defaults, which give ClearType on the window and are what Foldera uses. Do not set TextOptions here.</summary>
    public static T Set<T>(T root) where T : FrameworkElement
    {
        TextElement.SetFontFamily(root, Text); TextElement.SetFontSize(root, Body);
        return root;
    }
}

/// <summary>The 4 px grid. Every gap and padding is one of these.</summary>
public static class Space
{
    public const double X1 = 4, X2 = 8, X3 = 12, X4 = 16, X5 = 20, X6 = 24, X8 = 32;
    /// <summary>One step to the right inside a line of text, where a list can't take a margin.</summary>
    public const char Step = '\u2003';
}

/// <summary>Sizes of the shell's parts. Each has a roomy value and a compact one. The Compact preference picks, and a change shows at once.</summary>
public static class Metric
{
    public static bool Compact { get; private set; }
    static double Of(double roomy, double compact) => Compact ? compact : roomy;
    public static double TitleBar => Of(48, 42);
    public static double CommandBar => Of(48, 40);
    /// <summary>Height of a button in the command bar.</summary>
    public static double Command => Of(36, 32);
    /// <summary>What a tab of the title band adds below a button's height to reach the bar under the band.</summary>
    public static double TabFoot => (TitleBar - Command) / 2;
    public static double ButtonPad => Of(12, 9);
    public static double ButtonGap => Of(4, 2);
    public static double SidebarRow => Of(36, 28);
    public static double SubjectRow => Of(38, 30);
    /// <summary>A row with a second, smaller line.</summary>
    public static double RowTwo => Of(52, 42);
    public static double MessageRow => Of(92, 52);
    /// <summary>Space above and below the text of a list row.</summary>
    public static double RowPad => Of(12, 8);
    public static double Pane => Of(16, 12);
    public static double PaneWide => Of(20, 16);
    public static double ReaderSide => Of(24, 16);
    public static double ReaderTop => Of(20, 14);
    /// <summary>From the edge of the reading pane to the text of the message.</summary>
    public static double ReaderText => Of(28, 20);
    public static double IconButton => Of(32, 28);
    public const double Glyph = 16;
    /// <summary>Corner of a rounded panel that holds a whole part of a window.</summary>
    public const double PanelRadius = 15;
    public static double MenuRow => Of(34, 26);
    public static double Field => Of(34, 28);
    /// <summary>Between an icon and its label.</summary>
    public static double IconLabel => Of(12, 8);
    /// <summary>Between groups of controls.</summary>
    public static double Group => Of(16, 12);

    /// <summary>Styles in App.xaml read these, so they follow the preference without a restart.</summary>
    internal static void Apply(bool compact)
    {
        Compact = compact;
        var r = Application.Current.Resources;
        r["ButtonPadding"] = new Thickness(ButtonPad, Of(6, 5), ButtonPad, Of(6, 5));
        r["PrimaryPadding"] = new Thickness(ButtonPad + Space.X1, Of(6, 5), ButtonPad + Space.X1, Of(6, 5));
        r["TabFoot"] = new Thickness(0, 0, 0, TabFoot);
        r["IconButtonSize"] = IconButton;
        r["IconLabelGap"] = new Thickness(IconLabel, 0, 0, 0);
        r["RowInset"] = new Thickness(Of(Space.X2, 6), 0, Of(Space.X2, 6), 0);
        // The theme's own text boxes and combo boxes take their height from this key.
        r["TextControlThemeMinHeight"] = Field;
    }
}

/// <summary>Scroll bars lie over the content and show only while it scrolls or the pointer is over it. One second later they fade.</summary>
public static class Scrolling
{
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(1);
    /// <summary>Off when animations are off: the bars then appear and go without a fade.</summary>
    public static bool Motion { get; set; } = true;
    static readonly ConditionalWeakTable<ScrollViewer, DispatcherTimer> timers = [];

    internal static void Hook()
    {
        EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) =>
        {
            // A change of size alone is layout, not scrolling.
            if (ReferenceEquals(e.OriginalSource, s) && (e.VerticalChange != 0 || e.HorizontalChange != 0)) Wake((ScrollViewer)s);
        }), true);
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseMoveEvent, new MouseEventHandler((s, _) => Wake((ScrollViewer)s)), true);
    }
    public static IEnumerable<ScrollBar> Bars(ScrollViewer view)
    {
        if (view.Template?.FindName("PART_VerticalScrollBar", view) is ScrollBar v) yield return v;
        if (view.Template?.FindName("PART_HorizontalScrollBar", view) is ScrollBar h) yield return h;
    }
    static void Wake(ScrollViewer view)
    {
        var bars = Bars(view).Where(b => b.Visibility == Visibility.Visible).ToList();
        if (bars.Count == 0) return;
        foreach (var b in bars) Fade(b, 1);
        var timer = timers.GetValue(view, v =>
        {
            var t = new DispatcherTimer(DispatcherPriority.Background, v.Dispatcher) { Interval = Linger };
            // The timer holds the view only while its bars show.
            t.Tick += (_, _) => { if (v.IsLoaded && (v.IsMouseOver || Bars(v).Any(b => b.IsMouseCaptureWithin))) return; t.Stop(); foreach (var b in Bars(v)) Fade(b, 0); };
            return t;
        });
        timer.Stop(); timer.Start();
    }
    static void Fade(ScrollBar bar, double to)
    {
        bar.IsHitTestVisible = to > 0;
        if (Motion && bar.IsVisible) bar.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 100 : 300)) { FillBehavior = FillBehavior.HoldEnd });
        else { bar.BeginAnimation(UIElement.OpacityProperty, null); bar.Opacity = to; }
    }
}

/// <summary>Nothing in Correspo casts a shadow. Windows' own menus, lists and tips do, each in its own template, so it is taken off where they open.</summary>
static class Flat
{
    internal static void Hook()
    {
        void On(System.Type type, RoutedEvent when, Action<FrameworkElement> run) => EventManager.RegisterClassHandler(type, when, new RoutedEventHandler((s, _) => run((FrameworkElement)s)), true);
        On(typeof(ContextMenu), FrameworkElement.LoadedEvent, Clear); On(typeof(ToolTip), FrameworkElement.LoadedEvent, Clear);
        // A list that opens from a control is there with the control, before it is shown for the first time.
        // Not every control says that it was loaded, but each says that it got its size.
        foreach (var type in new[] { typeof(MenuItem), typeof(ComboBox), typeof(DatePicker) }) EventManager.RegisterClassHandler(type, FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((s, _) => Under((FrameworkElement)s)), true);
        On(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, Under);
    }
    static readonly ConditionalWeakTable<ComboBox, object> stilled = [];
    /// <summary>The theme lets a list slide down from its field while it opens, in a window that is sent to the screen whole for every step. It stuttered, so the list is there at once.</summary>
    static void Still(ComboBox box)
    {
        if (!stilled.TryAdd(box, box)) return;
        box.DropDownOpened += (_, _) => { if (box.Template?.FindName("DropDownBorder", box) is FrameworkElement { RenderTransform: TranslateTransform { IsFrozen: false } slide }) { slide.BeginAnimation(TranslateTransform.YProperty, null); slide.Y = 0; } };
    }
    static void Under(FrameworkElement owner)
    {
        if (owner is ComboBox box) Still(box);
        if (owner is Control { Template: { } look } && (look.FindName("PART_Popup", owner) ?? look.FindName("Popup", owner)) is Popup { Child: FrameworkElement child }) Clear(child);
    }
    static void Clear(FrameworkElement root) => Clear(root, 0);
    static void Clear(DependencyObject at, int depth)
    {
        if (at is UIElement { Effect: not null } e) e.Effect = null;
        // The frame is in the first few layers. What lies in it is the app's own.
        if (depth < 5) for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++) Clear(VisualTreeHelper.GetChild(at, i), depth + 1);
        if (at is Decorator { Child: { } inner } && VisualTreeHelper.GetChildrenCount(at) == 0) Clear(inner, depth + 1);
    }
}

public static class Direction
{
    /// <summary>First strong character decides, as in the Unicode bidi algorithm.</summary>
    public static bool IsRightToLeft(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            int c = rune.Value;
            if (c is >= 0x590 and <= 0x8FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFC)
            {
                if (System.Text.Rune.IsLetter(rune)) return true;
            }
            else if (System.Text.Rune.IsLetter(rune)) return false;
        }
        return false;
    }
}

/// <summary>Dates in lists always include a time, so two messages from one day stay in order at a glance.</summary>
public static class When
{
    public static string Short(DateTimeOffset value, DateTimeOffset now)
    {
        if (value == default) return "";
        var d = value.ToLocalTime(); var today = now.ToLocalTime().Date;
        string time = d.ToString("t", CultureInfo.CurrentCulture);
        int days = (today - d.Date).Days;
        if (days == 0) return time;
        if (days == 1) return "Yesterday " + time;
        if (days is > 1 and < 7) return d.ToString("ddd ", CultureInfo.CurrentCulture) + time;
        return d.Year == today.Year ? d.ToString("d MMM ", CultureInfo.CurrentCulture) + time : d.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }
    /// <summary>The day alone, or for today the time, where there is no room for both.</summary>
    public static string Brief(DateTimeOffset value, DateTimeOffset now)
    {
        if (value == default) return "";
        var d = value.ToLocalTime(); int days = (now.ToLocalTime().Date - d.Date).Days;
        return days switch { 0 => d.ToString("t", CultureInfo.CurrentCulture), 1 => "Yesterday", > 1 and < 7 => d.ToString("ddd", CultureInfo.CurrentCulture), _ => d.ToString(d.Year == now.ToLocalTime().Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture) };
    }
    public static string Long(DateTimeOffset value) => value == default ? "" : value.ToLocalTime().ToString("ddd d MMM yyyy, ", CultureInfo.CurrentCulture) + value.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
    /// <summary>A day the way Correspo writes it everywhere, whatever short date Windows is set to: "Tue 22 Dec 2026". A day-first reader and a month-first reader read it alike.</summary>
    public static string Day(DateTime value) => value.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture);
    /// <summary>The same moment in fewer and fewer words, for a place that may be short of room: with the weekday, without it, and the day alone.</summary>
    public static string[] Forms(DateTimeOffset value)
    {
        if (value == default) return [""];
        var d = value.ToLocalTime(); string time = d.ToString("t", CultureInfo.CurrentCulture);
        return [Long(value), d.ToString("d MMM yyyy, ", CultureInfo.CurrentCulture) + time, d.ToString("d MMM yyyy", CultureInfo.CurrentCulture)];
    }
}
