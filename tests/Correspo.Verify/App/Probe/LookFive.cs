using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing 0.5.0. A draft's row under the pointer, the header of a draft with names being chosen and carried, the reader's buttons and the Repeat window.</summary>
sealed class LookFive : IChecks
{
    public string Area => "Look five";
    public int Minimum => 1;
    public int Order => 902;
    static AttachmentItem File(string name, long size, Action? remove = null) => new(name, "application/octet-stream", size, AttachmentKind.File, _ => Task.FromResult(new byte[8]), Remove: remove);
    public async Task RunAsync(Suite suite)
    {
        foreach (var theme in new[] { "Dark", "Light" })
        {
            await using var w = await World.OpenAsync(suite, "five-" + theme.ToLowerInvariant(), prefs: p => p.Theme = theme);
            await w.IndexedAsync(); var main = w.Main; string Shot(string n) => Path.Combine(suite.Evidence, $"five-{theme.ToLowerInvariant()}-{n}.png");
            main.Reader.Files.Show([.. new[] { "Budget.xlsx", "Minutes.docx", "Plan.pdf" }.Select(n => File(n, 88000))]); await World.SettleAsync(300);
            var item = main.Rows[2]; main.Hover(item, true); await World.SettleAsync(100); await World.ShotAsync(main, Shot("reader")); main.Hover(item, false);
            World.Click(main.CommandButton(MailCommand.New)); await World.SettleAsync(1500);
            var view = World.All<ComposeView>(main).First(); view.SubjectBox.Text = "Cover options for the second round";
            view.To.Add([new("Priya Raman", "priya@northline.example"), new("Jonas Weber", "jonas@weberstudio.example"), new("Dana Whitfield", "dana.whitfield@cove.example"), new("Marcus Oyelaran", "marcus@cove.example"), new("Tom Ellery", "tom.ellery@northline.example")]);
            view.Cc.Add([new("Bea Lindqvist", "bea@halden.example"), new("Otis Grant", "otis@halden.example")]);
            view.Files.Show([.. new[] { "Budget.xlsx", "Minutes.docx" }.Select(n => File(n, 88000, () => { }))]);
            view.To.Pick(view.To.People.Skip(1).Take(2)); await World.SettleAsync(900); await World.ShotAsync(main, Shot("compose"));
            await view.SaveAsync(); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.SettleAsync(500); main.Hover(main.Rows.First(r => r.Header.Draft), true); await World.SettleAsync(100); await World.ShotAsync(main, Shot("draft-row"));
            await CalendarKit.WithAsync<RepeatDialog>(() => RepeatDialog.Ask(main, new Repeat { Kind = RepeatKind.Monthly, MonthDay = 20 }, new DateTime(2026, 12, 20), new WeekShape(DayOfWeek.Monday, DayOfWeek.Monday)), async d => { await World.ShotAsync(d, Shot("repeat")); CalendarKit.Press(d, "Cancel"); });
        }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
