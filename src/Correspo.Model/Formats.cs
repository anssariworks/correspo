namespace Correspo;

public sealed record RenderOptions
{
    /// <summary>Off by default. Remote images stay blocked until the user asks for them on this message. Even then the document names only parts, and the caller fetches them.</summary>
    public bool AllowRemoteImages { get; init; }
    /// <summary>Adapts simple messages to a dark reading surface. The original colours remain the default.</summary>
    public bool DarkSurface { get; init; }
    public bool PlainText { get; init; }
    public string Background { get; init; } = "#FFFFFF";
    /// <summary>The shade of the background on which text is hardest to read, where the page may take several. The same as the background when empty.</summary>
    public string Hardest { get; init; } = "";
    public string Foreground { get; init; } = "#1B1B1B";
    public string Link { get; init; } = "#0B63B6";
}

/// <summary>A complete, sanitised document for the reader. Inline and allowed remote images point at <see cref="PartPrefix"/> + id.</summary>
/// <param name="RemoteHosts">Hosts whose content was withheld, for the notice above the message.</param>
public sealed record RenderedMessage(MessageKey Key, string Html, int BlockedImages, IReadOnlyList<string> RemoteHosts, string? Notice = null)
{
    /// <summary>Web address of every remote image the document shows, by its part id. Empty unless they were allowed.</summary>
    public IReadOnlyDictionary<string, string> RemoteImages { get; init; } = new Dictionary<string, string>();
    /// <summary>The emails quoted in this one, from the newest down. The document holds the place under the header of number n as <see cref="Place"/>(n).</summary>
    public IReadOnlyList<QuotedHead> Quotes { get; init; } = [];
    public static string Place(int quote) => "<span data-quoted=\"" + quote.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"></span>";
    /// <summary>The colour of the page as the document itself names it.</summary>
    public string Paper { get; init; } = "";
    /// <summary>The margin the page keeps beside its text, in its own pixels.</summary>
    public const int Side = 20;
    public const string Origin = "https://message.correspo.invalid";
    public const string PartPrefix = Origin + "/part/";
}

/// <summary>What the header of a quoted email says about it: From, Sent and Subject, as written there.</summary>
/// <param name="Sent">Every way to read the date. One of the kind Utc is an exact moment; the others are the clock of whoever quoted it.</param>
public sealed record QuotedHead(string From, IReadOnlyList<DateTime> Sent, string Subject);

public enum PasteMode { KeepSource, Merge, TextOnly }

/// <summary>A finished message ready to encode. Attachment bytes are resolved by the caller.</summary>
public sealed record OutgoingMessage
{
    public required MailAddress From { get; init; }
    public MailAddress? Sender { get; init; }
    public IReadOnlyList<MailAddress> To { get; init; } = [];
    public IReadOnlyList<MailAddress> Cc { get; init; } = [];
    public string Subject { get; init; } = "";
    public string Html { get; init; } = "";
    public BodyFormat Format { get; init; } = BodyFormat.Html;
    public string InternetMessageId { get; init; } = "";
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];
    public DateTimeOffset Date { get; init; }
    public Importance Importance { get; init; }
    public Sensitivity Sensitivity { get; init; }
    public bool ReadReceipt { get; init; }
    public bool DeliveryReceipt { get; init; }
    public IReadOnlyList<(DraftAttachment Info, byte[] Bytes)> Attachments { get; init; } = [];
    /// <summary>A draft for the mailbox and not a message on its way. Its signature stays marked, so that it is still known as one when the draft comes back.</summary>
    public bool Unsent { get; init; }
    /// <summary>Takes the place of the marked company signature in the text, byte for byte.</summary>
    public SealedSignature? Signature { get; init; }
    public string? Calendar { get; init; }
    public string? CalendarMethod { get; init; }
}

/// <summary>Message formats, kept free of UI, storage and network code.</summary>
public interface IMessageFormats
{
    /// <summary>Decodes a provider's raw message. Malformed input yields a readable result with Problem set and never throws.</summary>
    MessageContent Read(MessageKey key, RawMessage raw);
    /// <summary>Bytes of one attachment inside raw MIME (including TNEF). Null when the id isn't present.</summary>
    byte[]? Attachment(RawMessage raw, string attachmentId);
    /// <summary>Several of them in one go. Ids that aren't present are left out.</summary>
    IReadOnlyDictionary<string, byte[]> Attachments(RawMessage raw, IReadOnlyCollection<string> ids) => ids.Distinct().Select(id => (id, Bytes: Attachment(raw, id))).Where(p => p.Bytes != null).ToDictionary(p => p.id, p => p.Bytes!);
    RenderedMessage Render(MessageContent content, RenderOptions options);
    /// <summary>Sanitised body fragment for the editor. Keeps original typography, tables, lists and cid: images.</summary>
    string EditableHtml(MessageContent content);
    /// <summary>Outlook-style quoted history: separator, From/Sent/To/Cc/Subject block and the original body. Never includes Bcc.</summary>
    string Quote(MessageHeader header, MessageContent content);
    byte[] Encode(OutgoingMessage message);
    /// <summary>Whether a file may name hidden recipients somewhere inside, so that it can leave other than it lies here.</summary>
    bool MayHide(string name, string type) => false;
    /// <summary>A file as it leaves: a saved email without its hidden recipients. The same array when nothing had to be taken out.</summary>
    byte[] Leaving(string name, string type, byte[] file) => file;
    string PlainText(string html);
    /// <summary>What a plain text says itself, without the emails quoted below it.</summary>
    string Unquoted(string text) => text;
    string CleanPaste(string clipboardHtml, PasteMode mode);
    /// <summary>Removes script, active content and unsafe URLs from a fragment while preserving presentation.</summary>
    string Sanitise(string fragment);
}
