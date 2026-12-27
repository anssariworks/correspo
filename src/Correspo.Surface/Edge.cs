using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace Correspo.Surface;

/// <summary>
/// The scroll bar of a page. It is the application's own, standing beside the page, because nothing can be drawn over a browser and its own bar looks like nothing else in the window.
/// The page tells where it is, and a move of the bar scrolls the page.
/// </summary>
sealed class Edge
{
    /// <summary>What the bar takes from the right side of the page.</summary>
    public const double Width = 14;
    const string Name = "correspoEdge";
    /// <summary>Runs in a world of its own beside the message, which can neither see it nor call it. A message has no script at all.</summary>
    const string Script = """
        (() => {
          const send = () => { const e = document.scrollingElement; if (e) correspoEdge(JSON.stringify([e.scrollTop, e.scrollHeight, visualViewport.height])); };
          addEventListener('scroll', send, { passive: true });
          addEventListener('resize', send);
          addEventListener('load', send, true);
          let near = 0;
          addEventListener('pointermove', () => { const now = performance.now(); if (now - near > 250) { near = now; correspoEdge('near'); } }, { passive: true });
          const grown = new ResizeObserver(send), watch = () => { for (const e of [document.documentElement, document.body, document.getElementById('editor')]) if (e) grown.observe(e); };
          if (document.readyState === 'loading') addEventListener('DOMContentLoaded', watch); else watch();
        })()
        """;

    readonly ScrollViewer view = new() { Width = Width, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly Border page = new() { Background = Brushes.Transparent };
    readonly Action<double> go;
    double ratio = 1, told;

    /// <param name="go">Scrolls the page to this offset, in its own pixels.</param>
    public Edge(Action<double> go)
    {
        this.go = go; view.Content = page; KeyboardNavigation.SetIsTabStop(view, false);
        view.ScrollChanged += (_, e) =>
        {
            // A change the page reported itself comes back here, rounded to the pixels of the screen.
            if (e.VerticalChange == 0 || Math.Abs(view.VerticalOffset - told) < 1) return;
            told = view.VerticalOffset; this.go(told / ratio);
        };
    }
    public FrameworkElement View => view;

    public async Task WatchAsync(CoreWebView2 core)
    {
        core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var data = JsonDocument.Parse(e.ParameterObjectAsJson);
            if (data.RootElement.GetProperty("name").GetString() == Name) Hear(data.RootElement.GetProperty("payload").GetString() ?? "");
        };
        await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Runtime.addBinding", Pane.Literal(new { name = Name, executionContextName = Name }));
        await core.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument", Pane.Literal(new { source = Script, worldName = Name }));
    }

    void Hear(string said)
    {
        if (said == "near")
        {
            // The pointer over the page counts as the pointer over the content of any other scrolling part: the bar shows, and fades once it rests.
            view.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseMoveEvent });
            return;
        }
        var now = JsonSerializer.Deserialize<double[]>(said);
        if (now is [var top, var whole, var seen]) Tell(top, whole, seen);
    }

    void Tell(double top, double whole, double seen)
    {
        if (seen <= 0 || view.ActualHeight <= 0) return;
        ratio = view.ActualHeight / seen;
        page.Height = whole > seen + 1 ? whole * ratio : 0;
        if (view.IsMouseCaptureWithin) return; // the hand on the bar leads
        told = top * ratio; view.ScrollToVerticalOffset(told);
    }

    /// <summary>Nothing is shown, so there is nothing to scroll.</summary>
    public void Rest() { told = 0; page.Height = 0; }
}
