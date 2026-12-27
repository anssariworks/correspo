using MailKit;
using MailKit.Net.Imap;

namespace Correspo.Imap;

/// <summary>
/// One connection to the incoming server, lent to one piece of work at a time. Services allow only a few for each account, so there are three in all: for the reader, for the sync and for listening.
/// </summary>
internal sealed class Line(SignIn signIn, TimeProvider clock, Action<MailException?> report) : IAsyncDisposable
{
    /// <summary>Breaking off a command costs the connection. One that nobody waits for any more gets a moment to finish.</summary>
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(3), Usual = TimeSpan.FromMinutes(2), Trusted = TimeSpan.FromMinutes(1);

    readonly SemaphoreSlim turn = new(1);
    readonly CancellationTokenSource closing = new();
    ImapClient? client;
    long used;
    volatile bool doubtful;

    /// <summary>The PC was asleep or the network changed, so the next piece of work starts on a new connection.</summary>
    public void Doubt() => doubtful = true;

    /// <param name="repeat">The work may run a second time from its start after a lost connection. Without it, an old connection is tested first.</param>
    public async Task<T> RunAsync<T>(Func<ImapClient, CancellationToken, Task<T>> work, CancellationToken cancel, bool repeat = true, TimeSpan? limit = null)
    {
        ObjectDisposedException.ThrowIf(closing.IsCancellationRequested, this);
        using (var either = CancellationTokenSource.CreateLinkedTokenSource(cancel, closing.Token))
            try { await turn.WaitAsync(either.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { cancel.ThrowIfCancellationRequested(); throw Closed(); }
        var job = Task.Run(() => HoldAsync(work, repeat, limit ?? Usual, cancel), CancellationToken.None);
        try { return await job.WaitAsync(cancel).ConfigureAwait(false); }
        catch (OperationCanceledException) { _ = job.ContinueWith(static t => t.Exception, TaskScheduler.Default); throw; }
    }
    public Task RunAsync(Func<ImapClient, CancellationToken, Task> work, CancellationToken cancel, bool repeat = true, TimeSpan? limit = null) =>
        RunAsync(async (c, t) => { await work(c, t).ConfigureAwait(false); return true; }, cancel, repeat, limit);

    static MailException Closed() => new(MailError.Offline, "The mail account is being closed.");

    async Task<T> HoldAsync<T>(Func<ImapClient, CancellationToken, Task<T>> work, bool repeat, TimeSpan limit, CancellationToken cancel)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            if (limit != Timeout.InfiniteTimeSpan) stop.CancelAfter(limit);
            using var hurry = cancel.UnsafeRegister(static s => ((CancellationTokenSource)s!).CancelAfter(Grace), stop);
            for (bool again = false; ; again = true)
                try
                {
                    await ReadyAsync(repeat, stop.Token).ConfigureAwait(false);
                    var result = await work(client!, stop.Token).ConfigureAwait(false);
                    used = clock.GetTimestamp();
                    report(null);
                    return result;
                }
                catch (MailException ex) when (client == null) { Tell(ex); throw; }
                catch (FolderNotFoundException) { throw new MailException(MailError.NotFound, Failures.NoFolder); }
                catch (ImapProtocolException ex) when (ex.ErrorType is ProtocolErrorType.InvalidResponse or ProtocolErrorType.ResponseTooLarge)
                {
                    Drop();
                    if (again || !repeat) throw new UnreadableException(ex);
                }
                catch (Exception ex) when (Failures.Broken(ex) || ex is OperationCanceledException)
                {
                    Drop();
                    if (repeat && !again && !stop.IsCancellationRequested) continue;
                    cancel.ThrowIfCancellationRequested();
                    if (closing.IsCancellationRequested) throw Closed();
                    var told = Failures.Offline("The mail service", ex);
                    report(told);
                    throw told;
                }
        }
        finally { turn.Release(); }

        void Tell(MailException ex) { if (!cancel.IsCancellationRequested && !closing.IsCancellationRequested) report(ex); }
    }

    async Task ReadyAsync(bool repeat, CancellationToken cancel)
    {
        if (doubtful) { doubtful = false; Drop(); }
        if (client is { IsConnected: true, IsAuthenticated: true })
        {
            if (repeat || clock.GetElapsedTime(used) < Trusted) return;
            try { await client.NoOpAsync(cancel).ConfigureAwait(false); return; }
            catch (Exception ex) when (Failures.Broken(ex)) { }
        }
        Drop();
        client = await signIn.IncomingAsync(cancel).ConfigureAwait(false);
    }

    void Drop() { client?.Dispose(); client = null; }

    /// <summary>Opens a folder, or goes on with it when it is open already.</summary>
    /// <param name="validity">The numbering the caller knows. Under another one the same number is another message.</param>
    public static async Task<ImapFolder> OpenAsync(ImapClient client, string path, bool write, uint? validity, CancellationToken cancel, bool afresh = false)
    {
        var folder = (ImapFolder)await client.GetFolderAsync(path, cancel).ConfigureAwait(false);
        if (afresh || !folder.IsOpen || write && folder.Access != FolderAccess.ReadWrite) await folder.OpenAsync(write ? FolderAccess.ReadWrite : FolderAccess.ReadOnly, cancel).ConfigureAwait(false);
        return validity == null || folder.UidValidity == validity ? folder : throw Failures.Missing();
    }

    /// <summary>What the server says about these messages and no others. While it answers it may also mention what another program just did, and MailKit hands that over as if it had been asked for.</summary>
    public static async Task<IReadOnlyList<IMessageSummary>> FetchAsync(ImapFolder folder, IReadOnlyCollection<uint> uids, FetchRequest request, CancellationToken cancel)
    {
        var asked = uids as HashSet<uint> ?? [.. uids];
        return [.. (await folder.FetchAsync([.. asked.Order().Select(u => new UniqueId(u))], request, cancel).ConfigureAwait(false)).Where(m => asked.Contains(m.UniqueId.Id))];
    }

    public async ValueTask DisposeAsync()
    {
        closing.Cancel();
        await turn.WaitAsync().ConfigureAwait(false);
        if (client is { IsConnected: true } open) await SignIn.LeaveAsync(open).ConfigureAwait(false);
        Drop();
    }
}
