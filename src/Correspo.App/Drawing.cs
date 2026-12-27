using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Correspo.Shell;

/// <summary>
/// How the windows get to the screen: who draws them, and how often.
/// <para>
/// WPF speaks Direct3D 9. PCs with a Snapdragon have no driver for that, so Windows translates it (d3d9on12), and what is kept for the translation is 600 MB at once and more than 1 GB after some use.
/// Drawn by the processor instead, the same window needs none of it, and scrolls at 51 frames a second where the chip does 120 (measured on 26 December 2026 on a Snapdragon X, full screen).
/// So the chip draws while somebody uses Correspo, and gives its memory back when nobody does. Taking it again costs one step of about 45 ms, at the first move of the mouse.
/// </para>
/// <para>
/// A screen with a dynamic refresh rate rests at 60 frames a second, and goes higher only for an app that asks. Correspo asks while something scrolls.
/// </para>
/// Emails and drafts are drawn by a browser of its own and don't take part in this.
/// </summary>
static class Drawing
{
    /// <summary>Every graphics chip of an ARM PC is reached through the translation. On other PCs Windows decides, as it always did.</summary>
    static readonly bool translated = RuntimeInformation.OSArchitecture == Architecture.Arm64;
    /// <summary>Left for another app, or not touched although it is in front.</summary>
    internal static TimeSpan Left { get; set; } = TimeSpan.FromSeconds(15);
    internal static TimeSpan Untouched { get; set; } = TimeSpan.FromSeconds(60);
    static readonly DispatcherTimer watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) }, calm = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
    static long last; static bool begun, fast;

    /// <summary>Whether the chip draws. Always true where nothing is translated.</summary>
    internal static bool Chip { get; private set; } = true;
    /// <summary>Whether the screen was asked for its highest rate.</summary>
    internal static bool Fast => fast;

    /// <summary>Said once, before the first window. The start itself draws little, so the chip is first taken when somebody moves the mouse.</summary>
    public static void Begin()
    {
        if (begun) return; begun = true; calm.Tick += (_, _) => { calm.Stop(); Boost(false); };
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            if (e.StagingItem.Input is MouseButtonEventArgs or MouseWheelEventArgs or KeyEventArgs or TouchEventArgs or StylusEventArgs) Used();
            // A bar, a border between two panes or an event on its way through the week follows the hand.
            else if (e.StagingItem.Input is MouseEventArgs mouse && Moved()) { if (mouse.LeftButton == MouseButtonState.Pressed) Moving(); else Used(); }
        };
        if (!translated) return;
        Take(false);
        watch.Tick += (_, _) => Look(Application.Current?.Windows.OfType<Window>().Any(w => w.IsActive) == true); watch.Start();
    }
    static System.Drawing.Point place;
    /// <summary>WPF reports a move of the mouse also when only what lies under it has changed.</summary>
    static bool Moved() { if (!GetCursorPos(out var now) || now == place) return false; place = now; return true; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point at);
    /// <summary>Somebody is here.</summary>
    internal static void Used() { last = Environment.TickCount64; if (translated && !Chip) Take(true); }
    /// <param name="active">Whether one of the windows is in front.</param>
    internal static void Look(bool active) { if (Chip && translated && !calm.IsEnabled && Environment.TickCount64 - last > (active ? Untouched : Left).TotalMilliseconds) Take(false); }
    static void Take(bool chip) { Chip = chip; System.Windows.Media.RenderOptions.ProcessRenderMode = chip ? RenderMode.Default : RenderMode.SoftwareOnly; }

    /// <summary>Something moves right now. Said with every frame of it, and ends by itself soon after the last.</summary>
    public static void Moving() { Used(); calm.Stop(); calm.Start(); Boost(true); }
    static void Boost(bool on)
    {
        if (fast == on) return; fast = on;
        // Windows 11 knows this. Before it, a screen had one rate.
        try { _ = DCompositionBoostCompositorClock(on); } catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
    }
    [DllImport("dcomp.dll")] static extern int DCompositionBoostCompositorClock([MarshalAs(UnmanagedType.Bool)] bool enable);
}
