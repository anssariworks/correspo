namespace Correspo;

/// <summary>
/// What the user keeps writing in one mailbox, learned on this PC from their own sent mail, for the few words shown after the caret. Every member may be called from any thread.
/// </summary>
public interface IPhrases : IAsyncDisposable
{
    /// <summary>Starts or stops both learning and suggesting. Mail sent while it was off is never learned.</summary>
    Task UseAsync(bool on);
    /// <summary>What most probably follows, to be put right after the caret, or null where that isn't sure enough.</summary>
    /// <param name="line">The line up to the caret.</param>
    /// <param name="to">Who the email goes to, as its greeting names them.</param>
    Task<string?> SuggestAsync(string line, IReadOnlyList<MailAddress> to, CancellationToken cancel);
    /// <summary>What became of a suggestion: how many of its characters were taken, or 0 when something else was written.</summary>
    void Answer(string line, string words, int taken, IReadOnlyList<MailAddress> to);
    /// <summary>Forgets everything. Only mail sent from now on is learned again.</summary>
    Task ForgetAsync();
}
