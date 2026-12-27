using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing 1.1.0: the side panel as one list, menus with their signs, the third look of the open email, emails in tabs, and files under the line.</summary>
sealed class LookSix : IChecks
{
    public string Area => "Look six";
    public int Minimum => 1;
    public int Order => 903;
    static AttachmentItem File(string name, long size, Action? remove = null) => new(name, "application/octet-stream", size, AttachmentKind.File, _ => Task.FromResult(new byte[8]), Remove: remove);
    /// <summary>A menu lies in a window of its own, so it is drawn by itself.</summary>
    internal static async Task MenuAsync(FrameworkElement at, IEnumerable<Control> items, string file, int lit = -1)
    {
        var menu = Correspo.Shell.UI.Pop(at, items, System.Windows.Controls.Primitives.PlacementMode.Relative); await World.SettleAsync(350); if (lit >= 0) { typeof(MenuItem).GetProperty("IsHighlighted")!.GetSetMethod(true)!.Invoke(menu.Items.OfType<MenuItem>().ElementAt(lit), [true]); await World.SettleAsync(150); }
        const double scale = 1.5; var b = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * scale), (int)Math.Ceiling(menu.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); b.Render(menu);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using (var to = System.IO.File.Create(file)) png.Save(to); menu.IsOpen = false; await World.SettleAsync(150);
    }
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "six-" + theme.ToLowerInvariant(), prefs: p => { p.Theme = theme; p.FoldersOpen = true; p.Open = OpenLook.Shaded; });
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"six-{theme.ToLowerInvariant()}-{n}.png");
            main.Reader.Files.Show([.. new[] { "Budget.xlsx", "Minutes.docx", "Plan.pdf" }.Select(n => File(n, 88000))]); await World.SettleAsync(400);
            main.Hover(main.Rows[2], true); await World.SettleAsync(100); await World.ShotAsync(main, Shot("main")); main.Hover(main.Rows[2], false);
            await MenuAsync(main.List, Commands.Menu(main, main.Chosen), Shot("menu-message"), 0); await MenuAsync(main.List, Commands.Menu(main, main.Chosen), Shot("menu-delete"), 15);
            await MenuAsync(main.List, main.FolderMenu(main.Desk.Work.Mailbox.Folders.First(f => f.Kind == FolderKind.Deleted)), Shot("menu-folder"), 1);
            await main.OpenTabAsync(main.Rows[3].Row); await main.OpenTabAsync(main.Rows[5].Row); await World.SettleAsync(900); await World.ShotAsync(main, Shot("tabs"));
            World.Click(main.CommandButton(MailCommand.New)); await World.SettleAsync(1500);
            var view = World.All<ComposeView>(main).First(); view.SubjectBox.Text = "Cover options for the second round"; view.To.Add([new("Priya Raman", "priya@northline.example"), new("Jonas Weber", "jonas@weberstudio.example")]);
            view.Files.Show([.. new[] { "Budget.xlsx", "Minutes.docx" }.Select(n => File(n, 88000, () => { }))]); await World.SettleAsync(500); await World.ShotAsync(main, Shot("compose"));
            main.Height = 560; await World.SettleAsync(500); await World.ShotAsync(main, Shot("compose-low")); main.Width = 1100; await World.SettleAsync(500); await World.ShotAsync(main, Shot("compose-low-narrow")); main.Height = 900; await World.SettleAsync(500); await World.ShotAsync(main, Shot("compose-narrow"));
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
