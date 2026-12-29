using System.Runtime.CompilerServices;
using MailKit;
using MailKit.Net.Imap;

namespace Correspo.Imap;

/// <summary>
/// A mailbox on any mail server, over IMAP and SMTP, with Gmail understood for what it is. The server is the truth. The directory holds only what a server has no place for: the journal of sending,
/// dates of follow-ups, where a Gmail message was filed, and receipts that were answered.
/// </summary>
public sealed class ImapProvider : IMailProvider, IDraftFolder
{
    readonly Account account;
    readonly bool gmail;
    readonly TimeProvider clock;
    readonly Notes notes, journal;
    readonly SignIn signIn;
    readonly Line reading, syncing, listening;
    readonly Folders folders;
    readonly Mapping mapping;
    readonly Whereabouts where;
    readonly Reader reader;
    readonly Changes changes;
    readonly Sending sending;
    readonly MailboxDrafts drafts;
    readonly Replies replies;
    readonly Watcher watcher;
    readonly Task watching;
    readonly SemaphoreSlim pass = new(1);
    readonly CancellationTokenSource closing = new();
    readonly Lock gate = new();
    readonly List<Task> errands = [];
    Connection connection = Connection.Connecting;
    Task events = Task.CompletedTask;
    bool disposed, knocking;
    volatile bool barred;

    /// <param name="directory">A private folder for this account alone. Losing it loses due dates and places, never mail, and no message is sent twice because of it.</param>
    public ImapProvider(Account account, ImapSettings settings, ICredentials who, string directory, TimeProvider clock)
    {
        _ = (settings.Incoming.Protection, settings.Outgoing.Protection);
        (this.account, gmail, this.clock) = (account, settings.Gmail, clock);
        Info = new(gmail ? "gmail" : "imap", gmail ? "Gmail" : "Mail account", true, Capability.Read | Capability.ChangeState | Capability.Move | Capability.Delete | Capability.Send | Capability.ManageFolders,
            "The mail service keeps the flag of a follow-up. Its due date, its reminder and that it is complete are kept on this PC only. Messages can't be scheduled for later.");
        (notes, journal) = (new(Path.Combine(directory, "notes.log"), clock), new(Path.Combine(directory, "sending.log"), clock));
        signIn = new(settings, who, clock);
        (reading, syncing, listening) = (new(signIn, clock, Report), new(signIn, clock, Report), new(signIn, clock, Report));
        folders = new(account.Id, gmail, notes);
        var labels = new Labels(folders, notes);
        mapping = new(account, gmail, labels, notes);
        where = new(clock);
        reader = new(reading, folders, mapping, where, gmail);
        changes = gmail ? new GmailChanges(reading, folders, mapping, notes, reader, labels, where) : new Changes(reading, folders, mapping, notes, reader);
        sending = new(account, settings, signIn, journal, new(directory, account, gmail, settings.FilesSent, syncing, folders, reader, clock, Announce), Locked);
        replies = new(account, gmail, reading, folders, reader, where, notes, sending, clock);
        drafts = new(gmail, reading, folders, reader, mapping, clock);
        watcher = new(listening, folders, clock, Announce, Alive);
        watching = Task.Run(() => watcher.RunAsync(closing.Token));
    }

    /// <summary>Signs in to both servers and sends nothing.</summary>
    /// <returns>Null when both work, otherwise one sentence that says which one didn't and what to do.</returns>
    public static Task<string?> TryAsync(ImapSettings settings, ICredentials who, CancellationToken cancel) => new SignIn(settings, who, TimeProvider.System).TryAsync(cancel);
    /// <summary>The certificates that servers on this PC made for themselves, to be remembered from now on. Null where there is nothing to remember.</summary>
    public static async Task<(string? Incoming, string? Outgoing)> CertificatesAsync(ImapSettings settings, CancellationToken cancel)
    {
        var both = await Task.WhenAll(SignIn.CertificateAsync(new ImapClient(), settings.Incoming, cancel), SignIn.CertificateAsync(new MailKit.Net.Smtp.SmtpClient(), settings.Outgoing, cancel)).ConfigureAwait(false);
        return (both[0], both[1]);
    }
    /// <summary>The user signed in again, perhaps with other servers. The mailbox stays open.</summary>
    public void Use(ImapSettings settings) => signIn.Use(settings);

    public ProviderInfo Info { get; }
    public Connection Connection { get { lock (gate) return connection; } }
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed;

    // Connection and events

    void Report(MailException? problem)
    {
        if (problem == null && barred) { Knock(); return; }
        var now = problem == null ? Connection.Online : problem.Error == MailError.SignInRequired ? Connection.SignInRequired : problem.Error == MailError.Invalid ? Connection.Failed : Connection.Offline;
        lock (gate)
        {
            if (disposed || connection == now) return;
            connection = now;
            Raise(() => ConnectionChanged?.Invoke(now));
        }
        if (problem != null) watcher.Nudge();
    }

    /// <summary>The outgoing server refused. Reading may go on, but the user has to know, and nobody would try again while the account isn't online. So every sign of life leads to another look, as often as <see cref="SignIn"/> allows.</summary>
    void Locked(MailException problem)
    {
        if (problem.Error == MailError.SignInRequired) { barred = true; Report(problem); }
        else watcher.Nudge();
    }
    void Knock()
    {
        lock (gate) { if (knocking) return; knocking = true; }
        Errand(async token =>
        {
            try { await sending.KnockAsync(token).ConfigureAwait(false); barred = false; }
            catch (MailException ex) when (ex.Error != MailError.SignInRequired) { barred = false; }
            finally { lock (gate) knocking = false; }
            Report(null);
        });
    }

    void Announce() { lock (gate) if (!disposed) Raise(() => Changed?.Invoke(account.Id)); }

    /// <summary>Listeners hear what happened in its order, without a lock and never on the thread of a connection, so they may call straight back.</summary>
    void Raise(Action notify) { lock (gate) events = events.ContinueWith(_ => notify(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default); }

    /// <summary>The listening connection stands. If it had to be made again, the other two are probably dead as well and only don't know it yet.</summary>
    void Alive(bool again)
    {
        if (again) { reading.Doubt(); syncing.Doubt(); }
        Report(null);
        Errand(sending.ResumeAsync);
    }

    /// <summary>Something worth doing that nobody waits for. If it fails, it is tried again with the next connection or left alone.</summary>
    void Errand(Func<CancellationToken, Task> work)
    {
        lock (gate)
        {
            if (disposed) return;
            errands.RemoveAll(t => t.IsCompleted);
            errands.Add(Task.Run(async () =>
            {
                try { await work(closing.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is MailException or CommandException or UnreadableException or OperationCanceledException or IOException or FormatException or ObjectDisposedException) { }
            }));
        }
    }

    /// <summary>Whatever goes wrong below arrives as one sentence.</summary>
    async Task<T> AskAsync<T>(string of, Func<Task<T>> work)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (of != account.Id) throw new MailException(MailError.NotFound, "This account isn't available any more.");
        try { return await work().ConfigureAwait(false); }
        catch (Exception ex) when (Told(ex) is { } told) { throw told; }
    }
    static MailException? Told(Exception ex) => ex switch
    {
        MailException or OperationCanceledException or ObjectDisposedException => null,
        ImapCommandException refused => Failures.Command(refused),
        UnreadableException => new(MailError.Rejected, "The mail service gave an answer Correspo can't read."),
        _ => new(MailError.Rejected, "Something unexpected happened while talking to the mail service.", ex)
    };

    // Reading

    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) => Task.FromResult<IReadOnlyList<Account>>([account]);

    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => AskAsync<IReadOnlyList<MailFolder>>(account, async () => [.. (await syncing.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false)).Select(folders.Tell)]);

    public async IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, [EnumeratorCancellation] CancellationToken cancel)
    {
        await AskAsync(account, async () => { await pass.WaitAsync(cancel).ConfigureAwait(false); return true; }).ConfigureAwait(false);
        try
        {
            await using var pages = new MailSync(syncing, folders, mapping, where, notes, gmail, clock, cursor).RunAsync(cancel).GetAsyncEnumerator(cancel);
            while (await AskAsync(account, () => pages.MoveNextAsync().AsTask()).ConfigureAwait(false)) yield return pages.Current;
        }
        finally { pass.Release(); }
    }

    public Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel) => AskAsync(key.Account, async () => new RawMessage { Mime = await reader.BytesAsync(key.Id, "", cancel).ConfigureAwait(false) });

    public Task<RawMessage> TextAsync(MessageKey key, bool awaited, CancellationToken cancel) => AskAsync(key.Account, async () =>
        await reader.TextAsync(key.Id, cancel).ConfigureAwait(false) ?? new RawMessage { Mime = await reader.BytesAsync(key.Id, "", cancel).ConfigureAwait(false) });

    /// <summary>A file is one part on the server, or it is named and cut out of the complete message by the same code that shows it.</summary>
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel) => AskAsync(key.Account, async () =>
        attachmentId.StartsWith(Divided.Named) ? await reader.FileAsync(key.Id, attachmentId, cancel).ConfigureAwait(false) : new Formats.MessageFormats().Attachment(new() { Mime = await reader.BytesAsync(key.Id, "", cancel).ConfigureAwait(false) }, attachmentId) ?? throw new MailException(MailError.NotFound, "This attachment is no longer in the message."));

    // Changing

    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        if (change.Items.Count == 0) return [];
        var results = await AskAsync(account.Id, async () =>
        {
            var own = change.Items.Where(k => k.Account == account.Id).ToArray();
            if (change is not MailChange.AnswerReceipt answer) return await changes.ApplyAsync(change with { Items = own }, cancel).ConfigureAwait(false);
            List<ItemResult> answers = [];
            foreach (var key in own) answers.Add(await replies.ReceiptAsync(key, answer.Send, cancel).ConfigureAwait(false));
            return answers;
        }).ConfigureAwait(false);
        if (results.Any(r => r.Ok)) Announce();
        var known = results.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
        return [.. change.Items.Select(k => known.GetValueOrDefault(k) ?? new(k, false, MailError.NotFound, Failures.Gone))];
    }

    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) =>
        AskAsync(account, async () => { var made = await reading.RunAsync((c, t) => folders.CreateAsync(c, parentId, name, t), cancel, repeat: false).ConfigureAwait(false); Announce(); return made; });
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) =>
        AskAsync(account, async () => { var renamed = await reading.RunAsync((c, t) => folders.RenameAsync(c, id, name, t), cancel).ConfigureAwait(false); Announce(); return renamed; });
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) =>
        AskAsync(account, async () => { try { await changes.DeleteFolderAsync(account, id, cancel).ConfigureAwait(false); } finally { Announce(); } return true; });

    // Sending

    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel) => AskAsync(submission.Account, async () =>
    {
        var result = await sending.SubmitAsync(submission, true, cancel).ConfigureAwait(false);
        if (result.Outcome != SubmitOutcome.Accepted) return result;
        Announce();
        Errand(token => replies.MarkAsync(submission.Mime, token));
        return result;
    });
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => AskAsync(account, async () =>
    {
        var state = await sending.StateAsync(token, cancel).ConfigureAwait(false);
        if (state == SubmissionState.Accepted) Errand(sending.ResumeAsync);
        return state;
    });
    public Task DecideAsync(string account, string token, bool went, CancellationToken cancel) => AskAsync(account, async () => { await sending.DecideAsync(token, went, cancel).ConfigureAwait(false); return true; });
    /// <summary>Nothing is ever scheduled with the service, so a message that was handed over is out.</summary>
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => AskAsync(account, () => Task.FromResult(false));

    public Task<(OnlineDraft? Draft, DraftFate Fate)> DraftAsync(string account, string? id, string mark, CancellationToken cancel) => AskAsync(account, () => drafts.FindAsync(id, mark, cancel));
    public bool Replaces => false;
    public Task<OnlineDraft> PutDraftAsync(Submission draft, string? over, CancellationToken cancel) => AskAsync(draft.Account, () => drafts.PutAsync(draft, cancel));

    public async ValueTask DisposeAsync()
    {
        Task[] left;
        lock (gate) { if (disposed) return; disposed = true; left = [.. errands, events]; }
        await sending.CloseAsync().ConfigureAwait(false);
        await closing.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(watching, listening.DisposeAsync().AsTask(), reading.DisposeAsync().AsTask(), syncing.DisposeAsync().AsTask()).ConfigureAwait(false);
        await Task.WhenAll(left).ConfigureAwait(false);
        notes.Dispose(); journal.Dispose();
        closing.Dispose();
    }
}
