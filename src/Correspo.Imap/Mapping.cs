using System.Text;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace Correspo.Imap;

/// <summary>How a message is named. Gmail gives each one a number of its own. Elsewhere it is the folder, the folder's numbering and the number in it, so a moved message gets a new name.</summary>
internal readonly record struct Position(string Shelf, uint Validity, uint Uid)
{
    public string Key => $"{Shelf}|{Validity}|{Uid}";
    public static string Gmail(ulong message) => "g" + message;
    public static ulong? Number(string key) => key.Length > 1 && key[0] == 'g' && ulong.TryParse(key.AsSpan(1), out var n) ? n : null;
    public static Position? Parse(string key)
    {
        int last = key.LastIndexOf('|'), first = last > 0 ? key.LastIndexOf('|', last - 1) : -1;
        return first > 0 && uint.TryParse(key.AsSpan(first + 1, last - first - 1), out var validity) && uint.TryParse(key.AsSpan(last + 1), out var uid) ? new(key[..first], validity, uid) : null;
    }
}

/// <summary>Turns what the server says about a message into what a list row needs. No body is read for it.</summary>
internal sealed class Mapping(Account account, bool gmail, Labels labels, Notes notes)
{
    public const string ReceiptSent = "$MDNSent", Forwarded = "$Forwarded", Unreadable = "This message couldn't be read";
    static readonly string[] Asked =
    [
        "References", "Importance", "Priority", "X-Priority", "Sensitivity", "Disposition-Notification-To", "Return-Path", "Delivered-To", "Auto-Submitted", "Precedence", "List-Id", "List-Unsubscribe", "X-Auto-Response-Suppress"
    ];
    /// <summary>Keywords that other programs keep for themselves.</summary>
    static readonly HashSet<string> Foreign = new(StringComparer.OrdinalIgnoreCase) { "Junk", "NonJunk", "NotJunk", "Forwarded", "MDNSent", "Redirected", "Old", "Recent" };

    MessageSummaryItems Extra => gmail ? MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailLabels : MessageSummaryItems.None;
    public FetchRequest Light() => new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | Extra);
    public FetchRequest Named() => new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.Envelope | Extra);
    public FetchRequest Bare() => new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | Extra);
    public FetchRequest Full(bool preview) => new(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure
        | (preview ? MessageSummaryItems.PreviewText : 0) | Extra | (gmail ? MessageSummaryItems.GMailThreadId : 0), Asked);

    /// <summary>Stands for everything about a message that can change.</summary>
    public Known Seen(IMessageSummary m)
    {
        uint hash = 2166136261;
        void Mix(string text) { foreach (char c in text) hash = (hash ^ c) * 16777619; hash = (hash ^ 0x1F) * 16777619; }
        var flags = m.Flags ?? MessageFlags.None;
        Mix(((int)(flags & ~MessageFlags.Recent)).ToString());
        foreach (var word in (m.Keywords ?? Enumerable.Empty<string>()).Order(StringComparer.Ordinal)) Mix(word);
        if (gmail) foreach (var label in Names(m).Order(StringComparer.Ordinal)) Mix("l" + label);
        return new(hash & ~3u | (flags.HasFlag(MessageFlags.Seen) ? 0 : Known.Unread) | (gmail && Names(m).Contains(Labels.Inbox) ? Known.Inbox : 0), m.GMailMessageId ?? 0);
    }
    /// <summary>The categories that stand on the message itself. At Gmail its labels come on top of them.</summary>
    public static IEnumerable<string> Marked(IMessageSummary m) => (m.Keywords ?? Enumerable.Empty<string>()).Select(Categories.Name).OfType<string>();
    public static string[] Names(IMessageSummary m) => m.GMailLabels is { } l ? [.. l] : [];
    static bool Has(IMessageSummary m, string keyword) => m.Keywords?.Contains(keyword, StringComparer.OrdinalIgnoreCase) == true;
    public static bool IsDraft(IMessageSummary m) => m.Flags?.HasFlag(MessageFlags.Draft) == true;

    public MessageHeader Header(IMessageSummary m, Shelf shelf, string key)
    {
        var flags = m.Flags ?? MessageFlags.None;
        var names = Names(m);
        var arrived = m.InternalDate ?? m.Envelope?.Date ?? DateTimeOffset.UnixEpoch;
        string place = gmail ? labels.Place(shelf.Id, m.GMailMessageId ?? 0, names, IsDraft(m)) : shelf.Id;
        bool draft = IsDraft(m) || (gmail ? place == Folders.Drafts : shelf.Kind == FolderKind.Drafts);
        string id = Id(m.Envelope?.MessageId), known = Lasting(m, key);
        var categories = Marked(m).Concat(gmail ? labels.Others(place, names) : []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var plain = new MessageHeader
        {
            Key = new(account.Id, key), FolderId = place, InternetMessageId = id, Received = arrived, Sent = arrived, Draft = draft, Unread = !flags.HasFlag(MessageFlags.Seen), Replied = flags.HasFlag(MessageFlags.Answered), Forwarded = Has(m, Forwarded),
            Flag = notes.Flag(known, flags.HasFlag(MessageFlags.Flagged)), Categories = [.. categories], Size = m.Size ?? 0, ConversationId = m.GMailThreadId is { } thread ? "g" + thread : null, Stamp = draft ? m.UniqueId.ToString() : ""
        };
        if (m.Envelope is not { } e) return plain with { Subject = Unreadable };
        var from = People(e.From).FirstOrDefault() ?? new("", "");
        var sender = People(e.Sender).FirstOrDefault();
        var files = Files(m.Body, false).ToList();
        string? calendar = Parts(m.Body).FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"))?.ContentType.Parameters["method"];
        string? Field(string name) => m.Headers?[name]?.Trim();
        // What came in from outside carries the marks of its delivery. A copy of one's own sending doesn't, wherever it was filed later.
        bool own = gmail && shelf.Id == Folders.All ? names.Contains(Labels.Sent) && !names.Contains(Labels.Inbox) : shelf.Kind == FolderKind.Sent || account.IsSelf(from.Address) && Field("Return-Path") == null && Field("Delivered-To") == null;
        bool outgoing = own && !draft, machine = Field("Auto-Submitted") is { } auto && !auto.StartsWith("no", StringComparison.OrdinalIgnoreCase) || Field("Precedence")?.ToLowerInvariant() is "bulk" or "list" or "junk"
            || Field("List-Id") != null || Field("List-Unsubscribe") != null || Field("X-Auto-Response-Suppress") is { } less && !less.Equals("None", StringComparison.OrdinalIgnoreCase) || m.Body?.ContentType.IsMimeType("multipart", "report") == true;
        return plain with
        {
            InReplyTo = Id(e.InReplyTo) is { Length: > 0 } parent ? parent : null, References = m.Headers?["References"] is { } chain ? [.. MimeKit.Utils.MimeUtils.EnumerateReferences(chain).Select(Id).Where(r => r.Length > 0)] : [],
            Subject = e.Subject ?? "", From = from, Sender = sender != null && !sender.Same(from.Address) ? sender : null, ReplyTo = e.ReplyTo.Mailboxes.Select(a => a.Address).SequenceEqual(e.From.Mailboxes.Select(a => a.Address)) ? [] : People(e.ReplyTo),
            To = People(e.To), Cc = People(e.Cc), Bcc = outgoing || draft ? People(e.Bcc) : [], Sent = e.Date ?? arrived, Outgoing = outgoing, Importance = Weight(Field("Importance"), Field("Priority"), Field("X-Priority")),
            Sensitivity = Field("Sensitivity")?.ToLowerInvariant() switch { "personal" => Sensitivity.Personal, "private" => Sensitivity.Private, "company-confidential" or "confidential" => Sensitivity.Confidential, _ => Sensitivity.Normal },
            Kind = KindOf(m.Body, calendar), AttachmentNames = files, Preview = Line(m.PreviewText ?? "", 220),
            ReadReceiptRequested = !outgoing && !draft && !machine && shelf.Kind != FolderKind.Junk && !Has(m, ReceiptSent) && notes[ReceiptKey(known)] == null && Asker(Field("Disposition-Notification-To")) is { } asker && (from.Same(asker) || sender?.Same(asker) == true)
        };
    }

    /// <summary>What local notes about a message are kept under. Its own id survives a move, a key may not.</summary>
    public static string Lasting(IMessageSummary m, string key) => Id(m.Envelope?.MessageId) is { Length: > 0 } id ? id : key;
    public static string ReceiptKey(string id) => "receipt:" + Notes.Digest(id);
    static string? Asker(string? value) => value != null && InternetAddressList.TryParse(value, out var list) ? list.Mailboxes.FirstOrDefault()?.Address : null;
    public static string Id(string? id) => (id ?? "").Trim().Trim('<', '>').Trim();
    static MailAddress[] People(InternetAddressList? list) => list == null ? [] : [.. list.Mailboxes.Select(m => new MailAddress(m.Name ?? "", m.Address ?? ""))];

    static Importance Weight(string? importance, string? priority, string? number) => (importance?.ToLowerInvariant(), priority?.ToLowerInvariant(), number is { Length: > 0 } ? number[0] : ' ') switch
    {
        ("high", _, _) or (_, "urgent", _) or (_, _, '1' or '2') => Importance.High,
        ("low", _, _) or (_, "non-urgent", _) or (_, _, '4' or '5') => Importance.Low,
        _ => Importance.Normal
    };

    static ItemKind KindOf(BodyPart? body, string? method) => body?.ContentType.IsMimeType("multipart", "report") == true
        ? body.ContentType.Parameters["report-type"]?.ToLowerInvariant() switch { "disposition-notification" => ItemKind.ReadReceipt, "delivery-status" => ItemKind.DeliveryReport, _ => ItemKind.Mail }
        : ItemKinds.OfMethod(method);

    static IEnumerable<BodyPart> Parts(BodyPart? part) => part is BodyPartMultipart many ? many.BodyParts.SelectMany(Parts) : part == null ? [] : [part];

    /// <summary>Names of the files, by the same rule that opens them later: a picture the text shows isn't one, and neither is a part that only describes a report.</summary>
    static IEnumerable<string> Files(BodyPart? part, bool related)
    {
        static string Named(string? name, string ending) => string.IsNullOrWhiteSpace(name) ? "Attachment" + ending : ending == ".eml" && !name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? name + ending : name;
        switch (part)
        {
            case BodyPartMultipart many:
                bool within = many.ContentType.IsMimeType("multipart", "related") || related && !many.ContentType.IsMimeType("multipart", "report");
                return many.BodyParts.SelectMany(p => Files(p, within));
            case BodyPartMessage attached: return [Named(attached.FileName ?? attached.Envelope?.Subject, ".eml")];
            case BodyPartBasic file:
                bool report = file.ContentType.IsMimeType("message", "*") && !file.IsAttachment, text = file.ContentType.IsMimeType("text", "*") && !file.IsAttachment && (file.ContentType.IsMimeType("text", "calendar") || string.IsNullOrEmpty(file.FileName));
                return report || text || !file.IsAttachment && !string.IsNullOrEmpty(file.ContentId) && related ? [] : [Named(file.FileName, ".dat")];
            default: return [];
        }
    }

    static string Line(string text, int limit)
    {
        var line = new StringBuilder(limit);
        foreach (char c in text)
        {
            if (line.Length >= limit) break;
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) line.Append(c);
            else if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
        }
        if (line.Length > 0 && char.IsHighSurrogate(line[^1])) line.Length--;
        return line.ToString().TrimEnd();
    }

    /// <summary>A category travels as a keyword of the message. Names that a keyword can't hold are written in hexadecimal, so they come back exactly as they were.</summary>
    internal static class Categories
    {
        const string Coded = "Correspo-";
        public static string Keyword(string name) => name.Length is > 0 and <= 60 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !name.StartsWith(Coded, StringComparison.OrdinalIgnoreCase) && !Foreign.Contains(name)
            ? name : Coded + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(name));
        /// <summary>Null for a keyword that isn't a category.</summary>
        public static string? Name(string keyword)
        {
            if (keyword.StartsWith(Coded, StringComparison.OrdinalIgnoreCase))
                try { return Encoding.UTF8.GetString(Convert.FromHexString(keyword[Coded.Length..])); } catch (FormatException) { return null; }
            return keyword.Length == 0 || keyword[0] is '$' or '\\' || Foreign.Contains(keyword) || keyword.Contains(',') || keyword.Contains(';') ? null : keyword;
        }
    }
}
