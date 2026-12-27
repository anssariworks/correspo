using System.Threading.Channels;

namespace Correspo;

/// <summary>What one transaction changed, or several of them put together.</summary>
internal sealed class Delta
{
    public HashSet<MessageKey> Added { get; } = [];
    public HashSet<MessageKey> Updated { get; } = [];
    public HashSet<MessageKey> Removed { get; } = [];
    /// <summary>Subject folders whose counts, name or context need another look before the transaction commits.</summary>
    public HashSet<long> Subjects { get; } = [];
    /// <summary>Items whose body may have changed, so a cached copy is stale.</summary>
    public List<MessageKey> Stale { get; } = [];
    public MailboxAspect Aspects { get; set; }

    public bool TouchesMessages => Added.Count + Updated.Count + Removed.Count > 0;

    public void Add(MessageKey key) { if (Removed.Remove(key)) Updated.Add(key); else Added.Add(key); }
    public void Update(MessageKey key) { if (!Added.Contains(key)) Updated.Add(key); }
    /// <summary>Also told of what came and went before anybody heard of it. Somebody may know that message from the mail service itself.</summary>
    public void Remove(MessageKey key) { Updated.Remove(key); Added.Remove(key); Removed.Add(key); }

    public void Merge(MailboxChange change)
    {
        Aspects |= change.Aspects;
        foreach (var key in change.Removed) Remove(key);
        foreach (var key in change.Added) Add(key);
        foreach (var key in change.Updated) Update(key);
    }

    public MailboxChange ToChange() => new(Aspects, [.. Added], [.. Updated], [.. Removed]);
}

/// <summary>
/// Raises events one at a time and in order, away from the database threads. Changes from syncing are gathered, so a
/// large sync costs the interface a few refreshes instead of hundreds. Changes the user made are passed on at once and unmixed.
/// </summary>
internal sealed class Events(Action<MailboxChange> changed, Action<SyncStatus> status) : IAsyncDisposable
{
    static readonly TimeSpan pause = TimeSpan.FromMilliseconds(100);
    readonly Channel<(MailboxChange? Change, SyncStatus? Status, bool Now)> queue = Channel.CreateUnbounded<(MailboxChange?, SyncStatus?, bool)>(new() { SingleReader = true });
    readonly SemaphoreSlim hurry = new(0);
    Task loop = Task.CompletedTask;

    public void Start() => loop = Task.Run(RunAsync);
    public void Raise(MailboxChange change, bool now = false)
    {
        queue.Writer.TryWrite((change, null, now));
        if (now) hurry.Release();
    }
    public void Raise(SyncStatus value) => queue.Writer.TryWrite((null, value, false));

    async Task RunAsync()
    {
        while (await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            Delta? gathered = null;
            SyncStatus? latest = null;
            while (queue.Reader.TryRead(out var item))
            {
                if (item.Status != null) { latest = item.Status; continue; }
                if (!item.Now) { (gathered ??= new()).Merge(item.Change!); continue; }
                Flush();
                Tell(changed, item.Change!);
            }
            Flush();
            if (latest != null) Tell(status, latest);
            // Whatever arrives meanwhile goes out together, unless the user is waiting for it.
            await hurry.WaitAsync(pause).ConfigureAwait(false);

            void Flush()
            {
                if (gathered is { } some && (some.TouchesMessages || some.Aspects != MailboxAspect.None)) Tell(changed, some.ToChange());
                gathered = null;
            }
        }
    }

    static void Tell<T>(Action<T> handler, T value)
    {
        // A listener's fault must not stop mail from arriving.
        try { handler(value); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("A mailbox listener failed: " + ex.GetType().Name); }
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        hurry.Release();
        await loop.ConfigureAwait(false);
    }
}
