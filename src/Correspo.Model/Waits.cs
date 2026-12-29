namespace Correspo;

/// <summary>Waiting for work that belongs to somebody else, with an end to one's patience.</summary>
public static class Waits
{
    /// <summary>For work that nobody follows once the wait for it is over. Whoever waited has been told that it took too long, so what goes wrong with it later is no news to anybody.</summary>
    public static Task<T> LetGo<T>(this Task<T> work) { ((Task)work).LetGo(); return work; }
    /// <inheritdoc cref="LetGo{T}"/>
    public static Task LetGo(this Task work)
    {
        _ = work.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return work;
    }
}
