using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Surface;

namespace Correspo.Verify;

public sealed class SurfaceReaderChecks : IChecks
{
    public string Area => "Reader surface";
    public int Minimum => 60;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    internal static readonly Func<string, CancellationToken, Task<(byte[], string)?>> none = (_, _) => Task.FromResult<(byte[], string)?>(null);
    internal static MessageKey Key(string id) => new("maya@correspo.example", id);
    internal static RenderedMessage Message(string id, string body, string head = "", string background = "#FFFFFF", string foreground = "#1B1B1B") => new(Key(id),
        $"<!DOCTYPE html><html><head><meta charset=\"utf-8\">{head}</head><body style=\"margin:16px;background:{background};color:{foreground};font:14px 'Segoe UI'\">{body}</body></html>", 0, []);

    public async Task RunAsync(Suite suite)
    {
        await Runtime(suite);
        using var host = new SurfaceHost(suite.Folder("reader-surface"));
        await host.WarmAsync();
        suite.Equal(null, host.Problem, "The shared browser environment starts without a problem");

        var view = new MailReaderView(host);
        using var stage = new SurfaceStage(view);
        await Showing(suite, stage, view);
        await Lifecycle(suite, stage, view);
        await Rapid(suite, stage, view);
        await Reading(suite, stage, view);
        await Links(suite, stage, view);
        await LateLinks(suite, stage, view);
        await Hostile(suite, stage, view);
        await Keys(suite, stage, view);
        suite.Untested("Printing opens the Windows print dialog", "A system dialog can't be driven here without taking over the keyboard");
        await Crash(suite, stage, view);
        await Evidence(suite, view);

        var last = new MailReaderView(host);
        var closing = new SurfaceStage(last, 300, 200, 820);
        var pending = last.ShowAsync(Message("closing", "Never seen"), none, default);
        closing.Dispose();
        suite.Equal(false, await pending.WaitAsync(TimeSpan.FromSeconds(5 * Suite.Patience)), "Closing the view ends a request that was still starting");
        suite.Equal(false, await last.ShowAsync(Message("closed", "Never seen"), none, default), "A closed view refuses new messages without throwing");
    }

    static async Task Runtime(Suite suite)
    {
        const string name = "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER";
        var before = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, suite.Folder("no-runtime"));
            using var host = new SurfaceHost(suite.Folder("missing-runtime"));
            await host.WarmAsync();
            suite.Check(host.Problem?.Contains("WebView2 Runtime") == true, "A missing browser runtime is named in plain words", host.Problem);
            var view = new MailReaderView(host);
            using var stage = new SurfaceStage(view, 420, 260);
            suite.Equal(false, await view.ShowAsync(Message("a", "x"), none, default).WaitAsync(TimeSpan.FromSeconds(10 * Suite.Patience)), "Without a runtime, showing a message reports false instead of hanging");
            suite.Equal(host.Problem, view.Children.OfType<System.Windows.Controls.TextBlock>().SingleOrDefault()?.Text, "Without a runtime, the pane itself explains why it is empty");
        }
        finally { Environment.SetEnvironmentVariable(name, before); }

        var blocked = Path.Combine(suite.Folder("blocked"), "file");
        await File.WriteAllTextAsync(blocked, "in the way");
        using var unusable = new SurfaceHost(blocked);
        await unusable.WarmAsync();
        suite.Check(unusable.Problem?.Contains("data folder") == true, "An unusable data folder is reported, not thrown", unusable.Problem);
    }

    static async Task Showing(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        suite.Equal(null, view.Shown, "Nothing counts as shown before the first message");
        const string words = "Cove Energy | AR26 | Design route 03";
        suite.Equal(true, await view.ShowAsync(Message("first", $"<p>{words}</p><p dir=\"rtl\">مراجعة النسخة العربية، الفصل المالي</p>"), none, default), "The first message reports that it is on screen");
        suite.Equal(Key("first"), view.Shown, "Shown names exactly that message");
        suite.Equal(words + "\n\nمراجعة النسخة العربية، الفصل المالي", (await view.VisibleTextAsync()).Trim().ReplaceLineEndings("\n"), "English and Arabic text arrive unchanged");

        var asked = new List<string>();
        var red = SurfaceStage.Png(64, 48, Colors.Red);
        await view.ShowAsync(Message("parts", $"<img id=\"a\" src=\"{RenderedMessage.PartPrefix}{Uri.EscapeDataString("logo 1/شعار@x")}\"><img id=\"b\" src=\"{RenderedMessage.PartPrefix}page\"><img id=\"c\" src=\"{RenderedMessage.PartPrefix}gone\">"),
            (id, _) => { lock (asked) asked.Add(id); return Task.FromResult<(byte[], string)?>(id == "gone" ? null : (red, id == "page" ? "text/html" : "image/png")); }, default);
        for (int i = 0; i < 100 && !await stage.JsAsync<bool>("[...document.images].every(i=>i.complete)"); i++) await Task.Delay(20);
        suite.Check(asked.Contains("logo 1/شعار@x"), "A part is requested by its exact attachment id", string.Join(", ", asked));
        suite.Equal("64x48", await stage.JsAsync<string>("a.naturalWidth+'x'+a.naturalHeight"), "An inline image is drawn from the caller's bytes");
        suite.Equal("64,0", await stage.JsAsync<string>("b.naturalWidth+','+c.naturalWidth"), "A picture whose sender mislabelled it is still drawn, and a missing part stays empty");
    }

    static async Task Lifecycle(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        await view.ShowAsync(Message("base", "Base"), none, default);
        using var early = new CancellationTokenSource();
        early.Cancel();
        suite.Equal(false, await view.ShowAsync(Message("never", "Never"), none, early.Token), "A request cancelled beforehand isn't shown");
        suite.Equal("Base", await view.VisibleTextAsync(), "and it leaves the message on screen alone");

        using var midway = new CancellationTokenSource();
        var show = view.ShowAsync(Message("midway", "Midway"), none, midway.Token);
        midway.Cancel();
        suite.Equal(false, await show, "A request cancelled on the way reports false");
        await suite.Until(() => view.Shown == null, "the old message to be hidden");
        await Task.Delay(150);
        suite.Equal("null True", $"{view.Shown?.Id ?? "null"} {Parked(stage)}", "After a cancelled switch the old message is hidden, not left under a new header");

        var older = view.ShowAsync(Message("older", "Older"), none, default);
        var newer = view.ShowAsync(Message("newer", "Newer"), none, default);
        suite.Equal("False True newer", $"{await older} {await newer} {view.Shown?.Id}", "The newest of two requests wins and the other reports false");

        // Large enough that the browser needs well over 80 ms.
        var heavy = new StringBuilder();
        for (int i = 0; i < 24000; i++) heavy.Append("<table><tr><td>").Append(i).Append("</td><td>AR26 ledger</td></tr></table>");
        var slow = view.ShowAsync(Message("heavy", heavy.ToString()), none, default);
        var clock = Stopwatch.StartNew();
        double hidden = 0;
        while (!slow.IsCompleted) { if (hidden == 0 && Parked(stage)) hidden = clock.Elapsed.TotalMilliseconds; await Task.Delay(4); }
        suite.Check(await slow && hidden > 40 && (hidden < 130 || hidden * 4 < clock.ElapsedMilliseconds), "While a large message loads, the previous one is hidden after about 80 ms", $"hidden after {hidden:N0} ms, shown after {clock.ElapsedMilliseconds} ms");
        suite.Equal(false, Parked(stage), "The large message is brought back into view once it is painted");
        suite.Metric("message with 24,000 tables", $"{clock.ElapsedMilliseconds} ms");

        var letters = new string('م', 3_000_000);
        suite.Equal(true, await view.ShowAsync(Message("long", $"<p>{letters}</p>"), none, default), "A 6 MB message opens");
        suite.Equal(3_000_000, (await view.VisibleTextAsync()).Trim().Length, "and none of its text is lost");

        view.Clear();
        suite.Equal("null True", $"{view.Shown?.Id ?? "null"} {Parked(stage)}", "Clear empties the reader at once");
        suite.Equal("", await view.VisibleTextAsync(), "A cleared reader has no text to read back");
        await Task.Delay(150);
        suite.Equal(0, await stage.JsAsync<int>("document.body.childNodes.length"), "A cleared reader drops the old document from memory");
        suite.Equal(true, await view.ShowAsync(Message("again", "Again"), none, default) && !Parked(stage), "The reader shows messages again after Clear");
    }
    static bool Parked(SurfaceStage stage) => stage.Browser.Margin.Left < -1000;

    static async Task Rapid(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        // Every message has its own text and an image whose width is its number. Parts answer late and out of order.
        var random = new Random(26);
        int requested = -1, newest = 0, wrongText = 0, wrongImage = 0, overdue = 0, samples = 0, claims = 0;
        var since = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();
        async Task Watch()
        {
            while (!stop.IsCancellationRequested)
            {
                int asked = requested;
                var shown = view.Shown;
                bool visible = !Parked(stage);
                var waited = since.ElapsedMilliseconds;
                var page = await stage.JsAsync<string>("(document.body?.dataset.id??'')+'|'+[...document.images].map(i=>i.naturalWidth).join()");
                if (view.Shown != shown || requested != asked) continue; // changed while asking, so the two can't be compared
                samples++;
                var parts = page.Split('|');
                if (shown is { } key && key.Id != "r" + parts[0]) wrongText++;
                if (parts[0] != "" && parts[1] is not ("" or "0") && parts[1] != (int.Parse(parts[0]) + 10).ToString()) wrongImage++;
                if (visible && asked >= 0 && parts[0] != asked.ToString() && waited > 130) overdue++;
                await Task.Delay(3);
            }
        }
        var watching = Watch();
        var results = new List<Task<bool>>();
        // A slow PC answers fewer questions in between, so it goes on until there are enough to say something.
        for (int i = 0; i < 60 || i < 600 && (samples <= 60 || claims <= 5); i++)
        {
            int n = i, delay = random.Next(0, 160); newest = i;
            var message = new RenderedMessage(Key("r" + n), $"<!DOCTYPE html><body data-id=\"{n}\"><p>Reply {n}</p><img src=\"{RenderedMessage.PartPrefix}logo\"></body>", 0, []);
            requested = n;
            since.Restart();
            // Every request uses the same part id, as real mail does with image001.png.
            results.Add(view.ShowAsync(message, async (_, cancel) => { await Task.Delay(delay, cancel); return (SurfaceStage.Png(n + 10, 5, Colors.Green), "image/png"); }, default));
            await Task.Delay(random.Next(0, 180));
            if (results[^1] is { IsCompletedSuccessfully: true, Result: true }) { claims++; if (view.Shown != Key("r" + n)) wrongText++; }
        }
        var outcomes = await Task.WhenAll(results);
        await Task.Delay(300);
        stop.Cancel();
        await watching;
        suite.Check(outcomes[^1] && view.Shown == Key("r" + newest), "After 60 rapid switches the last message is the one shown", $"{view.Shown}");
        suite.Check(wrongText == 0 && samples > 60 && claims > 5, "Shown never names a message other than the one in the page", $"{wrongText} wrong of {samples} samples, {claims} completed switches");
        suite.Check(wrongImage == 0, "No message ever holds another message's image", $"{wrongImage} wrong of {samples}");
        suite.Check(overdue == 0, "No old body stays visible more than a moment after a newer request", $"{overdue} of {samples}");
        suite.Equal(newest + 10, await stage.JsAsync<int>("document.images[0].naturalWidth"), "The last message ends with its own image");

        var stale = Regex.Match(await stage.JsAsync<string>("document.images[0].src"), "[0-9a-f]{32}").Value;
        await view.ShowAsync(new RenderedMessage(Key("after"), "<!DOCTYPE html><body>After</body>", 0, []), (_, _) => Task.FromResult<(byte[], string)?>((SurfaceStage.Png(7, 7, Colors.Red), "image/png")), default);
        await stage.Core.ExecuteScriptAsync($"window.probe=new Image();probe.src='{RenderedMessage.Origin}/{stale}/part/logo'");
        for (int i = 0; i < 50 && !await stage.JsAsync<bool>("probe.complete"); i++) await Task.Delay(10);
        suite.Equal("True 0", $"{await stage.JsAsync<bool>("probe.complete")} {await stage.JsAsync<int>("probe.naturalWidth")}", "An address from an earlier message is refused");
    }

    static async Task Reading(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        var body = string.Concat(Enumerable.Range(1, 200).Select(i => $"<p>Paragraph {i} approval</p>"));
        await view.ShowAsync(Message("tall", body), none, default);
        await view.ScrollToAsync(1234);
        double offset = await view.ScrollOffsetAsync();
        await view.ShowAsync(Message("other", "Short"), none, default);
        suite.Equal(0d, await view.ScrollOffsetAsync(), "Another message starts at its top");
        await view.ShowAsync(Message("tall", body), none, default);
        await view.ScrollToAsync(offset);
        suite.Check(Math.Abs(offset - 1234) < 1 && Math.Abs(await view.ScrollOffsetAsync() - 1234) < 1, "A message returns to the exact scroll position it was left at", $"{offset}");

        // The bar beside the page is the application's own. It follows the page, and the page follows it.
        var bar = ((System.Windows.Controls.Grid)view).Children.OfType<System.Windows.Controls.ScrollViewer>().Single(); double whole = await stage.JsAsync<double>("document.scrollingElement.scrollHeight"), seen = await stage.JsAsync<double>("innerHeight");
        for (int i = 0; i < 60 && Math.Abs(bar.VerticalOffset - 1234) > 2; i++) await Task.Delay(20);
        // Shares, because on a screen at 150% the page can be a fraction of a unit taller than the room it is shown in.
        suite.Check(Math.Abs(bar.VerticalOffset / bar.ExtentHeight - 1234 / whole) < 0.0005 && Math.Abs(bar.ViewportHeight / bar.ExtentHeight - seen / whole) < 0.0005, "The scroll bar beside the page stands where the page is", $"bar {bar.VerticalOffset} of {bar.ExtentHeight}, page {await view.ScrollOffsetAsync()} of {whole}, seen {bar.ViewportHeight} and {seen}");
        bar.ScrollToVerticalOffset(2000); double there = 2000 / bar.ExtentHeight * whole; for (int i = 0; i < 60 && Math.Abs(await view.ScrollOffsetAsync() - there) > 1.5; i++) await Task.Delay(20);
        suite.Check(Math.Abs(await view.ScrollOffsetAsync() - there) <= 1.5, "Moving that bar scrolls the page", $"{await view.ScrollOffsetAsync()}");
        suite.Equal("none 0", await stage.JsAsync<string>("getComputedStyle(document.documentElement).overscrollBehaviorY+' '+(innerWidth-document.documentElement.clientWidth)"), "The page has no upright bar of its own and doesn't bounce at its ends");

        // The arrow that leads back to the top. It stands in the page, because nothing can be laid over a page, but not in the message.
        const string under = "(() => { const e = document.elementFromPoint(innerWidth - 38, innerHeight - 38); return e?.localName === 'correspo-up' })()"; async Task<bool> Arrow(bool there) { for (int i = 0; i < 50; i++) { if (await stage.JsAsync<bool>(under) == there) return true; await Task.Delay(20); } return false; }
        await view.ShowAsync(Message("short way", body), none, default); suite.Check(await Arrow(false) && await stage.JsAsync<bool>("document.querySelector('correspo-up') === null"), "A message at its top has no arrow, and none was made");
        await view.ScrollToAsync(80); suite.Check(await Arrow(false), "nor a little further down"); await view.ScrollToAsync(1600); suite.Check(await Arrow(true), "Further down an arrow stands at the bottom right"); await Task.Delay(180);
        suite.Check(!(await view.VisibleTextAsync()).Contains("top", StringComparison.OrdinalIgnoreCase) && await stage.JsAsync<bool>("document.querySelector('correspo-up').shadowRoot === null && !document.body.contains(document.querySelector('correspo-up'))"), "It is no part of the message, and a message can't reach into it");
        await stage.ClickAsync(await stage.JsAsync<double>("innerWidth - 38"), await stage.JsAsync<double>("innerHeight - 38")); suite.Check(await Arrow(false) && await view.ScrollOffsetAsync() == 0, "A click on it goes to the top at once, and it is gone");

        await view.ShowAsync(Message("pictures", $"<p>Top</p><img src=\"{RenderedMessage.PartPrefix}tall\"><p>End</p>"),
            async (_, cancel) => { await Task.Delay(250, cancel); return (SurfaceStage.Png(20, 3000, Colors.Teal), "image/png"); }, default);
        await view.ScrollToAsync(1500);
        for (int i = 0; i < 80 && await view.ScrollOffsetAsync() < 1499; i++) await Task.Delay(20);
        suite.Check(Math.Abs(await view.ScrollOffsetAsync() - 1500) < 1, "A position below pictures that are still loading is restored once they arrive", $"{await view.ScrollOffsetAsync()}");

        await view.ShowAsync(Message("find", "<p>Approval, then approval again. الموافقة</p><p>Nothing else</p>"), none, default);
        suite.Equal("2 2 1 0", $"{await view.FindAsync("approval", false)} {await view.FindAsync("approval", true)} {await view.FindAsync("الموافقة", false)} {await view.FindAsync("missing", false)}", "Find counts matches in English and Arabic, and none where there are none");
        suite.Equal(0, await view.FindAsync("", false), "Empty text ends the search");
        await stage.Core.ExecuteScriptAsync("getSelection().selectAllChildren(document.querySelectorAll('p')[1])");
        suite.Equal("Nothing else", await view.SelectedTextAsync(), "Selected text is exactly what is selected");

        view.Zoom = 1.5;
        await view.ShowAsync(Message("zoomed", "Zoomed"), none, default);
        await Task.Delay(60);
        suite.Equal("1.5 1.5", FormattableString.Invariant($"{view.Zoom} {stage.Browser.ZoomFactor}"), "Zoom carries over to the next message");
        view.Zoom = 1;

        await view.ShowAsync(Message("paper", "<h1>Design route 03</h1>"), none, default);
        var path = Path.Combine(suite.Folder("pdf"), "مراجعة.pdf");
        suite.Check(await view.SavePdfAsync(path) && Encoding.ASCII.GetString(await File.ReadAllBytesAsync(path), 0, 5) == "%PDF-", "A message is saved as a real PDF under an Arabic file name");
        suite.Equal(false, await view.SavePdfAsync(Path.Combine(suite.Folder("pdf"), "no", "such", "folder", "x.pdf")), "A PDF that can't be written reports false");
    }

    static async Task Links(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        var followed = new List<string>();
        void Follow(Uri uri) => followed.Add(uri.AbsoluteUri);
        view.LinkActivated += Follow;
        await view.ShowAsync(Message("links", """
            <p><a id="web" href="https://www.correspo.example/ar26?a=1&amp;b=2">Web</a></p><p><a id="tab" target="_blank" href="http://proofs.example/3">New tab</a></p>
            <p><a id="mail" href="mailto:lina@meridian.example?subject=AR26">Mail</a></p><p><a id="js" href="javascript:document.title='ran'">Script</a></p>
            <p><a id="file" href="file:///C:/Windows/win.ini">File</a></p><p><a id="app" href="ms-settings:privacy">App</a></p><p><a id="self" href="/part/x">Relative</a></p>
            <p><a id="jump" href="#end">Jump</a></p><div style="height:3000px"></div><p id="end">End</p>
            """), none, default);
        await stage.FocusAsync();
        foreach (var id in new[] { "web", "tab", "mail" }) { await stage.ClickAsync("#" + id); await Task.Delay(120); }
        suite.Equal("https://www.correspo.example/ar26?a=1&b=2 http://proofs.example/3 mailto:lina@meridian.example?subject=AR26", string.Join(' ', followed), "Web, new-window and mail links are handed to the application once each");
        followed.Clear();
        foreach (var id in new[] { "js", "file", "app", "self" }) { await stage.ClickAsync("#" + id); await Task.Delay(120); }
        suite.Equal("|", string.Join(' ', followed) + "|" + await stage.JsAsync<string>("document.title"), "Script, file, application and relative links do nothing at all");
        suite.Equal(Key("links"), view.Shown, "Following links never replaces the message");
        await stage.ClickAsync("#jump");
        await Task.Delay(100);
        suite.Check(await view.ScrollOffsetAsync() > 1000, "A link inside the message scrolls to its target");

        var at = new List<System.Windows.Point>();
        view.ContextRequested += at.Add;
        await stage.ClickAsync(200, 120, "right");
        await Task.Delay(250);
        suite.Check(at is [{ X: > 199 and < 201, Y: > 119 and < 121 }], "A right-click asks for the application's own menu at that point", string.Join(' ', at));
        view.LinkActivated -= Follow;
    }

    static async Task Hostile(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        using var trap = new SurfaceTrap();
        using (var probe = new System.Net.Sockets.TcpClient()) await probe.ConnectAsync("127.0.0.1", trap.Port);
        await suite.Until(() => trap.Count == 1, "the listener to notice a connection");
        int followed = 0;
        void Follow(Uri uri) => followed++;
        view.LinkActivated += Follow;
        suite.Equal(true, await view.ShowAsync(new RenderedMessage(Key("hostile"), trap.Hostile, 0, []), none, default), "An unsanitised hostile message is still readable");
        await Task.Delay(1500);
        suite.Equal(1, trap.Count, "Images, fonts, frames, prefetch, refresh, media, sockets and script make no connection");
        suite.Equal("x", await stage.JsAsync<string>("document.title"), "Script in a message never runs");
        suite.Equal("0 hostile", $"{followed} {view.Shown?.Id}", "A refresh neither navigates nor opens a link by itself");
        await stage.FocusAsync();
        await stage.Core.ExecuteScriptAsync("send.scrollIntoView()");
        await stage.ClickAsync("#send");
        await stage.Core.ExecuteScriptAsync("document.getElementById('ping').scrollIntoView()");
        await stage.ClickAsync("#ping");
        await Task.Delay(700);
        suite.Equal("1 1", $"{trap.Count} {followed}", "A submitted form and a tracking ping send nothing, and the visible link still works");
        view.LinkActivated -= Follow;
    }

    static async Task Keys(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        await view.ShowAsync(Message("keys", "Keys"), none, default);
        var keys = new List<string>();
        void Seen(object? s, SurfaceKeyEventArgs e) { keys.Add($"{e.Modifiers}+{e.Key}"); e.Handled = true; }
        view.SurfaceKey += Seen;
        await stage.PostKeyAsync(0x1B);
        await stage.PostKeyAsync(0x28); // Down
        bool reply = stage.Chord(System.Windows.Input.Key.R, System.Windows.Input.Key.LeftCtrl), copy = stage.Chord(System.Windows.Input.Key.C, System.Windows.Input.Key.LeftCtrl);
        stage.Chord(System.Windows.Input.Key.R, System.Windows.Input.Key.LeftCtrl, System.Windows.Input.Key.LeftShift);
        view.SurfaceKey -= Seen;
        suite.Equal("None+Escape, Control+R, Control, Shift+R", string.Join(", ", keys), "Escape, Reply and Reply All reach the application from the reader, copying and scrolling don't");
        suite.Equal("True False", $"{reply} {copy}", "A key the application handled stops there, and the rest goes on to the page");
        suite.Equal(0, stage.Escaped.Count, "Keys pressed in the reader aren't replayed to the window");
    }

    static async Task LateLinks(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        await view.ShowAsync(Message("late", string.Concat(Enumerable.Repeat("<table><tr><td>Row</td></tr></table>", 24000)) + "<a id=\"last\" href=\"https://proofs.example/last\">Last</a>"), none, default);
        for (int i = 0; i < 200 && await stage.JsAsync<string>("document.readyState") != "complete"; i++) await Task.Delay(15);
        await Task.Delay(50);
        suite.Equal("_blank", await stage.JsAsync<string>("document.getElementById('last').target"), "A link at the end of a message that was painted before it had all arrived works too");
    }
    static async Task Crash(Suite suite, SurfaceStage stage, MailReaderView view)
    {
        await view.ShowAsync(Message("crash", "Survives"), none, default);
        _ = stage.CdpAsync("Page.crash").ContinueWith(t => t.Exception);
        await suite.Until(() => view.Shown == null, "the crash to be noticed");
        await suite.Until(() => view.Shown == Key("crash"), "the message to return");
        suite.Equal("Survives", await view.VisibleTextAsync(), "A crashed page is replaced and shows the same message again");
        await view.ShowAsync(Message("crash", "Survives"), none, default);
        _ = stage.CdpAsync("Browser.crash").ContinueWith(t => t.Exception);
        await suite.Until(() => view.Shown == null, "the browser to stop", 15);
        await suite.Until(() => view.Shown == Key("crash"), "the browser to return", 20);
        suite.Equal("Survives", await view.VisibleTextAsync(), "Even a crash of the whole browser recovers without the application's help");
    }

    static async Task Evidence(Suite suite, MailReaderView view)
    {
        await view.ShowAsync(Message("evidence", $$"""
            <p style="margin:0 0 10px">Dear Lina,</p>
            <p style="margin:0 0 10px">Route 03 is approved. Please use <b>version 7</b> of the proof, and see <a href="https://proofs.example/3" style="color:#0B63B6">the comments</a>.</p>
            <p dir="rtl" style="margin:0 0 10px;text-align:right">تمت الموافقة على الفصل المالي في تقرير AR26، مع تعديل الجدول رقم 4.</p>
            <table style="border-collapse:collapse;margin-bottom:12px" cellpadding="6"><tr style="background:#DCE9F7"><th style="border:1px solid #8FA9C4">Item</th><th style="border:1px solid #8FA9C4">2025</th><th style="border:1px solid #8FA9C4">2026</th></tr>
            <tr><td style="border:1px solid #8FA9C4">Revenue</td><td style="border:1px solid #8FA9C4" colspan="2">Restated</td></tr><tr><td style="border:1px solid #8FA9C4">Net profit</td><td style="border:1px solid #8FA9C4">41.2</td><td style="border:1px solid #8FA9C4">47.9</td></tr></table>
            <table cellpadding="0" cellspacing="0"><tr><td style="padding-right:12px"><img src="{{RenderedMessage.PartPrefix}}logo" width="56" height="56"></td><td style="width:3px;background:linear-gradient(#6A3FA0,#1C7ED6)"></td>
            <td style="padding-left:12px;font:13px 'Segoe UI'"><b>Maya Haddad</b><br>Editorial Lead, Northwind Reports<br><i style="color:#6A3FA0">Clear words, exact numbers.</i></td></tr></table>
            """), (_, _) => Task.FromResult<(byte[], string)?>((SurfaceStage.Png(56, 56, Color.FromRgb(0x6A, 0x3F, 0xA0)), "image/png")), default);
        await Task.Delay(200);
        Directory.CreateDirectory(suite.Evidence);
        var path = Path.Combine(suite.Evidence, "reader.png");
        using (var png = File.Create(path)) await view.CaptureAsync(png);
        using var saved = File.OpenRead(path);
        var frame = BitmapDecoder.Create(saved, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        double scale = VisualTreeHelper.GetDpi(view).DpiScaleX;
        suite.Check(Math.Abs(frame.PixelWidth - ((System.Windows.Controls.Grid)view).Children.OfType<Microsoft.Web.WebView2.Wpf.WebView2>().Single().ActualWidth * scale) <= 2, "A capture is a PNG at the page's real size", $"{frame.PixelWidth}x{frame.PixelHeight} at {scale:P0}");
    }
}

/// <summary>How fast an email is on screen. It runs alone, because beside another area it would measure that one as well.</summary>
public sealed class SurfaceReaderSpeed : IChecks
{
    public string Area => "Reader surface performance";
    public int Minimum => 1;
    public int Order => 90;

    public async Task RunAsync(Suite suite)
    {
        using var host = new SurfaceHost(suite.Folder("reader-speed")); await host.WarmAsync(); var view = new MailReaderView(host); using var stage = new SurfaceStage(view);
        await view.ShowAsync(SurfaceReaderChecks.Message("first", "Hello"), SurfaceReaderChecks.none, default); await Timing(suite, view);
    }

    static async Task Timing(Suite suite, MailReaderView view)
    {
        view.Surround = Colors.White;
        var body = string.Concat(Enumerable.Range(1, 40).Select(i => $"<p style=\"margin:0\">Line {i} of an ordinary reply about the AR26 proof.</p>"));
        var times = new List<double>();
        for (int i = 0; i < 60; i++)
        {
            var clock = Stopwatch.StartNew();
            if (await view.ShowAsync(SurfaceReaderChecks.Message("t" + i, body), SurfaceReaderChecks.none, default)) times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        double median = times[times.Count / 2], p95 = times[(int)(times.Count * 0.95)];
        suite.Metric("message switch until painted", $"median {median:N0} ms, p95 {p95:N0} ms");
        suite.Check(times.Count == 60 && median < 150 && p95 < 300, "Ordinary messages are painted quickly", $"median {median:N0} ms, p95 {p95:N0} ms");
    }
}
