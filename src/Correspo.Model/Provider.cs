namespace Correspo;

[Flags]
public enum Capability
{
    None = 0, Read = 1, ChangeState = 2, Move = 4, Delete = 8, Send = 16, Recall = 32, Calendar = 64,
    Rules = 128, AutomaticReplies = 256, Directory = 512, ManageFolders = 1024,
    /// <summary>The service itself keeps a message until its time comes, also while this PC is off.</summary>
    SendLater = 2048,
    All = Read | ChangeState | Move | Delete | Send | Recall | Calendar | Rules | AutomaticReplies | Directory | ManageFolders | SendLater
}

public enum Connection { Connecting, Online, Offline, SignInRequired, Failed }

public sealed record ProviderInfo(string Id, string Name, bool Live, Capability Capabilities, string? Limitation = null)
{
    public bool Can(Capability c) => (Capabilities & c) == c;
}

public class MailException(MailError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public MailError Error { get; } = error;
    /// <summary>Part of what was asked is done and stays. Asking again goes on from there, and the message says how far it came.</summary>
    public bool Begun { get; init; }
}
public enum MailError { NotSupported, ReadOnly, Offline, NotFound, Conflict, AccessDenied, SignInRequired, Rejected, TooLarge, Timeout, Invalid }

/// <summary>One page of an incremental sync. Apply upserts, then removals, then remember the cursor, in one transaction.</summary>
/// <param name="Kinds">What messages from earlier pages turned out to be, by their ids. Nothing else about them has changed, and ids that aren't known mean nothing.</param>
public sealed record SyncPage(IReadOnlyList<MessageHeader> Upserts, IReadOnlyList<string> Removed, string Cursor, bool More,
    int Done = 0, int Total = 0, bool Reset = false, IReadOnlyDictionary<string, ItemKind>? Kinds = null);

public abstract record MailChange(IReadOnlyList<MessageKey> Items)
{
    public sealed record SetUnread(IReadOnlyList<MessageKey> Items, bool Unread) : MailChange(Items);
    public sealed record SetFlag(IReadOnlyList<MessageKey> Items, FollowUp Flag) : MailChange(Items);
    /// <param name="Opened">The categories the person saw. Given, only what was added to them or taken away is stored, and what the messages got elsewhere stays. Null puts the new ones in place of whatever is there.</param>
    public sealed record SetCategories(IReadOnlyList<MessageKey> Items, IReadOnlyList<string> Categories, IReadOnlyList<string>? Opened = null) : MailChange(Items)
    {
        public IReadOnlyList<string> Onto(IReadOnlyList<string> now) => Opened == null ? Categories : EventChanges.Names(Opened, Categories, now);
    }
    public sealed record Move(IReadOnlyList<MessageKey> Items, string FolderId) : MailChange(Items);
    public sealed record Copy(IReadOnlyList<MessageKey> Items, string FolderId) : MailChange(Items);
    /// <summary>The user's answer to a request for a read receipt. Nothing is ever sent without one, and a refusal is final.</summary>
    public sealed record AnswerReceipt(IReadOnlyList<MessageKey> Items, bool Send) : MailChange(Items);
    /// <summary>Permanent. The ordinary Delete command is a Move to Deleted Items.</summary>
    /// <param name="Where">The folder in which each one was chosen. A service whose messages keep their ids when they move deletes none that has been taken out of it on another device since.</param>
    public sealed record Purge(IReadOnlyList<MessageKey> Items, IReadOnlyDictionary<MessageKey, string>? Where = null) : MailChange(Items);
}

/// <summary>Per-item outcome, so partial failure is always visible. NewKey is set when the provider re-keys a moved item.</summary>
public sealed record ItemResult(MessageKey Key, bool Ok, MailError? Error = null, string? Message = null, MessageKey? NewKey = null);

/// <summary>A finished message on its way out. The MIME never contains Bcc. Envelope recipients carry it separately.</summary>
public sealed record Submission(string Account, string Token, MailAddress From, IReadOnlyList<MailAddress> To, IReadOnlyList<MailAddress> Cc,
    IReadOnlyList<MailAddress> Bcc, byte[] Mime, string InternetMessageId, DateTimeOffset? DeferUntil = null, string? SharedMailbox = null);

public enum SubmitOutcome { Accepted, Rejected, Unknown }
/// <param name="Outcome">Unknown means the request may or may not have been accepted. Ask <see cref="IMailProvider.SubmissionAsync"/> before retrying.</param>
public sealed record SubmitResult(SubmitOutcome Outcome, string? Message = null, MessageKey? SentItem = null);
/// <summary>
/// What became of a token. NotFound is a promise: the service has not accepted this message and never will on its own. The Outbox hands the message over again on that word, and gives a cancelled one
/// back as a draft. A service that can't promise it yet, because its lists lag behind, answers Pending, and is asked again later.
/// </summary>
public enum SubmissionState { NotFound, Accepted, Rejected, Pending }

/// <summary>A draft as it stands in the mailbox right now.</summary>
/// <param name="Words">Stands for what it says. A service may touch a draft without changing a word of it, and then its stamp is a new one and this isn't. Empty where that never happens.</param>
/// <param name="Files">Stands for the files that lie with it, not for what is in them. The same means that nobody touched them. Empty where <paramref name="Words"/> already tells.</param>
public sealed record OnlineDraft(MessageHeader Header, string Words, string Files = "");
/// <summary>A mail service that keeps drafts, so that what is begun on one device can be finished on another.</summary>
public interface IDraftFolder
{
    /// <param name="id">What the service calls the draft. Null to look for it by its mark alone.</param>
    /// <param name="mark">What it was put there with. Empty when it began somewhere else.</param>
    /// <returns>A draft only while it lies among the drafts, and otherwise what became of it.</returns>
    Task<(OnlineDraft? Draft, DraftFate Fate)> DraftAsync(string account, string? id, string mark, CancellationToken cancel);
    /// <summary>Whether new words can take the place of the old ones in a draft that is there. Otherwise a new one is put beside it, and the old one is taken away afterwards.</summary>
    bool Replaces => true;
    /// <summary>Puts a draft into the mailbox. The token of what is handed over is its mark, and nothing is ever sent by this.</summary>
    /// <param name="over">The draft whose words these replace, when its files stay the same. Only for a service that <see cref="Replaces"/>.</param>
    Task<OnlineDraft> PutDraftAsync(Submission draft, string? over, CancellationToken cancel);
}

/// <summary>
/// The only boundary between Correspo and a mail system. The controlled mailbox and classic Outlook implement the same contract,
/// so the rest of the application cannot tell them apart. Implementations are thread-safe and never touch the UI thread.
/// Members a provider doesn't support throw <see cref="MailException"/> with NotSupported or ReadOnly.
/// </summary>
public interface IMailProvider : IAsyncDisposable
{
    ProviderInfo Info { get; }
    Connection Connection { get; }
    /// <summary>The service one account is with, and how it is reached. They differ only where several services stand behind one provider.</summary>
    ProviderInfo InfoOf(string account) => Info;
    Connection ConnectionOf(string account) => Connection;
    IMailProvider ServiceOf(string account) => this;
    event Action<Connection>? ConnectionChanged;
    /// <summary>Raised with an account id when a new sync would return something. May repeat. Never carries data.</summary>
    event Action<string>? Changed;
    Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel);
    Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel);
    IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, CancellationToken cancel);
    Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel);
    /// <summary>What it takes to read the message: its text and what its files are, without their bytes. A service that can't divide a message hands it over whole.</summary>
    /// <param name="awaited">Somebody looks at an empty page until it is there. Otherwise it is read ahead, and may wait.</param>
    Task<RawMessage> TextAsync(MessageKey key, bool awaited, CancellationToken cancel) => ContentAsync(key, cancel);
    /// <summary>How long each part of a request took that somebody waited for. Figures only, no word of any message.</summary>
    event Action<string>? Timed { add { } remove { } }
    Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel);
    Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel);
    Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel);
    /// <summary>Default folders such as Inbox keep their names. The id stays the same.</summary>
    Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel);
    /// <summary>Removes a folder the user made, with its subfolders. Their messages move to Deleted Items, and rules that file mail there are switched off.</summary>
    Task DeleteFolderAsync(string account, string id, CancellationToken cancel);
    /// <summary>
    /// Hands a message over, to all of its recipients or to none. The envelope says who they are: Bcc stands nowhere else, and a service that reads recipients from the message must be given it separately
    /// or refuse. The sender and the shared mailbox are used as given or refused, never replaced. The same token twice is one message, also after a restart.
    /// Rejected, and an exception that means refusal, are only for what certainly was not accepted. Everything else is Unknown.
    /// </summary>
    Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel);
    /// <summary>Looks a submission up by its token after an uncertain result. The token has to be kept by the service itself, not only here. A scheduled message stays findable while it is released.</summary>
    Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel);
    /// <summary>What the writer decided about a submission that stayed Pending because nobody can tell: it arrived, or it is taken for not sent.</summary>
    Task DecideAsync(string account, string token, bool went, CancellationToken cancel) => Task.CompletedTask;
    /// <summary>What became of an accepted submission whose time has come. Pending means that the service still has it and hasn't released it.</summary>
    Task<SubmissionState> ReleasedAsync(string account, string token, DateTimeOffset due, CancellationToken cancel) => SubmissionAsync(account, token, cancel);
    /// <summary>Withdraws a deferred submission the service has not released yet. True is final: it will not go out, and asking again says the same. False when it already went out.</summary>
    Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel);
}

public sealed record Person(MailAddress Address, string? Title = null, string? Company = null, string? Department = null, string? Phone = null,
    bool Group = false, IReadOnlyList<MailAddress>? Members = null, string? Id = null, string? Notes = null);

/// <summary>What the organisation's own directory says about the person who signed in. Empty where it says nothing.</summary>
public sealed record PersonDetails(string Name, string Title, string Mobile, string Address);
public interface IProfile
{
    Task<PersonDetails> ProfileAsync(string account, CancellationToken cancel);
}

public interface IDirectory
{
    Task<IReadOnlyList<Person>> FindPeopleAsync(string account, string text, int limit, CancellationToken cancel);
    Task<IReadOnlyList<Person>> ContactsAsync(string account, CancellationToken cancel);
    /// <param name="opened">The contact as it was when the person began to change it. Only what differs is stored, see <see cref="FieldChanges"/>.</param>
    Task<Person> SaveContactAsync(string account, Person person, CancellationToken cancel, Person? opened = null);
    Task DeleteContactAsync(string account, string id, CancellationToken cancel);
    /// <summary>
    /// The small picture a person shows beside their mail, as the bytes of an image file. Null when they have none, which is the answer of a
    /// mailbox that keeps no pictures. The caller treats the bytes as it treats anything from outside: it limits their size and expects that they may not be a picture.
    /// </summary>
    Task<byte[]?> PictureAsync(string account, string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
}

public enum RecallOutcome { Pending, Recalled, AlreadyRead, NotEligible, Failed }
public sealed record RecallRecipient(MailAddress Recipient, RecallOutcome Outcome, string? Reason = null);
/// <summary>Recall acts on delivered copies. It is separate from delaying or cancelling a send.</summary>
public sealed record RecallStatus(string Id, MessageKey Original, DateTimeOffset Requested, IReadOnlyList<RecallRecipient> Recipients)
{
    /// <summary>The service sends the results in a mail of its own and tells nothing else, so the recipients stay empty.</summary>
    public bool ByMail { get; init; }
    public bool Finished => ByMail || Recipients.All(r => r.Outcome != RecallOutcome.Pending);
}
public interface IRecall
{
    /// <summary>Whether copies that were read are deleted too is up to the sender. Elsewhere the organisation has decided it.</summary>
    bool RecallsReadByChoice => true;
    /// <summary>The results come by mail, see <see cref="RecallStatus.ByMail"/>.</summary>
    bool RecallReportsByMail => false;
    /// <summary>The sent message in the service's own web app, where it can be recalled when the service doesn't let Correspo do it.</summary>
    Task<Uri?> RecallPageAsync(MessageKey sent, CancellationToken cancel) => Task.FromResult<Uri?>(null);
    /// <summary>Null when the item can be recalled, otherwise the reason it can't.</summary>
    Task<string?> RecallObstacleAsync(MessageKey sent, CancellationToken cancel);
    /// <exception cref="MailException"><see cref="MailError.NotSupported"/> when the service itself can recall, but not for Correspo.</exception>
    Task<RecallStatus> RecallAsync(MessageKey sent, bool deleteReadCopies, CancellationToken cancel);
    Task<RecallStatus?> RecallStatusAsync(MessageKey sent, CancellationToken cancel);
}

public enum AutoReplyMode { Off, On, Scheduled }
public enum ExternalAudience { None, Contacts, Everyone }
public sealed record AutomaticReplies(AutoReplyMode Mode, DateTimeOffset? Start, DateTimeOffset? End, string InternalHtml, string ExternalHtml, ExternalAudience Audience)
{
    /// <summary>A schedule that has run out is off. Some services leave it standing there, and written back it would be refused or begin again.</summary>
    public AutomaticReplies At(DateTimeOffset now) => Mode == AutoReplyMode.Scheduled && End <= now ? this with { Mode = AutoReplyMode.Off, Start = null, End = null } : this;
}
public interface IAutomaticReplies
{
    Task<AutomaticReplies> AutomaticRepliesAsync(string account, CancellationToken cancel);
    /// <param name="opened">The replies as they were when the person began to change them. Only what differs is stored, see <see cref="FieldChanges"/>.</param>
    /// <returns>The replies as the mailbox keeps them now.</returns>
    Task<AutomaticReplies> SetAutomaticRepliesAsync(string account, AutomaticReplies value, CancellationToken cancel, AutomaticReplies? opened = null);
}

public enum ResponseStatus { None, Organizer, NotResponded, Accepted, Tentative, Declined }
public enum BusyStatus { Free, Tentative, Busy, OutOfOffice, WorkingElsewhere }
public sealed record Attendee(MailAddress Address, bool Optional, ResponseStatus Status, bool Resource = false)
{
    /// <summary>When this person answered. Only the organiser learns it.</summary>
    public DateTimeOffset? Answered { get; init; }
    /// <summary>The other time this person asked for with their answer.</summary>
    public TimeSlot? Proposed { get; init; }
}
public sealed record TimeSlot(DateTimeOffset Start, DateTimeOffset End);
/// <summary>A file on an event. One that is new has no Id and opens from this PC. One with an Id is there already and is fetched by it.</summary>
public sealed record EventFile(string Id, string Name, string ContentType, long Size)
{
    [System.Text.Json.Serialization.JsonIgnore] public Func<Stream>? Open { get; init; }
}

/// <summary>Start and End carry the event's own offset. TimeZone is the organiser's IANA id and governs recurrence across clock changes.</summary>
public sealed record CalendarEvent
{
    public required string Account { get; init; }
    public required string Id { get; init; }
    public required string Uid { get; init; }
    public string Title { get; init; } = "";
    public string Location { get; init; } = "";
    public string BodyHtml { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public bool AllDay { get; init; }
    public string TimeZone { get; init; } = "UTC";
    public MailAddress Organizer { get; init; } = new("", "");
    public IReadOnlyList<Attendee> Attendees { get; init; } = [];
    public ResponseStatus MyResponse { get; init; }
    public BusyStatus ShowAs { get; init; } = BusyStatus.Busy;
    public int? ReminderMinutes { get; init; } = 15;
    public string? RecurrenceRule { get; init; }
    /// <summary>Original start of this occurrence when the row is one occurrence or an exception of a series.</summary>
    public DateTimeOffset? Occurrence { get; init; }
    public bool IsException { get; init; }
    public bool Cancelled { get; init; }
    public int Sequence { get; init; }
    public string? OnlineMeetingUrl { get; init; }
    public bool Private { get; init; }
    /// <summary>The files on the event. Null when nobody has looked yet, and in a save when they are to stay as they are.</summary>
    public IReadOnlyList<EventFile>? Files { get; init; }
    public bool HasFiles { get; init; }
    /// <summary>Everyone invited sees only the organiser and themselves.</summary>
    public bool HideAttendees { get; init; }
    public bool RequestResponses { get; init; } = true;
    /// <summary>Whether people may answer with another time.</summary>
    public bool AllowProposals { get; init; } = true;
    public IReadOnlyList<string> Categories { get; init; } = [];
}
/// <summary>What a calendar can do with a meeting beyond its time, place and people. What is missing isn't offered.</summary>
[Flags]
public enum MeetingAbility
{
    None = 0, HideAttendees = 1, RequestResponses = 2, RefuseProposals = 4, Forward = 8, Categories = 16,
    /// <summary>Whether proposals are taken can also be changed after the meeting was made.</summary>
    RefuseProposalsLater = 32
}
public enum SeriesScope { ThisOccurrence, WholeSeries }
/// <summary>How many dates of a series were changed on their own, and how many were cancelled.</summary>
public sealed record SeriesApart(int Changed, int Cancelled);
/// <param name="Title">What it is about, where that person lets others see it. Empty when only the time is shared.</param>
public sealed record BusySlot(DateTimeOffset Start, DateTimeOffset End, BusyStatus Status, string Title = "", string Place = "");

public interface ICalendar
{
    /// <summary>The name of the online meetings the service makes itself, such as "Microsoft Teams". An event saved with <see cref="AskForMeeting"/> as its address then comes back with the real one. Null where it makes none.</summary>
    string? Meetings => null;
    const string AskForMeeting = "https://meeting.invalid/";
    MeetingAbility Abilities => MeetingAbility.None;
    /// <summary>The size of the largest file an event can carry. Zero where events carry none.</summary>
    long LargestFile => 0;
    /// <summary>Expanded occurrences overlapping the window, exceptions applied.</summary>
    Task<IReadOnlyList<CalendarEvent>> EventsAsync(string account, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel);
    Task<CalendarEvent?> EventByUidAsync(string account, string uid, DateTimeOffset? occurrence, CancellationToken cancel);
    /// <summary>
    /// Creates or updates. When there are attendees and notify is set, invitations or updates are delivered as real messages.
    /// A new event has no Id and brings a Uid of its own. Saving it again with the same Uid, because the first answer was lost, creates nothing new and invites nobody a second time.
    /// </summary>
    /// <param name="onlyChanged">Of the people in the meeting, only those who were added or removed are told. For a change that leaves everything else as it is.</param>
    /// <param name="opened">The event as it was when the person began to change it. Only what differs from it is stored, see <see cref="EventChanges"/>, and an <see cref="EventClash"/> says that the same was changed elsewhere since.
    /// Without it the value is stored whole, which is right only for one that was read a moment ago.</param>
    Task<CalendarEvent> SaveEventAsync(CalendarEvent value, SeriesScope scope, bool notify, CancellationToken cancel, bool onlyChanged = false, CalendarEvent? opened = null);
    /// <summary>The dates of a series that no longer follow it. A new time or pattern can undo what was done to them.</summary>
    Task<SeriesApart> ApartAsync(CalendarEvent series, CancellationToken cancel);
    Task CancelEventAsync(string account, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment, CancellationToken cancel);
    Task<CalendarEvent> RespondAsync(string account, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment,
        bool sendResponse, (DateTimeOffset Start, DateTimeOffset End)? proposed, CancellationToken cancel);
    Task<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>> AvailabilityAsync(string account, IReadOnlyList<string> addresses,
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancel);
    /// <summary>The files of an event, for when they came as unknown.</summary>
    Task<IReadOnlyList<EventFile>> EventFilesAsync(CalendarEvent value, CancellationToken cancel) => Task.FromResult<IReadOnlyList<EventFile>>(value.Files ?? []);
    Task<byte[]> EventFileAsync(CalendarEvent value, EventFile file, CancellationToken cancel) => throw new MailException(MailError.NotSupported, "This calendar keeps no files.");
    /// <summary>Invites more people to a meeting, also to somebody else's. The organiser is told.</summary>
    Task ForwardEventAsync(CalendarEvent value, SeriesScope scope, IReadOnlyList<MailAddress> to, string? comment, CancellationToken cancel) => throw new MailException(MailError.NotSupported, "This calendar can't forward an invitation.");
}
