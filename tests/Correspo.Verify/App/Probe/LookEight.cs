using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>Quick look while developing 1.1.0: writing help in compose, with its menus.</summary>
sealed class LookEight : IChecks
{
    public string Area => "Look eight";
    public int Minimum => 1;
    public int Order => 905;
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "eight-" + theme.ToLowerInvariant(), prefs: p => { p.Theme = theme; p.FoldersOpen = true; });
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"eight-{theme.ToLowerInvariant()}-{n}.png");
            World.Click(main.CommandButton(MailCommand.New)); await World.SettleAsync(1500);
            var view = World.All<ComposeView>(main).First(); view.SubjectBox.Text = "Second round"; view.To.Add([new("Priya Raman", "priya@northline.example")]);
            var core = view.Editor.CoreWebView2!; await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", """{"enabled":true}""");
            async Task Js(string code) => await core.ExecuteScriptAsync(code);
            async Task Type(string text) { foreach (char c in text) { if (c == '\n') { await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", """{"type":"keyDown","key":"Enter","windowsVirtualKeyCode":13,"text":"\r"}"""); continue; } string s = System.Text.Json.JsonSerializer.Serialize(c.ToString()); await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $$"""{"type":"keyDown","key":{{s}},"text":{{s}}}"""); } }
            await Js("editor.focus()"); await Type("hi team,\nteh second round took a hour longer then we planned. what is left:\n1) covers\nprints\n"); await Type("\n- one more thing \n\n\nplease ask @"); await Task.Delay(700); await World.SettleAsync(400);
            await World.ShotAsync(main, Shot("mention")); await Js("editor.blur()"); await Task.Delay(200); await World.ShotAsync(main, Shot("text"));
            EditorMenu Menu(string word, string slip = "", string put = "", int number = 0, bool above = false) => new(new(60, 60), slip.Length == 0 && number == 0, slip.Length == 0 && number == 0 ? ["mistake", "mistaken"] : [], word, "", slip, put, true, false, number, above, false, false);
            // Counted without the lines, and without what is offered only while this PC has a picture in its clipboard.
            async Task Picture(EditorMenu menu, string name, int lit, bool under = false)
            {
                view.Editor.DrawMenu!(menu); await World.SettleAsync(350); var shown = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).Last(m => m.IsOpen); var open = under ? shown.Items.OfType<MenuItem>().First(i => i.HasItems) : null; if (lit >= 0) typeof(MenuItem).GetProperty("IsHighlighted")!.GetSetMethod(true)!.Invoke(shown.Items.OfType<MenuItem>().Where(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) != "Text.PasteFile").ElementAt(lit), [true]);
                if (open != null) open.IsSubmenuOpen = true; await World.SettleAsync(350); Draw(shown, Shot(name));
                if (open?.Items[0] is MenuItem first) { DependencyObject top = first; while (System.Windows.Media.VisualTreeHelper.GetParent(top) is { } up) top = up; Draw((FrameworkElement)top, Shot(name + "-sub")); }
                shown.IsOpen = false; await World.SettleAsync(150);
            }
            await Picture(Menu("important"), "menu-word", 3, under: true); await Picture(Menu("a", "a", "an"), "menu-slip", 0); await Picture(Menu("covers", number: 2, above: true), "menu-list", 5);
            var state = new EditorState(Numbering: true, BulletStyle: "decimal)", Number: 2, ListAbove: true);
            await LookSix.MenuAsync(view.Editor, TextMenus.Numbers(state, (_, _) => { }, main), Shot("numbers")); await LookSix.MenuAsync(view.Editor, TextMenus.Bullets(new(Bullets: true, BulletStyle: "dash"), (_, _) => { }, main), Shot("bullets"));
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static void Draw(FrameworkElement what, string file)
    {
        const double scale = 1.5; var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(what.ActualWidth * scale), (int)Math.Ceiling(what.ActualHeight * scale), 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32); b.Render(what);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var to = File.Create(file); png.Save(to);
    }
}
