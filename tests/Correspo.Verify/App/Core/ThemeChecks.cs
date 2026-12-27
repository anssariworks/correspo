using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The colours Correspo starts with, and that everything opening over the page wears the chosen ones: menus and their second level, drop-down lists, tips and the small windows of Correspo's own.</summary>
sealed class ThemeChecks : IChecks
{
    public string Area => "Theme and menus";
    public int Minimum => 25;
    public int Order => 26;

    static Color? Fill(Brush? b) => (b as SolidColorBrush)?.Color;

    public async Task RunAsync(Suite suite)
    {
        // ---- What a new profile starts with
        var fresh = new Settings(); suite.Check(fresh.Theme == "System" && fresh.Palette == "Cobalt" && Palette.Choices["Cobalt"] == "#002EE3" && Palette.Choices.Keys.First() == "Cobalt", "Correspo starts in cobalt, light or dark as Windows is");
        suite.Check(Palette.Bases[Palette.FirstLight] == "#FFFFFF" && Palette.Bases[Palette.FirstDark] == "#050403" && Palette.MainColor("System", null) is var system && (system == UI.ColorOf("#FFFFFF").Color || system == UI.ColorOf("#050403").Color), "with white for a light page and the deepest black for a dark one");
        string file = Path.Combine(suite.Folder("theme"), "settings.json");
        Settings Read(string json) { File.WriteAllText(file, json); return Settings.Load(file); }
        var own = Read("""{"Version":2,"Theme":"Custom","CustomMain":"#050403","Palette":"Custom","Custom":"#002ee3"}"""); suite.Check(own is { Theme: "Coal", Palette: "Cobalt" }, "somebody who had typed these very colours finds them marked in the list", $"{own.Theme}, {own.Palette}");
        var other = Read("""{"Version":2,"Theme":"Custom","CustomMain":"#112233","Palette":"Custom","Custom":"#445566"}"""); suite.Check(other is { Theme: "Custom", CustomMain: "#112233", Palette: "Custom", Custom: "#445566" }, "any other colour of one's own stays as it is");
        suite.Equal("Coal", Read("""{"Version":2,"Theme":"Onyx","Palette":"Ocean"}""").Theme, "Onyx, one shade away and gone, becomes it"); suite.Equal("Ocean", Settings.Load(file).Palette, "and an accent chosen earlier stays");
        foreach (var (theme, hex) in Palette.Bases.Append(new("green of one's own", "#12302A")))
        {
            var c = Palette.ColorsFor("Cobalt", null, UI.ColorOf(hex).Color); double least = new[] { "Ink", "Sub", "Accent" }.Min(t => Palette.Ratio(c[t], c["Menu"]));
            suite.Check(least >= 4.4, $"on {theme} everything in a menu can be read", string.Join(", ", new[] { "Ink", "Sub", "Accent" }.Select(t => $"{t} {Palette.Ratio(c[t], c["Menu"]):0.00}")) + $"; menu on page {Palette.Ratio(c["Menu"], c["Paper"]):0.00}");
        }

        // ---- What opens over the page
        await using var w = await World.OpenAsync(suite, "theme"); var main = w.Main;
        foreach (var (name, theme, custom) in new[] { ("green", "Custom", "#12302A"), ("coal", "Coal", "#050403"), ("sand", "Sand", "") })
        {
            w.Desk.Pref.Theme = theme; if (custom.Length > 0) w.Desk.Pref.CustomMain = custom; w.Desk.Pref.Palette = "Cobalt"; w.Desk.Restyle(); await World.SettleAsync(250); Color ground = Palette.Of("Menu");
            var more = new MenuItem { Header = "Second level" }; more.Items.Add(UI.Option("Inside", () => { })); more.Items.Add(UI.Option("Also inside", () => { }, "Ctrl+I", check: true));
            var menu = UI.Pop(main.List, [UI.Option("Reply", () => { }, "Ctrl+R"), UI.Option("Not now", () => { }, enabled: false), new Separator(), more, UI.Option("Delete", () => { }, "Delete").Red()], PlacementMode.Center); await World.SettleAsync(200);
            var frame = World.All<Border>(menu).First(); suite.Check(Fill(frame.Background) == ground && (frame.BorderThickness == default || Fill(frame.BorderBrush) == ground), $"{name}: a menu has the theme's colour, and no outline", $"{Fill(frame.Background)} inside {Fill(frame.BorderBrush)}, not {ground}");
            suite.Check(World.All<TextBlock>(menu).Where(t => t.IsVisible && t.Text is "Reply" or "Second level").All(t => Fill(t.Foreground) == Palette.Of("Ink")), $"{name}: with its text colour");
            more.IsSubmenuOpen = true; await World.SettleAsync(250); var second = more.Template.FindName("SubmenuBorder", more) as Border; suite.Check(second != null && Fill(second.Background) == ground, $"{name}: and so has its second level", $"{Fill(second?.Background)}");
            Save(frame, Path.Combine(suite.Evidence, $"menu-{name}.png")); if (second != null) Save(second, Path.Combine(suite.Evidence, $"menu-{name}-second.png")); menu.IsOpen = false; await World.SettleAsync(80);
            var p = await w.OpenPreferencesAsync("Writing"); await World.SettleAsync(200); var combo = World.All<ComboBox>(p).FirstOrDefault(c => c.IsVisible && c.Items.Count > 1);
            if (combo != null)
            {
                combo.IsDropDownOpen = true; await World.SettleAsync(250); var popup = combo.Template.FindName("PART_Popup", combo) as Popup; var list = popup?.Child == null ? null : World.All<Border>(popup.Child).Prepend(popup.Child as Border ?? new()).FirstOrDefault(b => b.ActualWidth > 80 && Fill(b.Background) is { A: > 200 }); suite.Check(list != null && Fill(list.Background) == ground, $"{name}: a list that drops down has it too", $"{Fill(list?.Background)}"); if (list != null) Save(list, Path.Combine(suite.Evidence, $"list-{name}.png")); combo.IsDropDownOpen = false;
            }
            else suite.Check(false, $"{name}: a list that drops down has it too", "none found");
            if (name == "coal") { await p.PageAsync("Appearance"); await World.SettleAsync(300); await World.ShotAsync(p, Path.Combine(suite.Evidence, "appearance.png")); }
            await p.CloseAsync("Cancel");
            var tip = new ToolTip { Content = "What it does", PlacementTarget = main.List, IsOpen = true }; await World.SettleAsync(150); suite.Check(World.All<Border>(tip).Any(b => Fill(b.Background) == ground), $"{name}: and a tip", string.Join(", ", World.All<Border>(tip).Select(b => Fill(b.Background)))); tip.IsOpen = false;
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static void Save(FrameworkElement e, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(e); var picture = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(e.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32); picture.Render(e);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(picture)); Directory.CreateDirectory(Path.GetDirectoryName(file)!); using var to = File.Create(file); png.Save(to);
    }
}
