namespace Correspo;

/// <summary>Saved by number, so a new order goes to the end.</summary>
public enum SubjectOrder { LatestActivity, Alphabetical, MostMessages }
/// <summary>All, received messages wherever they are filed, or messages this account sent.</summary>
public enum BoxFilter { All, Inbox, Sent }
public enum ScopeKind { Latest, Unread, Sent, Drafts, Flagged, Folder, Subject, Search }

/// <summary>What the middle list shows. Search keeps the scope it was launched from in <see cref="Within"/>.</summary>
/// <param name="Account">The account a folder is in. In every other scope it limits the list to that account and the shared mailboxes reached through it.</param>
public sealed record ListScope(ScopeKind Kind, string? Account = null, string? Id = null, string? Query = null, ListScope? Within = null)
{
    public static readonly ListScope Latest = new(ScopeKind.Latest);
    public static ListScope Subject(string id) => new(ScopeKind.Subject, Id: id);
    public static ListScope Folder(string account, string id) => new(ScopeKind.Folder, account, id);
    public static ListScope Search(string query, ListScope? within = null) => new(ScopeKind.Search, Query: query, Within: within);
}

/// <summary>One virtual subject folder. Id is stable across refreshes and never derived from the text alone,
/// because unrelated chains can share a subject.</summary>
/// <param name="Context">Correspondents that tell this chain apart. Show it when <paramref name="Ambiguous"/> is set.</param>
/// <param name="Shared">What all folders of one name have in common. Empty for a name that is used once.</param>
public sealed record SubjectFolder(string Id, string Name, int Count, int Unread, DateTimeOffset Latest, string Context, bool Ambiguous, bool HasDraft = false, string Shared = "");

/// <param name="SubjectId">Subject folder that owns this message. Empty, like the name, when it belongs to none: an invitation or an answer to one, mail without a subject, a notice whose email isn't here.</param>
/// <param name="Snippet">Search context around a match, or null.</param>
/// <param name="Copies">Other stored copies of the same internet message (for example Sent and Inbox) collapsed into this row. Some may be in another account, such as a shared mailbox.</param>
public sealed record MessageRow(MessageHeader Header, string SubjectId, string SubjectName, string? Snippet = null, IReadOnlyList<MessageKey>? Copies = null)
{
    public MessageKey Key => Header.Key;
    /// <summary>In a search: the email doesn't say it itself, only an email quoted in it does.</summary>
    public bool Quoted { get; init; }
}

/// <summary>Newest first. In a search, all rows that say it themselves stand before those that only quote it.</summary>
/// <param name="Complete">False while part of the mailbox isn't indexed yet, so results may be missing. Never present such a list as final.</param>
public sealed record MessageList(ListScope Scope, BoxFilter Filter, IReadOnlyList<MessageRow> Rows, bool Complete, string? Notice = null, string Title = "")
{
    /// <summary>How many rows, from the top, say it themselves.</summary>
    public int Own => Rows.Count(r => !r.Quoted);
    /// <summary>How many more emails a search of all mail found in Deleted Items and Junk, which it leaves out.</summary>
    public int Away { get; init; }
    /// <summary>The order of every list, for rows that come from more than one answer.</summary>
    public static IReadOnlyList<MessageRow> InOrder(IEnumerable<MessageRow> rows) => [.. rows.OrderBy(r => r.Quoted).ThenByDescending(r => r.Header.Date)];
}

public sealed record SyncStatus(Connection Connection, bool Busy, int Done, int Total, bool IndexComplete, DateTimeOffset? LastSync, string? Problem);

[Flags]
public enum MailboxAspect { None = 0, Messages = 1, Folders = 2, Subjects = 4, Drafts = 8, Accounts = 16, Everything = 31 }

public sealed record MailboxChange(MailboxAspect Aspects, IReadOnlyCollection<MessageKey> Added, IReadOnlyCollection<MessageKey> Updated, IReadOnlyCollection<MessageKey> Removed);

/// <summary>
/// The local, searchable view of one provider. All queries read the local index and honour cancellation, including inside SQLite.
/// Events may arrive on any thread. Methods never block the caller.
/// </summary>
public interface IMailbox : IAsyncDisposable
{
    IMailProvider Provider { get; }
    IReadOnlyList<Account> Accounts { get; }
    IReadOnlyList<MailFolder> Folders { get; }
    SyncStatus Status { get; }
    event Action<SyncStatus>? StatusChanged;
    event Action<MailboxChange>? Changed;

    /// <summary>Opens the index and returns once cached data can be listed. Sync and body indexing continue in the background.</summary>
    Task StartAsync(CancellationToken cancel);
    Task SyncAsync(CancellationToken cancel);

    /// <param name="account">Only what this account and the shared mailboxes reached through it hold, counted there. Null for everything.</param>
    Task<IReadOnlyList<SubjectFolder>> SubjectsAsync(SubjectOrder order, string? account, CancellationToken cancel);
    Task<IReadOnlyList<SubjectFolder>> SubjectsAsync(SubjectOrder order, CancellationToken cancel) => SubjectsAsync(order, null, cancel);
    Task<MessageList> ListAsync(ListScope scope, BoxFilter filter, CancellationToken cancel);
    Task<MessageHeader?> HeaderAsync(MessageKey key, CancellationToken cancel);
    /// <summary>The subject folder of a message. Null when it belongs to none, which is no sign that the message is gone.</summary>
    Task<string?> SubjectOfAsync(MessageKey key, CancellationToken cancel);
    /// <summary>The email with the number its sender gave it, wherever in the mailbox it lies now.</summary>
    Task<MessageHeader?> SameAsync(string account, string internetId, CancellationToken cancel);
    /// <summary>Whether the user has ever sent mail to this address.</summary>
    Task<bool> WrittenToAsync(string address, CancellationToken cancel) => Task.FromResult(true);
    /// <summary>Who a sender may be taken for: somebody the user writes to, when the address is new here. Null for everybody else.</summary>
    Task<Unfamiliar?> UnfamiliarAsync(MessageHeader message, CancellationToken cancel) => Task.FromResult<Unfamiliar?>(null);
    /// <summary>
    /// The emails of this mailbox that are quoted in this one, one answer for each header in the same order. An email names the one it answers, and that one the one before it.
    /// What a header says has to agree, so there is no answer where it isn't certain.
    /// </summary>
    Task<IReadOnlyList<MessageHeader?>> QuotedAsync(MessageKey key, IReadOnlyList<QuotedHead> heads, CancellationToken cancel);
    /// <summary>What a rule would find in one folder. It is looked up here, by the same meaning the service gives the rule, and nothing is changed.</summary>
    Task<RuleFind> FitsAsync(MailRule rule, string account, string folder, CancellationToken cancel);
    /// <summary>Resolves a subject id from an earlier session, following merges. Null when it no longer exists.</summary>
    Task<SubjectFolder?> SubjectAsync(string id, CancellationToken cancel);

    /// <summary>Body for exactly this key. The result always carries the key it was loaded for.</summary>
    Task<MessageContent> ContentAsync(MessageKey key, CancellationToken cancel);
    Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel);
    /// <summary>Fetches the files of an open email before anybody asks for one, as far as they aren't too large.</summary>
    Task PrepareFilesAsync(MessageKey key, CancellationToken cancel) => Task.CompletedTask;

    /// <summary>Applies optimistically, confirms with the provider, and rolls back whatever the provider refused.</summary>
    Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel);

    IReadOnlyList<MailAddress> RecentRecipients(string text, int limit);
    void RememberRecipients(IEnumerable<MailAddress> people);
    void ForgetRecipient(string address);
}

/// <summary>Resend makes a new message out of one that was sent, as Outlook's "Resend this message" does.</summary>
public enum ComposeMode { New, Reply, ReplyAll, Forward, Resend }
public enum DraftState { Editing, Queued, Sending, Checking, Failed, Sent }

/// <summary>An attachment captured into the draft's own store when it was added, so later changes to the source file can't alter it.</summary>
public sealed record DraftAttachment(string Id, string Name, string ContentType, long Size, string Sha256, bool Inline = false,
    string? ContentId = null, string? SourcePath = null, AttachmentKind Kind = AttachmentKind.File, string? Url = null);

/// <summary>Html holds the complete editable document body, with inline images as cid: references.</summary>
/// <param name="Known">Who the user knows. Without a name it is a domain.</param>
/// <param name="Alike">The two addresses are nearly the same to the eye.</param>
public sealed record Unfamiliar(MailAddress Known, bool Alike);

public sealed record Draft
{
    public required Guid Id { get; init; }
    public required string Account { get; init; }
    public required MailAddress From { get; init; }
    public string? SharedMailbox { get; init; }
    public ComposeMode Mode { get; init; }
    /// <summary>The exact item being answered or forwarded.</summary>
    public MessageKey? Source { get; init; }
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];
    public IReadOnlyList<MailAddress> To { get; init; } = [];
    public IReadOnlyList<MailAddress> Cc { get; init; } = [];
    public IReadOnlyList<MailAddress> Bcc { get; init; } = [];
    /// <summary>Text typed in a recipient box that is not a resolved address yet. Blocks sending, never discarded.</summary>
    public string UnresolvedTo { get; init; } = "";
    public string UnresolvedCc { get; init; } = "";
    public string UnresolvedBcc { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Html { get; init; } = "";
    public BodyFormat Format { get; init; } = BodyFormat.Html;
    public IReadOnlyList<DraftAttachment> Attachments { get; init; } = [];
    /// <summary>Names of files that were chosen for it and never arrived. They are told until its writer attaches them after all or lets them go.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];
    public Importance Importance { get; init; }
    public Sensitivity Sensitivity { get; init; }
    public bool ReadReceipt { get; init; }
    public bool DeliveryReceipt { get; init; }
    public DateTimeOffset? DeferUntil { get; init; }
    public string? SignatureId { get; init; }
    /// <summary>The company signature in this draft, word for word. Null when it carries none.</summary>
    public SealedSignature? Sealed { get; init; }
    public DraftState State { get; init; }
    public string? Problem { get; init; }
    public string? Token { get; init; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Updated { get; init; }
    /// <summary>Incremented on every save. Saving over a newer revision raises <see cref="MailError.Conflict"/>.</summary>
    public int Revision { get; init; }
}

public sealed record Signature(string Id, string Name, string Html, IReadOnlyList<DraftAttachment> Images)
{
    /// <summary>Set for a company signature that nobody has changed. It leaves exactly as its company wrote it.</summary>
    public SealedSignature? Sealed { get; init; }
    /// <summary>What a message says right above it, such as "Best wishes". It is part of the text and not of the signature.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Above { get; init; } = "";
}
/// <summary>A company signature filled in for one sender. The draft keeps it, so what is sent is what was shown, also after the layout or a job title changed.</summary>
/// <param name="Text">The same in plain text.</param>
public sealed record SealedSignature(string Html, string Text);

/// <summary>Durable local drafts. A completed save survives a process kill or power loss.</summary>
public interface IDraftStore : IDisposable
{
    event Action<Guid>? Changed;
    Task<IReadOnlyList<Draft>> AllAsync(CancellationToken cancel);
    Task<Draft?> GetAsync(Guid id, CancellationToken cancel);
    /// <summary>Returns the stored draft with its new revision. Throws Conflict when draft.Revision is stale.</summary>
    Task<Draft> SaveAsync(Draft draft, CancellationToken cancel);
    /// <summary>Moves the draft to a recoverable bin kept for 30 days.</summary>
    Task DiscardAsync(Guid id, CancellationToken cancel);
    Task<Draft?> RestoreAsync(Guid id, CancellationToken cancel);
    /// <summary>What the mailbox calls its own copies of these drafts. A list that shows the drafts of this PC leaves them out.</summary>
    Task<IReadOnlyCollection<MessageKey>> OnlineAsync(CancellationToken cancel) => Task.FromResult<IReadOnlyCollection<MessageKey>>([]);
    Task<DraftAttachment> AttachFileAsync(string path, CancellationToken cancel);
    Task<DraftAttachment> AttachBytesAsync(string name, string contentType, byte[] bytes, bool inline, string? contentId, CancellationToken cancel);
    Task<byte[]> ReadAsync(DraftAttachment attachment, CancellationToken cancel);
    Task<IReadOnlyList<Signature>> SignaturesAsync(CancellationToken cancel);
    Task SaveSignatureAsync(Signature signature, CancellationToken cancel);
    Task DeleteSignatureAsync(string id, CancellationToken cancel);
}

/// <summary>Problems that block a send, and warnings the user can accept.</summary>
public sealed record SendCheck(IReadOnlyList<string> Blockers, IReadOnlyList<string> Warnings);

/// <param name="Scheduled">It goes out at Due, a time its writer chose.</param>
/// <param name="Here">Correspo holds it and has to be open at that time. Otherwise the mail service holds it and sends it whether or not Correspo is open.</param>
/// <param name="Open">Nobody can tell whether it went out, and nothing more is to be found out. Its writer decides, by <see cref="IOutbox.DecideAsync"/>.</param>
public sealed record SendProgress(Guid Draft, DraftState State, string Message, bool CanCancel, DateTimeOffset? Due = null, bool Scheduled = false, bool Here = false, bool Open = false);

public interface IOutbox : IDisposable
{
    event Action<SendProgress>? Progress;
    SendCheck Check(Draft draft, Account account);
    /// <summary>Queues a saved draft. A hold keeps it cancellable before it is submitted.</summary>
    Task QueueAsync(Guid draft, TimeSpan hold, CancellationToken cancel);
    /// <summary>Whether Correspo itself keeps this account's scheduled messages until their time, because the mail service can't or because the user prefers it.</summary>
    bool HoldsHere(string account);
    /// <summary>Returns the draft to editing. False when it was already submitted.</summary>
    Task<bool> CancelAsync(Guid draft, CancellationToken cancel);
    Task RetryAsync(Guid draft, CancellationToken cancel);
    /// <summary>Ends a doubt that nothing else can end: the message arrived and counts as sent, or it is a draft again. False when it has been settled meanwhile.</summary>
    Task<bool> DecideAsync(Guid draft, bool went, CancellationToken cancel);
    IReadOnlyList<SendProgress> Pending { get; }
    /// <summary>Resumes queued work after a restart. Uncertain items are checked with the provider before any retry.</summary>
    Task StartAsync(CancellationToken cancel);
}

/// <summary>Builds a new draft from the exact selected item.</summary>
public interface IReplyPlanner
{
    Task<Draft> PlanAsync(ComposeMode mode, MessageHeader? source, Account account, Identity? from, string? signatureId, CancellationToken cancel);
}
