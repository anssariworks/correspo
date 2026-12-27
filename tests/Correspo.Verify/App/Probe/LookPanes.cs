using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing. The panes at rest, under the pointer and in use, long file names, open recipients and the header of a draft, in both themes.</summary>
sealed class LookPanes : IChecks
{
    public string Area => "Look panes";
    public int Minimum => 1;
    public int Order => 901;
    static AttachmentItem File(string name, long size, Action? remove = null) => new(name, "application/octet-stream", size, AttachmentKind.File, _ => Task.FromResult(new byte[8]), Remove: remove);
    static readonly string[] names =
    [
        "Harbour Museum annual report 2026 - final layout with corrections from the board meeting - version 14 approved for print.pdf", "Budget.xlsx", "Cover options side by side for the second round of comments.png",
        "Minutes.docx", "Site photographs north entrance and courtyard.zip", "Plan.pdf", "Translation notes for the bilingual edition, chapters 3 to 9, with open questions.docx", "Logo.svg"
    ];
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "look-" + theme.ToLowerInvariant(), prefs: p => p.Theme = theme);
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"panes-{theme.ToLowerInvariant()}-{n}.png");
            main.SubjectQuery.Text = "route 03"; await World.SettleAsync(); main.SubjectList.SelectedIndex = 0; await World.SettleAsync(700);
            main.Shades.Point(main.SidePane); await World.ShotAsync(main, Shot("list-used-side-hover"));
            main.Shades.Use(main.ReadPane); main.Reader.Files.Show([.. names.Select((n, i) => File(n, 4000L * (i + 3) * (i + 7)))]); main.Reader.Expand.IsChecked = true; await World.SettleAsync(300);
            await World.ShotAsync(main, Shot("reader-used-open"));
            main.Reader.Files.Show([.. names.Skip(1).Take(2).Select(n => File(n, 88000))]); main.Reader.Expand.IsChecked = false; main.Shades.Use(main.ListPane); main.Shades.Point(main.ReadPane); await World.SettleAsync(300);
            await World.ShotAsync(main, Shot("reader-hover"));
            main.Shades.Point(null); World.Click(main.CommandButton(MailCommand.ReplyAll)); await World.SettleAsync(1500);
            var view = World.All<ComposeView>(main).First(); view.Files.Show([.. names.Select((n, i) => File(n, 4000L * (i + 3) * (i + 7), () => { }))]); await World.SettleAsync(300);
            await World.ShotAsync(main, Shot("compose-files"));
            view.Files.Show([]); main.Shades.Use(main.ReadPane); await World.SettleAsync(300); await World.ShotAsync(main, Shot("compose-used"));
            suite.Metric(theme + " header", view.Files.ActualWidth.ToString("0") + " wide");
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
