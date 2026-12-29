using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Correspo.Surface;

/// <summary>
/// Shows one message at a time. Page script is off, nothing is fetched from a network, and every byte comes from the caller.
/// Use it from the UI thread. The newest request wins, whatever order the work finishes in.
/// </summary>
public sealed class MailReaderView : Grid, IDisposable
{
    /// <summary>How long the previous message may stay visible once another one was asked for.</summary>
    static readonly TimeSpan patience = TimeSpan.FromMilliseconds(70);
    /// <summary>An empty message, or one in a minimised window, never reports a first paint.</summary>
    static readonly TimeSpan paintLimit = TimeSpan.FromMilliseconds(150);

    const string Policy = "default-src 'none'; img-src {0} data:; style-src 'unsafe-inline'; font-src data:; form-action 'none'; base-uri 'none'; frame-src 'none'; object-src 'none'; frame-ancestors 'none'; sandbox allow-popups allow-popups-to-escape-sandbox";

    /// <summary>
    /// The allowlist stops a message leaving its page so early that the browser shows an error instead of asking us. A new window is asked about first,
    /// so every outward link opens one, and the application is told the address.
    /// </summary>
    const string outward = "for(const a of document.querySelectorAll('a,area'))if(!(a.getAttribute('href')??'').startsWith('#'))a.setAttribute('target','_blank')";

    /// <summary>One request to show something. A turn without a message is a blank page.</summary>
    sealed class Turn(RenderedMessage? message, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>>? part, IReadOnlyList<IReadOnlyList<QuotedFile>>? files = null)
    {
        public IReadOnlyList<IReadOnlyList<QuotedFile>> Files => files ?? [];
        /// <summary>Where the page's own files point. Only this page knows the name, so no link a sender wrote can lead there.</summary>
        public string FilePlace { get; } = Guid.NewGuid().ToString("N");
        public string FileAddress => Address + "file/" + FilePlace + "/";
        readonly CancellationTokenSource life = new();
        public RenderedMessage? Message => message;
        public Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>>? Part => part;
        public string Token { get; } = Guid.NewGuid().ToString("N");
        public string Address => $"{RenderedMessage.Origin}/{Token}/";
        public string Parts => Address + "part/";
        public CancellationToken Life => life.Token;
        public TaskCompletionSource<bool> Result { get; init; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Again { get; init; }
        public long Born { get; } = Environment.TickCount64;
        public bool Started, Served, Committed, Painted;
        public ulong Navigation;
        public string? Loader;
        public (double Wanted, double Reached)? Scroll;
        /// <summary>The words of a search are marked in this message, and are looked for again once the rest of it has come.</summary>
        public bool Sought;
        public void End() { Result.TrySetResult(false); life.Cancel(); }
    }

    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    readonly SurfaceHost host;
    readonly Pane pane;
    readonly DispatcherTimer late;
    Turn? current;
    string? finding;

    public MailReaderView(SurfaceHost host)
    {
        this.host = host;
        pane = new Pane(this, host, editing: false, Configure);
        pane.Key += (_, e) => SurfaceKey?.Invoke(this, e);
        pane.Lost += Recover;
        late = new DispatcherTimer(DispatcherPriority.Send, Dispatcher) { Interval = patience };
        late.Tick += (_, _) => { late.Stop(); Hide(); };
    }

    /// <summary>The document really on screen. Null while nothing is shown and in the moment one message replaces another.</summary>
    public MessageKey? Shown { get; private set; }
    public double Zoom { get => pane.Zoom; set => pane.Zoom = value; }
    /// <summary>Drawn before and around content.</summary>
    public Color Surround { get => pane.Surround; set => pane.Surround = value; }

    (Color Page, Color Shade)? ground;
    /// <summary>
    /// Messages are made for one page colour. The pane around them may lie a touch off it, and then the page and every part of the message that has the page's own colour
    /// take the pane's shade, so no edge shows. A message with a page of another colour keeps it.
    /// </summary>
    public void Ground(Color page, Color shade)
    {
        Surround = shade; if (ground == (page, shade)) return;
        ground = (page, shade); if (Shown != null) Shade(false);
    }
    static bool Dark(string colour) => colour.Length > 0 && ColorConverter.ConvertFromString(colour) is Color c && 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128;
    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    bool Shaded(RenderedMessage message) => ground is { } g && g.Page != g.Shade && message.Paper.Length > 0 && ColorConverter.ConvertFromString(message.Paper) is Color own && own == g.Page;
    /// <param name="arriving">More of the message may have come since the last time.</param>
    async void Shade(bool arriving)
    {
        if (ground is not { } g || current?.Message is not { } message || message.Paper.Length == 0 || ColorConverter.ConvertFromString(message.Paper) is not Color own || own != g.Page || pane.Core == null) return;
        // The parts are found once and marked. From then on a change of shade is one rule.
        string code = $$"""
            (()=>{const own='rgb({{g.Page.R}}, {{g.Page.G}}, {{g.Page.B}})';let s=document.adoptedStyleSheets.find(s=>s.ground);const first=!s;
            if(first){s=new CSSStyleSheet();s.ground=true;document.adoptedStyleSheets=[...document.adoptedStyleSheets,s]}
            if(first||{{(arriving ? "true" : "false")}})for(const e of document.querySelectorAll('body *:not([data-ground])'))if(getComputedStyle(e).backgroundColor===own)e.setAttribute('data-ground','');
            s.replaceSync('html,body,[data-ground]{background-color:{{Hex(g.Shade)}}!important}')})()
            """;
        try { await pane.ScriptAsync(code); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
    }

    /// <summary>A web or mail link the user clicked. Nothing opens by itself.</summary>
    public event Action<Uri>? LinkActivated;
    /// <summary>Raised inside the browser's key callback. Set Handled, then queue the work with Dispatcher.BeginInvoke, because calls into other
    /// processes fail here.</summary>
    public event EventHandler<SurfaceKeyEventArgs>? SurfaceKey;
    /// <summary>Right-click or the menu key, relative to this view.</summary>
    public event Action<Point>? ContextRequested;
    /// <summary>A file of a quoted email was opened with a double click or with Enter: the number of the quote, and of the file in it.</summary>
    public event Action<int, int>? FileOpened;
    /// <summary>The menu of such a file is wanted: under the place of the file in this view when its arrow was pressed, and at the pointer when there is no place.</summary>
    public event Action<int, int, Rect?>? FileMenuRequested;
    /// <summary>The mouse went down on such a file. Whatever comes of it, the file will most likely be needed.</summary>
    public event Action<int, int>? FilePressed;
    /// <summary>Such a file is being dragged. The button is still held, and the application takes over from here.</summary>
    public event Action<int, int>? FileDragged;
    (string Address, long At) pressed;

    internal CoreWebView2? CoreWebView2 => pane.Core;

    /// <summary>True once exactly this message is on screen. False when another request, a cancellation or a failure came first.</summary>
    /// <param name="files">The files of each email in <see cref="RenderedMessage.Quotes"/>, in the same order.</param>
    public Task<bool> ShowAsync(RenderedMessage message, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>> part, CancellationToken cancel, IReadOnlyList<IReadOnlyList<QuotedFile>>? files = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (pane.Disposed || cancel.IsCancellationRequested) return Task.FromResult(false);
        var turn = new Turn(message, part, files);
        if (cancel.CanBeCanceled)
        {
            var link = cancel.Register(() => Dispatcher.BeginInvoke(() => Abandon(turn)));
            turn.Result.Task.ContinueWith(_ => link.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        Begin(turn);
        return turn.Result.Task;
    }

    public void Clear()
    {
        if (pane.Disposed) return;
        Hide();
        if (current is { Message: null }) return;
        if (pane.Core == null) { current?.End(); current = null; }
        else Begin(new Turn(null, null)); // replaces the document as well, so the old message isn't kept in memory
    }

    void Begin(Turn turn)
    {
        var before = current;
        current = turn;
        before?.End();
        EndFind();
        // Not restarted by later requests: holding an arrow key down must not keep the first message alive.
        if (Shown != turn.Message?.Key && !pane.Parked && !late.IsEnabled) late.Start();
        Navigate(turn);
    }

    async void Navigate(Turn turn)
    {
        try
        {
            var core = await pane.ReadyAsync();
            if (!ReferenceEquals(current, turn) || pane.Disposed) return;
            if (turn is { Message: not null, Part: { } part }) host.Share(turn.Token, part);
            core.Navigate(turn.Address);
        }
        catch (Exception ex) when (ex is SurfaceException or OperationCanceledException or InvalidOperationException or COMException) { turn.End(); }
    }

    void Hide()
    {
        late.Stop();
        Shown = null;
        if (!pane.Disposed) pane.Parked = true;
    }

    void Abandon(Turn turn)
    {
        if (turn.Painted || !ReferenceEquals(current, turn)) return;
        turn.End();
        // Another request usually follows at once. If none does, the timer hides what is left.
        if (turn.Committed) Hide(); else pane.Core?.Stop();
    }

    async Task Configure(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) =>
        {
            if (current is { Started: false } turn && e.Uri == turn.Address) { turn.Started = true; turn.Navigation = e.NavigationId; return; }
            e.Cancel = true;
            if (e.IsUserInitiated) Follow(e.Uri);
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) Follow(e.Uri); };
        core.NavigationCompleted += (_, e) => Finished(e);
        core.WebResourceRequested += Serve;
        core.ContextMenuRequested += (_, e) =>
        {
            e.Handled = true;
            var at = new Point(e.Location.X, e.Location.Y); var file = e.ContextMenuTarget.HasLinkUri ? FileOf(e.ContextMenuTarget.LinkUri) : null;
            Dispatcher.BeginInvoke(() => { if (pane.Disposed || pane.Parked) return; if (file is { } f) FileMenuRequested?.Invoke(f.Quote, f.File, null); else ContextRequested?.Invoke(at); });
        };
        // The protocol names each document it commits and paints. Browser events alone can't say which document a frame belongs to.
        core.GetDevToolsProtocolEventReceiver("Page.frameNavigated").DevToolsProtocolEventReceived += (_, e) => Committed(e.ParameterObjectAsJson);
        core.GetDevToolsProtocolEventReceiver("Page.lifecycleEvent").DevToolsProtocolEventReceived += (_, e) => Lifecycle(e.ParameterObjectAsJson);
        core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (_, e) => Handed(e.ParameterObjectAsJson);
        await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Page.setLifecycleEventsEnabled", """{"enabled":true}""");
        await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Runtime.addBinding", Pane.Literal(new { name = Hand, executionContextName = Hand }));
        await core.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument", Pane.Literal(new { source = HandScript, worldName = Hand }));
    }

    const string Hand = "correspoHand";
    /// <summary>Tells when the mouse goes down on one of the page's own files and when it is dragged. It runs in a world of its own beside the message, like the script of the scroll bar.</summary>
    const string HandScript = """
        (() => {
          let from = null;
          addEventListener('mousedown', e => { const a = e.button === 0 ? e.target?.closest?.('[data-quoted] a[data-file]') : null; from = a ? [e.clientX, e.clientY, a.dataset.file] : null; if (a) correspoHand('press/' + a.dataset.file); }, true);
          addEventListener('mousemove', e => {
            if (!from) return; if (!(e.buttons & 1)) { from = null; return; }
            if (Math.abs(e.clientX - from[0]) < 5 && Math.abs(e.clientY - from[1]) < 5) return;
            const file = from[2]; from = null; correspoHand('drag/' + file);
          }, true);
          addEventListener('mouseup', () => { from = null; }, true);

          // The way back to the top of a long email. It is made the first time somebody has scrolled further than a page, and stands beside the message, not in it.
          let up = null, on = false;
          const lift = () => {
            const page = document.scrollingElement; if (!page) return;
            const far = page.scrollTop > Math.max(240, visualViewport.height * .6); if (far === on) return;
            on = far; up ??= make(); up.classList.toggle('on', on); up.tabIndex = on ? 0 : -1;
          };
          const make = () => {
            const host = document.createElement('correspo-up'), root = host.attachShadow({ mode: 'closed' }), look = new CSSStyleSheet(), b = document.createElement('button');
            look.replaceSync(`:host{all:initial!important}button{all:unset;position:fixed;right:18px;bottom:18px;z-index:2147483647;width:40px;height:40px;border-radius:10px;display:grid;place-items:center;cursor:default;opacity:0;visibility:hidden;transition:opacity .12s,visibility .12s;background:var(--correspo-up,#E4E4E4);color:var(--correspo-up-ink,#1B1B1B)}
              button.on{opacity:1;visibility:visible}button:hover{background:var(--correspo-up-hover,#D8D8D8)}button:active{background:var(--correspo-up-press,#CCC)}button:focus-visible{outline:2px solid currentColor;outline-offset:-4px}@media print{button{display:none}}@media (prefers-reduced-motion:reduce){button{transition:none}}`);
            root.adoptedStyleSheets = [look]; b.type = 'button'; b.title = 'Back to the top  Ctrl+Home'; b.setAttribute('aria-label', 'Back to the top');
            const s = 'http://www.w3.org/2000/svg', svg = document.createElementNS(s, 'svg'), line = document.createElementNS(s, 'path');
            for (const [k, v] of [['width', 18], ['height', 18], ['viewBox', '0 0 18 18'], ['fill', 'none'], ['stroke', 'currentColor'], ['stroke-width', 1.5], ['stroke-linecap', 'round'], ['stroke-linejoin', 'round'], ['aria-hidden', true]]) svg.setAttribute(k, v);
            line.setAttribute('d', 'M9 15V3.5M3.75 8.5L9 3.25L14.25 8.5'); svg.append(line); b.append(svg); root.append(b);
            b.addEventListener('mousedown', e => e.preventDefault());
            b.addEventListener('click', () => { scrollTo({ top: 0, behavior: 'instant' }); if (document.activeElement === host) b.blur(); });
            document.documentElement.append(host); return b;
          };
          addEventListener('scroll', lift, { passive: true });
        })()
        """;
    void Handed(string json)
    {
        using var data = JsonDocument.Parse(json); if (data.RootElement.GetProperty("name").GetString() != Hand || current is not { } turn) return;
        if ((data.RootElement.GetProperty("payload").GetString() ?? "").Split('/') is not [var what, var q, var f] || FileOf(turn.FileAddress + q + "/" + f) is not { } file) return;
        Dispatcher.BeginInvoke(() => { if (!pane.Disposed && !pane.Parked && ReferenceEquals(current, turn)) (what == "drag" ? FileDragged : FilePressed)?.Invoke(file.Quote, file.File); });
    }
    /// <summary>Opens the menu of a file right under its plate.</summary>
    async void Offer((int Quote, int File) file)
    {
        Rect? place = null; string at = $"{file.Quote}/{file.File}";
        try
        {
            var r = JsonSerializer.Deserialize<double[]>(await pane.ScriptAsync($"(()=>{{const r=document.querySelector('[data-quoted] a[data-file=\"{at}\"]')?.parentElement.getBoundingClientRect();return r?[r.left,r.top,r.width,r.height]:[]}})()"));
            if (r is [var x, var y, var w, var h]) place = new(x * pane.Zoom, y * pane.Zoom, w * pane.Zoom, h * pane.Zoom);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
        if (!pane.Disposed && !pane.Parked) FileMenuRequested?.Invoke(file.Quote, file.File, place);
    }

    /// <summary>The file of the shown page an address stands for. Null for every other address.</summary>
    (int Quote, int File)? FileOf(string address) => current is { } turn && address.StartsWith(turn.FileAddress, StringComparison.Ordinal) && Bare(address[turn.FileAddress.Length..]).Split('/') is [var q, var f]
        && int.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out int quote) && int.TryParse(f, NumberStyles.None, CultureInfo.InvariantCulture, out int file) && quote < turn.Files.Count && file < turn.Files[quote].Count ? (quote, file) : null;

    static string Bare(string file) => file.EndsWith("/" + More, StringComparison.Ordinal) ? file[..^(More.Length + 1)] : file;

    void Follow(string address)
    {
        if (FileOf(address) is { } own)
        {
            if (address.EndsWith("/" + More, StringComparison.Ordinal)) { pressed = default; Dispatcher.BeginInvoke(() => { if (!pane.Disposed) Offer(own); }); return; }
            // One click chooses the file and two open it, as everywhere in Correspo. Enter opens it at once.
            long now = Environment.TickCount64; bool open = GetAsyncKeyState(0x0D) < 0 || pressed.Address == address && now - pressed.At <= GetDoubleClickTime();
            pressed = open ? default : (address, now); if (open) Dispatcher.BeginInvoke(() => { if (!pane.Disposed) FileOpened?.Invoke(own.Quote, own.File); });
            return;
        }
        // The browser is waiting for this callback, so the application acts after it returns.
        if (Pane.Link(address) is { } link) Dispatcher.BeginInvoke(() => { if (!pane.Disposed) LinkActivated?.Invoke(link); });
    }

    async void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var turn = current;
        if (turn == null || !e.Request.Uri.StartsWith(turn.Address, StringComparison.Ordinal)) { e.Response = pane.Answer(403); return; }
        if (e.Request.Uri == turn.Address)
        {
            if (turn.Served || e.ResourceContext != CoreWebView2WebResourceContext.Document) { e.Response = pane.Answer(403); return; }
            turn.Served = true;
            // Parts carry this turn's token, so a slow image for one message can never be answered into another.
            var html = turn.Message?.Html.Replace(RenderedMessage.PartPrefix, turn.Parts, StringComparison.Ordinal) ?? "<!DOCTYPE html><title></title>";
            if (turn.Files.Any(f => f.Count > 0)) html = WithFiles(turn, html).Replace("</head>", FileLook + "</head>", StringComparison.Ordinal);
            // The page has its shade from the first frame on. Its text ends where it would without the scroll bar that stands beside it.
            string shade = turn.Message is { } shown && Shaded(shown) ? $"html,body{{background-color:{Hex(ground!.Value.Shade)}}}" : "";
            // The arrow back to the top has the application's colours, unless the email keeps light paper in a dark theme.
            string up = SurfaceTones.Current is var t && turn.Message is { } lit && Dark(lit.Paper) == Dark(t.Surface) ? $":root{{--correspo-up:{t.Menu};--correspo-up-ink:{t.Ink};--correspo-up-hover:{t.Pick};--correspo-up-press:color-mix(in srgb,{t.Pick} 90%,{t.Ink})}}" : "";
            html = html.Replace("</head>", string.Create(CultureInfo.InvariantCulture, $"<style>{up}{Pane.Bars}@media screen{{body{{margin-right:{Math.Max(0, RenderedMessage.Side - Edge.Width / pane.Zoom):0.##}px}}}}{shade}</style></head>"), StringComparison.Ordinal);
            e.Response = pane.Answer(200, Encoding.UTF8.GetBytes(html), string.Join('\n', "Content-Type: text/html; charset=utf-8",
                "Content-Security-Policy: " + string.Format(CultureInfo.InvariantCulture, Policy, turn.Parts), "Connection-Allowlist: (response-origin)",
                "Referrer-Policy: no-referrer", "X-DNS-Prefetch-Control: off", "X-Content-Type-Options: nosniff", "Cache-Control: no-store"));
            return;
        }
        if (turn.Part == null || !e.Request.Uri.StartsWith(turn.Parts, StringComparison.Ordinal)) { e.Response = pane.Answer(403); return; }
        var wait = e.GetDeferral();
        try
        {
            var id = Uri.UnescapeDataString(e.Request.Uri[turn.Parts.Length..].Split('?', '#')[0]);
            var found = await Task.Run(() => turn.Part(id, turn.Life), turn.Life);
            if (!pane.Disposed) e.Response = ReferenceEquals(current, turn) ? pane.AnswerPart(found) : pane.Answer(403);
        }
        catch (Exception) when (!pane.Disposed) { e.Response = pane.Answer(404); } // a missing part leaves a broken picture, never a broken message
        catch (Exception) { }
        finally { wait.Complete(); }
    }

    /// <summary>
    /// Each file is a quiet plate with its picture, its name and an arrow for its menu, in the colours of the text it stands under: whatever paper the sender chose, it can be read there.
    /// The page gets it as a link that only this view understands. Nothing about the file itself is in the page but its name.
    /// </summary>
    const string FileLook = """
        <style>[data-quoted]:not(:empty){display:block;margin:8px 0 2px;font:400 13px/18px 'Segoe UI',sans-serif;letter-spacing:normal;word-spacing:normal;text-align:start;text-indent:0;text-transform:none;white-space:normal;user-select:none}
        [data-quoted]>span{display:inline-flex;align-items:stretch;box-sizing:border-box;max-width:100%;margin:0 8px 6px 0;border-radius:8px;background:color-mix(in srgb,currentColor 7%,transparent)}
        [data-quoted]>span:hover{background:color-mix(in srgb,currentColor 11%,transparent)}[data-quoted]>span:focus-within,[data-quoted]>span:active{background:color-mix(in srgb,currentColor 17%,transparent)}
        [data-quoted] a{display:flex;align-items:center;box-sizing:border-box;min-width:0;color:inherit;text-decoration:none;cursor:default;outline:none}[data-quoted] a[data-file]{padding:6px 2px 6px 9px}[data-quoted] a:focus-visible{border-radius:6px;outline:2px solid currentColor;outline-offset:-1px}
        [data-quoted] a[data-more]{flex:none;justify-content:center;align-self:center;width:24px;height:24px;margin:0 4px;border-radius:6px}[data-quoted] a[data-more]:hover{background:color-mix(in srgb,currentColor 12%,transparent)}
        [data-quoted] i{flex:none;margin-inline-end:8px;font:normal 400 16px/18px 'Segoe Fluent Icons','Segoe MDL2 Assets'}[data-quoted] a[data-more] i{margin:0;font-size:10px;opacity:.75}[data-quoted] i::before{content:attr(data-g)}[data-quoted] bdi{min-width:0;overflow-wrap:anywhere}@media print{[data-quoted]{display:none!important}}</style>
        """;
    const string More = "more";
    static string WithFiles(Turn turn, string html)
    {
        static string Safe(string text) => System.Net.WebUtility.HtmlEncode(text);
        for (int q = 0; q < turn.Files.Count; q++)
        {
            if (turn.Files[q].Count == 0) continue; var plates = new StringBuilder("<span data-quoted=\"" + q.ToString(CultureInfo.InvariantCulture) + "\">");
            for (int f = 0; f < turn.Files[q].Count; f++)
                if (turn.Files[q][f] is var file) plates.Append(CultureInfo.InvariantCulture, $"<span><a draggable=\"false\" data-file=\"{q}/{f}\" href=\"{turn.FileAddress}{q}/{f}\" title=\"{Safe(file.Tip)}\"><i aria-hidden=\"true\" data-g=\"{Safe(file.Glyph)}\" style=\"color:{Safe(file.Colour)}\"></i><bdi>{Safe(file.Name)}</bdi></a><a draggable=\"false\" data-more href=\"{turn.FileAddress}{q}/{f}/{More}\" title=\"More for {Safe(file.Name)}\" aria-label=\"More for {Safe(file.Name)}\"><i aria-hidden=\"true\" data-g=\"\uE70D\"></i></a></span>");
            html = html.Replace(RenderedMessage.Place(q), plates.Append("</span>").ToString(), StringComparison.Ordinal);
        }
        return html;
    }

    void Committed(string json)
    {
        using var data = JsonDocument.Parse(json);
        var frame = data.RootElement.GetProperty("frame");
        if (frame.TryGetProperty("parentId", out _)) return;
        Shown = null;
        if (current is not { } turn) return;
        if (frame.GetProperty("url").GetString() != turn.Address)
        {
            if (turn.Committed) Dispatcher.BeginInvoke(Recover); // a link clicked before it could be redirected left an error page here
            return;
        }
        turn.Committed = true;
        turn.Loader = frame.GetProperty("loaderId").GetString();
        if (turn.Result.Task.IsCompleted && !turn.Again) Hide(); // cancelled a moment too late to stop it
    }

    async void Lifecycle(string json)
    {
        if (current is not { Loader: { } loader } turn) return;
        using (var data = JsonDocument.Parse(json))
        {
            if (data.RootElement.GetProperty("loaderId").GetString() != loader) return;
            var stage = data.RootElement.GetProperty("name").GetString();
            // Visible links are redirected before anyone can click them, and the rest of a long message once it has all arrived.
            if (stage is "firstPaint" or "DOMContentLoaded") { Redirect(); Shade(true); }
            if (stage == "firstPaint") Present(turn);
            if (stage != "DOMContentLoaded") return;
        }
        SeekAgain(turn);
        await Task.Delay(paintLimit);
        Present(turn);
    }

    async void Redirect()
    {
        try { await pane.ScriptAsync(outward); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
    }

    void Present(Turn turn)
    {
        if (pane.Disposed || turn.Painted || !ReferenceEquals(current, turn) || turn.Message is not { } message || turn.Life.IsCancellationRequested) return;
        turn.Painted = true;
        late.Stop();
        pane.Parked = false;
        Shown = message.Key;
        turn.Result.TrySetResult(true);
    }

    async void Finished(CoreWebView2NavigationCompletedEventArgs e)
    {
        if (current is not { } turn || e.NavigationId != turn.Navigation) return;
        if (!turn.Committed && !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.Unknown) { turn.End(); return; }
        if (!turn.Painted && e.IsSuccess) { await Task.Delay(paintLimit); Present(turn); }
        SeekAgain(turn);
        // Pictures have their real height now, so a restored position that was out of reach may exist. Leave it if the user moved meanwhile.
        if (turn.Scroll is not { } scroll) return;
        turn.Scroll = null;
        try { if (Math.Abs(await ScrollOffsetAsync() - scroll.Reached) < 1 && ReferenceEquals(current, turn)) await ScrollAsync(scroll.Wanted); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
    }

    /// <summary>A crashed page is shown again. A message that keeps crashing it isn't, so the view stays empty.</summary>
    void Recover()
    {
        var turn = current;
        Hide();
        current = null;
        if (turn?.Message == null || (turn.Again && Environment.TickCount64 - turn.Born < 10_000)) { turn?.End(); return; }
        Begin(new Turn(turn.Message, turn.Part, turn.Files) { Result = turn.Result, Again = true });
    }

    async Task<string> ReadAsync(string code) => pane.Core == null || Shown == null ? "" : JsonSerializer.Deserialize<string>(await pane.ScriptAsync(code)) ?? "";
    Task<double> ScrollAsync(double offset) => NumberAsync($"(scrollTo({{top:{offset.ToString(CultureInfo.InvariantCulture)},behavior:'instant'}}),document.scrollingElement?.scrollTop??0)");
    async Task<double> NumberAsync(string code) => pane.Core == null || Shown == null ? 0 : JsonSerializer.Deserialize<double?>(await pane.ScriptAsync(code)) ?? 0; // A page that goes at this moment answers null.

    public Task<double> ScrollOffsetAsync() => NumberAsync("document.scrollingElement?.scrollTop??0");
    /// <summary>Restores a position. When pictures are still arriving, the view finishes the move once they have.</summary>
    public async Task ScrollToAsync(double offset)
    {
        if (!double.IsFinite(offset)) return;
        var turn = current;
        double reached = await ScrollAsync(Math.Max(0, offset));
        if (turn != null && ReferenceEquals(current, turn)) turn.Scroll = reached + 1 < offset ? (offset, reached) : null;
    }
    /// <summary>
    /// Lays a light plate behind one picture of the message that is loading or shown. It shows through the clear parts only, so a dark drawing
    /// without a background of its own can be seen on a dark page. The picture itself stays as it is.
    /// </summary>
    /// <param name="part">The id the picture was asked for with.</param>
    public async Task PlateAsync(string part)
    {
        if (current is not { Message: not null } turn || pane.Core == null) return;
        // A rule, not a change to one element: the picture may be asked for before the page has built it. The address holds this turn's token, so the rule fits no other message.
        // The dark rendering marks the pictures that stand on a dark background. On a panel that stayed light there is nothing to rescue.
        string rule = $"img[data-on-dark][src=\"{turn.Parts}{Uri.EscapeDataString(part)}\"]{{background-color:{Plate};box-shadow:0 0 0 4px {Plate};border-radius:3px}}";
        try { await pane.ScriptAsync($"(()=>{{const s=new CSSStyleSheet();s.replaceSync({Pane.Literal(rule)});document.adoptedStyleSheets=[...document.adoptedStyleSheets,s]}})()"); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException) { }
    }
    /// <summary>Soft enough not to glare on a dark page, light enough for black lines.</summary>
    public const string Plate = "#EDEDED";
    public Task<string> VisibleTextAsync() => ReadAsync("document.body?.innerText??''");
    public Task<string> SelectedTextAsync() => ReadAsync("getSelection()?.toString()??''");

    /// <summary>Where the search of the open message stands: the number of the match it is at, from one, and how many there are.</summary>
    public event Action<int, int>? Found;
    /// <summary>Finds text in the shown message and returns the number of matches. Pass next to move on through the same search. Empty text ends it.</summary>
    public async Task<int> FindAsync(string text, bool next, bool back = false)
    {
        if (pane.Core is not { } core || Shown == null) return 0;
        if (string.IsNullOrEmpty(text)) { EndFind(); return 0; }
        // The browser keeps whoever listens to its search until it ends itself, so a closed window has to stop listening.
        if (!ReferenceEquals(told, core.Find)) { Untell(); told = core.Find; told.ActiveMatchIndexChanged += Report; told.MatchCountChanged += Report; }
        if (next && finding == text) { if (back) core.Find.FindPrevious(); else core.Find.FindNext(); return core.Find.MatchCount; }
        if (current is { Sought: true }) EndFind();
        var turn = current; int mine = ++search;
        var options = core.Environment.CreateFindOptions();
        options.FindTerm = text;
        options.SuppressDefaultFindDialog = options.ShouldHighlightAllMatches = true;
        searching = true;
        await core.Find.StartAsync(options).LetGo().WaitAsync(pane.Life);
        // Ended while it was starting: the browser would otherwise go on marking.
        if (mine != search) { if (!searching) Stop(core); return 0; }
        if (!ReferenceEquals(current, turn)) return 0;
        finding = text; Report(null, null);
        return core.Find.MatchCount;
    }

    /// <summary>Marks what a mail search looked for in the shown message and goes to the place where it stands closest together.</summary>
    /// <param name="patterns">Regular expressions over the folded text of the message, each from the beginning of a word.</param>
    /// <param name="jump">Whether the page moves to the first match. The marks alone leave it where it is.</param>
    /// <returns>The number of the match the page is at, from one, and how many there are.</returns>
    public async Task<(int At, int Of)> SeekAsync(IReadOnlyList<string> patterns, bool jump)
    {
        if (current is not { } turn || Shown == null) return default;
        EndFind(); turn.Sought = true;
        return await SeekAsync($"{Pane.Literal(patterns)},0,{(jump ? "true" : "false")}");
    }
    /// <summary>Goes to the next of these words, or to the one before.</summary>
    public Task<(int At, int Of)> SeekOnAsync(bool back) => SeekAsync(back ? "null,3" : "null,2");
    async Task<(int At, int Of)> SeekAsync(string how)
    {
        if (pane.Core == null || Shown == null) return default;
        try { return JsonSerializer.Deserialize<int[]>(await pane.ScriptAsync($"{Seek.Script}({how})")) is [var at, var of] ? (at, of) : default; }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException or JsonException) { return default; }
    }
    /// <summary>Pictures push the text down as they arrive, and a long message comes in pieces.</summary>
    async void SeekAgain(Turn turn)
    {
        if (!turn.Sought || !ReferenceEquals(current, turn)) return;
        var (at, of) = await SeekAsync("null,1"); if (of > 0 && turn.Sought && ReferenceEquals(current, turn)) Found?.Invoke(at, of);
    }

    int search; bool searching;
    /// <summary>Takes every mark of a search away. The browser goes on searching whatever it shows next until it is told to stop, so this is also done before another message is shown, whoever asks for that.</summary>
    public void EndFind()
    {
        if (current is { Sought: true } turn) { turn.Sought = false; if (Shown != null) _ = SeekAsync("null,4"); }
        finding = null; if (!searching) return;
        searching = false; search++; if (pane.Core is { } core) Stop(core);
    }
    static void Stop(CoreWebView2 core)
    {
        try { core.Find.Stop(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { /* The browser ended, and its marks with it. */ }
    }

    CoreWebView2Find? told;
    void Untell()
    {
        if (told is not { } find) return; told = null;
        try { find.ActiveMatchIndexChanged -= Report; find.MatchCountChanged -= Report; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { /* The browser ended first, and let go by that. */ }
    }
    void Report(object? sender, object? e) { if (finding != null && pane.Core is { } core) Found?.Invoke(core.Find.ActiveMatchIndex, core.Find.MatchCount); }

    /// <summary>Opens the Windows print dialog for the shown message.</summary>
    public Task PrintAsync()
    {
        if (Shown != null) pane.Core?.ShowPrintUI(CoreWebView2PrintDialogKind.System);
        return Task.CompletedTask;
    }

    /// <summary>False when nothing is shown or the file can't be written.</summary>
    public async Task<bool> SavePdfAsync(string path)
    {
        if (pane.Core is not { } core || Shown == null) return false;
        var settings = core.Environment.CreatePrintSettings();
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        try { for (int i = 0; i < 80 && await pane.ScriptAsync("[...document.images].every(i=>i.complete)") == "false"; i++) await Task.Delay(100, pane.Life); } // pictures that are still on their way
        catch (Exception ex) when (ex is COMException or InvalidOperationException or OperationCanceledException) { return false; }
        try { return await core.PrintToPdfAsync(Path.GetFullPath(path), settings).LetGo().WaitAsync(pane.Life); }
        catch (Exception ex) when (ex is COMException or ArgumentException or IOException or NotSupportedException or OperationCanceledException) { return false; }
    }

    public Task CaptureAsync(Stream png) => pane.CaptureAsync(png);

    public void Dispose()
    {
        if (pane.Disposed) return;
        late.Stop();
        Shown = null;
        current?.End();
        current = null;
        Untell(); pane.Dispose();
    }
}
