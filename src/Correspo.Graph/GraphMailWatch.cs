using System.Text.Json;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// Finds out that something changed by asking. Microsoft announces new mail only to servers that can be reached from the internet, which a program on a PC can't.
/// So the Inbox is asked at every look, the other folders at every tenth, and each question brings back next to nothing.
/// </summary>
internal sealed class GraphMailWatch : IAsyncDisposable
{
    const int AllEvery = 10;
    /// <summary>How soon to look after something was sent, because the sent copy takes a moment to appear.</summary>
    static readonly TimeSpan Soon = TimeSpan.FromSeconds(3);

    readonly GraphClient client;
    readonly GraphMailFolders tree;
    readonly GraphMailSending sending;
    readonly Action changed;
    readonly TimeSpan interval;
    readonly ITimer timer;
    readonly Lock gate = new();
    readonly CancellationTokenSource closing = new();
    Task looking = Task.CompletedTask;
    Finished? last;
    int syncing, looks, widely;
    bool closed;

    public GraphMailWatch(GraphClient client, GraphMailFolders tree, GraphMailSending sending, TimeProvider clock, TimeSpan interval, Action changed)
    {
        (this.client, this.tree, this.sending, this.interval, this.changed) = (client, tree, sending, interval, changed);
        timer = clock.CreateTimer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public void Begin() { lock (gate) syncing++; }
    public void End(Finished? sync) { lock (gate) { syncing--; last = sync ?? last; } }
    /// <summary>Something went out, so Sent Items is about to change.</summary>
    public void Expect() { lock (gate) { widely = 3; if (!closed) timer.Change(Soon, Timeout.InfiniteTimeSpan); } }

    void Look()
    {
        lock (gate) if (!closed && looking.IsCompleted) looking = Task.Run(LookAsync);
    }

    async Task LookAsync()
    {
        try
        {
            Finished? known;
            bool all;
            lock (gate)
            {
                known = syncing > 0 ? null : last;
                all = known != null && (looks++ % AllEvery == AllEvery - 1 | widely > 0);
                if (known != null && widely > 0) widely--;
            }
            // The cheapest question there is, so that the connection shows itself again after trouble.
            if (known == null && client.Connection != Connection.Online) await client.GetAsync("me/mailFolders/inbox?$select=id", closing.Token).ConfigureAwait(false);
            if (known != null && await DiffersAsync(known, all).ConfigureAwait(false)) changed();
            await sending.TidyAsync(closing.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GraphException or MailException or OperationCanceledException or InvalidOperationException) { } // shown through Connection, and tried again next time
        finally
        {
            lock (gate) if (!closed) timer.Change(widely > 0 ? Soon * 2 : interval, Timeout.InfiniteTimeSpan);
        }
    }

    async Task<bool> DiffersAsync(Finished known, bool all)
    {
        var asked = known.Links.Where(l => all || known.Tree.Any(f => f.Id == l.Key && f.Kind == FolderKind.Inbox)).Select(l => l.Value).ToArray();
        var replies = await client.BatchAsync([.. asked.Select(link => Call.Get(link, $"{GraphClient.LastingIds}, odata.maxpagesize=1"))], closing.Token).ConfigureAwait(false);
        // An empty page with more behind it is news as well. A folder that is gone or has to be read again differs too. Any other trouble says nothing.
        if (replies.Any(r => r.Problem == null ? List(r.Body, "value").Any() || Text(r.Body, "@odata.nextLink").Length > 0 : r.Missing || GraphMailSync.IsExpired(r.Problem))) return true;
        foreach (var reply in replies) reply.Need();
        return all && !(await tree.ListAsync(closing.Token).ConfigureAwait(false)).Select(f => (f.Id, f.ParentId, f.Name)).ToHashSet().SetEquals(known.Tree.Select(f => (f.Id, f.ParentId, f.Name)));
    }

    public async ValueTask DisposeAsync()
    {
        Task open;
        lock (gate)
        {
            if (closed) return;
            (closed, open) = (true, looking);
        }
        await timer.DisposeAsync().ConfigureAwait(false);
        await closing.CancelAsync().ConfigureAwait(false);
        await open.ConfigureAwait(false);
        closing.Dispose();
    }
}
