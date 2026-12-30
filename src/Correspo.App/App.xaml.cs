using System.Diagnostics;
using Velopack;

namespace Correspo.Shell;

static class Program
{
    /// <summary>The installer and the updater start the program to tell it what they did, and expect it to end without a window. So they come before everything else.</summary>
    [STAThread]
    static void Main()
    {
        // A copy from a folder has no installer, and so no need for its log and its name for the taskbar.
        // Left to itself, a waiting update begins here and ends every running copy. A click on a mail link would then close the window somebody is writing in, so OnStartup decides.
        if (Updates.Packed) VelopackApp.Build().SetAutoApplyOnStartup(false).OnRestarted(_ => Updates.Returned = true).OnBeforeUninstallFastCallback(_ => { FileMenu.Remove(static _ => { }); MailApp.Remove(static _ => { }); }).Run();
        DayClock.Begin();
        var app = new App(); app.InitializeComponent(); app.Run();
    }
}

public partial class App : Application
{
    internal static readonly Stopwatch Clock = Stopwatch.StartNew();
#if CHECKS
    /// <summary>Set by the check host, which creates its own windows.</summary>
    internal static bool Embedded;
#endif
    static App()
    {
        // A fresh hover delay even when the previous tooltip was still open.
        ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(0));
        Scrolling.Hook(); Wheel.Hook(); Flat.Hook();
        // A menu is a window of its own, where Alt would otherwise close it.
        EventManager.RegisterClassHandler(typeof(ContextMenu), Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) => FrameWindow.Mute(e)));
        EventManager.RegisterClassHandler(typeof(ContextMenu), Keyboard.PreviewKeyUpEvent, new KeyEventHandler((_, e) => FrameWindow.Mute(e)));
    }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if CHECKS
        if (Embedded) return;
#endif
        StartOptions options;
        try
        {
            options = StartOptions.Parse(e.Args);
            if (Updates.Endangers(options.Profile, Updates.Root)) throw new ArgumentException("It lies in the folder Correspo is installed in, and an update would delete it. Choose another place.");
            Directory.CreateDirectory(options.Profile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show("Correspo can't use its data folder. " + ex.Message, "Correspo"); Shutdown(2); return;
        }
        var launch = new Launch(options.Profile);
        if (!launch.Primary)
        {
            try { launch.Forward(options.Handover); }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { MessageBox.Show("Correspo is already open but did not answer. Close it and try again.", "Correspo"); }
            launch.Dispose(); Shutdown(); return;
        }
        if (launch.Elsewhere)
        {
            MessageBox.Show("Correspo is already open for you in another Windows session, for example over Remote Desktop. Close it there first.", "Correspo");
            launch.Dispose(); Shutdown(); return;
        }
        if (options.Profile != StartOptions.DefaultProfile) Updates.Again = ["--profile", options.Profile];
        // A link or a file opens at once. The newer version then waits for a start without one, because the updater writes down what it passes on.
        if (options is { Handover: null, Signature: null } && Updates.Install()) { launch.Dispose(); Shutdown(); return; }
        string? ended = LastWords.Begin(options.Profile);
        Drawing.Begin();
        long begun = Since(); var card = LaunchWindow.Show(options.Profile); long shown = Since();
        var desk = new Desk(options.Profile, TimeProvider.System);
        DispatcherUnhandledException += (_, x) => { desk.Record(x.Exception); _ = desk.StumbleAsync(); x.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, x) => { desk.Record(x.Exception); x.SetObserved(); };
        var main = new MainWindow(desk);
        MainWindow = main; SessionEnding += (_, _) => main.Hasten();
        main.Closed += (_, _) =>
        {
            launch.Dispose();
            if (main.Next is { } again && Environment.ProcessPath is { } self)
                try { Process.Start(self, [.. Updates.Again, .. again.Handover is { } what ? new[] { what } : []])?.Dispose(); } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { desk.Record(ex); }
        };
        long made = Since(); card.Cover(main); main.Told = card.Say; main.Show(); long drawn = Since();
        _ = main.Opened.ContinueWith(_ => desk.Timings.Note($"started in {Since()} ms: launch window asked for at {begun}, shown at {shown}, main window made at {made}, laid out at {drawn}"), TaskScheduler.Default);
        // The launch window goes when the first mail is on screen. A question or a sign-in must not wait behind it.
        main.Deactivated += (_, _) => card.Close(); _ = Task.WhenAny(main.Opened, Task.Delay(TimeSpan.FromSeconds(12))).ContinueWith(_ => card.Close(), TaskScheduler.Default);
        _ = launch.ListenAsync(main.Receive); desk.Updates.Start();
        if (options.Signature is { } signature)
            try { desk.Company.Add(signature); }
            catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException) { desk.Record(ex); desk.Say("The company signature could not be added. " + ex.Message, problem: true); }
        if (ended != null) _ = main.Opened.ContinueWith(_ => desk.Say("Correspo closed by itself last time. What led to it is written down.", "Copy details", () => Pasteboard.Set(desk, desk.Report())), TaskScheduler.Default);
        await main.StartAsync(options.MailTo, options.File); if (options.EmailOf is { } of) await FileMenu.ShowEmailAsync(main, of);
    }
    /// <summary>Milliseconds since Windows began this program.</summary>
    static long Since() { using var self = System.Diagnostics.Process.GetCurrentProcess(); return (long)(DateTime.Now - self.StartTime).TotalMilliseconds; }
}
