using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Correspo.Controlled;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>A clock the checks move. Timers run on real time, only "now" is shifted.</summary>
public sealed class ShiftedClock : TimeProvider
{
    TimeSpan shift;
    public void Advance(TimeSpan by) => shift += by;
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + shift;
}

/// <summary>The real application window over a disposable practice service. Nothing here can reach a real mailbox.</summary>
public sealed class World : IAsyncDisposable
{
    public required Desk Desk { get; init; }
    public required MainWindow Main { get; init; }
    public required string Profile { get; init; }
    public required ShiftedClock Clock { get; init; }
    public ControlledService Service => Desk.Work.Service!;
    bool closed;

    /// <summary>For checks that make their own window.</summary>
    internal static void Prepare() => EnsureApplication();
    static void EnsureApplication()
    {
        if (Application.Current != null) return;
        Correspo.Shell.App.Embedded = true;
        var app = new Correspo.Shell.App();
        app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { Console.WriteLine("UNHANDLED " + e.Exception); Unhandled.Add(e.Exception); e.Handled = true; };
    }
    public static List<Exception> Unhandled { get; } = [];

    /// <param name="profile">Pass an earlier world's profile to simulate a restart.</param>
    /// <param name="prepare">Runs on the practice service before the application connects, for faults that must exist from the first request.</param>
    /// <param name="wrap">Optionally wraps the provider with delays or faults.</param>
    public static async Task<World> OpenAsync(Suite suite, string name, string? profile = null, Action<Settings>? prefs = null, int bulk = 0, double width = 1440, double height = 900, ShiftedClock? clock = null, Func<IMailProvider, IMailProvider>? wrap = null, Action<ControlledService>? prepare = null, Action<Workspace>? opened = null)
    {
        EnsureApplication();
        profile ??= suite.Folder(name); clock ??= new ShiftedClock();
        var desk = new Desk(profile, clock);
        desk.Pref.HoldSeconds = 0; desk.Pref.Animations = false; desk.Pref.Notifications = false; desk.Pref.W = width; desk.Pref.H = height; desk.Pref.Maximized = false; desk.Pref.Welcomed = true;
        prefs?.Invoke(desk.Pref);
        Palette.Apply(desk.Pref); DayClock.Use(desk.Pref.Hours);
        var main = new MainWindow(desk) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20 };
        main.Show();
        string root = Path.Combine(profile, "practice"); Directory.CreateDirectory(root);
        var service = await Task.Run(() => PracticeWorld.CreateAsync(Path.Combine(root, "service"), clock, bulk));
        prepare?.Invoke(service);
        IMailProvider provider = service.Connect(); if (wrap != null) provider = wrap(provider);
        var work = await Task.Run(() => Workspace.OpenAsync(root, Workspace.Practice, service, provider, clock, CancellationToken.None)); opened?.Invoke(work); desk.Attach(work);
        var world = new World { Desk = desk, Main = main, Profile = profile, Clock = clock };
        await main.Ready;
        return world;
    }
    /// <summary>Waits until the index holds every body, so search results are complete.</summary>
    /// <summary>From now on no email is kept on this PC, so each one is asked of the service again. For checks that make the service slow.</summary>
    public Task UnkeptAsync() => ((Mailbox)Desk.Work.Mailbox).Store.WriteAsync(db => { db.Script("CREATE TEMP TRIGGER unkept BEFORE INSERT ON main.kept BEGIN SELECT RAISE(IGNORE); END; DELETE FROM kept; DELETE FROM shown; DELETE FROM picture;"); return true; }, default);
    public async Task IndexedAsync(double seconds = 90)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds * Suite.Patience);
        while (!Desk.Work.Mailbox.Status.IndexComplete || Desk.Work.Mailbox.Status.Busy)
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("Indexing did not finish: " + Desk.Work.Mailbox.Status);
            await Task.Delay(40);
        }
        await SettleAsync();
    }
    /// <summary>Another person sends real mail through the practice service, and the window is told to look for it.</summary>
    /// <param name="to">One address, or several with commas between them.</param>
    public async Task DeliverAsync(string from, string to, string subject, string html, IReadOnlyList<(string Name, byte[] Bytes)>? files = null, (string Method, string Text)? calendar = null, string name = "")
    {
        await using var sender = Service.Connect(from);
        var id = Guid.NewGuid().ToString("N") + "@checks.example"; var person = new MailAddress(name, from);
        var message = new OutgoingMessage { From = person, To = to.Split(',').Select(a => new MailAddress("", a)).ToArray(), Subject = subject, Html = html, InternetMessageId = id, Date = Clock.GetUtcNow(), Calendar = calendar?.Text, CalendarMethod = calendar?.Method,
            Attachments = (files ?? []).Select(f => (new DraftAttachment(Guid.NewGuid().ToString("N"), f.Name, "application/octet-stream", f.Bytes.Length, "", false, null), f.Bytes)).ToList() };
        var result = await sender.SubmitAsync(new(from, id, person, message.To, [], [], Desk.Work.Formats.Encode(message), id), CancellationToken.None);
        if (result.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The practice service refused a check message: " + result.Message);
        await Desk.Work.Mailbox.SyncAsync(CancellationToken.None);
    }
    /// <summary>The menus that are open now.</summary>
    public static List<ContextMenu> Menus() => [.. PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.CheckAccess() && s.RootVisual != null).SelectMany(s => All<ContextMenu>(s.RootVisual)).Where(m => m.IsOpen)];
    public static async Task SettleAsync(int milliseconds = 250) { await Task.Delay(milliseconds); await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); }
    /// <summary>Waits a few seconds for something to become so, and says whether it did.</summary>
    public static async Task<bool> SoonAsync(Func<bool> so, double seconds = 4) { var limit = DateTime.UtcNow.AddSeconds(seconds * Suite.Patience); while (!so() && DateTime.UtcNow < limit) await Task.Delay(30); await World.SettleAsync(60); return so(); }
    public static async Task UntilAsync(Func<bool> done, string what, double seconds = 12)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds * Suite.Patience);
        while (!done()) { if (DateTime.UtcNow > limit) throw new TimeoutException("Timed out waiting for " + what); await Task.Delay(10); }
    }

    // ---- Driving controls the way a person does ----------------------------------------------------------------------

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var deep in All<T>(child)) yield return deep;
        }
    }
    public static T ById<T>(DependencyObject root, string id) where T : FrameworkElement =>
        All<T>(root).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id) ?? throw new InvalidOperationException($"No {typeof(T).Name} with id {id}");
    /// <summary>Clicks through the control's own automation peer, which respects IsEnabled.</summary>
    /// <param name="line">Who presses it, so that a button nobody could see is found again in the checks.</param>
    public static void Click(ButtonBase b, [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!b.IsEnabled) throw new InvalidOperationException("Button is disabled: " + AutomationProperties.GetName(b));
        if (!b.IsVisible) Suite.Hidden(AutomationProperties.GetName(b) is { Length: > 0 } name ? name : AutomationProperties.GetAutomationId(b) is { Length: > 0 } id ? id : b.Content?.ToString() ?? b.GetType().Name, $"{Path.GetFileNameWithoutExtension(file)}:{line}");
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
    }
    public static void Click(MenuItem item)
    {
        if (!item.IsEnabled) throw new InvalidOperationException("Menu item is disabled: " + item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }
    /// <summary>Where the drawn part of a sign lies in its box.</summary>
    public static Rect Ink(TextBlock t) => new System.Windows.Media.FormattedText(t.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new System.Windows.Media.Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, System.Windows.Media.Brushes.Black, 1).BuildGeometry(new(t.Padding.Left, t.Padding.Top)).Bounds;
    /// <summary>Sends a plain key through WPF's input pipeline to the element. Plain also while the person at this PC holds Ctrl, Shift or Alt.</summary>
    public static void Key(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target)!; var before = HeldKeys.Only();
        try
        {
            foreach (var e in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = e };
                target.RaiseEvent(args); if (args.Handled) return;
            }
        }
        finally { HeldKeys.Put(before); }
    }

    /// <summary>Renders a small window without a browser at once.</summary>
    public static void Shot(Window window, string file)
    {
        window.UpdateLayout(); var content = (FrameworkElement)window.Content; double w = window.ActualWidth, h = window.ActualHeight; var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null, content.TransformToAncestor(window).TransformBounds(new Rect(content.RenderSize)));
        }
        var bitmap = new RenderTargetBitmap((int)(w * 1.5), (int)(h * 1.5), 144, 144, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); Directory.CreateDirectory(Path.GetDirectoryName(file)!); using var stream = File.Create(file); encoder.Save(stream);
    }

    /// <summary>Renders a window with its browser surfaces, which WPF can't draw itself.</summary>
    public static async Task ShotAsync(FrameWindow window, string file)
    {
        await SettleAsync(300);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content; double scale = 1.5;
        double w = content.ActualWidth * window.TextScale, h = content.ActualHeight * window.TextScale;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
            foreach (var surface in All<Grid>(content).Where(g => g is MailReaderView or MailEditorView && g.IsVisible && g.ActualWidth > 0))
            {
                var png = new MemoryStream();
                // On a busy PC the browser now and then refuses a picture of its page. That says nothing about the page, so it is asked again for a few seconds. A page that is really gone still fails.
                for (int left = 12, unanswered = 3; ; left--)
                    // A page that is covered or replaced in this very moment never answers. The next one gets a picture of its own, because the old answer may still come.
                    try { await (surface is MailReaderView r ? r.CaptureAsync(png) : ((MailEditorView)surface).CaptureAsync(png)).WaitAsync(TimeSpan.FromSeconds(12)); break; }
                    catch (System.Runtime.InteropServices.COMException) when (left > 0) { png = new(); await Task.Delay(400); }
                    catch (TimeoutException) when (--unanswered > 0) { png = new(); }
                if (png.Length == 0) continue;
                png.Position = 0;
                var page = All<Microsoft.Web.WebView2.Wpf.WebView2>(surface).First(); // the bar beside the page isn't part of the picture
                var at = page.TransformToAncestor(content).TransformBounds(new Rect(0, 0, page.ActualWidth, page.ActualHeight)); at.Scale(window.TextScale, window.TextScale);
                dc.DrawImage(BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), at);
            }
            // An open menu is a window of its own, so it is drawn where it stands on the screen. The cards of saved files are another.
            if (PresentationSource.FromVisual(content)?.CompositionTarget is { } here)
            {
                foreach (var card in window.Saved?.Cards ?? [])
                {
                    Point At(double x, double y) => (Point)(Vector)here.TransformFromDevice.Transform((Vector)(card.Face.PointToScreen(new(x, y)) - content.PointToScreen(new())));
                    dc.DrawRectangle(new VisualBrush(card.Face) { Stretch = Stretch.Fill }, null, new Rect(At(0, 0), At(card.Face.ActualWidth, card.Face.ActualHeight)));
                }
                foreach (var menu in Menus().Where(m => m.IsVisible && m.ActualWidth > 1 && PresentationSource.FromVisual(m) != null))
                {
                    var from = here.TransformFromDevice.Transform((Vector)(menu.PointToScreen(new()) - content.PointToScreen(new()))); var at = new Rect(from.X, from.Y, menu.ActualWidth, menu.ActualHeight);
                    if (at.IntersectsWith(new Rect(0, 0, w, h))) dc.DrawRectangle(new VisualBrush(menu) { Stretch = Stretch.Fill }, null, at);
                }
            }
        }
        var bitmap = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await using var stream = File.Create(file); encoder.Save(stream);
    }

    /// <summary>Closes the way a user does: drafts and position are saved first.</summary>
    public async Task CloseAsync()
    {
        if (closed) return; closed = true;
        // A check may end with mail still on its way. The next start continues with it. Any other question stops the close.
        bool alone = Dialog.Answer == null; if (alone) Dialog.Answer = (_, options) => Math.Max(0, Array.IndexOf(options, "Close and send next time"));
        try { if (!await Main.CloseAsync()) throw new InvalidOperationException("The window refused to close"); }
        finally { if (alone) Dialog.Answer = null; }
        Main.Close();
        await SettleAsync(50);
    }
    public async ValueTask DisposeAsync() { try { await CloseAsync(); } catch (Exception ex) { Suite.Late(ex.Message); } }
}
