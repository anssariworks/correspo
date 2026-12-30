using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Correspo.Surface;

/// <summary>The browser control, minus its habit of replaying its own keystrokes to the window as WPF KeyDown events.
/// Without that, Delete or Ctrl+Z typed in a draft can't reach a shortcut meant for the message list.</summary>
sealed class Browser : WebView2
{
    public Func<Key, ModifierKeys, bool, bool>? Chord;
    protected override void OnPreviewKeyDown(KeyEventArgs e) =>
        e.Handled = Chord?.Invoke(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat) ?? false;
    protected override void OnPreviewKeyUp(KeyEventArgs e) { }
}

/// <summary>Decides which chords may leave the browser. Everything else belongs to the text.</summary>
static class Chords
{
    static readonly HashSet<Key> modifiers = [Key.LeftCtrl, Key.RightCtrl, Key.LeftShift, Key.RightShift, Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin,
        Key.System, Key.None, Key.CapsLock, Key.NumLock, Key.ImeProcessed, Key.DeadCharProcessed];
    static readonly HashSet<Key> movement = [Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.Back, Key.Delete, Key.Insert,
        Key.C, Key.A];
    static readonly HashSet<Key> writing = [Key.X, Key.V, Key.Z, Key.Y, Key.B, Key.I, Key.U, Key.L, Key.E, Key.R, Key.J, Key.Space,
        Key.OemOpenBrackets, Key.OemCloseBrackets, Key.OemPlus, Key.OemComma, Key.OemPeriod];

    /// <summary>Back and forward, as in a browser. The application gets them and the page doesn't.</summary>
    public static bool Travels(Key key, ModifierKeys held) => held == ModifierKeys.Alt && key is (Key.Left or Key.Right);
    /// <summary>Any other key with Alt does nothing anywhere in Correspo, so neither the page nor the application gets it. Function keys go on to Windows, which owns Alt+F4, and Alt with the number pad still types a character code.</summary>
    public static bool Dead(Key key, ModifierKeys held) => held.HasFlag(ModifierKeys.Alt) && !held.HasFlag(ModifierKeys.Control) && !modifiers.Contains(key)
        && key is not ((>= Key.F1 and <= Key.F24) or (>= Key.NumPad0 and <= Key.NumPad9));

    public static bool Offered(Key key, ModifierKeys held, bool editing)
    {
        if (modifiers.Contains(key)) return false;
        if (key is Key.Escape or (>= Key.F1 and <= Key.F24)) return true;
        bool ctrl = held.HasFlag(ModifierKeys.Control), alt = held.HasFlag(ModifierKeys.Alt), shift = held.HasFlag(ModifierKeys.Shift);
        if (ctrl && alt) return false; // AltGr types characters on many layouts
        if (alt) return false;
        if (!ctrl || movement.Contains(key)) return false;
        if (!editing) return true;
        return !writing.Contains(key) && !(key == Key.M && !shift);
    }
}

/// <summary>What the reader and the editor have in common: one locked-down browser inside a WPF grid.</summary>
sealed class Pane : IDisposable
{
    const double Away = 10_000;
    static readonly JsonSerializerOptions json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Grid owner;
    readonly SurfaceHost host;
    readonly bool editing;
    readonly Func<CoreWebView2, Task> configure;
    readonly CancellationTokenSource life = new();
    Browser view;
    Task<CoreWebView2>? ready;
    CoreWebView2Environment? environment;
    TextBlock? notice;
    readonly Edge edge;
    double zoom = 1;

    /// <summary>The page is gone because a browser process died. A fresh one is ready to start.</summary>
    public event Action? Lost;
    public event EventHandler<SurfaceKeyEventArgs>? Key;

    public Pane(Grid owner, SurfaceHost host, bool editing, Func<CoreWebView2, Task> configure)
    {
        (this.owner, this.host, this.editing, this.configure) = (owner, host, editing, configure);
        Life = life.Token;
        Surround = Colors.White;
        view = Create();
        edge = new Edge(top => _ = ScrollAsync(top));
        owner.ColumnDefinitions.Add(new()); owner.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(edge.View, 1); owner.Children.Add(edge.View);
        owner.Loaded += Loaded;
        // Focusing the view means focusing its page. The grid itself is never a stop of its own.
        owner.Focusable = true;
        KeyboardNavigation.SetIsTabStop(owner, false);
        owner.FocusVisualStyle = null;
        owner.GotKeyboardFocus += (_, e) => { if (ReferenceEquals(e.NewFocus, owner) && !Disposed) view.Focus(); };
    }

    public CancellationToken Life { get; }
    public bool Disposed { get; private set; }
    public Browser View => view;
    async Task ScrollAsync(double top)
    {
        try { await ScriptAsync($"scrollTo({{top:{top.ToString(System.Globalization.CultureInfo.InvariantCulture)},behavior:'instant'}})"); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
    }
    /// <summary>Null until the browser runs.</summary>
    public CoreWebView2? Core => !Disposed && ready is { IsCompletedSuccessfully: true } ? ready.Result : null;

    public Color Surround
    {
        get;
        set
        {
            field = Color.FromRgb(value.R, value.G, value.B); // the browser accepts no partial transparency
            owner.Background = new SolidColorBrush(field);
            view?.DefaultBackgroundColor = Drawn(field);
            if (notice != null) notice.Foreground = NoticeBrush();
        }
    }

    public double Zoom
    {
        get => zoom;
        set { zoom = Math.Clamp(double.IsFinite(value) ? value : 1, 0.25, 5); view.ZoomFactor = zoom; }
    }

    static System.Drawing.Color Drawn(Color c) => System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
    Brush NoticeBrush() => 0.299 * Surround.R + 0.587 * Surround.G + 0.114 * Surround.B < 128 ? Brushes.WhiteSmoke : Brushes.Black;

    Browser Create()
    {
        var made = new Browser { DefaultBackgroundColor = Drawn(Surround), AllowExternalDrop = editing, ZoomFactor = zoom, Chord = Press };
        made.ZoomFactorChanged += (_, _) => { if (ReferenceEquals(made, view)) zoom = made.ZoomFactor; };
        owner.Children.Insert(0, made);
        return made;
    }

    bool Press(Key key, ModifierKeys held, bool again)
    {
        bool travels = Chords.Travels(key, held);
        if (!travels && Chords.Dead(key, held)) return true;
        if (!travels && !Chords.Offered(key, held, editing)) return false;
        var e = new SurfaceKeyEventArgs(key, held) { Repeat = again };
        Key?.Invoke(owner, e);
        // Where there is nowhere to go, the browser in the page must not try it by itself.
        return e.Handled || travels;
    }
    public void Raise(SurfaceKeyEventArgs e) => Key?.Invoke(owner, e);
    /// <summary>Whether the page has the keyboard. Only Windows knows: for WPF nothing has it then, because the page is a window of the browser.</summary>
    public bool HasKeyboard => view.Handle is not 0 and var page && GetFocus() is not 0 and var at && (at == page || IsChild(page, at));
    [DllImport("user32.dll")] static extern nint GetFocus();
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);

    // Starting as soon as the view is on screen means the first message doesn't wait for a renderer.
    async void Loaded(object sender, RoutedEventArgs e)
    {
        try { await ReadyAsync(); }
        catch (Exception ex) when (ex is SurfaceException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>Completes once the view is inside a shown window and its browser runs.</summary>
    public Task<CoreWebView2> ReadyAsync()
    {
        ObjectDisposedException.ThrowIf(Disposed, owner);
        return ready is { IsFaulted: false, IsCanceled: false } ? ready : ready = StartAsync(view);
    }

    async Task<CoreWebView2> StartAsync(Browser starting)
    {
        try
        {
            var env = await host.EnvironmentAsync();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = editing ? "Editor" : "Reader";
            options.IsInPrivateModeEnabled = !editing;
            options.DefaultBackgroundColor = Drawn(Surround);
            await starting.EnsureCoreWebView2Async(env, options).LetGo().WaitAsync(Life);
            environment = env;
            var core = starting.CoreWebView2;
            Lock(core);
            await edge.WatchAsync(core).LetGo().WaitAsync(Life);
            await configure(core).LetGo().WaitAsync(Life);
            starting.ZoomFactor = zoom;
            Explain(null);
            return core;
        }
        catch (SurfaceException ex) { Explain(ex.Message); throw; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException && ex is not ObjectDisposedException)
        {
            if (environment is { } env) host.Forget(env);
            host.Fail();
            Explain(host.Problem);
            Replace();
            throw new SurfaceException(host.Problem!, ex);
        }
    }

    void Lock(CoreWebView2 core)
    {
        var s = core.Settings;
        s.IsScriptEnabled = s.IsWebMessageEnabled = editing;
        s.AreHostObjectsAllowed = s.AreDevToolsEnabled = s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = s.IsPasswordAutosaveEnabled = s.IsGeneralAutofillEnabled = false;
        s.IsStatusBarEnabled = s.IsBuiltInErrorPageEnabled = s.IsSwipeNavigationEnabled = s.IsReputationCheckingRequired = false;
        // A sender's design must look the same in both themes, so the page never learns which one is on.
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;
        core.Profile.IsPasswordAutosaveEnabled = core.Profile.IsGeneralAutofillEnabled = false;
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.ProcessFailed += (_, e) => Failed(core, e.ProcessFailedKind);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
    }

    void Failed(CoreWebView2 core, CoreWebView2ProcessFailedKind kind)
    {
        if (Disposed || !ReferenceEquals(core, Core)) return;
        if (kind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
        // Never rebuild inside the browser's own callback.
        owner.Dispatcher.BeginInvoke(() =>
        {
            if (Disposed || !ReferenceEquals(core, Core)) return;
            var end = ended; ended = new(TaskCreationOptions.RunContinuationsAsynchronously); end.TrySetResult();
            if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                if (environment != null) host.Forget(environment);
                Replace();
            }
            Lost?.Invoke();
        });
    }

    void Replace()
    {
        if (Disposed) return;
        var old = view;
        owner.Children.Remove(old);
        old.Dispose();
        ready = null;
        view = Create();
    }

    void Explain(string? problem)
    {
        if (problem == null) { if (notice != null) owner.Children.Remove(notice); notice = null; view.Visibility = Visibility.Visible; return; }
        if (notice == null)
        {
            notice = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, FontSize = 14, Margin = new(24),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = NoticeBrush() };
            owner.Children.Add(notice);
        }
        notice.Text = problem;
        view.Visibility = Visibility.Collapsed; // a browser window would cover the text
    }

    /// <summary>Moves the page out of the window without hiding it. A hidden page stops painting, and would flash its previous frame when shown again.</summary>
    public bool Parked
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            view.Margin = value ? new Thickness(-Away, 0, Away, 0) : default;
            view.Focusable = !value;
            if (value) edge.Rest();
            owner.UpdateLayout();
        }
    }

    public CoreWebView2WebResourceResponse Answer(int status, byte[]? body = null, string headers = "") =>
        environment!.CreateWebResourceResponse(body == null ? null : new MemoryStream(body, false), status, status == 200 ? "OK" : "Refused", headers);

    /// <summary>Serves bytes that came from a message. Only images, because nothing else may be embedded.</summary>
    public CoreWebView2WebResourceResponse AnswerPart((byte[] Bytes, string Type)? part)
    {
        if (part is not { } p || p.Bytes == null) return Answer(404);
        var type = p.Type?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        bool image = type.StartsWith("image/", StringComparison.Ordinal) && type.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '+' or '-' or '.');
        return Answer(200, p.Bytes, $"Content-Type: {(image ? type : "application/octet-stream")}\nX-Content-Type-Options: nosniff\nCache-Control: no-store\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\nCross-Origin-Resource-Policy: same-origin");
    }

    public static Uri? Link(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" && !uri.Host.EndsWith(".correspo.invalid", StringComparison.OrdinalIgnoreCase) ? uri : null;

    /// <summary>
    /// The page doesn't draw an upright scroll bar and doesn't bounce at its ends. Beside it stands the application's bar. A page that is too wide gets a bar below that looks the same.
    /// </summary>
    public const string Bars = "html{overscroll-behavior:none!important;scrollbar-width:auto!important;scrollbar-color:auto!important}html::-webkit-scrollbar{width:0;height:14px;background:transparent}html::-webkit-scrollbar-corner{background:transparent}"
        + "html::-webkit-scrollbar-thumb:horizontal{min-width:40px;border:solid transparent;border-width:6px 2px 2px;border-radius:7px;background:transparent content-box}html:hover::-webkit-scrollbar-thumb:horizontal{background-color:rgba(128,128,128,.8)}html::-webkit-scrollbar-thumb:horizontal:hover{border-width:2px}";

    public static string Literal(object? value) => JsonSerializer.Serialize(value, json);

    /// <summary>Set when the page dies. What was asked of it is never answered then, and whoever waits for that waits no longer.</summary>
    TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<T> AnswerAsync<T>(Task<T> asked)
    {
        var end = ended.Task; if (await Task.WhenAny(asked.LetGo(), end).WaitAsync(Life) != end) return await asked; // a closed browser never answers
        throw new InvalidOperationException("The page ended before it answered.");
    }
    /// <summary>Runs host script. It works with page scripts off, and a failure never repeats message content.</summary>
    public async Task<string> ScriptAsync(string code)
    {
        var core = Core ?? throw new InvalidOperationException("The view has no page yet.");
        var result = await AnswerAsync(core.ExecuteScriptWithResultAsync(code));
        if (result.Succeeded) return result.ResultAsJson;
        throw new InvalidOperationException($"The page could not run a command ({result.Exception?.Name} at line {result.Exception?.LineNumber}).");
    }

    public async Task CaptureAsync(Stream png)
    {
        var core = await ReadyAsync();
        using var buffer = new MemoryStream(); // the browser writes in small cross-process pieces, so never straight to a caller's stream
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, buffer).LetGo().WaitAsync(Life);
        buffer.Position = 0;
        await buffer.CopyToAsync(png);
    }

    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        owner.Loaded -= Loaded;
        life.Cancel();
        view.Chord = null;
        owner.Children.Remove(view);
        view.Dispose();
        life.Dispose();
    }
}
