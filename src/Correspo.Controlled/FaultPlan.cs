using System.Collections.Concurrent;

namespace Correspo.Controlled;

/// <summary>
/// Trouble on request. Faults stand between a client session and the service. Mail between the fictional people keeps flowing.
/// Delays run in real time, whatever clock the service uses.
/// </summary>
public sealed class FaultPlan
{
    readonly ConcurrentDictionary<string, TimeSpan> contentDelays = [];
    readonly ConcurrentDictionary<string, MailError> contentFailures = [], changeFailures = [];
    readonly ConcurrentDictionary<string, bool> denied = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentQueue<(NextSubmit Kind, string? Reason)> submits = [];
    volatile bool offline, expired, readOnly;

    internal enum NextSubmit { Normal, Reject, TimeOut, LoseAcknowledgement }
    internal event Action? ConnectionMayHaveChanged;

    /// <summary>Added to every request.</summary>
    public TimeSpan Latency { get; set; }
    /// <summary>Added to every submission, before the service sees it.</summary>
    public TimeSpan SubmitDelay { get; set; }

    public bool Offline { get => offline; set { offline = value; ConnectionMayHaveChanged?.Invoke(); } }
    public bool SessionExpired { get => expired; set { expired = value; ConnectionMayHaveChanged?.Invoke(); } }
    /// <summary>Reading works and every change is refused.</summary>
    public bool ReadOnly { get => readOnly; set => readOnly = value; }

    /// <param name="messageId">The item's <see cref="MessageKey.Id"/>.</param>
    public void DelayContent(string messageId, TimeSpan delay) => contentDelays[messageId] = delay;
    public void FailContent(string messageId, MailError error) => contentFailures[messageId] = error;
    /// <summary>Refuses changes to this one item, so a change to several partly fails.</summary>
    public void FailChange(string messageId, MailError error) => changeFailures[messageId] = error;

    /// <summary>The next submission is refused and nothing is stored. Calls queue up, one per submission.</summary>
    public void RejectNext(string reason) => submits.Enqueue((NextSubmit.Reject, reason));
    /// <summary>The next submission gets no answer and never arrives.</summary>
    public void TimeOutNextBeforeAcceptance() => submits.Enqueue((NextSubmit.TimeOut, null));
    /// <summary>The next submission is accepted and delivered, but the client isn't told.</summary>
    public void LoseNextAcknowledgement() => submits.Enqueue((NextSubmit.LoseAcknowledgement, null));

    /// <summary>Refuses clients access to a mailbox. A recall can't reach it either.</summary>
    public void DenyMailbox(string account) => denied[account] = true;
    public void AllowMailbox(string account) => denied.TryRemove(account, out _);

    public void Clear()
    {
        contentDelays.Clear();
        contentFailures.Clear();
        changeFailures.Clear();
        denied.Clear();
        submits.Clear();
        Latency = SubmitDelay = TimeSpan.Zero;
        offline = expired = readOnly = false;
        ConnectionMayHaveChanged?.Invoke();
    }

    internal bool IsDenied(string account) => denied.ContainsKey(account);
    internal MailError? ChangeFailure(string id) => changeFailures.TryGetValue(id, out var error) ? error : null;
    internal Connection Connection => offline ? Connection.Offline : expired ? Connection.SignInRequired : Connection.Online;
    internal (NextSubmit Kind, string? Reason) TakeSubmit() => submits.TryDequeue(out var next) ? next : default;

    internal async Task EnterAsync(string? account, bool write, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Check(account, write);
        if (Latency <= TimeSpan.Zero) return;
        await Task.Delay(Latency, cancel).ConfigureAwait(false);
        Check(account, write); // The connection may have gone while the request was on its way.
    }

    internal async Task ContentAsync(string id, CancellationToken cancel)
    {
        if (contentDelays.TryGetValue(id, out var delay)) await Task.Delay(delay, cancel).ConfigureAwait(false);
        if (contentFailures.TryGetValue(id, out var error)) throw new MailException(error, "The practice mailbox was told to fail this message.");
    }

    void Check(string? account, bool write)
    {
        if (offline) throw new MailException(MailError.Offline, "The practice mailbox is offline.");
        if (expired) throw new MailException(MailError.SignInRequired, "Your session has expired. Sign in again.");
        if (account != null && IsDenied(account)) throw new MailException(MailError.AccessDenied, "You don't have access to this mailbox.");
        if (write && readOnly) throw new MailException(MailError.ReadOnly, "This mailbox is read-only at the moment.");
    }
}
