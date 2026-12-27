namespace Correspo.Live;

/// <summary>MAPI property names in the form Outlook's tables and property accessors take. The last four digits are the type.</summary>
internal static class Tag
{
    const string Mapi = "http://schemas.microsoft.com/mapi/proptag/0x", Named = "http://schemas.microsoft.com/mapi/id/";
    const string Task = Named + "{00062003-0000-0000-C000-000000000046}/", Common = Named + "{00062008-0000-0000-C000-000000000046}/",
        Contact = Named + "{00062004-0000-0000-C000-000000000046}/";

    public const string
        LongId = Mapi + "66700102", EntryId = Mapi + "0FFF0102", RecordKey = Mapi + "0FF90102", Class = Mapi + "001A001F", Subject = Mapi + "0037001F", Flags = Mapi + "0E070003",
        Received = Mapi + "0E060040", Sent = Mapi + "00390040", Modified = Mapi + "30080040", Size = Mapi + "0E080003",
        MessageId = Mapi + "1035001F", InReplyTo = Mapi + "1042001F", References = Mapi + "1039001F",
        ConversationId = Mapi + "30130102", ConversationIndex = Mapi + "00710102",
        Importance = Mapi + "00170003", Sensitivity = Mapi + "00360003", LastVerb = Mapi + "10810003", FlagStatus = Mapi + "10900003",
        Due = Task + "81050040", ReminderSet = Common + "8503000B", Reminder = Common + "85020040",
        Categories = "urn:schemas-microsoft-com:office:office#Keywords",
        SenderName = Mapi + "0C1A001F", SenderType = Mapi + "0C1E001F", SenderAddress = Mapi + "0C1F001F", SenderSmtp = Mapi + "5D01001F", SenderEntry = Mapi + "0C190102",
        FromName = Mapi + "0042001F", FromType = Mapi + "0064001F", FromAddress = Mapi + "0065001F", FromSmtp = Mapi + "5D02001F", FromEntry = Mapi + "00410102",
        DisplayTo = Mapi + "0E04001F", DisplayCc = Mapi + "0E03001F", DisplayBcc = Mapi + "0E02001F",
        HasAttachments = Mapi + "0E1B000B", ReceiptRequested = Mapi + "0029000B", Preview = Mapi + "3FD9001F", Transport = Mapi + "007D001F",
        ReplyNames = Mapi + "0050001F", NativeBody = Mapi + "10160003",
        Name = Mapi + "3001001F", AddressType = Mapi + "3002001F", Address = Mapi + "3003001F", Smtp = Mapi + "39FE001F", RecipientType = Mapi + "0C150003", Proxies = Mapi + "800F101F",
        FolderType = Mapi + "36010003", FolderClass = Mapi + "3613001F", Total = Mapi + "36020003", Unread = Mapi + "36030003", Hidden = Mapi + "10F4000B", HasSubfolders = Mapi + "360A000B",
        Owner = Mapi + "661B0102", Outbox = Mapi + "35E20102", Deleted = Mapi + "35E30102", SentItems = Mapi + "35E40102",
        Drafts = Mapi + "36D70102", Special = Mapi + "36D81102", Archive = Mapi + "35FF0102",
        AttachNumber = Mapi + "0E210003", AttachSize = Mapi + "0E200003", AttachMethod = Mapi + "37050003", AttachLongName = Mapi + "3707001F", AttachShortName = Mapi + "3704001F",
        AttachType = Mapi + "370E001F", AttachContentId = Mapi + "3712001F", AttachHidden = Mapi + "7FFE000B", AttachUrl = Mapi + "370D001F", AttachData = Mapi + "37010102",
        Title = Mapi + "3A17001F", Company = Mapi + "3A16001F", Department = Mapi + "3A18001F", Mobile = Mapi + "3A1C001F", BusinessPhone = Mapi + "3A08001F",
        Email1Type = Contact + "8082001F", Email1 = Contact + "8083001F", Email1Original = Contact + "8084001F",
        Email2Type = Contact + "8092001F", Email2 = Contact + "8093001F", Email2Original = Contact + "8094001F",
        Email3Type = Contact + "80A2001F", Email3 = Contact + "80A3001F", Email3Original = Contact + "80A4001F";
}

/// <summary>Values read together, looked up by tag. The same mapping then serves table rows and opened items.</summary>
internal sealed class Shape(params string[] tags)
{
    readonly Dictionary<string, int> index = tags.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => x.i);
    public string[] Tags { get; } = tags;
    public Row Row(object?[] values) => new(this, values);
    public int this[string tag] => index.TryGetValue(tag, out int i) ? i : -1;

    public static readonly Shape Header = new(Tag.LongId, Tag.EntryId, Tag.Class, Tag.Subject, Tag.Flags, Tag.Received, Tag.Sent, Tag.Modified, Tag.Size,
        Tag.MessageId, Tag.InReplyTo, Tag.References, Tag.ConversationId, Tag.ConversationIndex, Tag.Importance, Tag.Sensitivity, Tag.LastVerb, Tag.FlagStatus,
        Tag.Due, Tag.ReminderSet, Tag.Reminder, Tag.Categories, Tag.SenderName, Tag.SenderType, Tag.SenderAddress, Tag.SenderSmtp, Tag.SenderEntry,
        Tag.FromName, Tag.FromType, Tag.FromAddress, Tag.FromSmtp, Tag.FromEntry, Tag.DisplayTo, Tag.DisplayCc, Tag.DisplayBcc,
        Tag.HasAttachments, Tag.ReceiptRequested, Tag.Preview, Tag.Transport, Tag.ReplyNames);
    /// <summary>The cheap pass over a folder. Read state doesn't move the modification time, so the flags are part of it.</summary>
    public static readonly Shape Scan = new(Tag.LongId, Tag.EntryId, Tag.Class, Tag.Flags, Tag.Modified, Tag.Received, Tag.LastVerb, Tag.FlagStatus);
    public static readonly Shape Recipient = new(Tag.Name, Tag.AddressType, Tag.Address, Tag.Smtp, Tag.RecipientType, Tag.EntryId);
    public static readonly Shape Folder = new(Tag.EntryId, Tag.Name, Tag.FolderClass, Tag.FolderType, Tag.Total, Tag.Unread, Tag.Hidden, Tag.HasSubfolders);
    public static readonly Shape Attachment = new(Tag.AttachNumber, Tag.AttachMethod, Tag.AttachLongName, Tag.AttachShortName, Tag.Name, Tag.AttachType, Tag.AttachSize,
        Tag.AttachContentId, Tag.AttachHidden, Tag.AttachUrl);
    public static readonly Shape Contact = new(Tag.LongId, Tag.EntryId, Tag.Class, Tag.Name, Tag.Title, Tag.Company, Tag.Department, Tag.Mobile, Tag.BusinessPhone,
        Tag.Email1Type, Tag.Email1, Tag.Email1Original, Tag.Email2Type, Tag.Email2, Tag.Email2Original, Tag.Email3Type, Tag.Email3, Tag.Email3Original);
}

/// <summary>Typed access to one set of values. A missing value or an unexpected type reads as absent.</summary>
internal readonly struct Row(Shape shape, object?[] values)
{
    object? At(string tag) => shape[tag] is >= 0 and var i && i < values.Length ? values[i] : null;
    public string Text(string tag) => At(tag) as string ?? "";
    public int? Int(string tag) => At(tag) is int i && !Hr.IsErrorValue(i) ? i : null;
    public bool Is(string tag) => At(tag) is true;
    public byte[]? Bytes(string tag) => At(tag) as byte[];
    public object? Raw(string tag) => At(tag);
    public string Hex(string tag) => Bytes(tag) is { Length: > 0 } b ? Convert.ToHexString(b) : "";
    /// <summary>MAPI stores moments in UTC and Outlook passes them through unconverted. Its "none" dates are 1601 and 4501.</summary>
    public DateTime? Utc(string tag) => At(tag) is DateTime { Year: > 1601 and < 4500 } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;
    /// <summary>Table rows carry a session-only id for Exchange items, so the permanent one wins when there is one.</summary>
    public string Id => Hex(Tag.LongId) is { Length: > 0 } id ? id : Hex(Tag.EntryId);
}
