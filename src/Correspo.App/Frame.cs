using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Correspo.Shell;

/// <summary>Window with Foldera's title band, caption buttons and text scaling. Every Correspo window derives from it.</summary>
public abstract class FrameWindow : Window
{
    public Desk Desk { get; }
    public Settings Pref => Desk.Pref;
    /// <summary>Windows' text size setting, applied on top of the display scale.</summary>
    public double TextScale { get; private set; } = 1;
    public bool Motion => Pref.Animations && SystemParameters.ClientAreaAnimation;
    public double Hairline => 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
    protected readonly DockPanel Root = new();
    /// <summary>What was saved from this window and can still be opened from here.</summary>
    internal SavedCards? Saved { get; set; }
    /// <summary>The part whose lower right corner those cards stand in.</summary>
    internal virtual FrameworkElement Corner => Root;
    /// <summary>F6 in the cards goes on to the next part of the window, or with Shift to the one before.</summary>
    internal virtual void Pass(int step) => Activate();
    /// <summary>Title band. Empty space in it drags the window. Interactive children need <see cref="Live{T}"/>.</summary>
    protected readonly DockPanel Band = new() { Height = Metric.TitleBar };
    readonly StackPanel controls = Line();
    /// <summary>Room the window buttons take at the right of the band.</summary>
    protected double ButtonsWidth => controls.DesiredSize.Width;
    readonly double least, low;
    HwndSource? source;

    protected FrameWindow(Desk desk, string title, double width, double height, double minWidth = 620, double minHeight = 410, bool resizable = true)
    {
        Desk = desk; Title = title; least = minWidth; low = minHeight;
        var area = Area;
        Width = Math.Min(width, area.Width); Height = Math.Min(height, area.Height);
        MinWidth = Math.Min(minWidth, area.Width); MinHeight = Math.Min(minHeight, area.Height);
        Type.Set(this); UseLayoutRounding = true;
        ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        this.Tint("Bar");
        SetResourceReference(ForegroundProperty, "Ink");
        Content = Root.Tint("Bar");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = Metric.TitleBar - 6, GlassFrameThickness = new(0), ResizeBorderThickness = new(resizable ? 6 : 0), CornerRadius = new(0), UseAeroCaptionButtons = false
        });
        BuildCaption(resizable);
        ApplyTextScale();
        DpiChanged += (_, e) => { if (e.OriginalSource == this) { ApplyTextScale(); Restyle(); } };
        Loaded += (_, _) => { FitCaption(); Restyle(); };
        SourceInitialized += (_, _) => { source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); source?.AddHook(Hook); RoundCorners(); };
        Desk.Restyled += Fit; Desk.Restyled += Restyle;
        Closed += (_, _) => { Desk.Restyled -= Fit; Desk.Restyled -= Restyle; source?.RemoveHook(Hook); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.System && Back(e.SystemKey, With(e)) is { } back && !e.IsRepeat) Travel(!back); Mute(e); }; PreviewKeyUp += (_, e) => Mute(e);
        Activated += (_, _) => { used.Remove(this); used.Add(this); }; Closed += (_, _) => used.Remove(this);
    }
    /// <summary>The windows in the order they were last used.</summary>
    static readonly List<FrameWindow> used = [];
    /// <summary>The room on this window's screen. Before it is shown, that is the screen of the window it is opened from.</summary>
    protected Rect Area => Screens.Room(PresentationSource.FromVisual(this) != null ? this : Owner ?? used.LastOrDefault(w => w != this && w.IsVisible));
    /// <summary>
    /// When a window without an owner closes, Windows brings forward whatever lies next on the screen. After a question over that window, that is often another program, and
    /// Correspo seems to have gone. So the window used before it comes forward first, while Correspo still has the right to do that.
    /// The same happens to a window that belongs to another one, when a browser in it had the keyboard: it is the browser's window that goes first. There the owner comes forward.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) GiveWay();
    }
    /// <summary>Lets the window used before this one come forward, before this one closes or hides.</summary>
    protected void GiveWay()
    {
        used.Remove(this); handing = InFront();
        // A window that waits for this one's answer can't come forward yet. It does once this one has closed.
        var next = !Returns ? null : Owner == null ? used.LastOrDefault(w => w.IsVisible && w.WindowState != WindowState.Minimized && w.Owner == null) : Owner is FrameWindow { IsVisible: true } of && IsWindowEnabled(new WindowInteropHelper(of).Handle) ? of : null;
#if CHECKS
        Returned = next;
#endif
        if (next != null && handing) next.Activate();
    }
    bool handing;
    /// <summary>Whether another window of Correspo comes forward when this one closes. A reminder leaves the user where they are.</summary>
    protected virtual bool Returns => true;
    protected override void OnClosed(EventArgs e)
    {
        var of = Owner as FrameWindow; base.OnClosed(e);
        if (handing && of is { IsVisible: true } && !InFront()) of.Activate();
    }
#if CHECKS
    /// <summary>The window that came forward when another one closed. A hidden desktop has no window in front, so the checks ask here.</summary>
    internal static FrameWindow? Returned;
#endif
    static bool InFront() { _ = GetWindowThreadProcessId(GetForegroundWindow(), out uint process); return process == Environment.ProcessId; }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    /// <summary>The keys held with this one. Windows marks a key pressed with Alt as its own, and F4 or a letter with Alt must never pass for the key alone.</summary>
    internal static ModifierKeys With(KeyEventArgs e) => Keyboard.Modifiers | (e.Key == Key.System && e.SystemKey != Key.F10 ? ModifierKeys.Alt : 0);
    /// <summary>Whether these keys go back (true) or forward (false), as in a browser and in Foldera. They are the only ones with Alt alone that do anything.</summary>
    internal static bool? Back(Key key, ModifierKeys held) => held != ModifierKeys.Alt ? null : key switch { Key.Left => true, Key.Right => false, _ => null };
    /// <summary>Goes back or forward. Only a window that remembers where it was does anything here.</summary>
    protected virtual void Travel(bool ahead) { }
    /// <summary>Alt by itself does nothing in Correspo: no access keys, no menu mode, no system menu. A key handled here never reaches Windows, which would otherwise look for a menu.
    /// Alt+F4 stays Windows' own, Alt with the number pad still types a character code, and Ctrl+Alt is AltGr, which types.</summary>
    internal static void Mute(KeyEventArgs e)
    {
        if (e.Key != Key.System || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (e.SystemKey is Key.F4 or (>= Key.NumPad0 and <= Key.NumPad9)) return;
        e.Handled = true;
#if CHECKS
        Muted++;
#endif
    }
#if CHECKS
    /// <summary>Alt keys swallowed and system menus refused so far.</summary>
    internal static int Muted, Refused;
    internal double BandHeight => Band.ActualHeight;
#endif
    /// <summary>The title band follows the Compact preference at once.</summary>
    void Fit() { Band.Height = Metric.TitleBar; FitCaption(); }
    /// <summary>Applies preferences. Called on load, after preference changes and when the display scale changes.</summary>
    protected virtual void Restyle() { }
    /// <summary>Opens a draft where this window shows drafts. The main window composes inline.</summary>
    public virtual void OpenDraft(Draft draft) => Desk.ComposeWindow(draft.Id);

    void BuildCaption(bool resizable)
    {
        Band.Tint("Tabs");
        Button WindowButton(string label, string glyph, Action action)
        {
            var b = Tool(label, glyph, action, size: 11).Id("Window." + label);
            b.Width = 46; b.Padding = new(0); b.VerticalAlignment = VerticalAlignment.Stretch; b.Focusable = false;
            controls.Children.Add(b);
            return b;
        }
        if (resizable)
        {
            WindowButton("Minimize", "\uE921", () => SystemCommands.MinimizeWindow(this));
            var max = WindowButton("Maximize", "\uE922", () => { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); });
            void State()
            {
                FitCaption();
                bool full = WindowState == WindowState.Maximized;
                max.Content = Symbol(full ? "\uE923" : "\uE922", "Ink", 11);
                max.Named(full ? "Restore" : "Maximize").ToolTip = full ? "Restore" : "Maximize";
            }
            StateChanged += (_, _) => State();
        }
        WindowButton("Close", "\uE8BB", () => SystemCommands.CloseWindow(this)).SetResourceReference(StyleProperty, "WindowClose");
        Live(controls);
        Band.DockIn(controls, Dock.Right);
        Root.DockIn(Band, Dock.Top);
    }
    protected static T Live<T>(T element) where T : UIElement { WindowChrome.SetIsHitTestVisibleInChrome(element, true); return element; }
    /// <summary>Icon and title for windows that have no tabs.</summary>
    protected TextBlock Caption(string text, string glyph = "\uE715")
    {
        var icon = Symbol(glyph, "Accent", Metric.Glyph); icon.Margin = new(Space.X4, 0, Space.X3, 0);
        var label = LabelText(text, "Ink", Type.Secondary); label.Margin = new(0, 0, 40, 0);
        Band.DockIn(icon); Band.DockIn(label);
        return label;
    }

    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int metric, uint dpi);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    void RoundCorners()
    {
        if (source == null) return;
        int round = 2; _ = DwmSetWindowAttribute(source.Handle, 33, ref round, 4);
    }
    void FitCaption()
    {
        double factor = VisualTreeHelper.GetDpi(this).DpiScaleX;
        uint dpi = (uint)Math.Round(factor * 96);
        double inset = WindowState == WindowState.Maximized ? (GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi)) / factor : 0;
        Root.Margin = new(inset);
        WindowChrome.GetWindowChrome(this).CaptionHeight = Metric.TitleBar * TextScale + inset - 6;
    }
#if CHECKS
    internal static double? ForcedTextScale;
#else
    static double? ForcedTextScale => null;
#endif
    void ApplyTextScale()
    {
        TextScale = ForcedTextScale ?? Math.Clamp(Convert.ToDouble(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100) ?? 100) / 100, 1, 2.25);
        FitCaption();
        Root.LayoutTransform = TextScale == 1 ? Transform.Identity : new ScaleTransform(TextScale, TextScale);
        var area = Area;
        MinWidth = Math.Min(area.Width, Math.Max(least, least * .75 * TextScale));
        // Narrow, a window puts parts aside and shortens labels. Low, it can only cut them off, so the least height grows with the text
        // and every part keeps the room it has at the normal size, as far as the screen goes.
        MinHeight = Math.Min(area.Height, low * TextScale);
    }
    internal void Rescale() { ApplyTextScale(); Restyle(); }
    nint Hook(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message == 0x1a) Dispatcher.InvokeAsync(() => { ApplyTextScale(); Restyle(); Desk.SystemThemeChanged(); });
        if (message == 0x1e) CalendarTime.LookAtZone();
        // The request for the window menu that Alt, Alt+Space or F10 ends in, by whatever route it arrives.
        if (message == 0x112 && ((int)w & 0xFFF0) == 0xF100)
        {
            handled = true;
#if CHECKS
            Refused++;
#endif
        }
        return 0;
    }
}

/// <summary>Small modal question or form in the shell's own style.</summary>
public class Dialog : FrameWindow
{
    protected readonly StackPanel Body = new() { Margin = new(Space.X6, Space.X4, Space.X6, Space.X2) };
    /// <summary>Beside each other, and under each other where large text leaves no room for that.</summary>
    readonly WrapPanel buttons = new();
    /// <summary>The width and height asked for, in the sizes the layout is written in. The window is this times the text size.</summary>
    double wide; readonly double tall;
    double fitted;
    /// <summary>As far as a title alone may widen a dialog. A longer one ends in an ellipsis.</summary>
    const double WidestTitle = 720;
    public int Choice { get; private set; } = -1;
    public Dialog(FrameWindow owner, string title, double width = 460, double height = double.NaN) : base(owner.Desk, title, width, double.IsNaN(height) ? 300 : height, 320, 150, !double.IsNaN(height))
    {
        Owner = owner; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        wide = width; tall = height;
        Band.Tint("Paper"); Root.Tint("Paper"); this.Tint("Paper");
        var label = LabelText(title, "Ink", Type.Title, true); label.Margin = new(Space.X6, Space.X2, Space.X6, 0); Band.DockIn(label);
        buttons.HorizontalAlignment = HorizontalAlignment.Right; buttons.Margin = new(Space.X6, Space.X2, Space.X6, Space.X6);
        Root.DockIn(buttons, Dock.Bottom);
        if (double.IsNaN(height)) { SizeToContent = SizeToContent.Height; MaxHeight = Area.Height; Root.DockIn(Body); }
        else Root.DockIn(new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); } };
        FitText(); Whole(Band, WidestTitle);
    }
    /// <summary>The same words need more of the screen at a larger text size, so the window grows with it, as far as the screen goes.</summary>
    void FitText()
    {
        if (fitted == TextScale) return;
        fitted = TextScale; var area = Area;
        Width = Math.Min(wide * TextScale, area.Width); if (!double.IsNaN(tall)) Height = Math.Min(tall * TextScale, area.Height);
    }
    /// <summary>Widens the dialog until a row of it is whole: a title or a button that is cut short can't be read.</summary>
    void Whole(FrameworkElement row, double limit = double.PositiveInfinity)
    {
        row.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        double need = Math.Ceiling(Math.Min(row.DesiredSize.Width, limit)); if (need <= wide) return;
        wide = need; fitted = 0; FitText();
    }
    // The text size can change while a dialog is open.
    protected override void Restyle() => FitText();
    /// <summary>Adds a button. The first one added is the default. <paramref name="valid"/> may keep the dialog open.</summary>
    public Button Add(string text, int choice, Func<bool>? valid = null, bool primary = false)
    {
        var b = Btn(text, text, () => { if (valid?.Invoke() != false) { Choice = choice; if (IsLoaded) DialogResult = choice >= 0; } }, primary ? "Primary" : "Action").Id("Dialog." + text);
        b.MinWidth = 96; b.MinHeight = Metric.Command; b.Margin = new(Space.X2, Space.X2, 0, 0); b.ToolTip = null;
        if (!primary) b.Tint("Field");
        if (buttons.Children.Count == 0) b.IsDefault = true;
        buttons.Children.Add(b); Whole(buttons);
        return b;
    }
    public T Put<T>(T element, double top = 0) where T : FrameworkElement
    {
        if (top > 0) element.Margin = new(element.Margin.Left, top, element.Margin.Right, element.Margin.Bottom);
        Body.Children.Add(element); return element;
    }

#if CHECKS
    /// <summary>Answers questions during automated checks. Compiled out of distribution builds.</summary>
    internal static Func<string, string[], int>? Answer;
    internal static readonly List<string> Asked = [];
#endif
    /// <summary>Asks one question. Returns the index of the chosen button, or -1 for Escape or Cancel.</summary>
    public static int Ask(FrameWindow owner, string title, string text, params string[] options) => Ask(owner, title, text, false, options);
    /// <summary>The same question before something that can't be taken back: every choice that loses something turns red under the pointer.</summary>
    public static int Warn(FrameWindow owner, string title, string text, params string[] options) => Ask(owner, title, text, true, options);
    static int Ask(FrameWindow owner, string title, string text, bool red, string[] options)
    {
#if CHECKS
        if (Answer != null) { Asked.Add(title + "\n" + text); return Answer(title, options); }
#endif
        var d = new Dialog(owner, title);
        d.Put(Wrapped(text, "Ink", Type.Body));
        for (int i = 0; i < options.Length; i++) { bool cancel = options[i] == "Cancel"; var b = d.Add(options[i], cancel ? -1 : i, primary: i == 0); if (red && !cancel && options[i].Split(' ')[0] is not ("Keep" or "Save")) b.Red(); }
        d.ShowDialog();
        return d.Choice;
    }
    public static void Tell(FrameWindow owner, string title, string text) => Ask(owner, title, text, "OK");

    public static string? Prompt(FrameWindow owner, string title, string label, string value = "", string accept = "OK", Func<string, string?>? problem = null)
    {
        var d = new Dialog(owner, title);
        d.Put(Wrapped(label));
        var box = d.Put(new TextBox { Text = value, Padding = new(Space.X2, 6, Space.X2, 6) }.Named(label).Id("Dialog.Input"), 8);
        var error = d.Put(Wrapped("", "Problem", Type.Caption), 6);
        d.Add(accept, 1, () => { var p = problem?.Invoke(box.Text); error.Text = p ?? ""; return p == null; }, true);
        d.Add("Cancel", -1);
        d.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return d.ShowDialog() == true ? box.Text : null;
    }
}
