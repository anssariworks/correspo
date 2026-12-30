using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>Something that was just written to the disk.</summary>
/// <param name="Path">The file, or the last one of several in one folder.</param>
/// <param name="Title">Its name, or how many there are.</param>
/// <param name="Icon">What stands for it, at a size.</param>
/// <param name="Open">Opens it. Null for several at once and for a type that can run code.</param>
internal sealed record SavedFile(string Path, string Title, Func<double, TextBlock> Icon, Action? Open, Action Show)
{
    /// <summary>The names, where the title only counts them.</summary>
    public string? Names { get; init; }
}

/// <summary>
/// A card in the corner of the window for every file that was saved, with the two things people do next: open it, or see where it lies. Each goes by itself after ten seconds.
/// Several stand on top of one another with the newest in the corner, and none ever covers another. An email is drawn by a browser that nothing in the same window can lie over, so they have
/// a small window of their own, which belongs to the one below it, moves with it and never takes the keyboard from it.
/// </summary>
internal sealed class SavedCards : Window
{
    const double Wide = 316, Edge = Space.X4, Gap = Space.X2;
    /// <summary>How long one more is left once the pointer has gone, in milliseconds.</summary>
    const int After = 3000;
#if CHECKS
    internal static int Stay = 10_000;
    /// <summary>Stands in for the pointer of the person at this PC, which the checks leave alone.</summary>
    internal static (int X, int Y)? Pointer;
#else
    const int Stay = 10_000;
#endif
    internal sealed class Card(SavedFile file)
    {
        public SavedFile File => file;
        /// <summary>Holds the room in the stack. Its height grows and shrinks, and what lies on it keeps its own.</summary>
        public Canvas Place { get; } = new() { Width = Wide };
        public Border Face { get; } = new() { Width = Wide };
        public Button? Open; public Button Show = null!, Close = null!;
        public long Due; public bool Going, Small; public double Tall;
    }
    readonly FrameWindow window; readonly StackPanel stack = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 0, Edge, Edge) };
    readonly List<Card> cards = []; readonly DispatcherTimer due = new(); FrameworkElement? corner; bool held; long since; Pixel rest;
    internal IReadOnlyList<Card> Cards => [.. cards.Where(c => !c.Going)];
    internal bool Held => held;
    static long Now => App.Clock.ElapsedMilliseconds;

    public static void Show(FrameWindow window, SavedFile file)
    {
        // A window that was closed while its file was still being fetched leaves the word to the main one.
        if (!window.IsVisible) { if (Main(window) is not { } main) return; window = main; }
        (window.Saved ??= new(window)).Add(file);
    }
    static MainWindow? Main(FrameWindow window) => Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m != window && m.Desk == window.Desk && m.IsVisible);

    SavedCards(FrameWindow window)
    {
        this.window = window; Owner = window; Title = "Saved"; Type.Set(this); UseLayoutRounding = true;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Focusable = false; WindowStartupLocation = WindowStartupLocation.Manual; Width = Height = 1;
        SetResourceReference(ForegroundProperty, "Ink"); Content = stack;
        SourceInitialized += (_, _) =>
        {
            nint h = new WindowInteropHelper(this).Handle; _ = SetWindowLongPtr(h, -20, GetWindowLongPtr(h, -20) | 0x08000000 | 0x80);
            // A press on a card leaves the keyboard where it is: whoever is writing goes on writing.
            HwndSource.FromHwnd(h)?.AddHook((nint _, int message, nint _, nint _, ref bool handled) => { if (message != 0x21) return 0; handled = true; return 3; });
        };
        due.Tick += (_, _) => { foreach (var c in Cards.Where(c => c.Due <= Now + 15)) Leave(c); Wait(); };
        MouseMove += (_, _) => { if (!held && GetCursorPos(out var at) && (at.X != rest.X || at.Y != rest.Y)) Hold(true); };
        MouseLeave += (_, _) => { if (!IsActive) Hold(false); };
        Deactivated += (_, _) => { Keys(false); if (!IsMouseOver) Hold(false); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F6) { e.Handled = true; window.Pass(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); }
            else if (e.Key == Key.Escape) { e.Handled = true; if (Cards.FirstOrDefault(c => c.Face.IsKeyboardFocusWithin) is { } here) Leave(here); window.Activate(); }
        };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Put);
        window.LocationChanged += Moved; window.SizeChanged += Moved; window.StateChanged += Moved; window.Closed += Over;
        Closed += (_, _) =>
        {
            due.Stop(); Corner(null); window.LocationChanged -= Moved; window.SizeChanged -= Moved; window.StateChanged -= Moved; if (window.Saved == this) window.Saved = null;
        };
    }
    /// <summary>What was offered in a window that closes is offered in the main one: a picture of an email as a PDF is saved, and the window it was made in is shut at once.</summary>
    void Over(object? sender, EventArgs e) { window.Closed -= Over; var left = Cards; if (left.Count > 0 && Main(window) is { } main) foreach (var c in left) Show(main, c.File); }

    // ---- Coming and going --------------------------------------------------------------------------------------------

    void Add(SavedFile file)
    {
        // Saved again in the same place, it is the same file. The old card goes after the new one is there: with the last one the window closes.
        var same = Cards.Where(c => c.File.Title == file.Title && string.Equals(c.File.Path, file.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        var card = new Card(file); card.Place.Children.Add(card.Face); cards.Add(card); stack.Children.Add(card.Place); foreach (var old in same) Out(old);
        if (!IsVisible) base.Show();
        Fill(card, false); Put(); Fit();
        // A pointer that happens to rest here, where the button that saved the file was a moment ago, doesn't keep it. One that comes here does.
        GetCursorPos(out rest); card.Due = Now + Stay; Wait();
        if (window.Motion)
        {
            Drawing.Moving(); card.Place.BeginAnimation(HeightProperty, Ease(0, card.Tall + Gap, 200)); card.Face.BeginAnimation(OpacityProperty, Ease(0, 1, 160));
        }
        UIElementAutomationPeer.CreatePeerForElement(card.Show)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.All, $"Saved {file.Title} in {Folder(file)}", "Correspo.Saved");
    }
    void Leave(Card card)
    {
        if (card.Going) return; card.Going = true; card.Place.IsHitTestVisible = false; Wait();
        if (!window.Motion || !IsVisible) { Out(card); return; }
        // It fades first, and those above it sink into its place.
        Drawing.Moving(); card.Face.BeginAnimation(OpacityProperty, Ease(null, 0, 120));
        var close = Ease(null, 0, 200); close.Completed += (_, _) => Out(card); card.Place.BeginAnimation(HeightProperty, close);
    }
    void Out(Card card)
    {
        card.Going = true; if (!cards.Remove(card)) return; stack.Children.Remove(card.Place);
        if (cards.Count == 0) Close();
    }
    static DoubleAnimation Ease(double? from, double to, int time) => new() { From = from, To = to, Duration = TimeSpan.FromMilliseconds(time), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = from == null ? FillBehavior.HoldEnd : FillBehavior.Stop };
    /// <summary>While somebody points at a card or has the keyboard in it, none of them goes, and so nothing moves under the pointer.</summary>
    void Hold(bool on)
    {
        if (on == held) return; held = on;
        if (on) since = Now; else foreach (var c in Cards) c.Due = Math.Max(c.Due + Now - since, Now + After);
        Wait();
    }
    void Wait()
    {
        due.Stop(); if (held || Cards.Select(c => c.Due).DefaultIfEmpty(long.MaxValue).Min() is var next && next == long.MaxValue) return;
        due.Interval = TimeSpan.FromMilliseconds(Math.Max(1, next - Now)); due.Start();
    }

    // ---- One card ----------------------------------------------------------------------------------------------------

    static string Folder(SavedFile file) => Path.GetDirectoryName(file.Path) is { Length: > 0 } at ? Path.GetFileName(at.TrimEnd('\\')) is { Length: > 0 } name ? name : at : file.Path;
    /// <param name="small">One line, for the older ones in a window too low for all of them.</param>
    void Fill(Card card, bool small)
    {
        var f = card.File; card.Small = small;
        var name = LabelText("", "Ink", small ? Type.Secondary : Type.Body, true).Id("Saved.Name"); name.Bidi(AttachmentStrip.Shown(f.Title)); if (!small) { name.TextTrimming = TextTrimming.None; name.TextWrapping = TextWrapping.Wrap; }
        var icon = f.Icon(small ? 20 : 26); icon.VerticalAlignment = small ? VerticalAlignment.Center : VerticalAlignment.Top; icon.Margin = new(0, 0, small ? 10 : 12, 0);
        void Go(Action run) { Leave(card); run(); }
        card.Show = small ? IconButton("Show in folder", Icons.Folder, () => Go(f.Show)) : Btn("Show in folder", "Show in folder", () => Go(f.Show)); card.Show.Id("Saved.Folder");
        card.Open = f.Open is { } open ? Btn("Open", "Open", () => Go(open), "Primary").Id("Saved.Open") : null;
        card.Close = IconButton("Close", "\uE711", () => Leave(card), "Sub", 10).Id("Saved.Close");
        foreach (var b in new[] { card.Close, small ? card.Show : null }.OfType<Button>()) { b.Width = b.Height = 28; b.MinWidth = b.MinHeight = 0; b.Padding = new(0); }
        foreach (var b in new[] { card.Open, small ? null : card.Show }.OfType<Button>()) { b.Height = small ? 28 : 34; b.MinHeight = b.MinWidth = 0; b.Padding = new(Space.X3, 0, Space.X3, 0); b.FontWeight = FontWeights.SemiBold; b.ToolTip = null; }
        if (small)
        {
            card.Close.Margin = new(Space.X1, 0, 0, 0); card.Show.Margin = new(Space.X1, 0, 0, 0); var row = new DockPanel(); row.DockIn(icon); row.DockIn(card.Close, Dock.Right); row.DockIn(card.Show, Dock.Right);
            if (card.Open != null) { card.Open.Margin = new(Space.X2, 0, 0, 0); row.DockIn(card.Open, Dock.Right); }
            row.DockIn(name); card.Face.Child = row; card.Face.Padding = new(Space.X3, Space.X2, Space.X2, Space.X2); card.Face.CornerRadius = new(14);
        }
        else
        {
            var where = Wrapped($"Saved in {PlainMarks.Strip(Folder(f))}", "Sub", Type.Caption).Id("Saved.Where"); where.Margin = new(0, 2, 0, 0); var words = new StackPanel(); words.Children.Add(name); words.Children.Add(where);
            card.Close.VerticalAlignment = VerticalAlignment.Top; card.Close.Margin = new(Space.X2, -6, -7, 0);
            var top = new DockPanel(); top.DockIn(icon); top.DockIn(card.Close, Dock.Right); top.DockIn(words);
            var ways = new Grid { Margin = new(0, 14, 0, 0) }; card.Show.Tint("Pick");
            if (card.Open != null) { ways.ColumnDefinitions.Add(new()); ways.ColumnDefinitions.Add(new() { Width = new(Space.X2) }); ways.ColumnDefinitions.Add(new()); ways.Children.Add(card.Open); ways.Children.Add(card.Show.At(0, 2)); } else ways.Children.Add(card.Show);
            var all = new StackPanel(); all.Children.Add(top); all.Children.Add(ways); card.Face.Child = all; card.Face.Padding = new(Space.X4, 14, 14, 14); card.Face.CornerRadius = new(15);
        }
        name.ToolTip = f.Names is { } names ? $"{names}\nin {Path.GetDirectoryName(f.Path)}" : f.Path; card.Face.Tint("Card"); Canvas.SetTop(card.Face, Gap); Keys(IsActive); Measure(card);
    }
    void Measure(Card card) { card.Face.Measure(new(card.Face.Width, double.PositiveInfinity)); card.Tall = card.Face.DesiredSize.Height; card.Place.Height = card.Tall + Gap; }

    // ---- Its place ---------------------------------------------------------------------------------------------------

    void Moved(object? sender, EventArgs e) => Put();
    void Seen(object sender, DependencyPropertyChangedEventArgs e) => Dispatcher.InvokeAsync(Put, DispatcherPriority.Loaded);
    void Sized(object sender, SizeChangedEventArgs e) => Put();
    void Corner(FrameworkElement? next)
    {
        if (next == corner) return;
        if (corner != null) { corner.IsVisibleChanged -= Seen; corner.SizeChanged -= Sized; } corner = next; if (next != null) { next.IsVisibleChanged += Seen; next.SizeChanged += Sized; }
    }
    /// <summary>Lies over the pane in the corner, as tall as it. What isn't a card lets the pointer through.</summary>
    void Put()
    {
        if (!IsVisible || window.WindowState == WindowState.Minimized) return;
        Corner(window.Corner); if (corner is not { IsVisible: true } at || PresentationSource.FromVisual(at) == null) return;
        double size = VisualTreeHelper.GetDpi(window).DpiScaleX * window.TextScale, own = size / VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (stack.LayoutTransform is not ScaleTransform now || Math.Abs(now.ScaleX - own) > .001) { stack.LayoutTransform = new ScaleTransform(own, own); stack.Margin = new(0, 0, Edge * own, Edge * own); }
        Point low = at.PointToScreen(new(at.ActualWidth, at.ActualHeight)), high = at.PointToScreen(new(0, 0)); double wide = Math.Min(low.X - high.X, (Wide + 2 * Edge) * size), each = Math.Max(200, Math.Min(Wide, wide / size - 2 * Edge));
        nint h = new WindowInteropHelper(this).Handle; int x = (int)Math.Round(low.X - wide), y = (int)Math.Round(high.Y), w = (int)Math.Round(wide), t = (int)Math.Round(low.Y - high.Y);
        if (!FolderBar.GetWindowRect(h, out var has) || has.Left != x || has.Top != y || has.Right - has.Left != w || has.Bottom - has.Top != t) SetWindowPos(h, 0, x, y, w, t, 0x14);
        foreach (var c in cards.Where(c => Math.Abs(c.Face.Width - each) > .5)) { c.Face.Width = c.Place.Width = each; Measure(c); }
        double room = t / size - 2 * Edge; if (Math.Abs(room - free) < .5) return; free = room; Fit();
    }
    double free;
    /// <summary>All of them are in sight. In a window too low for that the older ones have one line each, and only when even those don't fit does the oldest go early.</summary>
    void Fit()
    {
        var all = Cards.ToList(); bool Over() => all.Sum(c => c.Tall + Gap) - Gap > free;
        foreach (var c in all.SkipLast(1).ToList()) if (Over() && !c.Small) Fill(c, true);
        while (all.Count > 1 && Over()) { Leave(all[0]); all.RemoveAt(0); }
    }

    // ---- The keyboard ------------------------------------------------------------------------------------------------

    /// <summary>Nothing here can have the keyboard until somebody comes with it.</summary>
    void Keys(bool on) { foreach (var b in cards.SelectMany(c => new[] { c.Open, c.Show, c.Close }).OfType<Button>()) b.Focusable = on; }
    /// <summary>Brings the keyboard to the newest one.</summary>
    internal bool Reach()
    {
        if (Cards.LastOrDefault() is not { } last) return false;
        Hold(true); Activate(); Keys(true); Ring.Keys = true; (last.Open ?? last.Show).Focus(); return true;
    }

    [StructLayout(LayoutKind.Sequential)] struct Pixel { public int X, Y; }
    static bool GetCursorPos(out Pixel at)
    {
#if CHECKS
        if (Pointer is { } p) { at = new() { X = p.X, Y = p.Y }; return true; }
#endif
        return CursorAt(out at);
    }
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] static extern bool CursorAt(out Pixel at);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
