using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Pictures of what 1.2.0 adds, each with the window around it.</summary>
sealed class LookTen : IChecks
{
    public string Area => "Look ten";
    public int Minimum => 1;
    public int Order => 907;
    public async Task RunAsync(Suite suite)
    {
        string links = suite.Folder("look-ten-recent"), files = suite.Folder("look-ten-files"); int ago = 4;
        foreach (var name in new[] { "Harbour plan rev C.pdf", "Cost overview.xlsx", "Site photographs.jpg", "Minutes, third meeting.docx" }) { string p = Path.Combine(files, name); File.WriteAllBytes(p, new byte[300000]); ReadyFileChecks.Shortcut(links, p, ago); ago *= 6; }
        RecentFiles.Folder = links;
        try
        {
            foreach (var theme in new[] { "Light", "Dark" })
            {
                await using var w = await World.OpenAsync(suite, "ten-" + theme.ToLowerInvariant(), prefs: p => { p.Theme = theme; p.Palette = "Custom"; p.Custom = "#002EE3"; });
                await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"ten-{n}-{theme.ToLowerInvariant()}.png");
                var mail = main.Rows.First(r => !r.Key.IsLocalDraft && !r.Header.Outgoing && r.Header.AttachmentNames.Count > 0); await main.OpenAsync(mail); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var v = await main.ComposerAsync(); await World.SettleAsync(900);
                World.Click(World.ById<Button>(v, "Compose.Attach")); await World.UntilAsync(() => World.Menus().Count > 0, "the menu"); await World.SettleAsync(200); With(main, Shot("attach")); World.Click(World.Menus().Last().Items.OfType<MenuItem>().First()); foreach (var m in World.Menus()) m.IsOpen = false; await World.SettleAsync(500);
                var chip = World.All<Button>(v.Files).First(b => b.IsVisible && b.ActualWidth > 60); UI.Pop(chip, v.Files.Options(v.Files.Items[0])); await World.SettleAsync(400); With(main, Shot("file")); foreach (var m in World.Menus()) m.IsOpen = false;
                await SavedAsync(w, Shot);
            }
        }
        finally { RecentFiles.Folder = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    /// <summary>The row where a file gets its name, the setting behind it, and the way back to the top of a long email.</summary>
    static async Task SavedAsync(World w, Func<string, string> Shot)
    {
        foreach (bool pressed in new[] { false, true })
        {
            var bar = new FolderBar("Save the file", "Harbour plan rev C.pdf", [], "Save", new(new(2026, 3, 9), "Nora Haddad")) { Left = 40, Top = 40 }; bar.Show(); bar.Width = 980; bar.Height = 52; await World.SettleAsync(200);
            if (pressed) { World.Click(World.ById<Button>(bar, "Folder.date")); World.Click(World.ById<Button>(bar, "Folder.sender")); await World.SettleAsync(200); } World.Shot(bar, Shot(pressed ? "name-added" : "name")); bar.Close();
        }
        var p = await w.OpenPreferencesAsync("Reading"); World.ById<System.Windows.Controls.Primitives.ToggleButton>(p, "Reading.FindEmails").BringIntoView(new Rect(0, -200, 10, 420)); await World.SettleAsync(300); World.Shot(p, Shot("find-setting")); p.Close();
        p = await w.OpenPreferencesAsync("Reading"); World.ById<ComboBox>(p, "Reading.NameDate").BringIntoView(new Rect(0, -160, 10, 460)); await World.SettleAsync(300); World.Shot(p, Shot("date")); p.Close();
        p = await w.OpenPreferencesAsync(Preferences.Notices); World.ById<System.Windows.Controls.Primitives.ToggleButton>(p, "Notices.QuietHours").IsChecked = true; await World.SettleAsync(300); World.Shot(p, Shot("notices")); World.All<PreferenceForm>(p).First(f => f.IsVisible).Scroll.ScrollToEnd(); await World.SettleAsync(200); World.Shot(p, Shot("notices-end")); p.Close();
        p = await w.OpenPreferencesAsync(Preferences.Accounts); World.ById<Button>(p, "Accounts.Default").BringIntoView(new Rect(0, -120, 10, 260)); await World.SettleAsync(300); World.Shot(p, Shot("mail-app")); p.Close();
        w.Desk.Pref.Notifications = true; MailNotice.State = () => 5; await w.DeliverAsync(Mail.Dana, Mail.Sam, "Cove proof is ready", "<p>Have a look at page four before lunch, the captions moved.</p>"); await World.UntilAsync(() => w.Received(Mail.Sam, "Cove proof is ready").Any(), "the email"); if (MailNotice.Current(w.Desk) == null) MailNotice.Show(w.Main, [(await w.Desk.Work.Mailbox.ListAsync(new ListScope(ScopeKind.Latest), BoxFilter.All, default)).Rows.First(r => r.Header.Subject == "Cove proof is ready").Header]); await World.UntilAsync(() => MailNotice.Current(w.Desk) is { IsLoaded: true }, "the notice"); await World.SettleAsync(200); World.Shot(MailNotice.Current(w.Desk)!, Shot("notice")); MailNotice.Current(w.Desk)!.Close(); w.Desk.Pref.Notifications = false; MailNotice.State = null;
        string html = string.Concat(Enumerable.Range(1, 60).Select(i => $"<p>Paragraph {i}. The quay wall stays where it is, and the crane rails move two metres to the east. The survey of March shows the same.</p>"));
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Quay wall, the long version", html); await World.UntilAsync(() => w.Main.Rows.Any(r => r.Header.Subject.StartsWith("Quay wall, the long")), "the long email", 20);
        await w.Main.OpenAsync(w.Main.Rows.First(r => r.Header.Subject.StartsWith("Quay wall, the long"))); await World.SettleAsync(900); await World.All<Microsoft.Web.WebView2.Wpf.WebView2>(w.Main.Reader.Body).First().CoreWebView2.ExecuteScriptAsync("scrollTo(0, 1500)"); await World.SettleAsync(700); await World.ShotAsync(w.Main, Shot("top"));
        // A known name from elsewhere, and the way out of a mailing list.
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Change of our bank details", "<p>Hi Sam,</p><p>Please use the new account from today for every invoice. The details are attached to my next email.</p><p>Dana</p>", name: "Dana Whitfield"); await World.UntilAsync(() => w.Main.Rows.Any(r => r.Header.Subject.StartsWith("Change of our")), "the email", 20);
        w.Main.Reader.Taken = new(new("Dana Whitfield", Mail.Dana), false); await w.Main.OpenAsync(w.Main.Rows.First(r => r.Header.Subject.StartsWith("Change of our"))); await World.SettleAsync(900); await World.ShotAsync(w.Main, Shot("sender")); w.Main.Reader.Taken = null;
        await w.Main.OpenAsync(w.Main.Rows.First(r => r.Header.Subject.StartsWith("ReportCraft"))); await World.SettleAsync(900); await World.ShotAsync(w.Main, Shot("unsubscribe"));
    }
    /// <summary>The window with its open menus where they stand on the screen.</summary>
    internal static void With(FrameWindow window, string file)
    {
        const double scale = 1.5; var content = (FrameworkElement)window.Content; window.UpdateLayout(); var origin = content.PointToScreen(new()); double dpi = VisualTreeHelper.GetDpi(content).DpiScaleX; var visual = new DrawingVisual(); double w = content.ActualWidth, h = content.ActualHeight;
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new(0, 0, w, h)); dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new(content.RenderSize));
            foreach (var m in World.Menus()) { var at = m.PointToScreen(new()); dc.DrawRectangle(new VisualBrush(m) { Stretch = Stretch.None }, null, new((at.X - origin.X) / dpi, (at.Y - origin.Y) / dpi, m.ActualWidth, m.ActualHeight)); }
        }
        var b = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); b.Render(visual); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); Directory.CreateDirectory(Path.GetDirectoryName(file)!); using var to = File.Create(file); png.Save(to);
    }
}
