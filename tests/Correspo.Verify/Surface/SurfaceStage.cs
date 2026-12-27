using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Surface;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Correspo.Verify;

/// <summary>A real window on screen that never takes focus. Input goes through Chromium's own pipeline, not through the user's keyboard and mouse.</summary>
sealed class SurfaceStage : IDisposable
{
    static readonly JsonSerializerOptions json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly FrameworkElement view;
    public Window Window { get; }
    /// <summary>Keys that escaped from the browser into the window as ordinary WPF input.</summary>
    public List<System.Windows.Input.Key> Escaped { get; } = [];

    public SurfaceStage(FrameworkElement view, double width = 760, double height = 560, double left = 40, Brush? background = null)
    {
        this.view = view;
        Window = new Window { Title = "Correspo checks", Width = width, Height = height, Left = left, Top = 40, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Content = view, Background = background ?? Brushes.White };
        Window.KeyDown += (_, e) => Escaped.Add(e.Key);
        // While the display sleeps Windows stops showing WPF's hardware drawing, though browser pages go on. These checks read the screen, so they draw in software.
        Window.SourceInitialized += (_, _) => ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(Window)).CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Window.Show();
    }

    public CoreWebView2 Core => (view is MailReaderView r ? r.CoreWebView2 : ((MailEditorView)view).CoreWebView2) ?? throw new InvalidOperationException("No browser yet");
    public WebView2 Browser => ((System.Windows.Controls.Grid)view).Children.OfType<WebView2>().Single();
    public Task FocusAsync() => CdpAsync("Emulation.setFocusEmulationEnabled", new { enabled = true });
    public Task<string> CdpAsync(string method, object? args = null) => Core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args ?? new { }, json));
    public async Task<T> JsAsync<T>(string code) => JsonSerializer.Deserialize<T>(await Core.ExecuteScriptAsync(code))!;

    /// <summary>Types text one key at a time, as a keyboard does.</summary>
    public async Task TypeAsync(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var c = rune.ToString();
            int code = rune.IsAscii && char.IsLetterOrDigit(c[0]) ? char.ToUpperInvariant(c[0]) : c == " " ? 32 : 0;
            await CdpAsync("Input.dispatchKeyEvent", new { type = "keyDown", key = c, text = c, unmodifiedText = c, windowsVirtualKeyCode = code });
            await CdpAsync("Input.dispatchKeyEvent", new { type = "keyUp", key = c, windowsVirtualKeyCode = code });
        }
    }

    /// <summary>Presses a named key or a chord such as "Ctrl+Shift+Z".</summary>
    public async Task PressAsync(string chord, int times = 1)
    {
        var parts = chord.Split('+');
        int modifiers = parts[..^1].Sum(p => p switch { "Alt" => 1, "Ctrl" => 2, "Shift" => 8, _ => throw new ArgumentException(p) });
        var name = parts[^1];
        var (code, text) = name switch
        {
            "Enter" => (13, "\r"), "Tab" => (9, ""), "Backspace" => (8, ""), "Delete" => (46, ""), "Escape" => (27, ""), "Space" => (32, " "),
            "Left" => (37, ""), "Up" => (38, ""), "Right" => (39, ""), "Down" => (40, ""), "Home" => (36, ""), "End" => (35, ""),
            "]" => (221, ""), "[" => (219, ""), "." => (190, ""), "," => (188, ""), _ when name.Length == 1 => (char.ToUpperInvariant(name[0]), ""), _ => throw new ArgumentException(name)
        };
        var key = name is "Left" or "Up" or "Right" or "Down" ? "Arrow" + name : name == "Space" ? " " : name.Length == 1 ? name.ToLowerInvariant() : name;
        for (int i = 0; i < times; i++)
        {
            await CdpAsync("Input.dispatchKeyEvent", new { type = text.Length > 0 && modifiers is 0 or 8 && text.Length > 0 ? "keyDown" : "rawKeyDown", modifiers, key, code = key, windowsVirtualKeyCode = code,
                text = modifiers is 0 or 8 ? text : "", unmodifiedText = text });
            await CdpAsync("Input.dispatchKeyEvent", new { type = "keyUp", modifiers, key, code = key, windowsVirtualKeyCode = code });
        }
    }

    /// <summary>Ctrl and one Shift key, pressed and released with nothing else.</summary>
    public async Task DirectionAsync(bool right)
    {
        var shift = right ? "ShiftRight" : "ShiftLeft";
        int location = right ? 2 : 1;
        await CdpAsync("Input.dispatchKeyEvent", new { type = "rawKeyDown", modifiers = 2, key = "Control", code = "ControlLeft", windowsVirtualKeyCode = 17, location = 1 });
        await CdpAsync("Input.dispatchKeyEvent", new { type = "rawKeyDown", modifiers = 10, key = "Shift", code = shift, windowsVirtualKeyCode = 16, location });
        await CdpAsync("Input.dispatchKeyEvent", new { type = "keyUp", modifiers = 2, key = "Shift", code = shift, windowsVirtualKeyCode = 16, location });
        await CdpAsync("Input.dispatchKeyEvent", new { type = "keyUp", modifiers = 0, key = "Control", code = "ControlLeft", windowsVirtualKeyCode = 17, location = 1 });
    }

    /// <summary>Clicks the centre of an element, or a point.</summary>
    public async Task ClickAsync(string selector, string button = "left", int modifiers = 0)
    {
        var at = await JsAsync<double[]>($"(()=>{{const r=document.querySelector({JsonSerializer.Serialize(selector)}).getClientRects()[0];return[r.x+r.width/2,r.y+r.height/2]}})()");
        await ClickAsync(at[0], at[1], button, modifiers);
    }
    public async Task ClickAsync(double x, double y, string button = "left", int modifiers = 0)
    {
        await CdpAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button, clickCount = 1, modifiers });
        await CdpAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button, clickCount = 1, modifiers });
    }

    /// <summary>Moves the pointer without a button held, as a hand does before it does anything else.</summary>
    public async Task HoverAsync(double x, double y) { await CdpAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y }); await FrameAsync(); }
    public async Task DragAsync(double x, double y, double toX, double toY, bool release = true)
    {
        await HoverAsync(x, y);
        await CdpAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", buttons = 1, clickCount = 1 });
        for (int i = 1; i <= 4; i++) await CdpAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x = x + (toX - x) * i / 4, y = y + (toY - y) * i / 4, button = "left", buttons = 1 });
        await FrameAsync();
        if (release) await CdpAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x = toX, y = toY, button = "left", clickCount = 1 });
        await FrameAsync();
    }
    /// <summary>Until the page has drawn twice, so what it lays out for the pointer is there.</summary>
    public Task FrameAsync() => CdpAsync("Runtime.evaluate", new { expression = "new Promise(r=>{requestAnimationFrame(()=>requestAnimationFrame(r));setTimeout(r,120)})", awaitPromise = true });
    /// <summary>Left, top, right and bottom of an element on the page.</summary>
    public Task<double[]> BoxAsync(string selector) => JsAsync<double[]>($"(()=>{{const r=document.querySelector({JsonSerializer.Serialize(selector)}).getBoundingClientRect();return[r.left,r.top,r.right,r.bottom]}})()");
    public Task<bool> SeenAsync(string selector) => JsAsync<bool>($"(()=>{{const e=document.querySelector({JsonSerializer.Serialize(selector)});return!!e&&!e.hidden&&e.getBoundingClientRect().width>0}})()");

    /// <summary>Posts one key to the browser's own window, so it takes the route a real key takes to the application.</summary>
    public async Task PostKeyAsync(int key)
    {
        IntPtr target = Find(Browser.Handle, "Chrome_WidgetWin_1");
        PostMessage(target, 0x100, key, 1);
        await Task.Delay(120);
        PostMessage(target, 0x101, key, unchecked((nint)0xC0000001));
        await Task.Delay(60);
    }

    /// <summary>Raises what the browser control raises for an accelerator, with modifiers held in this thread's key state only.
    /// A posted message can't carry Ctrl, and a real one would go through the user's keyboard.</summary>
    public bool Chord(System.Windows.Input.Key key, params System.Windows.Input.Key[] held)
    {
        var before = HeldKeys.Only([.. held.Select(System.Windows.Input.KeyInterop.VirtualKeyFromKey).SelectMany(code => new[] { code, code is 0xA0 or 0xA1 ? 0x10 : code is 0xA2 or 0xA3 ? 0x11 : 0x12 })]);
        try
        {
            var e = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(Browser), 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            Browser.RaiseEvent(e);
            return e.Handled;
        }
        finally { HeldKeys.Put(before); }
    }
    static IntPtr Find(IntPtr parent, string name)
    {
        for (var child = FindWindowEx(parent, 0, null, null); child != 0; child = FindWindowEx(parent, child, null, null))
        {
            var text = new StringBuilder(80);
            GetClassName(child, text, 80);
            if (text.ToString() == name) return child;
            if (Find(child, name) is var inner && inner != 0) return inner;
        }
        return 0;
    }

    /// <summary>What the screen really shows at a point of the view, given as fractions of its size. Null where it can't be read, for example under another program's window.</summary>
    /// <summary>On a locked PC nothing has the foreground, and neither the screen nor the clipboard can be used.</summary>
    public static bool Locked => GetForegroundWindow() == 0;
    [DllImport("user32")] static extern nint GetForegroundWindow();
    public Color? Pixel(double x, double y)
    {
        var at = view.PointToScreen(new Point(view.ActualWidth * x, view.ActualHeight * y));
        if (GetAncestor(WindowFromPoint((long)(int)at.Y << 32 | (uint)(int)at.X), 2) != new System.Windows.Interop.WindowInteropHelper(Window).Handle) return null;
        var screen = GetDC(0);
        uint c = GetPixel(screen, (int)at.X, (int)at.Y);
        ReleaseDC(0, screen);
        if (c == uint.MaxValue) return null;
        return Color.FromRgb((byte)c, (byte)(c >> 8), (byte)(c >> 16));
    }

    public static byte[] Png(int width, int height, Color colour)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, 255);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public void Dispose() { Window.Content = null; ((IDisposable)view).Dispose(); Window.Close(); }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? type, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr window, int message, nint w, nint l);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(long point); // x in the low half, y in the high half
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window, int which);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32")] static extern uint GetPixel(IntPtr dc, int x, int y);
}

/// <summary>Counts every connection anything makes to it.</summary>
sealed class SurfaceTrap : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    int count;
    public SurfaceTrap()
    {
        listener.Start();
        _ = AcceptAsync();
    }
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public int Count => Volatile.Read(ref count);
    async Task AcceptAsync()
    {
        try { while (true) { using var client = await listener.AcceptTcpClientAsync(); Interlocked.Increment(ref count); } }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }
    /// <summary>Everything mail has been known to try. $ is this listener.</summary>
    public string Hostile => """
        <!DOCTYPE html><html><head><title>x</title>
        <base href="http://$/base/"><meta http-equiv="refresh" content="0;url=http://$/refresh">
        <link rel="preconnect" href="http://$"><link rel="dns-prefetch" href="http://$"><link rel="prefetch" href="http://$/prefetch">
        <link rel="preload" as="image" href="http://$/preload"><link rel="stylesheet" href="http://$/style.css"><link rel="icon" href="http://$/icon">
        <link rel="modulepreload" href="http://$/module.js"><link rel="prerender" href="http://$/prerender">
        <script type="speculationrules">{"prefetch":[{"source":"list","urls":["http://$/speculate"]}]}</script>
        <style>@import url("http://$/import.css"); @font-face{font-family:trap;src:url("http://$/font.woff2")} body{font-family:trap;background:url("http://$/css")} div::before{content:url("http://$/content")}</style>
        <script src="http://$/script.js"></script>
        <script>document.title='ran'; new WebSocket('ws://$/socket'); fetch('http://$/fetch'); navigator.sendBeacon('http://$/beacon'); new Image().src='http://$/image'; location='http://$/location'; new RTCPeerConnection({iceServers:[{urls:'stun:$'}]}).createDataChannel('x'); new Worker('http://$/worker');</script>
        </head><body onload="document.title='ran';new WebSocket('ws://$/onload')" background="http://$/background">
        <div id="text">Hostile but readable</div>
        <img src="http://$/img"><img srcset="http://$/srcset 2x" src="x" onerror="document.title='ran';fetch('http://$/onerror')"><img src="//$/relative" loading="eager">
        <picture><source srcset="http://$/picture"><img src="http://$/fallback"></picture>
        <iframe src="http://$/iframe"></iframe><iframe srcdoc="&lt;img src='http://$/srcdoc'&gt;&lt;script&gt;fetch('http://$/srcdocscript')&lt;/script&gt;"></iframe>
        <object data="http://$/object"></object><embed src="http://$/embed"><video src="http://$/video" poster="http://$/poster" autoplay></video><audio src="http://$/audio" autoplay></audio>
        <svg width="10" height="10"><image href="http://$/svg"/><use href="http://$/use.svg#a"/></svg>
        <form id="f" action="http://$/form" method="post"><input name="a" value="b" autofocus onfocus="this.form.submit()"><input type="image" src="http://$/input"><button id="send">Send</button></form>
        <a id="ping" href="https://www.correspo.example/offer" ping="http://$/ping">Offer</a>
        <table background="http://$/table"><tr><td style="background-image:image-set('http://$/set' 1x)">cell</td></tr></table>
        </body></html>
        """.Replace("$", "127.0.0.1:" + Port);
    public void Dispose() => listener.Stop();
}
