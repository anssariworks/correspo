using System.Net;
using System.Text.RegularExpressions;

namespace Correspo.Live;

/// <summary>What mapping needs to know about the mailbox a row came from.</summary>
/// <param name="Mine">Addresses that mean the owner, both SMTP and the directory form Exchange uses internally.</param>
/// <param name="Resolve">Turns a directory address into an SMTP one from what is already known, or returns null.</param>
internal sealed record Origin(string Account, string FolderId, FolderKind Folder, TimeZoneInfo Zone, IReadOnlySet<string> Mine, Func<string, string?> Resolve);

/// <summary>What only an opened item can tell.</summary>
internal sealed record Detail(IReadOnlyList<MailAddress>? To, IReadOnlyList<MailAddress>? Cc, IReadOnlyList<MailAddress>? Bcc,
    IReadOnlyList<MailAddress> ReplyTo, IReadOnlyList<string> Files);

/// <summary>Pure translation from MAPI values to Correspo's records.</summary>
internal static partial class Mapping
{
    /// <summary>Outlook cuts text in table rows at this length.</summary>
    const int TableLimit = 255;

    public static MessageHeader Header(Row r, string id, Origin at, Detail? detail)
    {
        int flags = r.Int(Tag.Flags) ?? 1;
        var sender = Person(r, Tag.SenderName, Tag.SenderType, Tag.SenderAddress, Tag.SenderSmtp, at.Resolve);
        var from = Person(r, Tag.FromName, Tag.FromType, Tag.FromAddress, Tag.FromSmtp, at.Resolve);
        if (from is { Name: "", Address: "" }) from = sender;
        var modified = r.Utc(Tag.Modified);
        bool mine = at.Mine.Contains(r.Text(Tag.SenderAddress)) || at.Mine.Contains(r.Text(Tag.SenderSmtp));
        bool draft = (flags & 8) != 0;
        // An unsent draft has no sending time yet. Its last edit is the date that means something.
        var sent = (draft ? modified : null) ?? r.Utc(Tag.Sent) ?? r.Utc(Tag.Received) ?? modified ?? DateTime.UnixEpoch;
        bool cut = detail == null;
        return new()
        {
            Key = new(at.Account, id), FolderId = at.FolderId,
            InternetMessageId = Whole(r.Text(Tag.MessageId), cut), InReplyTo = MessageIds(r.Text(Tag.InReplyTo), cut).LastOrDefault(),
            References = MessageIds(r.Text(Tag.References), cut), ConversationId = Conversation(r.Bytes(Tag.ConversationId), r.Bytes(Tag.ConversationIndex)),
            Subject = r.Text(Tag.Subject), From = from,
            Sender = sender.Address != "" && from.Address != "" && !sender.Same(from.Address) ? sender : null,
            ReplyTo = detail?.ReplyTo ?? [], To = detail?.To ?? Names(r.Text(Tag.DisplayTo), cut), Cc = detail?.Cc ?? Names(r.Text(Tag.DisplayCc), cut),
            Bcc = detail?.Bcc ?? Names(r.Text(Tag.DisplayBcc), cut),
            Sent = Local(sent, at.Zone), Received = Local(r.Utc(Tag.Received) ?? sent, at.Zone),
            // A copy that arrived carries transport headers. One this account sent doesn't, wherever it was filed afterwards.
            Outgoing = !draft && (at.Folder is FolderKind.Sent or FolderKind.Outbox || mine && r.Text(Tag.Transport) == ""),
            Unread = (flags & 1) == 0, Draft = draft,
            Replied = r.Int(Tag.LastVerb) is 102 or 103, Forwarded = r.Int(Tag.LastVerb) is 104,
            Importance = r.Int(Tag.Importance) switch { 2 => Importance.High, 0 => Importance.Low, _ => Importance.Normal },
            Sensitivity = r.Int(Tag.Sensitivity) switch { 1 => Sensitivity.Personal, 2 => Sensitivity.Private, 3 => Sensitivity.Confidential, _ => Sensitivity.Normal },
            Flag = Flag(r, at.Zone), Kind = ItemKinds.OfClass(r.Text(Tag.Class)), Categories = Categories(r.Raw(Tag.Categories)),
            AttachmentNames = detail?.Files ?? [], Preview = Snippet(r.Text(Tag.Preview)), Size = Math.Max(0, r.Int(Tag.Size) ?? 0),
            ReadReceiptRequested = r.Is(Tag.ReceiptRequested), Stamp = Stamp(modified, flags)
        };
    }

    /// <summary>Read state changes without a new modification time, so the read flag is part of the stamp.</summary>
    public static string Stamp(DateTime? modified, int flags) => (modified ?? DateTime.UnixEpoch).ToString("yyyyMMdd'T'HHmmssfff", null) + ((flags & 1) == 0 ? "u" : "r");

    /// <summary>Deleted Items and similar folders also hold appointments, contacts and tasks, which are not correspondence.</summary>
    public static bool IsMail(string type)
    {
        bool Starts(string prefix) => type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (type.Length == prefix.Length || type[prefix.Length] == '.');
        return !(Starts("IPM.Appointment") || Starts("IPM.Contact") || Starts("IPM.AbchPerson") || Starts("IPM.DistList") || Starts("IPM.Task") || Starts("IPM.StickyNote")
            || Starts("IPM.Activity") || Starts("IPM.Document") || Starts("IPM.Configuration") || Starts("IPM.Microsoft") || Starts("IPM.File")
            || Starts("IPM.OLE.CLASS"));
    }

    public static bool IsMailFolder(int? type, bool hidden, string container, bool mailByDefault) => type is null or 1 && !hidden &&
        (container.Length == 0 ? mailByDefault : container.Equals("IPF.Note", StringComparison.OrdinalIgnoreCase) || container.Equals("IPF.Imap", StringComparison.OrdinalIgnoreCase));

    static MailAddress Person(Row r, string name, string type, string address, string smtp, Func<string, string?> resolve) =>
        Person(r.Text(name), r.Text(type), r.Text(address), r.Text(smtp), resolve);

    /// <summary>Exchange people carry an internal directory path. It is resolved when possible and never shown.</summary>
    public static MailAddress Person(string name, string type, string address, string smtp, Func<string, string?> resolve)
    {
        (name, address, smtp) = (Unquote(name), Unquote(address), Unquote(smtp));
        string found = IsSmtp(smtp) ? smtp : IsSmtp(address) ? address
            : address != "" && (type.Equals("EX", StringComparison.OrdinalIgnoreCase) || IsDirectoryPath(address)) && resolve(address) is { } known && IsSmtp(known) ? known
            : IsSmtp(name) ? name : "";
        return new(IsDirectoryPath(name) ? "" : name, found);
    }
    public static bool IsDirectoryPath(string text) => text.StartsWith("/o=", StringComparison.OrdinalIgnoreCase) || text.StartsWith("EX:/", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("/cn=", StringComparison.OrdinalIgnoreCase);
    public static bool IsSmtp(string text) => text.IndexOf('@') is > 0 and var at && at < text.Length - 1 && !IsDirectoryPath(text) && text.AsSpan().IndexOfAny(" \t\r\n<>;") < 0;
    static string Unquote(string text)
    {
        text = text.Trim();
        return text.Length > 1 && text[0] == '\'' && text[^1] == '\'' ? text[1..^1].Trim() : text;
    }

    /// <summary>The names Outlook displays for a line of recipients, until the item itself is opened for their addresses.</summary>
    public static IReadOnlyList<MailAddress> Names(string display, bool cut)
    {
        var names = display.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (cut && display.Length >= TableLimit && names.Count > 1) names.RemoveAt(names.Count - 1);
        return names.ConvertAll(n => Person(n, "", "", "", _ => null));
    }

    /// <summary>A cut-off message id would match the wrong thing, so it is left out until the full one is read.</summary>
    static string Whole(string text, bool cut) => cut && text.Length >= TableLimit ? "" : text.Trim();

    [GeneratedRegex(@"<[^<>\s]+>")] private static partial Regex MessageIdPattern();
    /// <summary>Message ids in header order, without duplicates. Folded headers can break an id with white space only between ids.</summary>
    public static IReadOnlyList<string> MessageIds(string text, bool cut = false)
    {
        var found = MessageIdPattern().Matches(text).Select(m => m.Value).Distinct().ToArray();
        return found.Length == 0 && Whole(text, cut) is { Length: > 0 } bare && bare.Contains('@') && !bare.Any(char.IsWhiteSpace) && !bare.Contains('<') ? [bare] : found;
    }

    /// <summary>The first 22 bytes of a conversation index are a marker, a time and then the conversation's own id.</summary>
    public static string? Conversation(byte[]? id, byte[]? index) =>
        id is { Length: 16 } ? Convert.ToHexString(id) : index is { Length: >= 22 } ? Convert.ToHexString(index, 6, 16) : null;

    public static DateTimeOffset Local(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc, TimeSpan.Zero), zone);

    static FollowUp Flag(Row r, TimeZoneInfo zone)
    {
        var state = r.Int(Tag.FlagStatus) switch { 2 => FlagState.Flagged, 1 => FlagState.Complete, _ => FlagState.None };
        if (state == FlagState.None) return FollowUp.None;
        // A due date is a calendar day with no zone attached. A reminder is a moment.
        DateTimeOffset? due = r.Utc(Tag.Due) is { } d ? Day(d, zone) : null;
        return new(state, due, r.Is(Tag.ReminderSet) && r.Utc(Tag.Reminder) is { } at ? Local(at, zone) : null);
    }
    static DateTimeOffset Day(DateTime stored, TimeZoneInfo zone)
    {
        var day = DateTime.SpecifyKind(stored.Date, DateTimeKind.Unspecified);
        return new(day, zone.GetUtcOffset(day));
    }

    public static IReadOnlyList<string> Categories(object? value) => value switch
    {
        string text => text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray(),
        Array list => list.OfType<string>().Select(s => s.Trim()).Where(s => s != "").Distinct().ToArray(),
        _ => []
    };

    [GeneratedRegex(@"[\s\u200B\u200C\uFEFF\u034F\u00AD]+")] private static partial Regex Blank();
    /// <summary>One line of preview. Newsletters pad theirs with invisible characters. Joiners inside a word are kept, since Persian spelling needs them.</summary>
    public static string Snippet(string text) => Blank().Replace(text, m => m.Value == "\u200C" ? m.Value : " ").Trim(' ', '\u200C');

    /// <summary>
    /// Outlook hides pictures that belong to the body. Some senders leave that mark off, so a picture the body refers to counts too.
    /// </summary>
    public static bool IsInline(bool hidden, string contentId, string contentType, string name, Func<string> html)
    {
        if (hidden) return true;
        if (contentId == "" || !(contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || Picture().IsMatch(name))) return false;
        var body = html();
        return body.Contains("cid:" + contentId, StringComparison.OrdinalIgnoreCase) || body.Contains("cid:" + Uri.EscapeDataString(contentId), StringComparison.OrdinalIgnoreCase)
            || body.Contains("cid:" + WebUtility.HtmlEncode(contentId), StringComparison.OrdinalIgnoreCase);
    }
    [GeneratedRegex(@"\.(png|jpe?g|gif|bmp|webp|svg|tiff?|emf|wmf|ico|heic)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Picture();

    public static BodyFormat Native(int? stored) => stored switch { 1 => BodyFormat.PlainText, 2 => BodyFormat.RichText, _ => BodyFormat.Html };
}
