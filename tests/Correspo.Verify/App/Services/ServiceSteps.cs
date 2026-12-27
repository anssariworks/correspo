using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>What the window tests of the real connections share. The services are stand-ins inside this process, so what is said there holds for Correspo's side only.</summary>
static class ServiceSteps
{
    public static async Task<ComposeView> Press(MainWindow main, string button) { var before = main.Compose; World.Click(World.ById<Button>(main.Reader, "Reader." + button)); return await main.ComposerAsync(before); }
    public static async Task Send(World w, ComposeView view)
    {
        var id = view.Id; World.Click(view.SendButton);
        await World.UntilAsync(() => w.Main.Drafts.All(d => d.Id != id), "the draft to leave", 30); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.All(p => p.Draft != id), "the outbox", 40);
    }
    public static string Who(IEnumerable<string> all) => string.Join(",", all.Order());

    public static async Task<bool> Soon(Func<bool> so, double seconds) { try { await World.UntilAsync(so, "it", seconds); return true; } catch (Exception ex) when (ex is TimeoutException or InvalidOperationException) { return so(); } }
}
