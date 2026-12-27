using System.Diagnostics;
using System.Windows.Media;
using Correspo.Surface;
using static Correspo.Verify.SurfaceReaderChecks;

namespace Correspo.Verify;

/// <summary>Reads real screen pixels, so it runs alone: another test's window would cover this one.</summary>
public sealed class SurfaceScreenChecks : IChecks
{
    public string Area => "Reader on screen";
    public int Minimum => 3 - skipped;
    int skipped; // checks this run reported as untested instead
    public bool Alone => true;

    static readonly Color dark = Color.FromRgb(0x1F, 0x1F, 0x1F);

    public async Task RunAsync(Suite suite)
    {
        using var host = new SurfaceHost(suite.Folder("reader-screen"));
        var view = new MailReaderView(host);
        using var stage = new SurfaceStage(view);
        await view.ShowAsync(Message("light", "Light"), none, default);
        await Dark(suite, view, stage);
    }

    async Task Dark(Suite suite, MailReaderView view, SurfaceStage stage)
    {
        stage.Window.Background = new SolidColorBrush(dark);
        view.Surround = dark;
        await view.ShowAsync(Message("d0", "Dark", background: "#1F1F1F", foreground: "#EEEEEE"), none, default);
        // The light message before this one may still be on a display that is asleep. Only what happens between dark messages counts.
        var settling = Stopwatch.StartNew();
        await suite.Until(() => stage.Pixel(0.5, 0.5) is null or { R: < 0x60 }, "the first dark message on screen", 5);
        suite.Metric("first dark message until the screen itself shows it", $"{settling.ElapsedMilliseconds} ms after ShowAsync returned");
        await Task.Delay(50);
        int samples = 0, covered = 0;
        byte brightest = 0;
        for (int i = 1; i <= 25; i++)
        {
            var show = view.ShowAsync(Message("d" + i, i % 5 == 0 ? string.Concat(Enumerable.Repeat("<table><tr><td>&nbsp;</td></tr></table>", 6000)) : "", background: "#1F1F1F", foreground: "#EEEEEE"), none, default);
            for (int tick = 0; tick < 8 || !show.IsCompleted; tick++)
            {
                foreach (var (x, y) in new[] { (0.5, 0.5), (0.9, 0.9), (0.2, 0.7) })
                {
                    if (stage.Pixel(x, y) is not { } c) { covered++; continue; }
                    samples++;
                    brightest = Math.Max(brightest, Math.Max(c.R, Math.Max(c.G, c.B)));
                }
                await Task.Delay(4);
            }
        }
        const string flash = "In a dark theme the screen never flashes light between messages";
        if (samples > 400) suite.Check(brightest < 0x60, flash, $"brightest {brightest} of {samples} samples, {covered} more were covered");
        else { skipped++; suite.Untested(flash, SurfaceStage.Locked ? "The checks ran off-screen or Windows is locked, so the screen can't be read" : $"Another program's window covered {covered} of {samples + covered} samples"); }
        await view.ShowAsync(Message("short", "", background: "#1F1F1F", foreground: "#EEEEEE"), none, default);
        using (var png = new MemoryStream())
        {
            await view.CaptureAsync(png); png.Position = 0;
            var frame = new System.Windows.Media.Imaging.FormatConvertedBitmap(System.Windows.Media.Imaging.BitmapFrame.Create(png), PixelFormats.Bgr24, null, 0); var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 3];
            frame.CopyPixels(pixels, frame.PixelWidth * 3, 0); suite.Check(frame.PixelWidth > 100 && pixels.Max() < 0x60, "A dark message is dark up to its edges in the page itself", $"brightest {pixels.Max()}");
        }
        view.Clear();
        await Task.Delay(120);
        const string empty = "An empty reader shows exactly the surround colour";
        if (stage.Pixel(0.5, 0.5) is { } seen) suite.Equal(dark, seen, empty);
        else { skipped++; suite.Untested(empty, SurfaceStage.Locked ? "The checks ran off-screen or Windows is locked, so the screen can't be read" : "Another program's window covers it"); }
    }
}
