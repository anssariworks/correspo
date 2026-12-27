using System.Runtime.CompilerServices;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

namespace Correspo.Shell;

/// <summary>Rules, automatic replies and people: the parts of Outlook that sit beside the mail itself.</summary>
public static class Tools
{
    /// <summary>Rules, automatic replies and people, for the More menu.</summary>
    public static IEnumerable<Control> Menu(MainWindow window)
    {
        MenuItem Item(string name, Capability need, Action<FrameWindow> open, string glyph, string id, string keys = "")
        {
            var why = window.Desk.Obstacle(need);
            return Option(name, () => open(window), keys, enabled: why == null, icon: Symbol(glyph), why: why).Id("Menu." + id);
        }
        yield return Item("Rules…", Capability.Rules, Rules, RulesPage.Glyph, "Rules");
        yield return Item("Automatic replies…", Capability.AutomaticReplies, AutomaticReplies, AutoReplyPage.Glyph, "AutomaticReplies");
        yield return Item("People", Capability.Directory, People, PeopleWindow.Glyph, "People", "Ctrl+3");
    }
    public static void People(FrameWindow window) => Open(window, Capability.Directory, () => new PeopleWindow(window));
    public static void Rules(FrameWindow window) { if (window.Desk.Obstacle(Capability.Rules) is { } why) window.Desk.Say(why); else Preferences.Open(window, Preferences.Rules); }
    /// <summary>A page of the preferences, which also says why where a mailbox can't have them.</summary>
    public static void AutomaticReplies(FrameWindow window) => Preferences.Open(window, Preferences.Replies);
    static void Open<T>(FrameWindow window, Capability need, Func<T> create) where T : ToolWindow
    {
        if (window.Desk.Obstacle(need) is { } why) { window.Desk.Say(why); return; }
        if (window.Desk.Windows.OfType<T>().FirstOrDefault() is { } open)
        {
            if (open.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(open);
            open.Activate(); return;
        }
        create().Show();
    }

    /// <summary>A sentence saying which automatic replies are going out right now, or null when none are.</summary>
    public static async Task<string?> ActiveAsync(Desk desk)
    {
        if (desk.Obstacle(Capability.AutomaticReplies) != null || desk.Work.Provider is not IAutomaticReplies service) return null;
        var work = desk.Work; var active = new List<string>();
        try
        {
            foreach (var account in work.Mailbox.Accounts.Where(a => work.Can(Capability.AutomaticReplies, a.Id)))
                if (AutoReply.End(await service.AutomaticRepliesAsync(account.Id, work.Life), work.Now) is (true, var end))
                    active.Add(account.Name + (end is { } until ? " until " + When.Long(until) : ""));
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { return null; }
        return active.Count == 0 ? null : $"Automatic replies are on for {Phrases.And(active)}.";
    }
    /// <summary>A quiet button for the status bar that appears only while automatic replies are going out. It keeps itself up to date.</summary>
    public static FrameworkElement Indicator(MainWindow window) => new AutoReplyIndicator(window);

    // ---- Shared by the tool windows ----------------------------------------------------------------------------------

    static readonly ConditionalWeakTable<FrameworkElement, object> tips = [];
    /// <summary>Disables a control with the reason as its tooltip, and restores its own tooltip when the reason is gone.</summary>
    internal static void Gate(this FrameworkElement element, string? why)
    {
        var own = tips.GetValue(element, e => e.ToolTip ?? DependencyProperty.UnsetValue);
        element.IsEnabled = why == null;
        element.ToolTip = why ?? (own == DependencyProperty.UnsetValue ? null : own);
        ToolTipService.SetShowOnDisabled(element, true);
    }

    /// <summary>Text boxes and lists take their accent from Windows. Here they follow the shell's, as in the preferences.</summary>
    internal static void Accent(FrameWindow window) => Palette.Theme(window.Resources);

    static ControlTemplate? switchTemplate;
    /// <summary>An on/off switch in the shell's colours.</summary>
    internal static CheckBox Switch(string name, bool on, Action<bool> change)
    {
        switchTemplate ??= (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:Correspo.Shell;assembly=Correspo" TargetType="CheckBox">
             <Grid Background="Transparent" MinWidth="48" MinHeight="32">
              <Border x:Name="track" Width="38" Height="20" CornerRadius="10" BorderThickness="1" BorderBrush="{DynamicResource Sub}" Background="Transparent" VerticalAlignment="Center" HorizontalAlignment="Center">
               <Ellipse x:Name="dot" Width="10" Height="10" Fill="{DynamicResource Sub}" HorizontalAlignment="Left" Margin="4,0"/>
              </Border>
              <Border x:Name="ring" Width="44" Height="26" CornerRadius="13" BorderThickness="1" BorderBrush="Transparent"/>
             </Grid>
             <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
               <Setter TargetName="track" Property="Background" Value="{DynamicResource AccentFill}"/><Setter TargetName="track" Property="BorderBrush" Value="{DynamicResource AccentMark}"/>
               <Setter TargetName="dot" Property="Fill" Value="{DynamicResource OnAccent}"/><Setter TargetName="dot" Property="HorizontalAlignment" Value="Right"/>
              </Trigger>
              <Trigger Property="local:Ring.Shown" Value="True"><Setter TargetName="ring" Property="BorderBrush" Value="{DynamicResource AccentMark}"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="track" Property="Opacity" Value="0.38"/></Trigger>
             </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        var box = new CheckBox { Template = switchTemplate, IsChecked = on, FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new(0) }.Named(name);
        // Screen readers toggle without a click, so the state itself is watched. The caller ignores what it sets itself.
        box.Checked += (_, _) => change(true); box.Unchecked += (_, _) => change(false);
        return box;
    }

    static ControlTemplate? radioTemplate;
    /// <summary>A choice with its explanation. The theme's own radio button follows the Windows accent colour, which may clash with the shell's.</summary>
    internal static RadioButton Radio(object content, string group, bool on)
    {
        radioTemplate ??= (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:Correspo.Shell;assembly=Correspo" TargetType="RadioButton">
             <DockPanel Background="Transparent">
              <Grid DockPanel.Dock="Left" Width="26" Height="26" Margin="-3,-3,7,0" VerticalAlignment="Top">
               <Ellipse x:Name="focus" Stroke="Transparent" StrokeThickness="1"/>
               <Ellipse x:Name="ring" Width="18" Height="18" Stroke="{DynamicResource Sub}" StrokeThickness="1" Fill="Transparent"/>
               <Ellipse x:Name="dot" Width="8" Height="8" Fill="{DynamicResource OnAccent}" Visibility="Hidden"/>
              </Grid>
              <ContentPresenter/>
             </DockPanel>
             <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="ring" Property="Stroke" Value="{DynamicResource Ink}"/></Trigger>
              <Trigger Property="IsChecked" Value="True">
               <Setter TargetName="ring" Property="Fill" Value="{DynamicResource AccentFill}"/><Setter TargetName="ring" Property="Stroke" Value="{DynamicResource AccentMark}"/><Setter TargetName="dot" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="local:Ring.Shown" Value="True"><Setter TargetName="focus" Property="Stroke" Value="{DynamicResource AccentMark}"/></Trigger>
             </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        return new RadioButton { Template = radioTemplate, Content = content, GroupName = group, IsChecked = on, FocusVisualStyle = null };
    }

    /// <summary>Inside a text field. The field's height comes from the theme's least height, which follows Compact; more padding would hold it open.</summary>
    internal static Thickness FieldPad => new(Space.X2, Space.X1, Space.X2, Space.X1);
    /// <summary>The small label above a field in a form.</summary>
    internal static TextBlock FieldLabel(string text) => LabelText(text, "Sub", Type.Secondary);
    /// <summary>The small chevron inside a button that opens a list or a menu. It is part of that button, never a target of its own.</summary>
    internal static TextBlock Drop() { var c = Symbol(Icons.ChevronDown, "Sub", Type.Caption); c.Margin = new(Space.X2, 0, 0, 0); return c; }

    /// <summary>A rounded single-line search field like the one in the main window.</summary>
    internal static Border SearchField(TextBox box, string hint, Action clear)
    {
        box.Bare(); box.FontSize = Type.Body; box.Named(hint);
        box.SetResourceReference(Control.ForegroundProperty, "Ink"); box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        var label = LabelText(hint, "Sub"); label.IsHitTestVisible = false; label.Margin = new(3, 0, 0, 0);
        var icon = Symbol(Icons.Search, "Sub"); icon.Margin = new(Space.X3, 0, Space.X2, 0);
        var x = IconButton("Clear search  Esc", Icons.Close, clear, "Sub", Type.Caption); x.Cursor = Cursors.Arrow; x.Visibility = Visibility.Hidden;
        var input = new Grid(); input.Children.Add(label); input.Children.Add(box);
        var row = new DockPanel(); row.DockIn(icon); row.DockIn(x, Dock.Right); row.DockIn(input);
        // The frame is as tall as the icon button inside it and its own two edges, in either density.
        var frame = new Border { Child = row, BorderThickness = new(1), Cursor = Cursors.IBeam }; frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); SearchBox.Ground(frame, box);
        frame.MouseLeftButtonDown += (_, _) => box.Focus();
        box.TextChanged += (_, _) =>
        {
            label.Show(box.Text.Length == 0); x.Visibility = box.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
            box.FlowDirection = Direction.IsRightToLeft(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        };
        return frame;
    }
    /// <summary>A list whose rows are drawn by <typeparamref name="T"/>, with the shell's selection, focus and scrolling.</summary>
    internal static VirtualList ListOf<T>(string name) where T : FrameworkElement =>
        new VirtualList("MessageRow") { ItemContainerStyle = (Style)Application.Current.FindResource("Item"), ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(T)) } }.Named(name);
}

static class Phrases
{
    public static string And(IReadOnlyList<string> parts) => Joined(parts, " and ");
    public static string Or(IReadOnlyList<string> parts) => Joined(parts, " or ");
    static string Joined(IReadOnlyList<string> parts, string last) => parts.Count < 2 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + last + parts[^1];
    /// <summary>Quoted user text. Right-to-left text is isolated so it can't reorder the sentence around it.</summary>
    public static string Quote(string text) => $"“{Isolate(text)}”";
    public static string Isolate(string text) => Direction.IsRightToLeft(text) ? $"\u2068{text}\u2069" : text;
}

/// <summary>A window beside the mail: a command strip, rounded panels and a status line that reports what happened here.</summary>
abstract class ToolWindow : FrameWindow
{
    protected readonly Workspace Work;
    readonly List<(Border Panel, Thickness Margin)> panels = [];
    readonly List<(Button Button, TextBlock Caption)> acts = [];
    readonly StackPanel strip = Line();
    readonly DockPanel head = new();
    readonly TextBlock status = LabelText("", "Sub", Type.Caption);
    readonly DispatcherTimer clear = new();
    protected readonly ComboBox Accounts = new() { MinWidth = PickerWidth, MaxWidth = 270, VerticalAlignment = VerticalAlignment.Center, Margin = new(Space.X3, 0, 0, 0) };
    readonly List<Border> dividers = []; readonly double leastHeight; readonly DockPanel bar = new();
    const double PickerWidth = 150;
    int acting; string summary = "";
    double[]? sizes; double full;

    /// <summary>The mailbox this window shows. Never null: a workspace without accounts can't open a tool window.</summary>
    protected Account Account { get; private set; }
    internal string StatusText => status.Text;
    internal ComboBox AccountBox => Accounts;

    protected ToolWindow(FrameWindow opener, string title, string glyph, double width, double height, double minWidth, double minHeight) : base(opener.Desk, title, width, height, minWidth, minHeight)
    {
        Work = Desk.Work;
        Account = Work.Primary ?? throw new MailException(MailError.Offline, "No account is available yet.");
        ShowActivated = opener.ShowActivated;
        // At large text sizes the same window has room for the same content.
        var area = SystemParameters.WorkArea;
        Width = Math.Min(width * TextScale, area.Width); Height = Math.Min(height * TextScale, area.Height);
        leastHeight = minHeight; MinHeight = Math.Min(minHeight * TextScale, area.Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        var over = opener.WindowState == WindowState.Normal && opener.ActualWidth > 0 ? new Rect(opener.Left, opener.Top, opener.ActualWidth, opener.ActualHeight) : area;
        Left = Math.Max(area.Left, Math.Min(over.Left + (over.Width - Width) / 2, area.Right - Width)); Top = Math.Max(area.Top, Math.Min(over.Top + (over.Height - Height) / 2, area.Bottom - Height));

        Caption(title, glyph);
        var trimmed = new FrameworkElementFactory(typeof(TextBlock)); trimmed.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding()); trimmed.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var named = new DataTemplate { VisualTree = trimmed };
        foreach (var a in Work.Mailbox.Accounts) Accounts.Items.Add(new ComboBoxItem { Content = a.Name, ContentTemplate = named, Tag = a, ToolTip = a.Address.Address }.Named(a.Name));
        Accounts.Named("Account").Id("Tool.Account"); Accounts.ToolTip = "Account"; Accounts.Show(Accounts.Items.Count > 1);
        Accounts.SelectedIndex = Math.Max(0, Work.Mailbox.Accounts.ToList().FindIndex(a => a.Id == Account.Id));
        Accounts.SelectionChanged += (_, _) =>
        {
            if (Accounts.SelectedItem is not ComboBoxItem { Tag: Account next } || next.Id == Account.Id) return;
            var old = Account; Account = next;
            if (!AccountChanging()) { Account = old; Accounts.SelectedIndex = Accounts.Items.IndexOf(Accounts.Items.Cast<ComboBoxItem>().First(i => ((Account)i.Tag).Id == old.Id)); return; }
            Dispatcher.InvokeAsync(FitCaptions, DispatcherPriority.Loaded); _ = LoadAsync();
        };
        head.DockIn(Accounts, Dock.Right); head.DockIn(strip);
        Root.DockIn(head, Dock.Top); Root.DockIn(Rule(), Dock.Top);
        status.Id("Tool.Status"); status.Margin = new(Space.X4, 0, Space.X4, 0); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        bar.DockIn(Rule(), Dock.Top); bar.DockIn(new Border { Child = status, Height = Space.X8 }); Root.DockIn(bar, Dock.Bottom);

        head.SizeChanged += (_, _) => FitCaptions();
        clear.Tick += (_, _) => { clear.Stop(); Summary = summary; };
        Desk.Noticed += OnNotice; Desk.Windows.Add(this);
        Activated += (_, _) => Refresh();
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); } };
        Loaded += (_, _) => _ = LoadAsync();
        Closed += (_, _) => { clear.Stop(); Desk.Noticed -= OnNotice; Desk.Windows.Remove(this); };
    }

    protected abstract Task LoadAsync();
    /// <summary>Asks before the account changes. False keeps the present one.</summary>
    protected virtual bool AccountChanging() => true;
    /// <summary>Enables what can be done right now and explains the rest.</summary>
    protected virtual void Refresh() { }

    protected Button Act(string name, string keys, string glyph, string id, Action run, string color = "Ink")
    {
        var caption = LabelText(name); caption.SetResourceReference(MarginProperty, "IconLabelGap");
        var b = Btn(keys.Length > 0 ? $"{name}  {keys}" : name, Line(Symbol(glyph, color), caption), run).Id(id); b.VerticalAlignment = VerticalAlignment.Center;
        acts.Add((b, caption)); strip.Children.Add(b); sizes = null;
        return b;
    }
    /// <summary>Puts a control before the commands.</summary>
    protected void Lead(UIElement element) => strip.Children.Insert(0, element);
    protected void Divide() { var d = Rule(true); dividers.Add(d); strip.Children.Add(d); }
    const double DividerSide = Space.X2;
    /// <summary>Shows the status in the window's own footer instead of a line of its own.</summary>
    protected TextBlock TakeStatus() { ((Border)status.Parent).Child = null; bar.Show(false); status.Margin = new(0); return status; }
    /// <summary>Captions leave from the right as the window narrows, so icons keep their place. The account list gives way last.</summary>
    void FitCaptions()
    {
        if (head.ActualWidth <= 0) return;
        var all = new Size(double.PositiveInfinity, double.PositiveInfinity);
        if (sizes == null)
        {
            // Measured while every caption is showing and every button has its full padding. A hidden caption reports nothing, and its button keeps the old size until a layout pass has run.
            foreach (var (b, caption) in acts) { caption.Show(true); Roomy(b, true); }
            foreach (var d in dividers) d.Show(true);
            strip.UpdateLayout(); strip.Measure(all); sizes = acts.Select(a => a.Caption.DesiredSize.Width).ToArray(); full = strip.DesiredSize.Width;
        }
        Accounts.MinWidth = PickerWidth; Accounts.Width = double.NaN; Accounts.Measure(all); double picker = Accounts.DesiredSize.Width;
        double over = full + picker - head.ActualWidth;
        for (int i = acts.Count - 1; i >= 0; i--) { acts[i].Caption.Show(over <= 0); if (over > 0) over -= sizes[i]; }
        foreach (var d in dividers) { d.Show(over <= 0); if (over > 0) over -= DividerSide * 2 + 1; }
        // In a small window at large text even the icons alone can be too many. Then they move closer together.
        bool tight = over > 0; if (tight) over -= acts.Count * ((Metric.ButtonPad - Space.X2) * 2 + Metric.ButtonGap);
        foreach (var (b, _) in acts) Roomy(b, !tight);
        if (over > 0) { Accounts.MinWidth = 0; Accounts.Width = Math.Max(72, picker - Accounts.Margin.Left - over); }
    }
    static void Roomy(Button b, bool roomy)
    {
        if (roomy) { b.ClearValue(PaddingProperty); b.Margin = new(0, 0, Metric.ButtonGap, 0); } else { b.Padding = new(Space.X2, 0, Space.X2, 0); b.Margin = new(0); }
    }
    Shades? shades;
    protected Border Panel(UIElement content, Thickness margin)
    {
        var b = new Border { Child = content }; b.SetResourceReference(Border.BorderBrushProperty, "Line");
        // A window with one part has nothing to tell apart.
        if (shades == null) { shades = new(this); shades.Add(b); shades.Use(b); } else shades.Add(b);
        panels.Add((b, margin)); return b;
    }
    protected override void Restyle()
    {
        MinHeight = Math.Min(leastHeight * TextScale, SystemParameters.WorkArea.Height);
        Tools.Accent(this);
        // Read here so that Compact shows at once in a window that is already open.
        head.Height = Metric.CommandBar; head.Margin = new(Space.X2, 0, Space.X3, 0);
        foreach (var (b, _) in acts) b.MinHeight = Metric.Command;
        double inset = (Metric.CommandBar - Space.X5) / 2; foreach (var d in dividers) d.Margin = new(DividerSide, inset, DividerSide, inset);
        sizes = null;
        foreach (var (b, margin) in panels)
        {
            bool last = margin.Right >= Space.X2; double line = Pref.PanelOutlines ? Hairline : 0;
            b.CornerRadius = new(Pref.Rounded ? Metric.PanelRadius : 0); b.Margin = Pref.Rounded ? margin : new(0, 0, last || line > 0 ? 0 : 3, 0);
            b.BorderThickness = Pref.Rounded ? new(line) : new(0, 0, last ? 0 : line, 0);
        }
        FitCaptions();
    }

    /// <summary>What the status line says when nothing just happened.</summary>
    protected string Summary
    {
        get => summary;
        set { summary = value; if (clear.IsEnabled) return; status.Text = value; status.ToolTip = null; status.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); }
    }
    /// <summary>Drops the last outcome once it no longer describes what is on screen.</summary>
    protected void Quiet() { clear.Stop(); Summary = summary; }
    void OnNotice(Notice n)
    {
        if (acting == 0) return;
        clear.Stop(); status.Text = n.Text; status.ToolTip = n.Text; status.SetResourceReference(TextBlock.ForegroundProperty, n.Problem ? "Problem" : "Ink");
        clear.Interval = TimeSpan.FromSeconds(n.Problem ? 20 : 9); clear.Start();
    }
    protected void Report(string text) { acting++; Desk.Say(text); acting--; }
    /// <summary>Runs an action whose outcome belongs to this window, so its notice shows here as well as in the main window.</summary>
    protected async Task<bool> DoAsync(Func<Task> action, string failed)
    {
        acting++;
        try { return await Desk.Guard(action, failed); }
        finally { acting--; Refresh(); }
    }
}

/// <summary>A dialog whose content scrolls when large text or a small screen leaves too little room for it.</summary>
abstract class ToolDialog : Dialog
{
    readonly StackPanel page; readonly double least; readonly ScrollViewer? scroll;
    /// <summary>What a dialog needs around its content: the title band, the margins of the content, the buttons and their margins, and a little air.</summary>
    static double Chrome => Metric.TitleBar + Space.X4 + Space.X2 + Space.X4 + Metric.Command + Space.X6 + Space.X4;
    /// <summary>Room for the title and the buttons, which never scroll away.</summary>
    double Room => Math.Max(120, SystemParameters.WorkArea.Height / TextScale - Chrome);
    protected ToolDialog(FrameWindow owner, string title, double width, double height = double.NaN) : base(owner, title, width, height)
    {
        ShowActivated = owner.ShowActivated;
        var area = SystemParameters.WorkArea;
        // Every dialog grows with the text size by itself. This one may also be made narrower again, down to what its form needs.
        least = Math.Min(width, 440); MinWidth = Math.Min(least * TextScale, area.Width);
        if (!double.IsNaN(height)) { page = Body; return; }
        page = new StackPanel { Margin = new(Space.X2, 0, Space.X2, 0) }; // Leaves room for focus rings, which would be cut off at the edge.
        base.Put(scroll = new ScrollViewer { Content = page, MaxHeight = Room, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new(-Space.X2, 0, -Space.X2, 0) });
    }
    // The text size and the density can change while the dialog is open, and both change the room its content has.
    protected override void Restyle() { base.Restyle(); MinWidth = Math.Min(least * TextScale, SystemParameters.WorkArea.Width); if (scroll != null) scroll.MaxHeight = Room; Tools.Accent(this); }
    public new T Put<T>(T element, double top = 0) where T : FrameworkElement
    {
        if (top > 0) element.Margin = new(element.Margin.Left, top, element.Margin.Right, element.Margin.Bottom);
        page.Children.Add(element); return element;
    }
}

/// <summary>A form that stays open, with everything typed in it, until the mailbox has accepted it.</summary>
abstract class FormDialog(FrameWindow owner, string title, double width, double height) : ToolDialog(owner, title, width, height)
{
    protected readonly TextBlock Error = Wrapped("", "Problem", Type.Caption).Id("Form.Error");
    Button? save; bool saving, stored;
    internal string ErrorText => Error.Text;
    protected abstract bool Changed { get; }
    /// <summary>Stores the form. Returns null once the mailbox has confirmed it, otherwise what is wrong, or an empty text when the person decided against it.</summary>
    protected abstract Task<string?> StoreAsync();
    protected void Finish(string accept, string failed)
    {
        AutomationProperties.SetLiveSetting(Error, AutomationLiveSetting.Assertive); Error.Show(false);
        save = Add(accept, 1, () => { _ = SaveAsync(failed); return false; }, true); Add("Cancel", -1);
        Closing += (_, e) =>
        {
            if (stored) return;
            e.Cancel = saving || Changed && Ask(this, "Discard your changes?", "What you entered here hasn't been saved.", "Discard", "Keep editing") != 0;
        };
    }
    protected void Fail(string text) { Error.Text = text; Error.Show(text.Length > 0); }
    async Task SaveAsync(string failed)
    {
        if (saving) return;
        saving = true; save!.IsEnabled = false; Fail("");
        try { if (await StoreAsync() is { } wrong) Fail(wrong); else stored = true; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ex is not MailException) Desk.Record(ex); Fail(failed + " " + Desk.Explain(ex)); }
        finally { saving = false; save.IsEnabled = true; }
        if (stored) DialogResult = true;
    }
}