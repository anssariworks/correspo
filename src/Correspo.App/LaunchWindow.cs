using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Correspo.Shell;

/// <summary>What the launch window shows. On the left the name, what is being done and for whom. On the right the envelope, first in soft greys: the letter rises, gets written, and then the light brings the colours.</summary>
sealed class LaunchFace : Border
{
    internal const double Wide = 960, High = 600; const double Side = 306, Edge = 12, Size = 1.42;
    /// <summary>When the letter stops rising, and when the light begins and ends, in seconds.</summary>
    const double Risen = .5, Light = .8, Lit = 1.5;
    static readonly Scribble[] lines = [new(48271, 213, 22, .28, .28), new(9173, 197, 61, .46, .28), new(2711, 119, 100, .64, .2)];
    readonly TranslateTransform rise = new(0, -76), cover; readonly Handwriting grey, blue; readonly Laid laid; readonly TextBlock status;
    public event Action? Cancelled;
    internal Button Cross { get; }
    internal string Says => status.Text;
    /// <summary>How far the colours have come.</summary>
    internal double Coloured => cover.X;

    public LaunchFace(IReadOnlyDictionary<string, Color> map, bool dark, bool rounded, string who, string version)
    {
        static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        TextBlock Words(string text, double size, string colour, double left, double top, bool bold = false)
        {
            var t = new TextBlock { OverridesDefaultStyle = true, Text = text, FontFamily = Type.Text, FontSize = size, Foreground = Solid(map[colour]), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Side - left - Edge };
            Canvas.SetLeft(t, left); Canvas.SetTop(t, top); return t;
        }
        // The window has a thread of its own, and only the app's own may read the styles. So nothing in here asks for one, and everything is put together from the outside in.
        InheritanceBehavior = InheritanceBehavior.SkipAllNext; Width = Wide; Height = High; UseLayoutRounding = true; Background = Solid(map["Bar"]); BorderBrush = Solid(map["Line"]); BorderThickness = new(1); CornerRadius = new(rounded ? 16 : 0);
        var all = new Grid(); Child = all; var left = new Canvas { Width = Side, HorizontalAlignment = HorizontalAlignment.Left }; all.Children.Add(left);
        var logo = new Image { Width = 60, Height = 60, Source = BitmapDecoder.Create(new Uri("pack://application:,,,/Correspo;component/correspo.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth) };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality); Canvas.SetLeft(logo, 36); Canvas.SetTop(logo, 84); left.Children.Add(logo);
        left.Children.Add(Words("Correspo", 44, "Ink", 36, 246, true)); left.Children.Add(Words("Stay sharp, own your mail.", 14, "Sub", 39, 306));
        status = Words("Opening your mailbox", 14, "Sub", 39, who.Length > 0 ? 504 : 540); left.Children.Add(status);
        if (who.Length > 0)
        {
            var initial = new Border { Width = 22, Height = 22, CornerRadius = new(rounded ? 6 : 0), Background = Solid(map["Field"]) }; Canvas.SetLeft(initial, 39); Canvas.SetTop(initial, 537); left.Children.Add(initial);
            var letter = Words(who[..1].ToUpperInvariant(), 11, "Ink", 0, 0, true); letter.HorizontalAlignment = HorizontalAlignment.Center; letter.VerticalAlignment = VerticalAlignment.Center; initial.Child = letter; left.Children.Add(Words(who, 14, "Ink", 70, 538));
        }
        Cross = Closer(Solid(map["Ink"]), Solid(map["CloseRed"]), rounded); Cross.Click += (_, _) => Cancelled?.Invoke(); Canvas.SetLeft(Cross, Edge); Canvas.SetTop(Cross, Edge); left.Children.Add(Cross);

        Color paper = map["Paper"], ink = map["Ink"]; double round = rounded ? Metric.PanelRadius : 0;
        var panel = new Border { Background = Solid(paper), CornerRadius = new(round), Margin = new(Side, Edge, Edge, Edge) }; all.Children.Add(panel);
        var sheet = new Grid(); panel.Child = sheet; sheet.SizeChanged += (_, e) => sheet.Clip = new RectangleGeometry(new(e.NewSize), round, round); laid = new(ink, dark); sheet.Children.Add(laid);
        grey = Handwriting.In(Handwriting.Mix(paper, ink, dark ? .25 : .05), ink, map["Accent"], dark, .62, lines); blue = new(ColorOf("#1F63E6").Color, ColorOf("#8FC1FF").Color, ColorOf("#0A3FB8").Color, .62, lines);
        foreach (var hand in new[] { grey, blue }) { Canvas.SetLeft(hand, 62); Canvas.SetTop(hand, 82); }
        var pale = Envelope.Pale(paper, ink, dark, rise, grey); var lit = Envelope.Lit(rise, blue); cover = Envelope.Reveal(pale, lit);
        var envelope = new Canvas { Width = 256, Height = 266, LayoutTransform = new ScaleTransform(Size, Size), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; sheet.Children.Add(envelope);
        foreach (var part in new[] { pale, lit }) { Canvas.SetTop(part, 22); envelope.Children.Add(part); }
        var number = Words(version, 13, "Sub", 0, 0); number.HorizontalAlignment = HorizontalAlignment.Right; number.VerticalAlignment = VerticalAlignment.Bottom; number.Margin = new(0, 0, 20, 16); sheet.Children.Add(number);
    }
    /// <summary>What a template puts into a button looks for its styles from the button on, so the button ends that as well.</summary>
    sealed class Sealed : Button { public Sealed() => InheritanceBehavior = InheritanceBehavior.SkipAllNow; }
    static Button Closer(Brush ink, Brush red, bool rounded)
    {
        var face = new FrameworkElementFactory(typeof(Border), "face"); face.SetValue(CornerRadiusProperty, new CornerRadius(rounded ? 8 : 0)); face.SetValue(BackgroundProperty, Brushes.Transparent);
        var sign = new FrameworkElementFactory(typeof(TextBlock), "sign"); sign.SetValue(OverridesDefaultStyleProperty, true); sign.SetValue(TextBlock.TextProperty, Icons.Close); sign.SetValue(TextBlock.FontFamilyProperty, Type.Icons); sign.SetValue(TextBlock.FontSizeProperty, 12d); sign.SetValue(TextBlock.ForegroundProperty, ink);
        sign.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center); sign.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); face.AppendChild(sign);
        var look = new ControlTemplate(typeof(Button)) { VisualTree = face }; var over = new Trigger { Property = IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(BackgroundProperty, red, "face")); over.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White, "sign")); look.Triggers.Add(over);
        var b = new Sealed { Width = 34, Height = 34, UseLayoutRounding = true, Template = look, Focusable = false, OverridesDefaultStyle = true }; AutomationProperties.SetName(b, "Stop starting Correspo"); AutomationProperties.SetAutomationId(b, "Launch.Cancel"); return b;
    }

    /// <summary>Plays it once from the greys to the colours. After that only the light goes on, for a start that takes longer. Until then the finished picture stands there.</summary>
    public void Start()
    {
        static AnimationTimeline Turn(double from, double to, double begin, double end, KeySpline way) { var k = new DoubleAnimationUsingKeyFrames(); k.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero)); k.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.FromSeconds(begin))); k.KeyFrames.Add(new SplineDoubleKeyFrame(to, TimeSpan.FromSeconds(end), way)); return k; }
        grey.Start(); blue.Start();
        rise.BeginAnimation(TranslateTransform.YProperty, Turn(0, -76, .08, Risen, new(.2, .7, .3, 1))); cover.BeginAnimation(TranslateTransform.XProperty, Turn(-20, 420, Light, Lit, new(.4, .1, .6, .9)));
        laid.Way.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-420, 700, TimeSpan.FromSeconds(1.9)) { BeginTime = TimeSpan.FromSeconds(.35), RepeatBehavior = RepeatBehavior.Forever });
    }
    public void Say(string text) { status.Text = text; if (SystemParameters.ClientAreaAnimation) status.BeginAnimation(OpacityProperty, new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(160))); }
}

/// <summary>
/// The window that stands on screen while Correspo starts. It has a thread of its own, so it plays smoothly while the main window is being built behind it, unseen.
/// It never takes the keyboard. Once its picture is complete and the mail is there, it gives way to the main window. Its cross ends the start, and Correspo with it.
/// </summary>
sealed class LaunchWindow
{
    /// <summary>How long it stays at least, in milliseconds. A start that is over sooner would cut the picture short.</summary>
    internal const int Least = 1650;
    readonly TaskCompletionSource<HwndSource?> made = new(TaskCreationOptions.RunContinuationsAsynchronously); int closed; long shown; bool plays; nint covered;
    /// <summary>The cross was pressed. Nothing may be written over what the last use left, so this ends the program where it stands.</summary>
    internal Action Abandon = static () => { _ = Task.Delay(2000).ContinueWith(_ => Process.GetCurrentProcess().Kill(), TaskScheduler.Default); Environment.Exit(0); };

    /// <param name="profile">The data folder. The theme, the accent and the account are read there.</param>
    public static LaunchWindow Show(string profile)
    {
        var window = new LaunchWindow(); var thread = new Thread(() => window.Run(profile)) { IsBackground = true, Name = "Correspo launch window" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return window;
    }
    /// <summary>Whose mail is opened: the address, or how many there are.</summary>
    internal static string Who(string profile, Settings s)
    {
        if (!s.Welcomed) return ""; if (s.Mailbox == Workspace.Practice) return "Practice mailbox"; if (s.Mailbox == Workspace.Outlook) return "Classic Outlook";
        var all = new Correspo.SignIn.AccountBook(profile).All; return all.Count switch { 0 => "", 1 => all[0].Address, _ => $"{all[0].Address} and {all.Count - 1} more" };
    }
    void Run(string profile)
    {
        try
        {
            var s = Settings.Load(System.IO.Path.Combine(profile, "settings.json")); var ground = Palette.MainColor(s.Theme, s.CustomMain); var map = Palette.ColorsFor(s.Palette, s.Custom, ground); plays = s.Animations && SystemParameters.ClientAreaAnimation;
            var face = new LaunchFace(map, Palette.Dark(ground), s.Rounded, Who(profile, s), typeof(LaunchWindow).Assembly.GetName().Version?.ToString(3) ?? "");
            GetCursorPos(out var at); var screen = MonitorFromPoint(at, 2); var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; GetMonitorInfo(screen, ref info); double scale = GetDpiForMonitor(screen, 0, out uint dpi, out _) == 0 ? dpi / 96d : 1;
            // On a small screen the whole picture gets smaller.
            double fit = Math.Min(1, Math.Min((info.Work.Right - info.Work.Left) * .92 / (LaunchFace.Wide * scale), (info.Work.Bottom - info.Work.Top) * .92 / (LaunchFace.High * scale))); if (fit < 1) face.LayoutTransform = new ScaleTransform(fit, fit);
            int w = (int)Math.Round(LaunchFace.Wide * scale * fit), h = (int)Math.Round(LaunchFace.High * scale * fit);
            // A tool window that isn't activated: the keyboard stays where it is.
            var source = new HwndSource(new HwndSourceParameters("Correspo", w, h) { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, UsesPerPixelOpacity = true, PositionX = (info.Work.Left + info.Work.Right - w) / 2, PositionY = (info.Work.Top + info.Work.Bottom - h) / 2 });
            if (source.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
            face.Cancelled += () => { if (Interlocked.Exchange(ref closed, 1) is 1 or 3) return; ShowWindow(source.Handle, 0); _ = Task.Run(Abandon); };
            source.RootVisual = face; ShowWindow(source.Handle, 4); shown = Stopwatch.GetTimestamp(); made.TrySetResult(source);
            if (plays) { face.Start(); face.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))); }
            Dispatcher.Run(); source.Dispose();
        }
        // The window is a courtesy. Without it Correspo starts all the same.
        catch (Exception ex) when (ex is not OutOfMemoryException) { made.TrySetResult(null); }
    }
    /// <summary>Keeps the main window out of sight while it fills in. It is there and works, only Windows doesn't draw it.</summary>
    public void Cover(Window main) => main.SourceInitialized += (_, _) => { if (closed == 0) Cloak(covered = new WindowInteropHelper(main).Handle, true); };
    static void Cloak(nint window, bool on) { int value = on ? 1 : 0; if (window != 0) _ = DwmSetWindowAttribute(window, 13, ref value, 4); }
    public async void Say(string text) { if (await made.Task is { IsDisposed: false } s && closed == 0) _ = s.Dispatcher.BeginInvoke(() => (s.RootVisual as LaunchFace)?.Say(text)); }
    /// <summary>The mail is there. The window goes as soon as its picture is complete.</summary>
    public async void Close()
    {
        if (Interlocked.CompareExchange(ref closed, 2, 0) != 0) return;
        var s = await made.Task; if (s != null && plays && Least - Stopwatch.GetElapsedTime(shown).TotalMilliseconds is > 0 and var rest) await Task.Delay((int)rest);
        // The cross works to the end.
        if (Interlocked.CompareExchange(ref closed, 3, 2) != 2) return;
        Cloak(covered, false); if (s == null) return;
        _ = s.Dispatcher.BeginInvoke(() =>
        {
            SetWindowPos(s.Handle, 0, 0, 0, 0, 0, 0x0013); void End() => s.Dispatcher.InvokeShutdown();
            if (s.RootVisual is not UIElement root || !plays) { End(); return; }
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)); fade.Completed += (_, _) => End(); root.BeginAnimation(UIElement.OpacityProperty, fade);
        });
    }

#if CHECKS
    internal bool Up => made.Task is { IsCompletedSuccessfully: true, Result: { IsDisposed: false } };
    /// <summary>Reads something of what it shows, on its own thread.</summary>
    internal T? On<T>(Func<LaunchFace, T> read) => made.Task is { IsCompletedSuccessfully: true, Result: { IsDisposed: false } s } ? s.Dispatcher.Invoke(() => read((LaunchFace)s.RootVisual)) : default;
    internal nint Handle => made.Task.Result?.Handle ?? 0;
#endif
    [StructLayout(LayoutKind.Sequential)] struct Spot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Area { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Area Whole, Work; public int Flags; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Spot at);
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(Spot at, int otherwise);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, int flags);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
