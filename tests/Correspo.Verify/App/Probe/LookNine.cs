using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing 1.1.0: the tools above the text at every width, in both themes.</summary>
sealed class LookNine : IChecks
{
    public string Area => "Look nine";
    public int Minimum => 1;
    public int Order => 906;
    public async Task RunAsync(Suite suite)
    {
        Directory.CreateDirectory(suite.Evidence);
        foreach (var theme in new[] { "Dark", "Light" })
        {
            await using var w = await World.OpenAsync(suite, "nine-" + theme.ToLowerInvariant(), prefs: p => { p.Theme = theme; p.FoldersOpen = true; });
            await w.IndexedAsync(); var main = w.Main; main.Height = 900; World.Click(main.CommandButton(MailCommand.New)); await World.SettleAsync(900);
            var v = World.All<ComposeView>(main).First(); v.SubjectBox.Text = "Second round"; v.To.Add([new("Priya Raman", "priya@northline.example")]); await World.SettleAsync(300);
            var id = v.Id; World.Click(World.ById<Button>(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == id && d.Compose.Ready), "the window", 20);
            var window = w.Desk.Windows.OfType<DraftWindow>().Single(); v = window.Compose; window.Height = 760; window.MinWidth = 380; var header = World.ById<Border>(v, "Compose.Header");
            double chrome = window.ActualWidth - v.ActualWidth; foreach (int width in new[] { 1300, 1080, 940, 800, 690, 640, 560, 440 })
            {
                window.Width = width + chrome; await World.SettleAsync(260);
                var shown = new[] { "Compose.Attach", "Format.Link", "Compose.Signature", "Format.Picture", "Compose.Options" }.Where(n => World.ById<Button>(v, n).IsVisible).ToList();
                Console.WriteLine($"{theme} {width}: {v.Standing}, {string.Join(" ", shown)}, tools {World.ById<Border>(v, "Compose.Tools").ActualHeight:0}, text {v.Editor.ActualHeight:0}");
                Draw(v, header, Path.Combine(suite.Evidence, $"nine-{theme.ToLowerInvariant()}-{width}.png"));
            }
            window.Width = 940; window.Height = 460; await World.SettleAsync(300); Draw(v, header, Path.Combine(suite.Evidence, $"nine-{theme.ToLowerInvariant()}-low.png"));
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static void Draw(ComposeView v, FrameworkElement what, string file)
    {
        const double scale = 1.25; var b = new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth * scale), (int)Math.Ceiling(what.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); b.Render(what);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using var to = File.Create(file); png.Save(to);
    }
}
