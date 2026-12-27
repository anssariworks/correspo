using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing. Takes screenshots of the main states.</summary>
sealed class Look : IChecks
{
    public string Area => "Look";
    public int Minimum => 1;
    public int Order => 900;
    public async Task RunAsync(Suite suite)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await using var w = await World.OpenAsync(suite, "look", prefs: p => p.Theme = "Light");
        suite.Metric("open", clock.ElapsedMilliseconds + " ms");
        await w.IndexedAsync(); suite.Metric("indexed", clock.ElapsedMilliseconds + " ms");
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "look-latest.png"));
        w.Main.SubjectQuery.Text = "route 03"; await World.SettleAsync();
        w.Main.SubjectList.SelectedIndex = 0; await World.SettleAsync(700);
        World.Click(w.Main.CommandButton(MailCommand.ReplyAll)); await World.SettleAsync(1500);
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "look-reply.png"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Pref.DarkMessages = true; w.Desk.Restyle(); await World.SettleAsync(400);
        w.Main.List.SelectedIndex = 6; await World.SettleAsync(700);
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "look-dark.png"));
        w.Main.Query.Text = "page 14"; await World.SettleAsync(900);
        await World.ShotAsync(w.Main, Path.Combine(suite.Evidence, "look-search.png"));
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
