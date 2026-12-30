namespace Correspo;

/// <summary>Identity of one stored item. A subject is never an identity. Every command resolves through this key.</summary>
public readonly record struct MessageKey(string Account, string Id)
{
    public const string DraftPrefix = "draft:";
    public bool IsLocalDraft => Id != null && Id.StartsWith(DraftPrefix, StringComparison.Ordinal);
    public Guid DraftId => IsLocalDraft && Guid.TryParse(Id.AsSpan(DraftPrefix.Length), out var id) ? id : Guid.Empty;
    public static MessageKey ForDraft(string account, Guid draft) => new(account, DraftPrefix + draft.ToString("N"));
    public override string ToString() => Account + "/" + Id;
}

public sealed record MailAddress(string Name, string Address)
{
    public string Display => string.IsNullOrWhiteSpace(Name) || Poses ? Address : PlainMarks.Strip(Name);
    /// <summary>A name that is an address, but another one than mail goes to. Shown alone it would say something untrue.</summary>
    bool Poses => Name.IndexOf('@') is > 0 and var at && Address.Length > 0 && at + 1 < Name.Length && !char.IsWhiteSpace(Name[at - 1]) && !char.IsWhiteSpace(Name[at + 1]) && Name.IndexOf('.', at) > 0
        && !Name.Contains(Address, StringComparison.OrdinalIgnoreCase);
    public string Domain => Address.LastIndexOf('@') is >= 0 and var at ? Address[(at + 1)..].ToLowerInvariant() : "";
    public bool Same(string? address) => string.Equals(Address, address, StringComparison.OrdinalIgnoreCase);
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Address : $"{PlainMarks.Strip(Name)} <{Address}>";
}

public enum Importance { Normal, High, Low }
public enum Sensitivity { Normal, Personal, Private, Confidential }
public enum FlagState { None, Flagged, Complete }
public enum ItemKind { Mail, MeetingRequest, MeetingResponse, MeetingCancelled, DeliveryReport, ReadReceipt, RecallRequest, RecallReport }
public enum BodyFormat { Html, RichText, PlainText }

public sealed record FollowUp(FlagState State, DateTimeOffset? Due = null, DateTimeOffset? Reminder = null)
{
    public static readonly FollowUp None = new(FlagState.None);
    /// <summary>Follow-ups are due by day, as in Outlook. One for today isn't late until tomorrow.</summary>
    public bool Overdue(DateTimeOffset now) => State == FlagState.Flagged && Due is { } due && due.LocalDateTime.Date < now.LocalDateTime.Date;
}

/// <summary>Everything a list row, a subject index and an action need, without a body.</summary>
public sealed record MessageHeader
{
    public required MessageKey Key { get; init; }
    public required string FolderId { get; init; }
    public string InternetMessageId { get; init; } = "";
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];
    public string? ConversationId { get; init; }
    public string Subject { get; init; } = "";
    public MailAddress From { get; init; } = new("", "");
    /// <summary>Set only when a delegate submitted on behalf of <see cref="From"/>.</summary>
    public MailAddress? Sender { get; init; }
    public IReadOnlyList<MailAddress> ReplyTo { get; init; } = [];
    public IReadOnlyList<MailAddress> To { get; init; } = [];
    public IReadOnlyList<MailAddress> Cc { get; init; } = [];
    /// <summary>Known only for the sender's own copy. Never copied into a reply, forward, quote or log.</summary>
    public IReadOnlyList<MailAddress> Bcc { get; init; } = [];
    public DateTimeOffset Sent { get; init; }
    public DateTimeOffset Received { get; init; }
    /// <summary>True when this account sent it (Sent Items copy), whichever folder it now lives in.</summary>
    public bool Outgoing { get; init; }
    public bool Unread { get; init; }
    public bool Draft { get; init; }
    public bool Replied { get; init; }
    public bool Forwarded { get; init; }
    public Importance Importance { get; init; }
    public Sensitivity Sensitivity { get; init; }
    public FollowUp Flag { get; init; } = FollowUp.None;
    public ItemKind Kind { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    /// <summary>File attachments only. Inline images are not listed here.</summary>
    public IReadOnlyList<string> AttachmentNames { get; init; } = [];
    public string Preview { get; init; } = "";
    public long Size { get; init; }
    /// <summary>The sender asked for a read receipt and the user hasn't answered yet.</summary>
    public bool ReadReceiptRequested { get; init; }
    /// <summary>Provider change stamp. A write that names an old stamp is a conflict.</summary>
    public string Stamp { get; init; } = "";
    public DateTimeOffset Date => Outgoing || Draft ? Sent : Received;
}

public enum AttachmentKind { File, Message, CloudLink }

public sealed partial record AttachmentInfo(string Id, string Name, string ContentType, long Size, bool Inline = false,
    string? ContentId = null, AttachmentKind Kind = AttachmentKind.File, string? Url = null)
{
    /// <summary>
    /// A picture that stood inside a text and was left behind when somebody cut that text. Outlook names such a picture itself, "image010.png", and gives it an id made of that name. A picture that a person attaches never gets one.
    /// The icons in what Teams sends are the other kind: the same long code is their name and their id. Nobody names a picture that way either.
    /// Outlook doesn't list these. The menu of the email can, and a forward takes them along, because this is a guess and nothing may be lost by it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Leftover => !Inline && Kind == AttachmentKind.File && (Picture || Untold(ContentType) || ContentType is "application/x-msmetafile") && IsLeftover(Name, ContentId);
    public static bool IsLeftover(string name, string? contentId) => contentId?.Trim('<', '>', ' ') is { } id && (id.Length > name.Length + 1 && id[name.Length] == '@' && id.StartsWith(name, StringComparison.OrdinalIgnoreCase) && Drawn().IsMatch(name) || Guid.TryParseExact(name, "D", out _) && id.Equals(name, StringComparison.OrdinalIgnoreCase));
    /// <summary>A picture, by what the email says it is. Nothing else can stand inside a text, so everything else is a file, whatever the text says about it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Picture => Kind == AttachmentKind.File && (ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || Untold(ContentType) && Pictures().IsMatch(Name));
    /// <summary>It may be a picture, although neither its kind nor its name says so. Where the text shows it as one, the page finds out.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Drawable => Picture || Kind == AttachmentKind.File && Untold(ContentType) && Path.GetExtension(Name).ToLowerInvariant() is "" or ".bin" or ".dat";
    /// <summary>What a person thinks of as a file of the email. A picture inside the text is one as well when it is of a kind the page can't draw, such as a scan in TIFF.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Listed => !Leftover && !(Inline && Picture && (Untold(ContentType) || Shapes().IsMatch(ContentType)));
    static bool Untold(string type) => type is "" or "application/octet-stream";
    [System.Text.RegularExpressions.GeneratedRegex(@"\.(?:png|apng|jpe?g|jfif|gif|bmp|webp|svg|ico|avif)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex Pictures();
    [System.Text.RegularExpressions.GeneratedRegex(@"^image/(?:x-)?(?:a?png|p?jpe?g|jpe|jfif|gif|(?:ms-|windows-)?bmp|webp|svg\+xml|icon|vnd\.microsoft\.icon|avif)\s*(?:;|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex Shapes();
    [System.Text.RegularExpressions.GeneratedRegex(@"^image\d{3,6}\.(?:png|jpe?g|gif|bmp|emz|wmz)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex Drawn();
}

/// <summary>What a provider hands over for one item. Either complete MIME, or the native parts a MAPI-style source exposes.</summary>
public sealed record RawMessage
{
    public byte[]? Mime { get; init; }
    public BodyFormat Native { get; init; } = BodyFormat.Html;
    public string? Html { get; init; }
    public string? Text { get; init; }
    public byte[]? Rtf { get; init; }
    public string? InternetHeaders { get; init; }
    /// <summary>Metadata only. Bytes come from <see cref="IMailProvider.AttachmentAsync"/>.</summary>
    public IReadOnlyList<AttachmentInfo> Attachments { get; init; } = [];
}

/// <summary>A decoded message body. <see cref="Html"/> is the ORIGINAL markup, unsanitised, with cid: references intact.</summary>
public sealed record MessageContent
{
    public required MessageKey Key { get; init; }
    public BodyFormat Native { get; init; }
    public string Html { get; init; } = "";
    public string Text { get; init; } = "";
    public byte[]? Rtf { get; init; }
    public IReadOnlyList<AttachmentInfo> Attachments { get; init; } = [];
    public string? InternetHeaders { get; init; }
    /// <summary>iCalendar payload when the message carries an invitation, response or cancellation.</summary>
    public string? Calendar { get; init; }
    /// <summary>Set when part of the source could not be decoded. Shown to the user and never hidden.</summary>
    public string? Problem { get; init; }
    /// <summary>The files are fetched one by one under the names the service gave them. Otherwise their ids are places in the complete message.</summary>
    public bool Parted { get; init; }
    /// <summary>Where this copy came from, for the record of how long opening took.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public ContentOrigin Origin { get; init; }
}

public enum ContentOrigin { Service, Kept, Memory }

public enum FolderKind { Other, Inbox, Sent, Drafts, Deleted, Junk, Archive, Outbox }

public sealed record MailFolder(string Account, string Id, string? ParentId, string Name, FolderKind Kind, int Total = 0, int Unread = 0);

/// <summary>An address the user may send from. <see cref="SharedMailbox"/> names the store it belongs to when it isn't the account's own.</summary>
public sealed record Identity(MailAddress Address, bool Default = false, string? SharedMailbox = null, bool OnBehalf = false);

public sealed record Account(string Id, string Name, MailAddress Address, IReadOnlyList<Identity> Identities)
{
    /// <summary>True when the service appends its own signature, so Correspo must not add another.</summary>
    public bool ServiceSignature { get; init; }
    public bool Shared { get; init; }
    /// <summary>One more place with mail of the same person, such as the online archive or a data file in Outlook. It stands inside their account, with folders of its own, and is no account by itself.</summary>
    public bool Part { get; init; }
    /// <summary>What a person means by one of their accounts.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Own => !Shared && !Part;
    /// <summary>This account and the shared mailboxes that are reached through it: what a person means by one of their accounts.</summary>
    public static IReadOnlyList<Account> Around(IReadOnlyList<Account> all, string id) => [.. all.Where(a => OwnerOf(all, a)?.Id == id)];
    /// <summary>The account a shared mailbox is reached through, or the one an archive belongs to. Any other account is its own.</summary>
    public static Account? OwnerOf(IReadOnlyList<Account> all, Account a) => a.Own ? a : all.FirstOrDefault(o => o.Own && (a.Part ? o.IsSelf(a.Address.Address) : o.Identities.Any(i => i.SharedMailbox == a.Id))) ?? all.FirstOrDefault(o => o.Own);
    public bool IsSelf(string? address) => Address.Same(address) || Identities.Any(i => i.Address.Same(address));
}
