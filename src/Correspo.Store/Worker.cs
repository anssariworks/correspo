namespace Correspo;

/// <summary>
/// Repeats one job whenever it's asked to. Requests made during a run share the next run. After a failure it tries again by
/// itself, waiting longer each time. A hint from the provider shortens that wait, but not to less than half a minute. A direct request always does.
/// A hint that came during a run that was refused has its answer already.
/// A successful run may name the time after which it wants to run again.
/// </summary>
internal sealed class Worker(Func<CancellationToken, Task<TimeSpan?>> run, TimeProvider clock, Action<Exception?> finished)
{
    readonly object gate = new();
    readonly SemaphoreSlim wake = new(0, 1);
    TaskCompletionSource? next;
    TimeSpan retry = Timeout.InfiniteTimeSpan;
    int failures;
    /// <summary>Asking again without the user would only fail again, or raise another prompt.</summary>
    bool locked;
    long failed;
    static readonly TimeSpan Rest = TimeSpan.FromSeconds(25), Slowly = TimeSpan.FromMinutes(1), Longest = TimeSpan.FromMinutes(5);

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

    public void Notify() { lock (gate) if (failures == 0 || !locked && clock.GetElapsedTime(failed) >= Rest) Wake(); }

    /// <summary>What stood in the way may be gone, so there is no reason to wait any longer.</summary>
    public void Hurry() { lock (gate) Wake(); }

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
                    failures = problem == null ? 0 : failures + 1; failed = clock.GetTimestamp();
                    var error = (problem as MailException)?.Error; locked = error == MailError.SignInRequired;
                    var wait = TimeSpan.FromSeconds(Math.Min(Longest.TotalSeconds, Math.Pow(2, Math.Min(failures, 10))));
                    // A refusal can pass as well: a rule of the organisation, a licence, one folder. It is only not worth a hurry.
                    retry = problem == null ? again ?? Timeout.InfiniteTimeSpan : locked ? Timeout.InfiniteTimeSpan : error == MailError.AccessDenied && wait < Slowly ? Slowly : wait;
                }
                finished(problem);
                if (problem is MailException { Error: MailError.AccessDenied }) lock (gate) if (next == null) wake.Wait(0, CancellationToken.None);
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
