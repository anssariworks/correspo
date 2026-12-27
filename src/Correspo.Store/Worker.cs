namespace Correspo;

/// <summary>
/// Repeats one job whenever it's asked to. Requests made during a run share the next run. After a failure it tries again by
/// itself, waiting longer each time, and hints from the provider don't shorten that wait. A direct request does.
/// A successful run may name the time after which it wants to run again.
/// </summary>
internal sealed class Worker(Func<CancellationToken, Task<TimeSpan?>> run, TimeProvider clock, Action<Exception?> finished)
{
    readonly object gate = new();
    readonly SemaphoreSlim wake = new(0, 1);
    TaskCompletionSource? next;
    TimeSpan retry = Timeout.InfiniteTimeSpan;
    int failures;

    /// <summary>Completes with the outcome of a run that started after this call.</summary>
    public Task Request()
    {
        lock (gate)
        {
            next ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            Wake();
            return next.Task;
        }
    }

    public void Notify() { lock (gate) if (failures == 0) Wake(); }

    void Wake() { if (wake.CurrentCount == 0) wake.Release(); }

    public async Task LoopAsync(CancellationToken cancel)
    {
        TaskCompletionSource? waiting = null;
        try
        {
            while (true)
            {
                await SleepAsync(cancel).ConfigureAwait(false);
                lock (gate) (waiting, next) = (next, null);
                Exception? problem = null;
                TimeSpan? again = null;
                try { again = await run(cancel).ConfigureAwait(false); }
                catch (Exception ex) when (!cancel.IsCancellationRequested) { problem = ex; }
                lock (gate)
                {
                    failures = problem == null ? 0 : failures + 1;
                    // Asking again without the user would only fail again, or raise another prompt.
                    retry = problem == null ? again ?? Timeout.InfiniteTimeSpan
                        : problem is MailException { Error: MailError.SignInRequired or MailError.AccessDenied } ? Timeout.InfiniteTimeSpan
                        : TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, Math.Min(failures, 10))));
                }
                finished(problem);
                if (problem == null) waiting?.TrySetResult();
                else if (waiting != null) { waiting.TrySetException(problem); _ = waiting.Task.Exception; }
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested) { }
        finally
        {
            waiting?.TrySetCanceled(CancellationToken.None);
            lock (gate) { next ??= new(TaskCreationOptions.RunContinuationsAsynchronously); next.TrySetCanceled(CancellationToken.None); }
        }
    }

    async Task SleepAsync(CancellationToken cancel)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var woken = wake.WaitAsync(either.Token);
        var due = Task.Delay(retry, clock, either.Token);
        await Task.WhenAny(woken, due).ConfigureAwait(false);
        await either.CancelAsync().ConfigureAwait(false);
        await woken.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await due.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancel.ThrowIfCancellationRequested();
    }
}
