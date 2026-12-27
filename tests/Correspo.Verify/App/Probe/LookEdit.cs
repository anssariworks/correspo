using System.Text.Json;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>Quick look while developing 0.5.0: the handles of a table and a picture, driven by the pointer of the page.</summary>
sealed class LookEdit : IChecks
{
    public string Area => "Look edit";
    public int Minimum => 1;
    public int Order => 903;
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            await using var w = await World.OpenAsync(suite, "edit-" + theme.ToLowerInvariant(), prefs: p => p.Theme = theme);
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"edit-{theme.ToLowerInvariant()}-{n}.png");
            World.Click(main.CommandButton(MailCommand.New)); await World.SettleAsync(1200);
            var view = World.All<ComposeView>(main).First(); await World.UntilAsync(() => view.Ready, "the page to write on", 20); var core = view.Editor.CoreWebView2!;
            Task<string> Js(string code) => core.ExecuteScriptAsync(code);
            async Task Mouse(string type, double x, double y, int buttons = 0, int clicks = 0) => await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = buttons > 0 || clicks > 0 ? "left" : "none", buttons, clickCount = clicks }));
            async Task<double[]> Box(string selector) => JsonSerializer.Deserialize<double[]>(await Js($"(()=>{{const b=document.querySelector('{selector}').getBoundingClientRect();return[b.left,b.top,b.right,b.bottom]}})()"))!;
            await view.Editor.InsertHtmlAsync("<div style=\"font-family:Aptos;font-size:12pt\">The figures for the second round are below.</div>"); await view.Editor.ExecAsync(EditorCommand.InsertTable, "3x3");
            await Js("[...document.querySelectorAll('td')].forEach((c,i)=>{c.firstChild.replaceWith(['Item','Pages','Due','Cover','4','Monday','Notes to the accounts','62','Thursday'][i])})");
            var t = await Box("table");
            await Mouse("mouseMoved", t[0] - 10, t[1] + (t[3] - t[1]) / 3); await World.SettleAsync(250); await World.ShotAsync(main, Shot("row"));
            await Mouse("mouseMoved", t[0] + (t[2] - t[0]) / 3, t[1] - 5); await World.SettleAsync(250); await World.ShotAsync(main, Shot("column"));
            double line = t[0] + (t[2] - t[0]) / 3;
            await Mouse("mouseMoved", line, t[1] + 20); await World.SettleAsync(80); await Mouse("mousePressed", line, t[1] + 20, 1, 1); await Mouse("mouseMoved", line + 60, t[1] + 20, 1); await World.SettleAsync(150); await World.ShotAsync(main, Shot("drag")); await Mouse("mouseReleased", line + 60, t[1] + 20, 0, 1);
            await Mouse("mouseMoved", t[0] + 20, t[1] + 10); await World.SettleAsync(100); var c = await Box(".corner"); await Mouse("mouseMoved", c[0] + 8, c[1] + 8); await Mouse("mousePressed", c[0] + 8, c[1] + 8, 1, 1); await Mouse("mouseReleased", c[0] + 8, c[1] + 8, 0, 1); await World.SettleAsync(250); await World.ShotAsync(main, Shot("whole"));
            await Js("(()=>{const c=document.querySelectorAll('td');getSelection().setBaseAndExtent(c[0],0,c[2],1)})()"); await World.SettleAsync(100); await Js("document.querySelector('.bar button').click()"); await World.SettleAsync(250); await World.ShotAsync(main, Shot("shade"));
            await view.Editor.ExecAsync(EditorCommand.CellShade, "#DEEBF7"); await view.Editor.ExecAsync(EditorCommand.Bold); await World.SettleAsync(250);
            suite.Metric("the table", await view.Editor.HtmlAsync());
            await Js("getSelection().collapse(document.querySelector('#editor').lastChild,0)");
            var store = view.Editor.ImagePasted!; var id = await store(new DroppedImage("photo.png", "image/png", SurfaceStage.Png(420, 260, System.Windows.Media.Colors.SeaGreen))); await Js($"correspo.insertImage({JsonSerializer.Serialize(id)},420,260)"); await World.SettleAsync(500);
            var p = await Box("img"); await Mouse("mousePressed", p[0] + 60, p[1] + 60, 1, 1); await Mouse("mouseReleased", p[0] + 60, p[1] + 60, 0, 1); await World.SettleAsync(300); await World.ShotAsync(main, Shot("picture"));
            await view.Editor.ExecAsync(EditorCommand.CropPicture); await World.SettleAsync(150); var g = await Box(".grip.se"); double gx = (g[0] + g[2]) / 2, gy = (g[1] + g[3]) / 2;
            await Mouse("mouseMoved", gx, gy); await Mouse("mousePressed", gx, gy, 1, 1); await Mouse("mouseMoved", gx - 120, gy - 80, 1); await World.SettleAsync(120); await World.ShotAsync(main, Shot("crop")); await Mouse("mouseReleased", gx - 120, gy - 80, 0, 1);
            await Js("document.querySelector('.bar button').click()"); await World.SettleAsync(900); await World.ShotAsync(main, Shot("cropped"));
            suite.Metric("the picture", (await view.Editor.HtmlAsync())[^300..]);
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
