using System.Collections.Concurrent;
using System.Globalization;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MimeKit;

namespace Correspo.Imap;

/// <summary>How far a message got. The word is on the disk before the step it stands for begins.</summary>
internal enum Trace { None, Looking, Began, Finishing, Accepted, Stored, Refused }

/// <summary>
/// Hands a message over by SMTP, to all of its recipients or to none. SMTP has one weak moment: once the final dot is out, a lost connection leaves open whether the server took the message. The journal
/// therefore says when that moment begins. Before it, a failure is certain and the message may be sent again. After it, only the message itself, found in the mailbox, can prove that it went out.
/// </summary>
internal sealed class Sending(Account account, ImapSettings settings, SignIn signIn, Notes journal, SentCopies copies, Action<MailException> locked)
{
    static readonly TimeSpan Answer = TimeSpan.FromMinutes(10);
    readonly ConcurrentDictionary<string, Task<SubmitResult>> underway = [];

    string Name => settings.Gmail ? "Gmail" : "The mail service";
    const string Kept = "sent:";
    Trace TraceOf(string digest) => journal[Kept + digest] is { } text && Enum.TryParse<Trace>(text, out var trace) ? trace : Trace.None;
    void Note(string digest, Trace trace) => journal[Kept + digest] = trace.ToString();

    /// <summary>The server has decided. A full disk can't change that, and must not make an accepted message look refused.</summary>
    void Settle(string digest, Trace trace) { try { Note(digest, trace); } catch (MailException) { } }

    static SubmitResult Refuse(string why) => new(SubmitOutcome.Rejected, why);

    /// <param name="keep">False for a receipt, which has no place among the mail the user wrote.</param>
    public async Task<SubmitResult> SubmitAsync(Submission s, bool keep, CancellationToken cancel)
    {
        if (s.DeferUntil != null) return Refuse("This mail service can't send a message later. Send it now, or keep it as a draft.");
        if (s.SharedMailbox != null) return Refuse("This mail account can't send from a shared mailbox.");
        if (!account.IsSelf(s.From.Address)) return Refuse($"This account can't send as {s.From.Address}. Choose one of its own addresses.");
        if (s.To.Count + s.Cc.Count + s.Bcc.Count == 0) return Refuse("Add somebody to send this message to.");
        while (true)
        {
            var mine = new TaskCompletionSource<SubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = underway.GetOrAdd(s.Token, mine.Task);
            if (running != mine.Task)
                try { return await running.WaitAsync(cancel).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { continue; }
            _ = Task.Run(async () =>
            {
                try { var result = await HandOverAsync(s, keep, cancel).ConfigureAwait(false); underway.TryRemove(s.Token, out _); mine.SetResult(result); }
                catch (OperationCanceledException) { underway.TryRemove(s.Token, out _); mine.SetCanceled(CancellationToken.None); }
                catch (Exception ex) { underway.TryRemove(s.Token, out _); mine.SetException(ex); }
            }, CancellationToken.None);
            _ = mine.Task.ContinueWith(static t => t.Exception, TaskScheduler.Default);
            // Whoever waits may stop waiting. A message past its last byte is followed to the end all the same.
            return await mine.Task.WaitAsync(cancel).ConfigureAwait(false);
        }
    }

    async Task<SubmitResult> HandOverAsync(Submission s, bool keep, CancellationToken cancel)
    {
        string digest = Notes.Digest(s.Token);
        var trace = TraceOf(digest);
        if (trace is Trace.Accepted or Trace.Stored) return new(SubmitOutcome.Accepted);
        // With a new journal the mailbox is searched before anything is sent. That this message only got as far as the search is noted first: if the search fails, or Correspo is closed, nothing has gone out.
        if (trace == Trace.None && journal.Incomplete) Note(digest, trace = Trace.Looking);
        if (trace is Trace.Finishing or Trace.Looking)
        {
            bool found = false;
            try { found = await copies.FindAsync(s.Token, cancel).ConfigureAwait(false); }
            // Not being able to look must not sound like a refusal, or the user would send it again.
            catch (Exception ex) when (trace == Trace.Looking && (ex is MailException or ImapCommandException or UnreadableException)) { throw Failures.Offline(Name); }
            catch (Exception ex) when (ex is MailException or ImapCommandException or UnreadableException) { }
            if (found) { Note(digest, Trace.Accepted); return new(SubmitOutcome.Accepted); }
            if (trace == Trace.Finishing) return new(SubmitOutcome.Unknown);
        }
        using var stream = new MemoryStream(s.Mime, false);
        using var message = await MimeMessage.LoadAsync(stream, cancel).ConfigureAwait(false);
        message.Headers.RemoveAll(HeaderId.Bcc); message.Headers.RemoveAll(HeaderId.ResentBcc);
        MailAddress[] people = [.. s.To.Concat(s.Cc).Concat(s.Bcc).DistinctBy(a => a.Address, StringComparer.OrdinalIgnoreCase)];

        // The copy for Sent waits on the disk, so that a crash between sending and storing can't lose it.
        keep &= !settings.Gmail;
        if (keep) copies.Prepare(digest, s);
        Note(digest, Trace.Began);
        bool over = false;
        using var client = await EnterAsync(cancel).ConfigureAwait(false);
        try
        {
            if (client.MaxSize > 0 && s.Mime.Length > client.MaxSize) return Drop(digest, $"This message is {Size(s.Mime.Length)}, and {Lower(Name)} takes at most {Size(client.MaxSize)}. Send large files as links.");
            bool foreign = people.Append(s.From).Any(a => !a.Address.All(char.IsAscii));
            if (foreign && !client.Capabilities.Contains(SmtpCapability.UTF8)) return Drop(digest, $"{Name} can't deliver to addresses with letters outside the English alphabet.");
            var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos; format.International = foreign;
            // From the last byte on the answer is awaited even if the user has lost patience, because without it nobody knows.
            using var stop = new CancellationTokenSource();
            var gate = new Lock();
            using var caller = cancel.UnsafeRegister(_ => { lock (gate) if (!over) stop.Cancel(); }, null);
            var request = new Handover(message, s.From, people, () =>
            {
                lock (gate)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    Note(digest, Trace.Finishing);
                    over = true;
                    stop.CancelAfter(Answer);
                }
            });
            await client.SendAsync(format, request, stop.Token).ConfigureAwait(false);
            Settle(digest, Trace.Accepted);
        }
        catch (SmtpCommandException ex)
        {
            // An answer to the final dot is an answer: the message was not taken.
            return Drop(digest, Why(ex));
        }
        catch (Exception ex) when (Failures.Broken(ex) || ex is OperationCanceledException or NotSupportedException or InvalidOperationException)
        {
            if (over) return new(SubmitOutcome.Unknown);
            cancel.ThrowIfCancellationRequested();
            throw Failures.Offline(Name, ex);
        }
        await SignIn.LeaveAsync(client).ConfigureAwait(false);
        return new(SubmitOutcome.Accepted, SentItem: keep ? await copies.KeepAsync(digest, () => Note(digest, Trace.Stored)).ConfigureAwait(false) : null);
    }

    async Task<SmtpClient> EnterAsync(CancellationToken cancel)
    {
        try { return await signIn.OutgoingAsync(cancel).ConfigureAwait(false); }
        catch (MailException ex) { locked(ex); throw; }
    }
    /// <summary>Whether the outgoing server lets the user in again.</summary>
    public async Task KnockAsync(CancellationToken cancel) { using var client = await signIn.OutgoingAsync(cancel).ConfigureAwait(false); await SignIn.LeaveAsync(client).ConfigureAwait(false); }

    SubmitResult Drop(string digest, string why)
    {
        Settle(digest, Trace.Refused);
        copies.Discard(digest);
        return Refuse(why);
    }

    string Why(SmtpCommandException ex)
    {
        bool later = (int)ex.StatusCode is >= 400 and < 500;
        return ex.ErrorCode switch
        {
            SmtpErrorCode.RecipientNotAccepted when ex.Mailbox is { Address: var who } => $"{Name} doesn't accept the address {who}{(later ? " right now. Try again later" : ". Check it")}. Nobody has received the message.",
            SmtpErrorCode.SenderNotAccepted => $"{Name} doesn't let this account send as {ex.Mailbox?.Address ?? "this address"}. Nobody has received the message.",
            _ when (int)ex.StatusCode == 552 || ex.ResponseText?.Contains("size", StringComparison.OrdinalIgnoreCase) == true => $"{Name} found this message too large. Nobody has received it.",
            _ when later => $"{Name} doesn't take messages right now. Nobody has received this one. Try again later.",
            _ => $"{Name} refused this message, perhaps because of its content or a daily limit. Nobody has received it."
        };
    }
    static string Lower(string name) => name.StartsWith("The ", StringComparison.Ordinal) ? "t" + name[1..] : name;
    static string Size(long bytes) => (bytes / 1_000_000.0).ToString(bytes >= 10_000_000 ? "0" : "0.0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>
    /// NotFound only while the journal proves that the last byte never left. After that the message has to turn up in the mailbox. If it doesn't, the answer stays Pending for good: no service promises
    /// how soon a message it accepted becomes visible, and a second copy can't be taken back.
    /// </summary>
    public async Task<SubmissionState> StateAsync(string token, CancellationToken cancel)
    {
        if (underway.ContainsKey(token)) return SubmissionState.Pending;
        string digest = Notes.Digest(token);
        switch (TraceOf(digest))
        {
            case Trace.Accepted or Trace.Stored: return SubmissionState.Accepted;
            case Trace.Refused: return SubmissionState.Rejected;
            case Trace.Began: return SubmissionState.NotFound;
            case Trace.None when !journal.Incomplete: return SubmissionState.NotFound;
            // The notes from before are gone, and this question shows that the message may have been on its way.
            case Trace.None: Note(digest, Trace.Finishing); break;
        }
        bool looking = TraceOf(digest) == Trace.Looking;
        if (!await copies.FindAsync(token, cancel).ConfigureAwait(false)) return looking ? SubmissionState.NotFound : SubmissionState.Pending;
        Note(digest, Trace.Accepted);
        return SubmissionState.Accepted;
    }

    /// <summary>The writer has decided about a message nobody can tell about. One that arrived gets its copy in Sent.</summary>
    public async Task DecideAsync(string token, bool went, CancellationToken cancel)
    {
        string digest = Notes.Digest(token); if (underway.ContainsKey(token) || TraceOf(digest) is Trace.Accepted or Trace.Stored or Trace.Refused) return;
        Note(digest, went ? Trace.Accepted : Trace.Refused);
        if (went) await copies.KeepAsync(digest, () => Note(digest, Trace.Stored)).WaitAsync(cancel).ConfigureAwait(false); else copies.Discard(digest);
    }

    /// <summary>Gives messages that may already be with the server a moment to hear about it before the app closes.</summary>
    public async Task CloseAsync() { try { await Task.WhenAll(underway.Values).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch (Exception ex) when (ex is MailException or OperationCanceledException or TimeoutException) { } }

    public Task ResumeAsync(CancellationToken cancel) => copies.ResumeAsync(TraceOf, digest => Note(digest, Trace.Stored), cancel);

    /// <summary>One transaction. The first refused recipient ends it for everybody, and the last byte is announced before it goes out.</summary>
    sealed class Handover : SmtpSendRequest, ITransferProgress
    {
        readonly Action finishing;
        bool told;
        public Handover(MimeMessage message, MailAddress from, IEnumerable<MailAddress> to, Action finishing) : base(message, new MailboxAddress("", from.Address), to.Select(a => new MailboxAddress("", a.Address)))
        {
            this.finishing = finishing;
            TransferProgress = this;
        }
        public void Report(long bytes, long total) { if (told || bytes < total) return; told = true; finishing(); }
        public void Report(long bytes) { }
    }
}
