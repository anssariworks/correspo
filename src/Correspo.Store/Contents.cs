namespace Correspo;

/// <summary>Recently read bodies, newest use last, within a memory budget. The latest one always stays, however large it is. The complete message is there only when it was fetched.</summary>
internal sealed class ContentCache(long budget)
{
    sealed record Entry(MessageContent Content, RawMessage? Raw, long Size);
    readonly Dictionary<MessageKey, LinkedListNode<(MessageKey Key, Entry Value)>> index = [];
    readonly LinkedList<(MessageKey Key, Entry Value)> order = new();
    readonly Dictionary<MessageKey, long> changed = [];
    long size, epoch, floor;

    public long Size { get { lock (index) return size; } }
    public int Count { get { lock (index) return index.Count; } }
    /// <summary>Changes whenever something is invalidated. Pass the value from before a fetch to <see cref="Put"/>.</summary>
    public long Epoch { get { lock (index) return epoch; } }

    public bool TryGet(MessageKey key, out MessageContent content, out RawMessage? raw)
    {
        lock (index)
        {
            if (index.TryGetValue(key, out var node))
            {
                order.Remove(node);
                order.AddLast(node);
                (content, raw) = (node.Value.Value.Content, node.Value.Value.Raw);
                return true;
            }
        }
        (content, raw) = (null!, null);
        return false;
    }

    public void Put(MessageKey key, MessageContent content, RawMessage? raw, long fetchedAt)
    {
        long weight = 1024 + 2L * (content.Html.Length + content.Text.Length) + (content.Rtf?.Length ?? 0)
            + (raw?.Mime?.Length ?? 0);
        lock (index)
        {
            // This item changed during the fetch. Changes to others don't count, or a large message opened during a sync would be fetched again for each of its pictures.
            if (fetchedAt < floor || changed.TryGetValue(key, out var at) && at > fetchedAt) return;
            Drop(key);
            index[key] = order.AddLast((key, new Entry(content, raw, weight)));
            size += weight;
            while (size > budget && order.Count > 1) Drop(order.First!.Value.Key);
        }
    }

    public void Invalidate(IReadOnlyCollection<MessageKey> keys)
    {
        if (keys.Count == 0) return;
        lock (index)
        {
            epoch++;
            if (changed.Count > 10_000) { changed.Clear(); floor = epoch; }
            foreach (var key in keys) { Drop(key); changed[key] = epoch; }
        }
    }

    void Drop(MessageKey key)
    {
        if (!index.Remove(key, out var node)) return;
        order.Remove(node);
        size -= node.Value.Value.Size;
    }
}

/// <summary>
/// Lets the message on screen go first. While anything is being fetched for the user, background fetches wait, and one that is
/// already running is cancelled, because a provider may serve only one request at a time.
/// </summary>
internal sealed class Priority
{
    readonly object gate = new();
    int foreground;
    TaskCompletionSource idle = Completed();
    CancellationTokenSource? background;

    static TaskCompletionSource Completed() { var done = new TaskCompletionSource(); done.SetResult(); return done; }

    public async Task<T> FirstAsync<T>(Func<Task<T>> fetch)
    {
        CancellationTokenSource? interrupted;
        lock (gate)
        {
            if (foreground++ == 0) idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            interrupted = background;
        }
        try
        {
            try { interrupted?.Cancel(); } catch (ObjectDisposedException) { }
            return await fetch().ConfigureAwait(false);
        }
        finally { lock (gate) if (--foreground == 0) idle.SetResult(); }
    }

    /// <returns>Done is false when it had to give way. Ask again.</returns>
    public async Task<(bool Done, T? Value)> WhenIdleAsync<T>(Func<CancellationToken, Task<T>> fetch, CancellationToken cancel)
    {
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        while (true)
        {
            Task wait;
            lock (gate)
            {
                if (foreground == 0) { background = mine; break; }
                wait = idle.Task;
            }
            await wait.WaitAsync(cancel).ConfigureAwait(false);
        }
        try { return (true, await fetch(mine.Token).LetGo().WaitAsync(mine.Token).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (mine.IsCancellationRequested && !cancel.IsCancellationRequested) { return (false, default); }
        finally { lock (gate) background = null; }
    }
}
