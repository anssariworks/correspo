using System.Runtime.CompilerServices;
using System.Text.Json;
using Correspo.Formats;

namespace Correspo.Graph;

/// <summary>One Microsoft 365 mailbox, reached through Microsoft Graph with the sign-in of its owner.</summary>
public sealed partial class GraphProvider : IMailProvider, IDraftFolder
{
    static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(30);
    static readonly ProviderInfo everybody = new("microsoft", "Microsoft 365", true, Capability.Read | Capability.ChangeState | Capability.Move | Capability.Delete | Capability.Send | Capability.ManageFolders
        | Capability.Calendar | Capability.Directory | Capability.AutomaticReplies | Capability.Rules | Capability.SendLater,
        "Microsoft announces new mail only to servers, so Correspo asks for it: in the Inbox every half minute, in other folders every five minutes.");

    readonly TimeProvider clock;
    readonly GraphMailFolders folders;
    readonly GraphMailSending sending;
    readonly GraphMailDrafts drafts;
    readonly GraphMailChanges changes;
    readonly GraphMailWatch watch;
    readonly Learned learned = new();
    readonly GraphMailNotes notes;
    readonly GraphRecall recall;
    readonly GraphMailText text;
    int disposed;

    /// <param name="directory">A private folder for this account alone, for what Microsoft 365 won't keep with a message.</param>
    public GraphProvider(Account account, ICredentials who, TimeProvider clock, string directory) : this(account, who, clock, null, LookEvery, directory) { }

    /// <param name="handler">Checks pass a stand-in, so nothing leaves the PC.</param>
    internal GraphProvider(Account account, ICredentials who, TimeProvider clock, HttpMessageHandler? handler, TimeSpan interval, string? directory = null)
    {
        (Owner, this.clock, Client) = (account, clock, new(who, clock, handler));
        text = new(Client);
        folders = new(Client, account, clock);
        notes = new(directory);
        sending = new(Client, folders, notes, account, clock, () => watch!.Expect());
        changes = new(Client, folders, sending, notes, account); drafts = new(Client, folders, sending, account, clock);
        watch = new(Client, folders, sending, clock, interval, () => Client.Raise(() => Changed?.Invoke(account.Id)));
        recall = new(Client, folders, notes, account, clock);
        Info = recall.Offered ? everybody with { Capabilities = everybody.Capabilities | Capability.Recall } : everybody;
        Complete(account, clock, interval);
    }

    /// <summary>For the calendar, people, automatic replies and rules of the same mailbox.</summary>
    internal GraphClient Client { get; }
    internal Account Owner { get; }

    public ProviderInfo Info { get; }
    public Connection Connection => Client.Connection;
    public event Action<Connection>? ConnectionChanged { add => Client.ConnectionChanged += value; remove => Client.ConnectionChanged -= value; }
    public event Action<string>? Changed;
    /// <summary>How long each part of a request took that somebody waited for. Figures only, no word of any message.</summary>
    public event Action<string>? Timed { add => Client.Timed += value; remove => Client.Timed -= value; }

    /// <summary>Everything runs away from the caller's thread, and every problem leaves as one sentence.</summary>
    Task<T> RunAsync<T>(string account, Func<Task<T>> work, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) == 1, this);
        return Task.Run(async () =>
        {
            Said.Meant(Owner.Id, account);
            try { return await work().ConfigureAwait(false); }
            catch (Exception ex) when (Explain(ex) is { } told) { throw told; }
        }, cancel);
    }
    static MailException? Explain(Exception ex) => ex switch
    {
        GraphException known => known.Told(),
        // An answer whose parts aren't what they should be.
        InvalidOperationException or KeyNotFoundException or JsonException or FormatException when ex is not ObjectDisposedException => new(MailError.Rejected, "Microsoft 365 answered with something Correspo can't read.", ex),
        _ => null
    };

    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) => cancel.IsCancellationRequested ? Task.FromCanceled<IReadOnlyList<Account>>(cancel) : Task.FromResult<IReadOnlyList<Account>>([Owner]);
    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => RunAsync<IReadOnlyList<MailFolder>>(account, async () =>
    {
        var shown = await folders.ShownAsync(cancel).ConfigureAwait(false);
        var read = await changes.ReadHereAsync(cancel).ConfigureAwait(false);
        return read.Count == 0 ? shown : [.. shown.Select(f => f with { Unread = Math.Max(0, f.Unread - read.GetValueOrDefault(f.Id)) })];
    }, cancel);

    public async IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, [EnumeratorCancellation] CancellationToken cancel)
    {
        Finished? done = null;
        watch.Begin();
        try
        {
            var pages = new GraphMailSync(Client, folders, Owner, clock, cursor, learned, notes, f => done = f).RunAsync(cancel).GetAsyncEnumerator(cancel);
            await using var closing = pages.ConfigureAwait(false);
            while (await RunAsync(account, () => pages.MoveNextAsync().AsTask(), cancel).ConfigureAwait(false)) yield return pages.Current;
        }
        finally { watch.End(done); }
    }

    public Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel) => RunAsync(key.Account, async () => new RawMessage { Mime = await MimeAsync(key, cancel).ConfigureAwait(false) }, cancel);
    public Task<RawMessage> TextAsync(MessageKey key, bool awaited, CancellationToken cancel) => RunAsync(key.Account, async () =>
        await text.ReadAsync(key.Id, cancel, awaited).ConfigureAwait(false) ?? new RawMessage { Mime = await MimeAsync(key, cancel, awaited).ConfigureAwait(false) }, cancel);
    /// <summary>A file is named by the service, or by its place in the MIME that <see cref="ContentAsync"/> returns, as for every provider that returns MIME.</summary>
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel) => RunAsync(key.Account, async () =>
        attachmentId.StartsWith(GraphMailText.Named) ? await text.FileAsync(key.Id, attachmentId, cancel).ConfigureAwait(false) : new MessageFormats().Attachment(new() { Mime = await MimeAsync(key, cancel).ConfigureAwait(false) }, attachmentId) ?? throw new MailException(MailError.NotFound, "That attachment isn't part of this message."), cancel);

    async Task<byte[]> MimeAsync(MessageKey key, CancellationToken cancel, bool awaited = true)
    {
        const string Unreadable = "Microsoft 365 couldn't open this message.";
        try
        {
            var mime = await Client.SendAsync(HttpMethod.Get, $"me/messages/{Said.Id(key.Id)}/$value", null, cancel, GraphClient.LastingIds, opened: awaited).ConfigureAwait(false);
            return mime.Length > 0 ? mime : throw new MailException(MailError.Rejected, Unreadable);
        }
        // One damaged message is no reason to think the whole mailbox can't be reached.
        catch (GraphException ex) when (ex.Status == 500) { throw new MailException(MailError.Rejected, Unreadable, ex); }
    }

    public Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel) => RunAsync(Owner.Id, () => changes.ApplyAsync(change, cancel), cancel);

    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => RunAsync(account, () => folders.CreateAsync(parentId, name, cancel), cancel);
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => RunAsync(account, () => folders.RenameAsync(id, name, cancel), cancel);
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => RunAsync(account, async () => { await folders.DeleteAsync(id, cancel).ConfigureAwait(false); return true; }, cancel);

    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel) => RunAsync(Owner.Id, () => sending.SubmitAsync(submission, cancel), cancel);
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => RunAsync(account, () => sending.StateAsync(token, cancel), cancel);
    public Task<SubmissionState> ReleasedAsync(string account, string token, DateTimeOffset due, CancellationToken cancel) => RunAsync(account, () => sending.ReleasedAsync(token, due, cancel), cancel);
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => RunAsync(account, () => sending.WithdrawAsync(token, cancel), cancel);

    public Task<(OnlineDraft? Draft, DraftFate Fate)> DraftAsync(string account, string? id, string mark, CancellationToken cancel) => RunAsync(account, () => drafts.FindAsync(id, mark, cancel), cancel);
    public Task<OnlineDraft> PutDraftAsync(Submission draft, string? over, CancellationToken cancel) => RunAsync(draft.Account, () => drafts.PutAsync(draft, over, cancel), cancel);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1) return;
        await watch.DisposeAsync().ConfigureAwait(false); await meetings.DisposeAsync().ConfigureAwait(false);
        Client.Dispose();
    }
}
