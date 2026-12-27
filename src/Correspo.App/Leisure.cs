using System.Windows.Threading;

namespace Correspo.Shell;

/// <summary>
/// After a lot has been read or synced, .NET keeps the room it needed for that, in case it is needed again. While nobody uses Correspo, that room goes back to Windows for the other programs.
/// Nothing that is open or kept is lost by it. It takes a moment in which the program stands still, so it never happens under somebody's hands.
/// </summary>
static class Leisure
{
    const long Worth = 16 << 20;
    /// <param name="after">How long nobody has used any window of Correspo, and how often it is looked after that.</param>
    public static void Follow(Window window, TimeSpan after) => Follow(window, after, () => Application.Current.Windows.OfType<Window>().Any(w => w.IsActive), Give);
    internal static void Follow(Window window, TimeSpan after, Func<bool> used, Action give)
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, window.Dispatcher) { Interval = after };
        timer.Tick += (_, _) => { if (!used()) _ = Task.Run(give); };
        window.Deactivated += (_, _) => timer.Start(); window.Activated += (_, _) => timer.Stop(); window.Closed += (_, _) => timer.Stop();
    }
    /// <summary>Gives the room back when there is enough of it to be worth the moment.</summary>
    internal static void Give()
    {
        if (GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes - GC.GetTotalMemory(false) > Worth) GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }
}
