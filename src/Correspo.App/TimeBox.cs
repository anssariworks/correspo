using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>
/// A time that can be typed or picked. What stands in the field is what is taken: with Enter, by leaving it, or by a click in the list. Esc puts the time it had back.
/// Text that isn't a time stays and is marked, so nothing changes behind the user's back.
/// It is a text field with a list under it, and not the editable list of Windows: that one owns the text, writes one of its rows over it when it opens and empties it after a choice.
/// </summary>
public sealed class TimeBox : TextBox
{
    const int Step = 30, Last = 24 * 60 - Step;
    static readonly ControlTemplate look = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
          <Grid>
            <Border x:Name="frame" Background="{DynamicResource Search}" CornerRadius="{DynamicResource ControlRadius}">
              <DockPanel>
                <Button x:Name="PART_Arrow" DockPanel.Dock="Right" Width="32" Focusable="False" ClickMode="Press" Cursor="Arrow" AutomationProperties.Name="Show times">
                  <Button.Template><ControlTemplate TargetType="Button"><Border Background="Transparent"><TextBlock Text="&#xE70D;" FontFamily="{DynamicResource IconFont}" FontSize="12" Foreground="{DynamicResource Sub}" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border></ControlTemplate></Button.Template>
                </Button>
                <ScrollViewer x:Name="PART_ContentHost" Margin="10,0,0,1" VerticalAlignment="Center" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Disabled"/>
              </DockPanel>
            </Border>
            <Popup x:Name="PART_Popup" AllowsTransparency="True" StaysOpen="True" Placement="Bottom" VerticalOffset="4" Focusable="False"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="frame" Property="Background" Value="{DynamicResource SearchOver}"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="frame" Property="Background" Value="{DynamicResource SearchOn}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.38"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    TimeSpan value; Popup? popup; ListBox? rows; Window? host;
    public event Action? Changed;
    /// <summary>A time stands here again after something that wasn't one, also when it is the same time as before.</summary>
    public event Action? Righted;
    public bool Valid { get; private set; } = true;
    public TimeSpan Value { get => value; set { this.value = value; Write(); } }
    public bool IsDropDownOpen { get => popup?.IsOpen == true; set { if (value) Open(); else Close(); } }

    // A window closes with Esc before the field in it hears the key. While the field has something to put back, the key is for the field.
    static TimeBox() => EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler((_, e) => { if (e.Key == Key.Escape && e.OriginalSource is TimeBox box && box.Revert()) e.Handled = true; }));

    public TimeBox(string name)
    {
        SetResourceReference(StyleProperty, typeof(TextBox)); Template = look; Width = 112; Height = Metric.Field; MinHeight = 0; Padding = new(0); VerticalContentAlignment = VerticalAlignment.Center; this.Named(name);
        SetResourceReference(CaretBrushProperty, "Ink"); Write();
        GotKeyboardFocus += (_, _) => SelectAll();
        LostKeyboardFocus += (_, _) => Leave();
        TextChanged += (_, _) => { if (IsDropDownOpen) Mark(); };
        PreviewKeyDown += (_, e) => e.Handled = Press(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        // The same time on the other clock. Text that isn't a time stays what it is, and only what is said about it changes.
        this.Timed(() => { Close(); rows = null; if (Valid) Write(); else Take(); });
    }
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate(); popup = (Popup)GetTemplateChild("PART_Popup");
        ((Button)GetTemplateChild("PART_Arrow")).Click += (_, _) => { if (IsDropDownOpen) Leave(); else { Focus(); Open(); } };
    }

    /// <summary>What the text says so far, before it is taken.</summary>
    internal TimeSpan? Typed => CalendarTime.Read(Text, value)?.ToTimeSpan();
    /// <summary>Reads what is typed. Returns false when it isn't a time.</summary>
    public bool Take(string? text = null)
    {
        if (CalendarTime.Read(text ?? Text, value) is not { } read) { Valid = false; ToolTip = $"Enter a time such as {DayClock.Example}."; SetResourceReference(ForegroundProperty, "Problem"); return false; }
        bool changed = read.ToTimeSpan() != value; value = read.ToTimeSpan(); Write(); if (changed) Changed?.Invoke();
        return true;
    }
    void Write() { bool wrong = !Valid; Valid = true; ToolTip = null; Text = Said(value); SetResourceReference(ForegroundProperty, "Ink"); this.Settled(); if (wrong) Righted?.Invoke(); }
    static string Said(TimeSpan time) => CalendarTime.Clock(DateTime.Today + time);

    bool Press(Key key, ModifierKeys mods)
    {
        switch (key, mods)
        {
            // Alt with an arrow opens such a list elsewhere. Here Alt does nothing, as in all of Correspo.
            case (Key.F4, 0): if (IsDropDownOpen) Leave(); else Open(); return true;
            case (Key.Down, 0): Turn(1); return true;
            case (Key.Up, 0): Turn(-1); return true;
            case (Key.PageDown, 0) when IsDropDownOpen: Turn(6); return true;
            case (Key.PageUp, 0) when IsDropDownOpen: Turn(-6); return true;
            // With the list open Enter is a choice. Otherwise it goes on to the button of the window, which finds the time taken.
            case (Key.Enter, 0): bool open = IsDropDownOpen; Leave(); SelectAll(); return open;
            default: return false;
        }
    }
    /// <summary>To the next half hour, or the one before, and no further than the day goes. In the open list it is only shown until it is taken.</summary>
    void Turn(int by)
    {
        int now = (int)(Typed ?? value).TotalMinutes, next = (by > 0 ? now / Step + by : (now + Step - 1) / Step + by) * Step;
        var to = TimeSpan.FromMinutes(by > 0 ? Math.Max(now, Math.Min(next, Last)) : Math.Max(next, 0));
        if (IsDropDownOpen) Text = Said(to); else Take(Said(to));
        SelectAll();
    }
    /// <summary>Puts the time back that was there before the list was opened or something was typed. False when there is nothing to put back.</summary>
    bool Revert() { if (!IsDropDownOpen && Text == Said(value)) return false; Close(); Write(); SelectAll(); return true; }
    void Leave() { Close(); Take(); }

    // ---- The list ----------------------------------------------------------------------------------------------------

    void Open()
    {
        if (IsDropDownOpen || !ApplyTemplate() && popup == null) return;
        if (rows == null)
        {
            rows = new ListBox { BorderThickness = new(0), MaxHeight = 280, Focusable = false, Background = Brushes.Transparent, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("Times"); ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
            for (int i = 0; i <= Last; i += Step) { var text = LabelText(Said(TimeSpan.FromMinutes(i))); text.Margin = new(Space.X2, Space.X1 + 1, Space.X2, Space.X1 + 1); rows.Items.Add(new ListBoxItem { Content = text, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(text.Text)); }
            rows.PreviewMouseLeftButtonUp += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { } row) { Close(); Take(System.Windows.Automation.AutomationProperties.GetName(row)); SelectAll(); } };
            var card = new Border { Child = rows, BorderThickness = new(1), CornerRadius = new(10), Padding = new(0, 5, 0, 5), Cursor = Cursors.Arrow }.Tint("Menu"); card.SetResourceReference(Border.BorderBrushProperty, "MenuEdge");
            // The list belongs to the field, so a press on its edge would come to the text as a press on the text.
            card.MouseDown += (_, e) => e.Handled = true; popup!.Child = card;
        }
        ((Border)popup!.Child).MinWidth = ActualWidth; popup.IsOpen = true; rows.UpdateLayout(); Mark(true);
        if ((host = Window.GetWindow(this)) == null) return;
        // The list stays where it was opened, so it goes as soon as the window moves or somebody turns to something else. A form that only grows, because an answer arrived, takes it along.
        host.PreviewMouseDown += Elsewhere; host.PreviewMouseWheel += Elsewhere; host.Deactivated += Away; host.LocationChanged += Away; host.SizeChanged += Follow;
    }
    void Close()
    {
        if (popup != null) popup.IsOpen = false;
        if (host == null) return;
        host.PreviewMouseDown -= Elsewhere; host.PreviewMouseWheel -= Elsewhere; host.Deactivated -= Away; host.LocationChanged -= Away; host.SizeChanged -= Follow; host = null;
    }
    void Elsewhere(object sender, MouseEventArgs e) { if (!IsAncestorOf((DependencyObject)e.OriginalSource) && Ancestor<Border>(e.OriginalSource as DependencyObject) is var _ && !Within(e.OriginalSource as DependencyObject)) Leave(); }
    bool Within(DependencyObject? at) { for (; at != null; at = VisualTreeHelper.GetParent(at)) if (at == popup?.Child) return true; return false; }
    void Away(object? sender, EventArgs e) => Leave();
    /// <summary>A popup looks for its place again only when its distance changes.</summary>
    void Follow(object? sender, EventArgs e) { popup!.VerticalOffset++; popup.VerticalOffset--; }
    /// <summary>Marks the row of the time in the field. A time between two rows has none, and the nearest comes into sight.</summary>
    void Mark(bool centre = false)
    {
        if (rows == null || Typed is not { } time) return;
        int minutes = (int)time.TotalMinutes, at = Math.Min((minutes + Step / 2 - 1) / Step, Last / Step); rows.SelectedIndex = minutes % Step == 0 ? at : -1;
        if (centre && Child<ScrollViewer>(rows) is { } view) view.ScrollToVerticalOffset(Math.Max(0, at - Math.Floor(view.ViewportHeight / 2))); else rows.ScrollIntoView(rows.Items[at]);
    }

    /// <summary>A screen reader hears a field with a list, as before.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(TimeBox box) : TextBoxAutomationPeer(box), IExpandCollapseProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ComboBox;
        protected override string GetClassNameCore() => nameof(TimeBox);
        public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.ExpandCollapse ? this : base.GetPattern(pattern);
        public ExpandCollapseState ExpandCollapseState => box.IsDropDownOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public void Expand() => box.Open();
        public void Collapse() => box.Leave();
    }
}
