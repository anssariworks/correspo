using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>Something the search in the preferences can find: a page, a setting or a shortcut. A page that is costly to build names its settings by automation id before it exists.</summary>
/// <param name="Words">Help text and other words people look for. Searched, never shown.</param>
/// <param name="Rank">Pages come first, then settings, then shortcuts.</param>
sealed record Find(string Section, string Label, string Words, FrameworkElement? Element = null, string? Id = null, int Rank = 1)
{
    static readonly string[] small = ["a", "an", "and", "for", "in", "of", "on", "the", "to"];
    static List<string> Split(string text) => Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}+#]+").Where(w => w.Length > 0).ToList();
    /// <summary>One and many are the same word to somebody searching: “reply” has to find “replies”, and “fonts” the font.</summary>
    static string One(string word) => word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal) ? word[..^3] + "y" : word.Length > 3 && word[^1] == 's' && word[^2] != 's' ? word[..^1] : word;
    static bool Begins(List<string> words, string with) => words.Any(w => w.StartsWith(with, StringComparison.Ordinal) || One(w).StartsWith(One(with), StringComparison.Ordinal));

    /// <summary>Every word of the question has to begin a word of the setting. The label counts most, then the section and the page, then the other words.</summary>
    public static List<(string Page, Find Find)> Search(IEnumerable<(string Page, Find Find)> all, string question)
    {
        var asked = Split(question); if (asked.Count > 1) asked.RemoveAll(small.Contains);
        if (asked.Count == 0) return [];
        var hits = new List<(int Rank, int Score, int Order, (string, Find) Hit)>(); int order = 0;
        foreach (var hit in all)
        {
            var (page, find) = hit; order++;
            List<string> label = Split(find.Label), near = Split(find.Section + " " + page), far = Split(find.Words); int score = 0;
            foreach (var word in asked)
            {
                int best = Begins(label, word) ? 4 : Begins(near, word) ? 2 : Begins(far, word) ? 1 : 0;
                if (best == 0) { score = 0; break; }
                score += best;
            }
            if (score > 0) hits.Add((find.Rank, score, order, hit));
        }
        return hits.OrderBy(h => h.Rank).ThenByDescending(h => h.Score).ThenBy(h => h.Order).Select(h => h.Hit).ToList();
    }
}

/// <summary>A scrolling page of sections, rows and explanations with one rhythm throughout.</summary>
sealed class PreferenceForm : DockPanel, IPreferencePage
{
    const double Widest = 760;
    /// <summary>Width of the control at the right end of a row, so the edges line up down the page.</summary>
    public const double FieldWidth = 240;
    /// <summary>From the edge of a check box or radio button to its text, where the explanation under it starts too.</summary>
    const double Indent = 28;
    readonly StackPanel rows = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, PanningMode = PanningMode.VerticalOnly };
    string section = "";
    public Action<double, double, double>? Fitted;
    public ScrollViewer Scroll => scroll;
    /// <summary>What the search can find on this page, in the order of the page.</summary>
    public List<Find> Finds { get; } = [];
    public PreferenceForm() { scroll.Content = rows; this.DockIn(scroll); }
    public void Fit(double side, double width, double windowHeight) { rows.Margin = new(side, 0, side, Space.X6); rows.Width = Math.Min(Widest, Math.Max(0, width - side * 2)); Fitted?.Invoke(side, width, windowHeight); }
    /// <summary>Keeps an element in view above the page when there is room, or puts it first on the page when there isn't.</summary>
    public void Place(FrameworkElement element, bool pinned, double side)
    {
        Panel parent = pinned ? this : rows;
        if (element.Parent != parent)
        {
            (element.Parent as Panel)?.Children.Remove(element);
            if (pinned) SetDock(element, Dock.Top);
            parent.Children.Insert(0, element);
        }
        element.HorizontalAlignment = pinned ? HorizontalAlignment.Left : HorizontalAlignment.Stretch; element.Width = pinned ? rows.Width : double.NaN;
        element.Margin = pinned ? new(side, 0, side, Space.X5) : new(0, 0, 0, Space.X5);
    }
    /// <summary>Scrolls a setting to the upper part of the page, with what comes before it still in view.</summary>
    public void Reveal(FrameworkElement element)
    {
        UpdateLayout();
        if (!rows.IsAncestorOf(element)) return;
        double at = element.TransformToAncestor(rows).Transform(new()).Y;
        scroll.ScrollToVerticalOffset(Math.Max(0, at - Math.Max(Space.X6, scroll.ViewportHeight / 4)));
        UpdateLayout();
    }
    /// <summary>Puts the keyboard on a setting. A heading stands for the first control of its section.</summary>
    public bool Enter(FrameworkElement element)
    {
        if (Take(First(element))) return true;
        int at = rows.Children.IndexOf(element); if (at < 0 || element is not TextBlock) return false;
        // The line above the next heading ends the section.
        for (int i = at + 1; i < rows.Children.Count && rows.Children[i] is not Border; i++) if (Take(First(rows.Children[i]))) return true;
        return false;
    }
    /// <summary>True when there was a control to take the keyboard. Focus itself answers false in a window that isn't the active one, although the control then gets the keyboard with the window.</summary>
    public static bool Take(Control? control) { control?.Focus(); return control != null; }
    /// <summary>The control a setting is changed with: of its radio buttons the chosen one, otherwise the first that takes the keyboard.</summary>
    public static Control? First(DependencyObject root)
    {
        var all = new List<Control>(); Walk(root);
        return all.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) ?? all.FirstOrDefault();
        void Walk(DependencyObject at)
        {
            if (at is Control { Focusable: true, IsEnabled: true, IsVisible: true } c && KeyboardNavigation.GetIsTabStop(c)) { all.Add(c); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++) Walk(VisualTreeHelper.GetChild(at, i));
        }
    }

    public T Add<T>(T element, double top = 0, double bottom = 0) where T : FrameworkElement
    {
        element.Margin = new(element.Margin.Left, element.Margin.Top + top, element.Margin.Right, element.Margin.Bottom + bottom);
        rows.Children.Add(element); return element;
    }
    T Found<T>(T element, string label, string? help, string words) where T : FrameworkElement { Finds.Add(new(section, label, help + " " + words, element)); return element; }
    /// <summary>More room above a heading than below it, so it belongs to what follows.</summary>
    public TextBlock Section(string title, bool first = false, string words = "")
    {
        if (!first) Add(Rule(), Space.X6, Space.X6);
        var text = LabelText(title, "Ink", Type.Title, true); AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        section = title;
        return Found(Add(text, 0, Space.X3), title, null, words);
    }
    public TextBlock Help(string text) => Add(Wrapped(text), 0, Space.X2);
    /// <summary>A row is as high as a field, and follows the Compact preference with it.</summary>
    static T Row<T>(T element) where T : FrameworkElement { element.SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight"); return element; }
    static TextBlock Under(string help, double left = 0) { var t = Wrapped(help); t.Margin = new(left, 0, 0, Space.X1); return t; }

    /// <summary>Label and explanation on the left, control on the right.</summary>
    public void Setting(string label, FrameworkElement field, string? help = null, string words = "")
    {
        var row = Row(new DockPanel());
        field.VerticalAlignment = VerticalAlignment.Center; field.Margin = new(Space.X4, 0, 0, 0);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Wrapped(label, "Ink", Type.Body));
        if (help != null) { text.Children.Add(Under(help)); AutomationProperties.SetHelpText(field, help); }
        row.DockIn(field, Dock.Right); row.DockIn(text);
        Found(Add(row, Space.X1, Space.X1), label, help, words);
    }
    public CheckBox Toggle(string text, bool value, Action<bool> set, string? help = null, string words = "")
    {
        var b = Switch(text, value, set, help);
        Found(Add((FrameworkElement)b.Parent, Space.X1, Space.X1), text, help, words);
        return b;
    }
    /// <summary>The same check box with its explanation, for a page that isn't made of rows.</summary>
    public static CheckBox Switch(string text, bool value, Action<bool> set, string? help)
    {
        var b = Row(new CheckBox { Content = Wrapped(text, "Ink", Type.Body), IsChecked = value, Padding = new(Space.X2, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center }).Named(text);
        b.Checked += (_, _) => set(true); b.Unchecked += (_, _) => set(false);
        var group = new StackPanel(); group.Children.Add(b);
        if (help != null) { group.Children.Add(Under(help, Indent)); AutomationProperties.SetHelpText(b, help); }
        return b;
    }
    /// <summary>One radio button per value. An option may bring a field that belongs to it.</summary>
    public IReadOnlyList<RadioButton> Choices<T>(string group, T now, Action<T> set, params (string Text, string? Help, T Value, FrameworkElement? Field)[] options) => Choices(group, null, "", now, set, options);
    /// <summary>The same under a line that says what is being chosen, where its section holds more than this one choice.</summary>
    public IReadOnlyList<RadioButton> Choices<T>(string group, string? title, string words, T now, Action<T> set, params (string Text, string? Help, T Value, FrameworkElement? Field)[] options)
    {
        var all = new List<RadioButton>(); var name = Guid.NewGuid().ToString("N"); var box = new StackPanel();
        if (title != null) { var t = Wrapped(title, "Ink", Type.Body); t.Margin = new(0, Space.X2, 0, Space.X1); box.Children.Add(t); }
        foreach (var (text, help, value, field) in options)
        {
            var b = Row(new RadioButton { Content = Wrapped(text, "Ink", Type.Body), GroupName = name, IsChecked = Equals(now, value), Padding = new(Space.X2, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center }).Named(group + ": " + text);
            b.Checked += (_, _) => set(value); all.Add(b);
            if (field == null) box.Children.Add(b);
            else { b.VerticalAlignment = VerticalAlignment.Center; field.Margin = new(Space.X3, 0, 0, 0); var line = new WrapPanel(); line.Children.Add(b); line.Children.Add(field); box.Children.Add(line); }
            if (help != null) { box.Children.Add(Under(help, Indent)); AutomationProperties.SetHelpText(b, help); }
        }
        Add(box, 0, Space.X1);
        if (title != null) Found(box, title, null, words + " " + string.Join(" ", options.Select(o => o.Text)));
        return all;
    }
    public Slider Percent(string label, double value, double least, double most, Action<double> set, string words = "")
    {
        // Snapping and the handler come after the value, so a finer value chosen elsewhere survives untouched.
        var slider = new Slider { Minimum = least, Maximum = most, Value = value, TickFrequency = .05, SmallChange = .05, LargeChange = .25, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = FieldWidth - 56, VerticalAlignment = VerticalAlignment.Center }.Named(label);
        var text = LabelText(value.ToString("P0"), "Ink", Type.Body); text.Width = 56; text.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, e) => { text.Text = e.NewValue.ToString("P0"); set(Math.Round(e.NewValue, 2)); };
        Setting(label, Line(slider, text), words: words);
        return slider;
    }
    public static ComboBox Combo<T>(string name, T now, Action<T> set, params (string Text, T Value)[] options)
    {
        var box = new ComboBox { Width = FieldWidth }.Named(name); Fill(box, now, options);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: var tag }) set((T)tag!); };
        return box;
    }
    public static void Fill<T>(ComboBox box, T now, params (string Text, T Value)[] options)
    {
        box.Items.Clear(); foreach (var (text, value) in options) { var item = new ComboBoxItem { Content = text, Tag = value }; box.Items.Add(item); if (Equals(value, now)) box.SelectedItem = item; }
    }
}

/// <summary>A ring and a soft tint that mark the setting a search led to, then go. It lies over the setting and takes no clicks.</summary>
sealed class Spotlight : Adorner
{
    /// <summary>Long enough to find it after the page has moved, short enough not to look like a selection.</summary>
    public static readonly TimeSpan Stay = TimeSpan.FromSeconds(1.8);
    readonly DispatcherTimer end = new() { Interval = Stay };
    Spotlight(FrameworkElement on) : base(on) { IsHitTestVisible = false; end.Tick += (_, _) => Remove(); }

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(AdornedElement.RenderSize); area.Inflate(Space.X3, Space.X1);
        // It lies over the text, so the tint stays faint enough to leave every word at full strength. The ring does the pointing.
        var tint = Res("Ink").Clone(); tint.Opacity = .06;
        double radius = ((CornerRadius)Application.Current.Resources["ControlRadius"]).TopLeft;
        dc.DrawRoundedRectangle(tint, new Pen(Res("AccentMark"), 2), area, radius, radius);
    }
    /// <summary>True while the mark shows.</summary>
    public bool Live { get; private set; } = true;
    public void Remove() { Live = false; end.Stop(); BeginAnimation(OpacityProperty, null); (VisualTreeHelper.GetParent(this) as AdornerLayer)?.Remove(this); }
    /// <summary>Null where nothing can be drawn over the element, which then simply has the focus.</summary>
    public static Spotlight? On(FrameworkElement element, bool motion)
    {
        if (AdornerLayer.GetAdornerLayer(element) is not { } layer) return null;
        var mark = new Spotlight(element); layer.Add(mark);
        if (motion)
        {
            var fade = new DoubleAnimationUsingKeyFrames { Duration = Stay };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0))); fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(.08)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(.6))); fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
            mark.BeginAnimation(OpacityProperty, fade);
        }
        mark.end.Start();
        return mark;
    }
}

/// <summary>A colour to choose. A radio button, so screen readers announce which one is chosen.</summary>
sealed class Swatch : RadioButton
{
    static readonly ControlTemplate template = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="RadioButton" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:Correspo.Shell;assembly=Correspo">
         <Grid>
          <Border x:Name="box" Background="Transparent" BorderThickness="1" BorderBrush="Transparent" CornerRadius="{DynamicResource SegmentRadius}" Padding="{TemplateBinding Padding}">
           <ContentPresenter VerticalAlignment="Center"/>
          </Border>
          <Border x:Name="ring" IsHitTestVisible="False" BorderThickness="2" BorderBrush="Transparent" CornerRadius="{DynamicResource SegmentRadius}"/>
         </Grid>
         <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="Background" Value="{DynamicResource Hover}"/></Trigger>
          <Trigger Property="IsChecked" Value="True"><Setter TargetName="box" Property="Background" Value="{DynamicResource Pick}"/><Setter Property="FontWeight" Value="SemiBold"/></Trigger>
          <Trigger Property="local:Ring.Shown" Value="True"><Setter TargetName="ring" Property="BorderBrush" Value="{DynamicResource AccentMark}"/></Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    readonly Border chip = new() { BorderThickness = new(1), CornerRadius = new(5) };
    /// <param name="tall">A named colour in the grid has its label underneath. The others sit on one line.</param>
    public Swatch(string group, string kind, string spoken, string name, Color? color, bool tall)
    {
        Template = template; GroupName = group; FocusVisualStyle = null; Padding = tall ? new(Space.X1, 6, Space.X1, Space.X1) : new(Space.X2, 6, Space.X3, 6); FontSize = tall ? Type.Caption : Type.Secondary; FontFamily = Type.For(FontSize);
        if (!tall) SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight");
        this.Named(spoken + ": " + name).Id($"{kind}.{name}");
        // Neutral edge at partial strength, visible on any base without competing with the colour.
        chip.BorderBrush = new SolidColorBrush(Color.FromArgb(76, 128, 128, 128)); Colour = color;
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }; label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        if (tall)
        {
            chip.Height = 28; label.TextAlignment = TextAlignment.Center; label.Margin = new(0, Space.X1, 0, 0);
            var stack = new StackPanel(); stack.Children.Add(chip); stack.Children.Add(label); Content = stack;
        }
        else
        {
            chip.Width = chip.Height = 16; chip.CornerRadius = new(8); chip.Margin = new(0, 0, Space.X2, 0); chip.VerticalAlignment = VerticalAlignment.Center;
            if (color == null)
            {
                // Half light and half dark, with a hard edge between them.
                var both = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) }; foreach (var (at, shade) in new[] { (0d, "#FFFFFF"), (.5, "#FFFFFF"), (.5, "#202124"), (1, "#202124") }) both.GradientStops.Add(new(ColorOf(shade).Color, at));
                chip.Background = both;
            }
            Content = Line(chip, label);
        }
    }
    public Color? Colour { get => (chip.Background as SolidColorBrush)?.Color; set { if (value is { } c) chip.Background = new SolidColorBrush(c); } }
}
