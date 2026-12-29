using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Correspo.Shell;

/// <summary>What a screen offers a window, without the taskbar. A window can stand on another screen than the main one, and that one can be larger or smaller.</summary>
static class Screens
{
#if CHECKS
    /// <summary>A second screen for checks on a PC that has only one.</summary>
    internal static Func<Window, Rect?>? Pretend;
#endif
    /// <param name="on">A window on the screen that is meant. Without one it is the main screen.</param>
    public static Rect Room(Window? on)
    {
#if CHECKS
        if (on != null && Pretend?.Invoke(on) is { } pretended) return pretended;
#endif
        var main = SystemParameters.WorkArea;
        if (on == null || new WindowInteropHelper(on).Handle is not (not 0 and var handle)) return main;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref info) || (info.Flags & 1) != 0) return main;
        var dpi = VisualTreeHelper.GetDpi(on); var w = info.Work;
        return new(w.Left / dpi.DpiScaleX, w.Top / dpi.DpiScaleY, (w.Right - w.Left) / dpi.DpiScaleX, (w.Bottom - w.Top) / dpi.DpiScaleY);
    }
    [StructLayout(LayoutKind.Sequential)] struct Area { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Area Whole, Work; public int Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, int otherwise);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
