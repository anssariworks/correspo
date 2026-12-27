using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Correspo.Live;

namespace Correspo.Verify;

// A stand-in for Outlook's object model with the behaviour measured on a real one: rows before columns, text in rows cut at 255 characters,
// session-only ids in tables, error numbers inside GetProperties, and members that some item types lack. The provider's own late-bound
// code runs against it unchanged. Everything in it is fictional.

/// <summary>Records who called and lets a check inject a failure.</summary>
public sealed class FakeWire
{
    public ConcurrentDictionary<int, ApartmentState> Threads { get; } = new();
    public ConcurrentQueue<string> Log { get; } = new();
    public volatile Action<string>? Hook;
    public int Calls;
    public void Touch(string member)
    {
        Interlocked.Increment(ref Calls);
        Threads[Environment.CurrentManagedThreadId] = Thread.CurrentThread.GetApartmentState();
        Log.Enqueue(member);
        Hook?.Invoke(member);
    }
    public static COMException Error(uint code) => new("Quarterly secret from someone@cove.example", unchecked((int)code)); // text that must never surface
}

public sealed class FakeOutlook
{
    public FakeWire Wire { get; } = new();
    public FakeSession Session { get; }
    public FakeOutlook() => Session = new(Wire);
}

public sealed class FakeSession(FakeWire wire)
{
    readonly List<FakeStore> stores = [];
    public Dictionary<string, FakeEntry> Book { get; } = [];
    public FakeStore Primary => stores[0];
    public FakeEntry Me { get; set; } = null!;
    public FakeStore Mount(FakeStore store) { stores.Add(store); return store; }
    public void Unmount(FakeStore store) => stores.Remove(store);

    public string Type { get { wire.Touch("Type"); return "MAPI"; } }
    public object CurrentUser { get { wire.Touch("CurrentUser"); return new FakeUser(Me); } }
    public object Accounts { get { wire.Touch("Accounts"); return new FakeList(wire, [.. stores.Where(s => s.Smtp != null).Select(s => new FakeAccount(s))]); } }
    public object Stores { get { wire.Touch("Stores"); return new FakeList(wire, [.. stores]); } }
    public object GetAddressEntryFromID(string id) { wire.Touch("GetAddressEntryFromID"); return Book.TryGetValue(id, out var e) ? e : throw FakeWire.Error(0x8004010F); }
    public object GetFolderFromID(string id, string store)
    {
        wire.Touch("GetFolderFromID");
        return stores.Single(s => s.StoreID == store).Root.All().FirstOrDefault(f => f.Id == id) ?? throw FakeWire.Error(0x8004010F);
    }
    public Action<string>? Opened { get; set; }
    public object GetItemFromID(string id, string store)
    {
        wire.Touch("GetItemFromID");
        Opened?.Invoke(id);
        foreach (var folder in stores.Single(s => s.StoreID == store).Root.All()) lock (folder.Items) if (folder.Items.Find(i => i.Id == id) is { } item) return item;
        throw FakeWire.Error(0x8004010F);
    }
}
public sealed record FakeUser(FakeEntry AddressEntry);
public sealed class FakeAccount(FakeStore store) { public object DeliveryStore => store; public string SmtpAddress => store.Smtp!; }

public sealed class FakeList(FakeWire wire, IReadOnlyList<object> items)
{
    public int Count { get { wire.Touch("Count"); return items.Count; } }
    public object Item(int index) { wire.Touch("Item"); return items[index - 1]; }
}

/// <summary>Anything with MAPI properties, keyed by the same tags the module uses.</summary>
public abstract class FakeBag(FakeWire wire)
{
    public Dictionary<string, object?> Values { get; } = [];
    protected FakeWire Wire => wire;
    public virtual object? Look(string tag) => Values.GetValueOrDefault(tag);
    public object PropertyAccessor { get { wire.Touch("PropertyAccessor"); return new FakeAccessor(wire, this); } }
}
public sealed class FakeAccessor(FakeWire wire, FakeBag bag)
{
    public object GetProperty(string tag) { wire.Touch("GetProperty"); return bag.Look(tag) ?? throw FakeWire.Error(0x8004010F); }
    public object GetProperties(object[] tags) { wire.Touch("GetProperties"); return tags.Select(t => bag.Look((string)t) ?? unchecked((int)0x8004010F)).ToArray(); }
}
public sealed class FakeEntry(FakeWire wire) : FakeBag(wire);

public sealed class FakeStore(FakeWire wire, string id, string name, int type) : FakeBag(wire)
{
    public string StoreID { get; } = id;
    public string DisplayName { get; } = name;
    public int ExchangeStoreType { get; } = type;
    public string? Smtp { get; init; }
    public FakeFolder Root { get; } = new(wire, "", "");
    public FakeFolder? Inbox { get; set; }
    public object GetRootFolder() { Wire.Touch("GetRootFolder"); return Root; }
    public object GetDefaultFolder(int kind) { Wire.Touch("GetDefaultFolder"); return kind == 6 && Inbox != null ? Inbox : throw FakeWire.Error(0x8004010F); }
}

public sealed class FakeFolder(FakeWire wire, string id, string name, string type = "IPF.Note") : FakeBag(wire)
{
    public string Id { get; } = id;
    public List<FakeFolder> Children { get; } = [];
    public List<FakeItem> Items { get; } = [];
    public bool HideRows { get; set; }
    public IEnumerable<FakeFolder> All() => Children.SelectMany(c => c.All().Prepend(c)).ToArray();
    public FakeFolder Add(FakeFolder child) { Children.Add(child); return child; }
    public FakeItem Put(FakeItem item) { lock (Items) Items.Add(item); return item; }
    public void Take(FakeItem item) { lock (Items) Items.Remove(item); }

    public int DefaultItemType => type.StartsWith("IPF.Contact") ? 2 : type.StartsWith("IPF.Appointment") ? 1 : 0;
    public object Folders { get { Wire.Touch("Folders"); return new FakeList(Wire, [.. Children]); } }
    public override object? Look(string tag)
    {
        if (Values.TryGetValue(tag, out var own)) return own;
        lock (Items)
            return tag == Tag.EntryId ? Convert.FromHexString(Id) : tag == Tag.Name ? name : tag == Tag.FolderClass ? type == "" ? null : type : tag == Tag.FolderType ? 1
                : tag == Tag.Total ? Items.Count : tag == Tag.Unread ? Items.Count(i => ((int)i.Values[Tag.Flags]! & 1) == 0) : tag == Tag.HasSubfolders ? Children.Count > 0 : null;
    }
    public object GetTable()
    {
        Wire.Touch("GetTable");
        lock (Items) return new FakeTable(Wire, HideRows ? [] : [.. Items]);
    }
}

public sealed class FakeTable(FakeWire wire, List<FakeItem> rows)
{
    readonly List<string> columns = ["EntryID", "Subject"];
    int at;
    public object Columns => new FakeColumns(columns);
    public bool EndOfTable { get { wire.Touch("EndOfTable"); return at >= rows.Count; } }
    public void Sort(string field, bool descending)
    {
        string tag = field == "[ReceivedTime]" ? Tag.Received : Tag.Modified;
        rows.Sort((a, b) => Nullable.Compare(b.Look(tag) as DateTime?, a.Look(tag) as DateTime?) * (descending ? 1 : -1));
    }
    public object GetArray(int max)
    {
        wire.Touch("GetArray");
        var part = rows.Skip(at).Take(max).ToArray();
        at += part.Length;
        var block = new object?[part.Length, columns.Count];
        for (int r = 0; r < part.Length; r++)
            for (int c = 0; c < columns.Count; c++)
                block[r, c] = part[r].Look(columns[c]) is string { Length: > 255 } text ? text[..255] : columns[c] == Tag.EntryId ? part[r].SessionId : part[r].Look(columns[c]);
        return block;
    }
}
public sealed class FakeColumns(List<string> columns)
{
    public void RemoveAll() => columns.Clear();
    public object Add(string name) { columns.Add(name); return name; }
}

public sealed class FakeItem(FakeWire wire) : FakeBag(wire)
{
    static int sessionIds;
    public string Id => Convert.ToHexString((byte[])Values[Tag.LongId]!);
    public byte[] SessionId { get; } = BitConverter.GetBytes((long)Interlocked.Increment(ref sessionIds));
    public List<FakeBag> People { get; } = [];
    public List<FakeBag> Replies { get; } = [];
    public List<FakeAttachment> Files { get; } = [];
    public string? Html { get; set; }
    public byte[]? Rtf { get; set; }
    public string Plain { get; set; } = "";
    public bool Report { get; init; }

    public object Recipients { get { Wire.Touch("Recipients"); return Report ? throw FakeWire.Error(0x80020006) : new FakeList(Wire, [.. People]); } }
    public object ReplyRecipients { get { Wire.Touch("ReplyRecipients"); return new FakeList(Wire, [.. Replies]); } }
    public object Attachments { get { Wire.Touch("Attachments"); return new FakeList(Wire, [.. Files]); } }
    public string HTMLBody { get { Wire.Touch("HTMLBody"); return Html ?? throw FakeWire.Error(0x80020006); } }
    public object RTFBody { get { Wire.Touch("RTFBody"); return Rtf ?? throw FakeWire.Error(0x80020006); } }
    public string Body { get { Wire.Touch("Body"); return Plain; } }
    public int MemberCount => People.Count;
    public object GetMember(int index) => People[index - 1];
}

public sealed class FakePerson(FakeWire wire) : FakeBag(wire);
public sealed class FakeAttachment(FakeWire wire) : FakeBag(wire)
{
    public byte[]? Exported { get; init; }
    public string? ExportedTo { get; private set; }
    public void SaveAsFile(string path) { Wire.Touch("SaveAsFile"); ExportedTo = path; File.WriteAllBytes(path, Exported!); }
}

/// <summary>A small fictional mailbox to run the provider against.</summary>
sealed class FakeWorld
{
    public const string MyPath = "/o=ExampleOrg/ou=Exchange/cn=Recipients/cn=0001-me", LaylaPath = "/o=ExampleOrg/ou=Exchange/cn=Recipients/cn=0002-layla";
    public static readonly DateTime Start = new(2026, 3, 1, 8, 0, 0);
    int counter;

    public FakeOutlook Outlook { get; } = new();
    public FakeWire Wire => Outlook.Wire;
    public FakeSession Session => Outlook.Session;
    public FakeFolder Inbox { get; }
    public FakeFolder Sent { get; }
    public FakeFolder Drafts { get; }
    public FakeFolder Projects { get; }
    public FakeFolder Deleted { get; }
    public FakeFolder Contacts { get; }
    public FakeFolder Outbox { get; }
    public volatile bool Running = true;

    public FakeWorld()
    {
        Session.Me = Entry("Omar Nasser", MyPath, "omar@meridian.example", ["SMTP:omar@meridian.example", "smtp:o.nasser@meridian.example", "x500:/o=Old/cn=omar"]);
        var store = Session.Mount(new(Wire, "AA01", "omar@meridian.example", 0) { Smtp = "omar@meridian.example" });
        store.Values[Tag.RecordKey] = new byte[16];
        Inbox = store.Root.Add(new(Wire, FolderId(1), "Inbox"));
        Sent = store.Root.Add(new(Wire, FolderId(2), "Sent Items"));
        Drafts = store.Root.Add(new(Wire, FolderId(3), "Drafts"));
        Deleted = store.Root.Add(new(Wire, FolderId(4), "Deleted Items"));
        Projects = Inbox.Add(new(Wire, FolderId(5), "مشاريع"));
        Contacts = store.Root.Add(new(Wire, FolderId(6), "Contacts", "IPF.Contact"));
        store.Root.Add(new(Wire, FolderId(7), "Calendar", "IPF.Appointment"));
        store.Root.Add(new(Wire, FolderId(8), "Hidden", "IPF.Note") { Values = { [Tag.Hidden] = true } });
        store.Root.Add(new(Wire, FolderId(9), "Search", "IPF.Note") { Values = { [Tag.FolderType] = 2 } });
        store.Root.Add(new(Wire, FolderId(10), "Conflicts", "IPF.Note"));
        store.Root.Add(new(Wire, FolderId(11), "No class", ""));
        Outbox = store.Root.Add(new(Wire, FolderId(12), "Outbox"));
        store.Values[Tag.Outbox] = Convert.FromHexString(Outbox.Id);
        store.Inbox = Inbox;
        store.Values[Tag.SentItems] = Convert.FromHexString(Sent.Id);
        store.Values[Tag.Deleted] = Convert.FromHexString(Deleted.Id);
        Inbox.Values[Tag.Drafts] = Convert.FromHexString(Drafts.Id);
        Inbox.Values[Tag.Special] = new object[] { Convert.FromHexString(FolderId(10)), new byte[0], new byte[0], new byte[0], new byte[] { 1 } };
    }

    public object? Attach() => Running ? Outlook : null;
    public OutlookProvider Provider(TimeSpan? interval = null, TimeProvider? clock = null) => new(clock ?? TimeProvider.System, Attach, interval ?? TimeSpan.FromHours(1));

    public static string FolderId(int n) => "00000000" + new string('A', 32) + n.ToString("X12") + "0000" + new string('0', 36);
    public byte[] ItemId()
    {
        var id = new byte[70];
        id.AsSpan(4, 58).Fill(0xAB);
        BinaryPrimitives.WriteInt64BigEndian(id.AsSpan(62), (long)++counter << 16);
        return id;
    }

    public FakeEntry Entry(string name, string path, string smtp, string[]? proxies = null) => new(Wire)
    {
        Values = { [Tag.Name] = name, [Tag.Address] = path, [Tag.AddressType] = "EX", [Tag.Smtp] = smtp, [Tag.Proxies] = proxies }
    };
    public FakePerson Someone(string name, string address, int role = 1, string type = "SMTP", string? smtp = null) => new(Wire)
    {
        Values = { [Tag.Name] = name, [Tag.Address] = address, [Tag.AddressType] = type, [Tag.Smtp] = smtp, [Tag.RecipientType] = role }
    };

    public FakeItem Mail(FakeFolder folder, string subject, int minutes = 0, string type = "IPM.Note", string from = "layla@cove.example", string name = "Layla Haddad") => folder.Put(new(Wire)
    {
        Html = "<html><body><p>" + subject + "</p></body></html>",
        People = { Someone("Omar Nasser", MyPath, 1, "EX", "omar@meridian.example") },
        Values =
        {
            [Tag.LongId] = ItemId(), [Tag.Class] = type, [Tag.Subject] = subject, [Tag.Flags] = 1, [Tag.Received] = Start.AddMinutes(minutes), [Tag.Sent] = Start.AddMinutes(minutes - 1),
            [Tag.Modified] = Start.AddMinutes(minutes), [Tag.Size] = 2048, [Tag.MessageId] = $"<{counter}@cove.example>", [Tag.SenderName] = name, [Tag.SenderType] = "SMTP", [Tag.SenderAddress] = from,
            [Tag.FromName] = name, [Tag.FromType] = "SMTP", [Tag.FromAddress] = from, [Tag.DisplayTo] = "Omar Nasser", [Tag.Transport] = "Received: from relay.example", [Tag.NativeBody] = 3, [Tag.HasAttachments] = false
        }
    });
}
