using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Correspo.Shell;
using CalendarMode = Correspo.Shell.CalendarMode;

namespace Correspo.Verify;

/// <summary>How many new pictures a second reach the screen while something is scrolled with the wheel, as Windows itself counts them, and when the graphics chip's memory is given back.
/// The count needs the real screen for some seconds. The rule about the chip is checked anywhere.</summary>
sealed class FramesChecks : IChecks
{
    public string Area => "Frames on screen";
    public int Minimum => 7;
    public int Order => 28;
    public bool Alone => true;

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point at);
    [DllImport("user32.dll")] static extern void mouse_event(int flags, int x, int y, int data, nint extra);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "frames", prefs: p => { p.Rounded = true; p.Open = OpenLook.Filled; p.Animations = p.SmoothScrolling = true; }); var main = w.Main; bool arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;

        // ---- Who draws
        Drawing.Begin(); Drawing.Used(); suite.Check(Drawing.Chip, "once somebody moves the mouse, the graphics chip draws");
        TimeSpan left = Drawing.Left, untouched = Drawing.Untouched;
        Drawing.Look(active: true); Drawing.Look(active: false); suite.Check(Drawing.Chip, "and goes on for as long as Correspo is in use");
        Drawing.Left = TimeSpan.FromMilliseconds(-1); Drawing.Look(active: true); suite.Check(Drawing.Chip, "in front it keeps the chip longer than behind another app"); Drawing.Look(active: false); suite.Equal(!arm, Drawing.Chip, "left for another app, it gives the chip's memory back on an ARM PC and only there");
        Drawing.Moving(); suite.Check(Drawing.Chip && Drawing.Fast, "something that moves takes the chip and asks the screen for its highest rate"); Drawing.Look(active: false); suite.Check(Drawing.Chip, "nothing is given back in the middle of a movement");
        await World.UntilAsync(() => !Drawing.Fast, "the end of the movement"); suite.Check(!Drawing.Fast, "once it rests, the screen may rest too"); Drawing.Left = left;

        // ---- What reaches the screen
        main.WindowState = WindowState.Maximized; main.Topmost = true; main.Activate(); await World.SettleAsync(900); Wheel.Smooth = () => true; Drawing.Moving(); await Task.Delay(300); double best = ScreenCount.Rate();
        if (ScreenCount.Run(50) is null) { suite.Untested("lists, the calendar and an email scroll at the screen's full rate", "It needs the real screen: Verify.ps1 -Visible -Area \"Frames on screen\"."); return; }
        GetCursorPos(out var before);
        try
        {
            async Task<double> ScrollAsync(FrameworkElement over, string what, double room)
            {
                // Turned before the end is reached, for at the end nothing moves and nothing could be counted.
                int turns = Math.Max(2, (int)(room * .7 / 96));
                var at = over.PointToScreen(new(over.ActualWidth / 2, over.ActualHeight / 2)); var p = Process.GetCurrentProcess(); p.Refresh(); var spent = p.TotalProcessorTime; long memory = p.PrivateMemorySize64; int steps = Wheel.Steps;
                var (frames, seconds, longest) = await Task.Run(() =>
                {
                    SetCursorPos((int)at.X, (int)at.Y); mouse_event(1, 1, 0, 0, 0); Thread.Sleep(200); bool go = true;
                    var wheel = new Thread(() => { for (int i = 0; go; i++) { mouse_event(0x0800, 0, 0, i / turns % 2 == 0 ? -120 : 120, 0); Thread.Sleep(45); } }); wheel.Start(); Thread.Sleep(250);
                    var seen = ScreenCount.Run(1500)!.Value; go = false; wheel.Join(); return seen;
                });
                p.Refresh(); double rate = frames / seconds; suite.Metric($"scrolling {what}", $"{rate:0} new pictures a second of {best:0} possible, longest gap {longest:0} ms, processor {(p.TotalProcessorTime - spent).TotalSeconds / (seconds + .45) * 100:0} % of a core, memory {memory >> 20} MB, {turns} turns each way, {(Wheel.Steps - steps) / (seconds + .45):0} steps a second"); await World.SettleAsync(500); return rate;
            }
            suite.Metric("the screen's highest rate", $"{best:0} a second");
            var messages = World.ById<System.Windows.Controls.ListBox>(main, "Messages"); double Room(FrameworkElement of) => World.All<System.Windows.Controls.ScrollViewer>(of).Max(v => v.ScrollableHeight);
            double list = await ScrollAsync(messages, "the message list", Room(messages)); suite.Check(list > best * .85, "the message list scrolls at the screen's full rate", $"{list:0} of {best:0}");
            await w.DeliverAsync(Mail.Dana, Mail.Sam, "A long report", "<div>" + string.Concat(Enumerable.Range(1, 500).Select(n => $"<p>Paragraph {n} of a report that is long enough to be scrolled for some time without coming to its end.</p>")) + "</div>");
            await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "A long report"), "the long email"); await main.OpenAsync(main.Row(h => h.Subject == "A long report", "the long email")); await World.SettleAsync(700);
            double page = await ScrollAsync(main.Reader.Body, "an email", 9000); suite.Metric("an email, drawn by the browser", $"{page:0}");
            main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List); await World.UntilAsync(() => World.All<CalendarView>(main).Any(), "the calendar"); var view = World.All<CalendarView>(main).First(); view.SetMode(CalendarMode.Week); await CalendarKit.LoadedAsync(view); await World.SettleAsync(400);
            async Task<double> TopAsync(string what) { view.Hours.Scroll.ScrollToVerticalOffset(0); await World.SettleAsync(200); return await ScrollAsync(view.Hours, what, view.Hours.Scroll.ScrollableHeight); }
            double week = await TopAsync("the week"); suite.Check(week > best * .8, "the calendar scrolls at the screen's full rate", $"{week:0} of {best:0}");
            _ = await view.Book.AddPersonAsync(new("Tom Ellery", Mail.Tom), default); await CalendarKit.LoadedAsync(view); await World.UntilAsync(() => view.Others.Count == 1, "Tom's calendar"); await World.SettleAsync(500);
            double two = await TopAsync("two calendars side by side"); suite.Check(two > best * .7, "and so do two beside each other", $"{two:0} of {best:0}");
            if (arm)
            {
                var p = Process.GetCurrentProcess(); long Memory() { p.Refresh(); return p.PrivateMemorySize64 >> 20; }
                long full = Memory(); Drawing.Left = TimeSpan.FromMilliseconds(-1); await Task.Delay(500); Drawing.Look(active: false); suite.Check(!Drawing.Chip, "left alone, the chip is let go"); var since = Stopwatch.StartNew(); while (since.ElapsedMilliseconds < 12_000 && Memory() > full * .6) await Task.Delay(250); Drawing.Left = left;
                suite.Check(Memory() < full * .7, "and its memory comes back", $"{full} MB, then {Memory()} MB after {since.Elapsed.TotalSeconds:0.0} s"); await Task.Delay(6000); suite.Metric("memory some seconds after Correspo was left", $"{full} MB before, {Memory()} MB after");
            }
        }
        finally { SetCursorPos(before.X, before.Y); main.Topmost = false; Drawing.Left = left; Drawing.Untouched = untouched; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}

/// <summary>Asks Windows how often the picture on the main screen changes. It is told when, and never looks at what.</summary>
static class ScreenCount
{
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(nint adapter, int type, nint software, uint flags, nint levels, uint count, uint sdk, out nint device, nint level, nint context);
    [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(nint window, byte[] info);
    delegate int Get(nint self, out nint result); delegate int GetAt(nint self, uint index, out nint result); delegate int Duplicate(nint self, nint device, out nint result); delegate int Next(nint self, uint wait, byte[] info, out nint resource); delegate int Done(nint self);
    static T Method<T>(nint of, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(of), slot * nint.Size));
    static nint As(nint of, string id) { var guid = new Guid(id); return Marshal.QueryInterface(of, in guid, out var found) < 0 ? 0 : found; }

    /// <summary>The rate at which Windows puts the screen together right now.</summary>
    public static double Rate() { var info = new byte[292]; BitConverter.GetBytes(292).CopyTo(info, 0); return DwmGetCompositionTimingInfo(0, info) < 0 ? 60 : Stopwatch.Frequency / (double)Math.Max(1, BitConverter.ToInt64(info, 12)); }
    /// <summary>Null where there is no screen to count on.</summary>
    public static (int Frames, double Seconds, double Longest)? Run(int milliseconds)
    {
        var made = new List<nint>(); nint Keep(nint o) { if (o != 0) made.Add(o); return o; }
        try
        {
            if (D3D11CreateDevice(0, 1, 0, 0, 0, 0, 7, out var device, 0, 0) < 0) return null; Keep(device);
            var dxgi = Keep(As(device, "54ec77fa-1377-44e6-8c32-88fd5f44c84c")); if (Method<Get>(dxgi, 7)(dxgi, out var adapter) < 0) return null; Keep(adapter);
            if (Method<GetAt>(adapter, 7)(adapter, 0, out var output) < 0) return null; Keep(output); var newer = Keep(As(output, "00cddea8-939b-4b83-a340-a685226666cc"));
            if (newer == 0 || Method<Duplicate>(newer, 22)(newer, device, out var copy) < 0) return null; Keep(copy);
            var next = Method<Next>(copy, 8); var done = Method<Done>(copy, 14); var info = new byte[48]; int frames = 0; long last = 0; double longest = 0; var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                if (next(copy, 60, info, out var resource) < 0) continue;
                long at = BitConverter.ToInt64(info, 0); if (at != 0) { frames += Math.Max(1, BitConverter.ToInt32(info, 16)); if (last != 0) longest = Math.Max(longest, (at - last) * 1000d / Stopwatch.Frequency); last = at; }
                if (resource != 0) Marshal.Release(resource); done(copy);
            }
            return (frames, clock.Elapsed.TotalSeconds, longest);
        }
        finally { made.Reverse(); foreach (var o in made) Marshal.Release(o); }
    }
}
