using MailKit;
using MailKit.Net.Imap;

namespace Correspo.Imap;

/// <summary>
/// Listens for new mail on a connection of its own. The Inbox is told at once where the server offers IDLE. Every few minutes the counters of all folders are compared, which also keeps the connection from ageing.
/// It is the part that finds the way back after a lost network, a server that restarted or a PC that slept.
/// </summary>
internal sealed class Watcher(Line line, Folders folders, TimeProvider clock, Action changed, Action<bool> alive)
{
    static readonly TimeSpan Slice = TimeSpan.FromMinutes(3), Poll = TimeSpan.FromMinutes(1), Step = TimeSpan.FromSeconds(15), Asleep = TimeSpan.FromSeconds(60), Longest = TimeSpan.FromMinutes(2), Locked = TimeSpan.FromSeconds(30), Sweep = TimeSpan.FromMinutes(10);
    /// <summary>The server has to confirm the end of IDLE. One that doesn't is no longer there.</summary>
    static readonly TimeSpan Goodbye = TimeSpan.FromSeconds(30);

    readonly SemaphoreSlim nudge = new(0, 1);
    string? before;
    int failures;
    bool again;

    /// <summary>Something else lost its connection. Then waiting makes no sense, and a connection that seems to listen may be dead as well.</summary>
    public void Nudge() { try { nudge.Release(); } catch (SemaphoreFullException) { } }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var pause = TimeSpan.Zero;
            try { await line.RunAsync(ListenAsync, stop, repeat: false, limit: Timeout.InfiniteTimeSpan).ConfigureAwait(false); }
            catch (MailException ex) { pause = ex.Error == MailError.SignInRequired ? Locked : TimeSpan.FromSeconds(Math.Min(Longest.TotalSeconds, 2 * Math.Pow(2, Math.Min(failures++, 6)))); }
            catch (Exception ex) when (ex is ImapCommandException or UnreadableException or NotSupportedException or InvalidOperationException) { line.Doubt(); pause = TimeSpan.FromSeconds(Math.Min(Longest.TotalSeconds, 10 * ++failures)); }
            catch (OperationCanceledException) { break; }
            if (pause == TimeSpan.Zero) continue;
            try { await PauseAsync(pause, stop).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>A nudge shortens a long wait, never the first seconds, or two broken connections would keep waking each other.</summary>
    async Task PauseAsync(TimeSpan pause, CancellationToken stop)
    {
        var least = TimeSpan.FromSeconds(2);
        await Task.Delay(pause < least ? pause : least, clock, stop).ConfigureAwait(false);
        if (pause <= least) return;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        await Task.WhenAny(nudge.WaitAsync(end.Token), Task.Delay(pause - least, clock, end.Token)).ConfigureAwait(false);
        await end.CancelAsync().ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
    }

    async Task ListenAsync(ImapClient client, CancellationToken cancel)
    {
        long swept = clock.GetTimestamp();
        for (bool first = true; ; first = false)
        {
            var list = await folders.ListAsync(client, cancel).LetGo().WaitAsync(Longest, cancel).ConfigureAwait(false);
            if (first) { failures = 0; alive(again); again = true; }
            string now = string.Join('\n', list.Select(s => $"{s.Id}|{s.Validity}|{s.Next}|{s.Count}|{s.Unread}|{s.Change}"));
            // Without change numbers a flag set elsewhere shows in no counter, so now and then a sync has a look by itself.
            bool blind = list.Any(s => s.Holds && s.Change == 0) && clock.GetElapsedTime(swept) >= Sweep;
            if (now != before || blind) { before = now; swept = clock.GetTimestamp(); changed(); }
            if (client.Capabilities.Contains(ImapCapability.Idle)) await IdleAsync(client, list.First(s => s.Kind == FolderKind.Inbox).Path, cancel).ConfigureAwait(false);
            else await DozeAsync(Poll, cancel).ConfigureAwait(false);
        }
    }

    async Task IdleAsync(ImapClient client, string inbox, CancellationToken cancel)
    {
        var folder = await Line.OpenAsync(client, inbox, false, null, cancel).ConfigureAwait(false);
        using var done = new CancellationTokenSource();
        using var dead = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        void Heard(object? sender, EventArgs e) { before = null; try { done.Cancel(); } catch (ObjectDisposedException) { } }
        folder.CountChanged += Heard; folder.MessageExpunged += Heard; folder.MessageFlagsChanged += Heard;
        try
        {
            var idle = client.IdleAsync(done.Token, dead.Token);
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var slice = DozeAsync(Slice, end.Token);
            await Task.WhenAny(idle, slice, nudge.WaitAsync(end.Token)).ConfigureAwait(false);
            await end.CancelAsync().ConfigureAwait(false);
            done.Cancel();
            dead.CancelAfter(slice.IsFaulted ? TimeSpan.Zero : Goodbye);
            await idle.ConfigureAwait(false);
            if (slice.IsFaulted) await slice.ConfigureAwait(false);
        }
        finally { folder.CountChanged -= Heard; folder.MessageExpunged -= Heard; folder.MessageFlagsChanged -= Heard; }
    }

    /// <summary>Waits in short steps, because a PC that slept notices it only by the clock. Its connections are dead although nothing says so.</summary>
    async Task DozeAsync(TimeSpan time, CancellationToken cancel)
    {
        for (var left = time; left > TimeSpan.Zero; left -= Step)
        {
            var began = clock.GetUtcNow();
            await Task.Delay(Step, clock, cancel).ConfigureAwait(false);
            if (clock.GetUtcNow() - began > Step + Asleep) throw new IOException("The PC was asleep.");
        }
    }
}
