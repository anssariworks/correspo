using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Correspo.Verify;

/// <summary>
/// Clicks and keys the way Windows hands them to a window, page of the browser included, without taking the mouse or the keyboard from the person at this PC.
/// A check that calls the program's own Press or raises an event never finds out who hears a key first. That is how Ctrl+Z in a text could take back a deleted email for weeks.
/// </summary>
static class Hand
{
    /// <summary>The part of the browser that draws the largest page on screen in this window or under this element.</summary>
    public static nint Page(FrameworkElement of)
    {
        var all = new List<nint>(); var window = Window.GetWindow(of)!; EnumChildWindows(new WindowInteropHelper(window).Handle, (h, _) => { if (Name(h) == "Chrome_RenderWidgetHostHWND" && IsWindowVisible(h)) all.Add(h); return true; }, 0);
        var from = of.PointToScreen(new()); var to = of.PointToScreen(new(of.ActualWidth, of.ActualHeight)); var area = new Rect(from, to);
        return all.Select(h => { GetWindowRect(h, out var r); return (h, Box: new Rect(r.L, r.T, Math.Max(0, r.R - r.L), Math.Max(0, r.B - r.T))); }).Where(p => p.Box.IntersectsWith(area)).OrderByDescending(p => Rect.Intersect(p.Box, area) is var i ? i.Width * i.Height : 0).Select(p => p.h).FirstOrDefault();
    }
    static string Name(nint window) { var b = new StringBuilder(80); GetClassNameW(window, b, 80); return b.ToString(); }

    /// <summary>A click into the page, at this place of it in its own measure.</summary>
    public static async Task ClickAsync(FrameworkElement page, double x, double y, bool right = false, int times = 1, params int[] held)
    {
        double scale = VisualTreeHelper.GetDpi(page).DpiScaleX; nint window = Page(page); if (window == 0) throw new InvalidOperationException("No page is on screen here.");
        await SendAsync(window, (int)(x * scale), (int)(y * scale), times, right, held);
    }
    /// <summary>
    /// One or more clicks on a part of the window itself. WPF drops a message of the mouse while another window lies over that place, which on a PC in use is nearly always so.
    /// Therefore they go in one step further on: where WPF has read the message and works out what is hit, how often, and who hears of it.
    /// </summary>
    public static async Task ClickAsync(UIElement on, int times = 1, Point? at = null)
    {
        // What still moves into its place is waited for, as a person does before they press.
        var source = (HwndSource)PresentationSource.FromVisual(on)!; Point Where() => source.CompositionTarget!.TransformToDevice.Transform(on.TranslatePoint(at ?? new(on.RenderSize.Width / 2, on.RenderSize.Height / 2), (UIElement)source.RootVisual));
        var p = Where(); for (int still = 0, look = 0; still < 3 && look < 200; look++) { await Task.Delay(15); var now = Where(); still = now == p ? still + 1 : 0; p = now; }
        Mouse(source, p, "Activate, AbsoluteMove"); await World.SettleAsync(60); int time = Environment.TickCount;
        for (int i = 0; i < times; i++)
        {
            // Both say where they are, and nothing comes between them. Otherwise WPF looks where the real pointer is, which is somewhere else, and takes the press back.
            var before = HeldKeys.Only(0x01); try { Mouse(source, p, "Activate, AbsoluteMove, Button1Press", time + i * 90); } finally { HeldKeys.Put(before); }
            // A button counts a click only while it holds the mouse, and Windows gives that to nobody on the hidden desktop the checks have to themselves. There it is clicked by hand,
            // once it is certain that the press arrived at it and at nothing that lies over it. On a real screen the press alone does it.
            bool held = on is not ButtonBase { ClickMode: ClickMode.Release } b || b.IsPressed || GetCursorPos(out _), here = System.Windows.Input.Mouse.DirectlyOver is DependencyObject over && (over == on || on.IsAncestorOf(over));
            Mouse(source, p, "Activate, AbsoluteMove, Button1Release", time + i * 90 + 40); if (!held && here && on.IsVisible) World.Click((ButtonBase)on); await Task.Delay(40);
        }
        await World.SettleAsync(250);
    }
    /// <summary>Moves a pointer onto the middle of a part, or out of its window. The real one stays where it is.</summary>
    /// <param name="aside">So far beside the middle. WPF hears of a move only where the place is another one than before.</param>
    public static void Point(UIElement on, bool away = false, double aside = 0)
    {
        var source = (HwndSource)PresentationSource.FromVisual(on)!; var p = away ? new Point(-4000, -4000) : source.CompositionTarget!.TransformToDevice.Transform(on.TranslatePoint(new(on.RenderSize.Width / 2 + aside, on.RenderSize.Height / 2), (UIElement)source.RootVisual));
        Mouse(source, p, away ? "Deactivate" : "Activate, AbsoluteMove");
    }
    static readonly System.Reflection.Assembly core = typeof(InputManager).Assembly; const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
    /// <param name="time">When it happened. Two presses are a double click by this time, however long a busy PC takes to work through them.</param>
    static void Mouse(HwndSource source, Point p, string actions, int? time = null)
    {
        var report = core.GetType("System.Windows.Input.RawMouseInputReport", true)!.GetConstructors(Any)[0].Invoke([InputMode.Foreground, time ?? Environment.TickCount, source, Enum.Parse(core.GetType("System.Windows.Input.RawMouseActions", true)!, actions), (int)p.X, (int)p.Y, 0, (nint)0]);
        var args = (InputEventArgs)core.GetType("System.Windows.Input.InputReportEventArgs", true)!.GetConstructors(Any)[0].Invoke([InputManager.Current.PrimaryMouseDevice, report]);
        args.RoutedEvent = (RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent", Any)!.GetValue(null)!; InputManager.Current.ProcessInput(args);
    }
    static async Task SendAsync(nint window, int x, int y, int times, bool right, int[] held)
    {
        nint at = y << 16 | x & 0xFFFF; uint down = right ? 0x204u : 0x201u; nint state = right ? 2 : 1; var before = HeldKeys.Only(held); if (held.Contains(0x11)) state |= 8;
        try
        {
            PostMessageW(window, 0x200, held.Contains(0x11) ? 8 : 0, at);
            for (int i = 0; i < times; i++) { PostMessageW(window, i % 2 == 1 ? down + 2 : down, state, at); PostMessageW(window, down + 1, 0, at); await Task.Delay(40); }
            await World.SettleAsync(120);
        }
        finally { HeldKeys.Put(before); }
        await World.SettleAsync(180);
    }

    /// <summary>A key with the ones held beside it, handed to whatever has the keyboard. That may be a page, which is a program of its own.</summary>
    public static async Task PressAsync(Key key, ModifierKeys mods = 0, int times = 1)
    {
        List<int> held = []; if (mods.HasFlag(ModifierKeys.Control)) held.AddRange([0x11, 0xA2]); if (mods.HasFlag(ModifierKeys.Shift)) held.AddRange([0x10, 0xA0]);
        int code = KeyInterop.VirtualKeyFromKey(key);
        for (int i = 0; i < times; i++)
        {
            nint to = GetFocus(); if (to == 0) throw new InvalidOperationException("Nothing has the keyboard."); bool page = !Name(to).StartsWith("HwndWrapper", StringComparison.Ordinal); int[] all = [.. held], down = [.. held.Where(k => k < 0x20)]; var before = HeldKeys.Only(all);
            // Windows sets the held keys back whenever the keyboard goes from one program to another, so they are held anew all along.
            async Task HoldAsync(int turns) { for (int t = 0; t < turns; t++) { HeldKeys.Only(all); await Task.Delay(4); } }
            void Tell(uint message, int k, nint data) { HeldKeys.Only(all); if (page) PostMessageW(to, message, k, data); else Hand.Tell(to, message, k, data); }
            try
            {
                foreach (int k in down) Tell(0x100, k, 1);
                if (page) await HoldAsync(3); Tell(0x100, code, 1); await HoldAsync(15); Tell(0x101, code, unchecked((nint)0xC0000001)); await HoldAsync(6);
                foreach (int k in down) Tell(0x101, k, unchecked((nint)0xC0000001)); if (page) await HoldAsync(12);
            }
            finally { HeldKeys.Put(before); }
            await World.SettleAsync(160);
        }
    }
    /// <summary>A key for a window of WPF, the way the loop of its thread hands it on: first to WPF, and to the window when WPF had no use for it.</summary>
    static void Tell(nint window, uint message, int key, nint data)
    {
        var m = new MSG { hwnd = window, message = (int)message, wParam = key, lParam = data, time = Environment.TickCount };
        if (!ComponentDispatcher.RaiseThreadMessage(ref m)) { TranslateMessage(ref m); DispatchMessageW(ref m); }
    }
    /// <summary>Letters, one after the other.</summary>
    public static async Task TypeAsync(string text)
    {
        foreach (char c in text) { nint to = GetFocus(); PostMessageW(to, 0x102, c, 1); await Task.Delay(12); }
        await World.SettleAsync(200);
    }

    delegate bool EnumProc(nint window, nint data); struct RECT { public int L, T, R, B; }
    [DllImport("user32")] static extern bool GetCursorPos(out Spot at); struct Spot { public int X, Y; }
    [DllImport("user32")] static extern bool EnumChildWindows(nint parent, EnumProc proc, nint data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, StringBuilder name, int most);
    [DllImport("user32")] static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32")] static extern nint DispatchMessageW(ref MSG m);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern nint GetFocus();
    [DllImport("user32")] static extern bool GetWindowRect(nint window, out RECT r);
}
