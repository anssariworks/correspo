using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>What the reader shows while an email's text is on its way, in both looks the owner chose.</summary>
sealed class WaitChecks : IChecks
{
    public string Area => "Waiting for an email";
    public int Minimum => 40;
    public int Order => 28;

    public async Task RunAsync(Suite suite)
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "wait" + theme, prefs: p => p.Theme = theme); var main = w.Main; await w.IndexedAsync(); await w.UnkeptAsync(); var reader = main.Reader;
            // An email that was open before is here at once. At the start the list opens the newest of the mail it knows so far, and that can be another one than the newest of all. So the ones to wait for come from further down.
            string low = theme.ToLowerInvariant();
            var quick = main.Row(h => !h.Outgoing, "a first email"); await main.OpenAsync(quick); await World.SettleAsync(150);
            suite.Check(!reader.Waiting.IsVisible, $"{low}: an email that is there at once shows nothing on the way");
            var used = new HashSet<string> { quick.Row.SubjectId }; MessageItem Another() => main.Rows.Skip(12).First(r => !r.Header.Outgoing && used.Add(r.Row.SubjectId)); if (theme == "Dark") await LaunchAsync(suite); bool motion = Scrolling.Motion; Scrolling.Motion = true;
            try
            {
                foreach (var look in new[] { WaitLook.Handwriting, WaitLook.Envelope })
                {
                    w.Desk.Pref.Waiting = look; var slow = Another();
                    w.Service.Faults.DelayContent(slow.Row.Key.Id, TimeSpan.FromSeconds(4)); await World.SettleAsync(50);
                    var opening = main.OpenAsync(slow); await World.UntilAsync(() => reader.Waiting.Showing, $"{look} in {low}"); double x = Way(reader.Waiting); int seen = 0; bool stands = false;
                    for (int i = 0; i < 4; i++) { await World.SettleAsync(420); if (i == 0) stands = reader.Row?.Key == slow.Row.Key && reader.Waiting.IsVisible && reader.Waiting.ActualHeight > 100; double next = Way(reader.Waiting); if (next > x) seen++; x = next; if (i > 0) await World.ShotAsync(main, System.IO.Path.Combine(suite.Evidence, $"waiting-{look}-{low}-{i}.png".ToLowerInvariant())); }
                    suite.Check(stands, $"{low}: {look} stands under the email's own header while its text is on the way");
                    suite.Check(seen >= 2, $"{low}: the light of {look} goes from left to right", $"{seen} of 4");
                    await opening; await World.UntilAsync(() => reader.Body.Shown == slow.Row.Key, "the text", 20); await World.SettleAsync(100);
                    suite.Check(!reader.Waiting.IsVisible && !reader.Waiting.Moving && !World.All<System.Windows.Shapes.Path>(reader.Waiting).Any(p => p.Clip is { } c && c.HasAnimatedProperties), $"{low}: {look} goes when the text is there, and nothing of it runs on");
                }
                await RefreshAsync(suite, w, low);
                // An email that can't be loaded says so. The wait doesn't lie over that.
                if (theme == "Light")
                {
                    w.Desk.Pref.Waiting = WaitLook.Handwriting; Scrolling.Motion = false; var still = Another(); w.Service.Faults.DelayContent(still.Row.Key.Id, TimeSpan.FromSeconds(4));
                    var opening = main.OpenAsync(still); await World.UntilAsync(() => reader.Waiting.Showing, "the wait without movement"); await World.SettleAsync(120);
                    suite.Check(!reader.Waiting.Moving && reader.Waiting.Opacity == 1, "with animations off the lines stand still"); await opening; await World.UntilAsync(() => !reader.Waiting.Showing, "the text", 20);
                }
            }
            finally { Scrolling.Motion = motion; }
        }
    }
    /// <summary>Get new mail, in both looks.</summary>
    static async Task RefreshAsync(Suite suite, World w, string low)
    {
        var main = w.Main; var reader = main.Reader; var show = main.Fetching; var button = World.ById<Button>(main, "Nav.Sync"); var shown = reader.Body.Shown;
        foreach (var look in new[] { WaitLook.Handwriting, WaitLook.Envelope })
        {
            w.Desk.Pref.Waiting = look; var clock = System.Diagnostics.Stopwatch.StartNew(); World.Click(button); suite.Check(show.Showing && reader.Body.Visibility == Visibility.Hidden, $"{low}: Get new mail plays {look} over the messages and the email");
            var side = World.All<SubjectRowView>(main.SubjectList).First(r => r.IsVisible); Rect In(FrameworkElement e) => e.TransformToAncestor(main).TransformBounds(new(e.RenderSize)); var covers = show.Children.OfType<Border>().Select(In).ToList(); suite.Check(covers.All(c => c.Left >= In(main.SidePane).Right), $"{low}: {look} leaves the left pane alone");
            if (look == WaitLook.Handwriting)
            {
                var hands = World.All<Handwriting>(show).ToList(); var sizes = World.All<System.Windows.Shapes.Path>(show).Select(p => (p.RenderTransform as ScaleTransform)?.ScaleX).Distinct().ToList(); suite.Check(hands.Count >= 5 && sizes.Count == 1, $"{low}: every line of handwriting has one size", $"{hands.Count}, {string.Join(' ', sizes)}");
                var fields = show.Children.OfType<Border>().Where(b => b.CornerRadius.TopLeft > 0 && b.ActualHeight < 200).Select(In).ToList(); suite.Check(hands.All(h => fields.Any(f => f.Contains(In(h).TopLeft) && f.Right >= In(h).Right)), $"{low}: and stands in a field", $"{fields.Count} fields");
            }
            foreach (int at in new[] { 350, 700, 1150 }) { await World.SettleAsync(Math.Max(1, at - (int)clock.ElapsedMilliseconds)); if (show.Showing) Picture((FrameworkElement)main.Content, System.IO.Path.Combine(suite.Evidence, $"refresh-{look}-{low}-{at}.png".ToLowerInvariant())); }
            await World.UntilAsync(() => !show.Showing, "the end of it", 8); suite.Check(clock.Elapsed >= RefreshView.Least - TimeSpan.FromMilliseconds(40) && show.Children.Count == 0 && reader.Body.Visibility == Visibility.Visible && reader.Body.Shown == shown, $"{low}: {look} plays to its end, and the same email is there again", $"{clock.ElapsedMilliseconds} ms");
        }
        World.Click(button); await World.SettleAsync(120); main.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent }); suite.Check(!show.Showing && reader.Body.Visibility == Visibility.Visible, $"{low}: the wheel ends it at once");
        // Whoever writes isn't interrupted.
        World.Click(main.CommandButton(MailCommand.New)); var view = await main.ComposerAsync(); World.Click(button); await World.SettleAsync(60); suite.Check(show.Showing && show.Children.OfType<Border>().All(b => b.TransformToAncestor(main).TransformBounds(new(b.RenderSize)).Right <= main.ReadPane.TransformToAncestor(main).Transform(default).X + 1), $"{low}: a draft that is being written is not covered", $"{show.Showing}, {string.Join(' ', show.Children.OfType<Border>().Select(b => $"{b.TransformToAncestor(main).TransformBounds(new(b.RenderSize)).Right:0}"))} of {main.ReadPane.TransformToAncestor(main).Transform(default).X:0}"); show.End(); World.Click(World.ById<Button>(view, "Compose.Close")); await World.UntilAsync(() => main.Compose == null, "the draft to close");
        bool was = Scrolling.Motion; Scrolling.Motion = false; World.Click(button); suite.Check(!show.Showing, $"{low}: with animations off nothing plays"); Scrolling.Motion = was; await World.SettleAsync(100);
    }
    static void Picture(FrameworkElement what, string file)
    {
        var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)what.ActualWidth, (int)what.ActualHeight, 96, 96, PixelFormats.Pbgra32); shot.Render(what); var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot)); using var to = System.IO.File.Create(file); png.Save(to);
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    static bool Hidden(Window w) => DwmGetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(w).Handle, 14, out int why, 4) == 0 && why != 0;
    /// <summary>The window that stands on screen while the app starts.</summary>
    static async Task LaunchAsync(Suite suite)
    {
        const string who = "sam.haddad@northline.example";
        foreach (var (name, bright) in new[] { ("light", "#F5F5F7"), ("dark", "#1D1F23") })
        {
            var ground = UI.ColorOf(bright).Color; var face = new LaunchFace(Palette.ColorsFor("Ocean", null, ground), Palette.Dark(ground), true, who, "0.8.0"); face.Say("Reading your subjects");
            var host = new Window { Content = face, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize }; host.Show(); await World.SettleAsync(60); double whole = face.Coloured; face.Start(); var clock = System.Diagnostics.Stopwatch.StartNew(); double begun = double.NaN;
            foreach (int at in new[] { 450, 780, 1150, 1700 })
            {
                await World.SettleAsync(Math.Max(1, at - (int)clock.ElapsedMilliseconds)); if (at == 450) begun = face.Coloured;
                Picture(face, System.IO.Path.Combine(suite.Evidence, $"launch-{name}-{at}.png"));
            }
            await World.SoonAsync(() => face.Coloured == whole, 3); suite.Check(begun < 0 && face.Coloured == whole, $"The launch picture begins in grey and ends in its colours, {name}", $"{begun:0} to {face.Coloured:0}");
            if (name == "light")
            {
                Rect In(FrameworkElement e) => e.TransformToAncestor(face).TransformBounds(new(e.RenderSize)); var cross = In(face.Cross); suite.Check(cross.Right < 60 && cross.Bottom < 60 && cross.Width >= 32, "the cross stands at the top left", $"{cross}");
                var words = World.All<TextBlock>(face).Where(w => w.Text.Length > 1).ToList(); suite.Check(words.Any(w => w.Text == "Correspo") && words.Any(w => w.Text == who) && words.Any(w => w.Text == "Reading your subjects") && words.All(w => !Frames.Cut(w)), "beside it stand the name, what is being done and whose mail it is", string.Join(" | ", words.Select(w => w.Text)));
            }
            host.Close();
        }
        // The real window, over a main window that isn't ready.
        string profile = suite.Folder("no settings"); var watch = System.Diagnostics.Stopwatch.StartNew(); var launch = LaunchWindow.Show(profile); double took = watch.Elapsed.TotalMilliseconds; bool ahead = !launch.Up;
        suite.Check(took < 60 || ahead, "the start doesn't wait for the launch window", $"{took:0} ms"); var behind = new Window { Width = 500, Height = 300, ShowActivated = false, ShowInTaskbar = false }; launch.Cover(behind); behind.Show();
        await World.UntilAsync(() => launch.Up, "the launch window", 8); suite.Check(Hidden(behind), "the window behind it stays out of sight while it fills in");
        double before = launch.On(f => f.Coloured); System.Threading.Thread.Sleep(1300); suite.Check(launch.On(f => f.Coloured) > before + 50, "its picture goes on while the app itself is busy");
        launch.Say("84 subjects ready"); await World.UntilAsync(() => launch.On(f => f.Says) == "84 subjects ready", "the new words", 4);
        launch.Close(); await World.UntilAsync(() => !launch.Up, "its end", 4); suite.Check(!Hidden(behind), "then it gives way to the window behind it"); behind.Close();
        // The mail is there at once: the picture is still played to its end.
        watch.Restart(); launch = LaunchWindow.Show(profile); launch.Close(); await World.UntilAsync(() => launch.Up, "the launch window", 8); await World.UntilAsync(() => !launch.Up, "its end", 6);
        suite.Check(!SystemParameters.ClientAreaAnimation || watch.ElapsedMilliseconds >= LaunchWindow.Least, "a start that is quicker doesn't cut it short", $"{watch.ElapsedMilliseconds} ms");
        // Started by accident
        bool ended = false; launch = LaunchWindow.Show(profile); launch.Abandon = () => ended = true; behind = new Window { Width = 500, Height = 300, ShowActivated = false, ShowInTaskbar = false }; launch.Cover(behind); behind.Show(); await World.UntilAsync(() => launch.Up, "the launch window", 8);
        launch.Close(); launch.On(f => { f.Cross.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return true; }); await World.UntilAsync(() => ended, "the end of the program", 4); await World.SettleAsync(LaunchWindow.Least + 200);
        suite.Check(Hidden(behind) && !IsWindowVisible(launch.Handle), "the cross ends the start at once, also in its last moment, and no window comes after it"); behind.Close();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    /// <summary>How far the light is: the largest shift of any brush that moves.</summary>
    static double Way(WaitView view)
    {
        var all = World.All<System.Windows.Shapes.Path>(view).Select(p => (p.Stroke as LinearGradientBrush)?.Transform as TranslateTransform)
            .Concat(World.All<Panel>(view).Select(g => (g.OpacityMask as LinearGradientBrush)?.Transform as TranslateTransform));
        return all.Where(t => t is { HasAnimatedProperties: true }).Select(t => t!.X).DefaultIfEmpty(double.NaN).First();
    }
}
