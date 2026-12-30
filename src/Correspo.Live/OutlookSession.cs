using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Correspo.Live;

/// <param name="Mailable">True when the mailbox receives mail of its own, so an Inbox is certain to exist.</param>
internal sealed record Mailbox(Account Account, string StoreId, HashSet<string> Mine, string OutboxId, bool Mailable);
/// <summary>Cheap evidence that a folder changed since it was last read.</summary>
internal readonly record struct FolderMark(int Total, int Unread, long Newest);
internal readonly record struct Scanned(string Id, int Digest, bool Mail, long When);

/// <summary>
/// One attachment to a running Outlook. Lives on the Outlook thread and hands out plain records only.
/// Everything here reads. See <see cref="Reads"/> for what is reachable.
/// </summary>
internal sealed class OutlookSession : IDisposable
{
    const int Inbox = 6, ExchangePublic = 2, ExchangeDelegate = 1;

    readonly object application;
    readonly object session;
    readonly TimeProvider clock;
    readonly Dictionary<string, string?> directory = new(StringComparer.OrdinalIgnoreCase); // Exchange path to SMTP
    readonly HashSet<OutlookTable> tables = [];
    readonly Dictionary<string, (long At, HashSet<string> Ids)> queued = [];
    IReadOnlyList<Mailbox>? mailboxes;

    public OutlookSession(object application, TimeProvider clock)
    {
        (this.application, this.clock) = (application, clock);
        try { session = Reads.Session(application) ?? throw new MailException(MailError.Offline, "Outlook is still starting. Correspo will try again."); }
        catch { Reads.Release(application); throw; }
    }

    public bool Disposed { get; private set; }

    /// <summary>A cheap call that fails when Outlook has gone.</summary>
    public void Ping() { using var io = new Reads(); io.Get(session, "Type"); }

    public IReadOnlyList<Mailbox> Mailboxes(bool refresh = false)
    {
        if (mailboxes != null && !refresh) return mailboxes;
        using var io = new Reads();
        var me = Owner(io, io.Object(io.Object(session, "CurrentUser"), "AddressEntry"));
        var configured = new Dictionary<string, string>();
        var accounts = io.Object(session, "Accounts");
        for (int i = 1, n = io.Count(accounts); i <= n; i++)
        {
            var account = io.Fetch(accounts, "Item", i);
            if (io.Get(account, "DeliveryStore") is { } delivery && io.Get(account, "SmtpAddress") is string smtp && Mapping.IsSmtp(smtp))
                configured.TryAdd((string)io.Object(delivery, "StoreID"), smtp);
        }
        if (me.Address.Address == "" && configured.Values.FirstOrDefault() is { } own) me = new(new(me.Address.Name, own), [own]);
        List<(int Rank, Mailbox Box)> found = [];
        var stores = io.Object(session, "Stores");
        for (int i = 1, n = io.Count(stores); i <= n; i++)
        {
            var store = io.Fetch(stores, "Item", i);
            int type = io.Get(store, "ExchangeStoreType") as int? ?? 3;
            if (type == ExchangePublic) continue;
            string id = (string)io.Object(store, "StoreID"), name = io.Get(store, "DisplayName") as string ?? "";
            var owner = me;
            if (type == ExchangeDelegate && io.Value(store, Tag.Owner) is byte[] entry)
                owner = Owner(io, io.Fetch(session, "GetAddressEntryFromID", Convert.ToHexString(entry)));
            else if (configured.TryGetValue(id, out var smtp) && !me.Address.Same(smtp)) owner = new(new("", smtp), [smtp]);
            // The primary mailbox keeps its identity when Outlook rebuilds its local copy. Others are told apart by their own record key.
            string key = type == 0 && owner.Address.Address != "" ? "primary|" + owner.Address.Address.ToLowerInvariant()
                : io.Value(store, Tag.RecordKey) is byte[] record ? "store|" + Convert.ToHexString(record) : "store|" + id;
            string code = "outlook-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
            Identity[] identities = [new(owner.Address, true), .. owner.All.Where(a => !owner.Address.Same(a)).Select(a => new Identity(new(owner.Address.Name, a)))];
            bool shared = type == ExchangeDelegate && !owner.Address.Same(me.Address.Address);
            found.Add((type switch { 0 => 0, 4 => 1, 3 => 2, _ => 3 }, new(new(code, name, owner.Address, identities) { Shared = shared }, id, owner.Mine,
                io.Value(store, Tag.Outbox) is byte[] outbox ? Convert.ToHexString(outbox) : "", type is 0 or 4 || shared || configured.ContainsKey(id))));
        }
        var all = found.OrderBy(f => f.Rank).Select(f => f.Box).DistinctBy(b => b.Account.Id).ToList(); var parts = Parts([.. all.Select(b => b.Account)]);
        return mailboxes = all.Select((b, i) => b with { Account = parts[i] }).ToArray();
    }

    /// <summary>Outlook lists the online archive and every data file beside the mailbox, under the same person. Only the first of them is that person's account, and the others are parts of it.</summary>
    internal static IReadOnlyList<Account> Parts(IReadOnlyList<Account> all) =>
        [.. all.Select((a, i) => a.Shared || a.Address.Address.Length == 0 || !all.Take(i).Any(b => !b.Shared && b.IsSelf(a.Address.Address)) ? a : a with { Part = true })];

    sealed record Party(MailAddress Address, IReadOnlyList<string> All)
    {
        public HashSet<string> Mine { get; init; } = new(All, StringComparer.OrdinalIgnoreCase);
    }
    Party Owner(Reads io, object entry)
    {
        var shape = new Shape(Tag.Name, Tag.Address, Tag.AddressType, Tag.Smtp, Tag.Proxies);
        var row = shape.Row(io.Values(entry, shape.Tags));
        var address = Mapping.Person(row.Text(Tag.Name), row.Text(Tag.AddressType), row.Text(Tag.Address), row.Text(Tag.Smtp), _ => null);
        var aliases = (row.Raw(Tag.Proxies) as Array)?.OfType<string>().Where(p => p.StartsWith("smtp:", StringComparison.OrdinalIgnoreCase)).Select(p => p[5..]).Where(Mapping.IsSmtp) ?? [];
        var person = new Party(address, aliases.Prepend(address.Address).Where(a => a != "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        if (Mapping.IsDirectoryPath(row.Text(Tag.Address))) { person.Mine.Add(row.Text(Tag.Address)); directory[row.Text(Tag.Address)] = address.Address; }
        return person;
    }

    public Mailbox Mailbox(string account) => Mailboxes().FirstOrDefault(m => m.Account.Id == account) ?? Mailboxes(true).FirstOrDefault(m => m.Account.Id == account)
        ?? throw new MailException(MailError.NotFound, "This mailbox isn't open in Outlook any more.");

    object Root(Reads io, Mailbox box)
    {
        var stores = io.Object(session, "Stores");
        for (int i = 1, n = io.Count(stores); i <= n; i++)
            if (io.Fetch(stores, "Item", i) is var store && io.Get(store, "StoreID") as string == box.StoreId) return store;
        throw new MailException(MailError.NotFound, "This mailbox isn't open in Outlook any more.");
    }

    /// <summary>Every mail folder, parents before children. A folder that can't be read fails the walk, because a silent gap would look like deleted mail.</summary>
    public IReadOnlyList<MailFolder> Folders(string account, CancellationToken cancel)
    {
        var box = Mailbox(account);
        using var io = new Reads();
        var store = Root(io, box);
        var kinds = new Dictionary<string, FolderKind>();
        var skip = new HashSet<string>();
        void Mark(object? id, FolderKind kind) { if (id is byte[] b) kinds.TryAdd(Convert.ToHexString(b), kind); }
        Mark(io.Value(store, Tag.SentItems), FolderKind.Sent);
        Mark(io.Value(store, Tag.Deleted), FolderKind.Deleted);
        Mark(io.Value(store, Tag.Outbox), FolderKind.Outbox);
        // Asking an archive or a plain data file for an Inbox it lacks could make Outlook add one.
        if (box.Mailable)
            try
            {
                var inbox = io.Fetch(store, "GetDefaultFolder", Inbox);
                Mark(io.Value(inbox, Tag.EntryId), FolderKind.Inbox);
                Mark(io.Value(inbox, Tag.Drafts), FolderKind.Drafts);
                Mark(io.Value(inbox, Tag.Archive), FolderKind.Archive);
                if (io.Value(inbox, Tag.Special) is Array special)
                    for (int i = 0; i < special.Length; i++)
                        if (i == 4) Mark(special.GetValue(i), FolderKind.Junk);
                        else if (i < 4 && special.GetValue(i) is byte[] { Length: > 0 } sync) skip.Add(Convert.ToHexString(sync)); // Outlook's own sync conflict and error logs
            }
            catch (Exception e) when (Hr.IsAbsent(e) || box.Account.Shared && Hr.IsDenied(e)) { } // a shared one may be closed to us
        List<MailFolder> found = [];
        Walk(io.Fetch(store, "GetRootFolder"), null, 0);
        return found;

        void Walk(object parent, string? parentId, int depth)
        {
            using var level = new Reads();
            var children = level.Object(parent, "Folders");
            for (int i = 1, n = level.Count(children); i <= n; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var folder = level.Fetch(children, "Item", i);
                var row = Shape.Folder.Row(level.Values(folder, Shape.Folder.Tags));
                string id = row.Hex(Tag.EntryId);
                if (id == "" || row.Is(Tag.Hidden) || skip.Contains(id)) continue;
                string type = row.Text(Tag.FolderClass);
                bool mail = Mapping.IsMailFolder(row.Int(Tag.FolderType), false, type, type == "" && level.Get(folder, "DefaultItemType") is 0);
                if (mail)
                    found.Add(new(account, id, parentId, row.Text(Tag.Name), kinds.GetValueOrDefault(id), row.Int(Tag.Total) ?? 0, row.Int(Tag.Unread) ?? 0));
                if (depth < 60 && row.Raw(Tag.HasSubfolders) is not false) Walk(folder, mail ? id : parentId, depth + 1);
            }
        }
    }

    object OpenFolder(Reads io, Mailbox box, string id) => io.Fetch(session, "GetFolderFromID", id, box.StoreId);

    /// <summary>Null when the folder has gone.</summary>
    public FolderMark? Mark(string account, string folderId)
    {
        var box = Mailbox(account);
        using var io = new Reads();
        object folder;
        try { folder = OpenFolder(io, box, folderId); }
        catch (Exception e) when (Hr.Explain(e).Error == MailError.NotFound) { return null; }
        var row = Shape.Folder.Row(io.Values(folder, Shape.Folder.Tags));
        long newest = 0;
        if (row.Int(Tag.Total) is not 0)
        {
            var shape = new Shape(Tag.Modified);
            using var top = Open(account, folderId, shape, "[LastModificationTime]");
            newest = top.Read(1).Select(r => shape.Row(r).Utc(Tag.Modified)?.Ticks ?? 0).FirstOrDefault();
        }
        return new(row.Int(Tag.Total) ?? 0, row.Int(Tag.Unread) ?? 0, newest);
    }

    public OutlookTable Open(string account, string folderId, Shape shape, string order = "[ReceivedTime]")
    {
        var box = Mailbox(account);
        var io = new Reads();
        try
        {
            var table = io.Table(OpenFolder(io, box, folderId), shape.Tags);
            io.NewestFirst(table, order);
            var opened = new OutlookTable(io, table, shape.Tags.Length, t => tables.Remove(t));
            tables.Add(opened);
            return opened;
        }
        catch { io.Dispose(); throw; }
    }

    /// <summary>
    /// Ids waiting in the Outbox. Opening one of those makes Outlook take it out of the sending queue, which would stop the owner's mail
    /// from leaving. They are shown from their table rows and never opened.
    /// </summary>
    HashSet<string> Queued(Mailbox box)
    {
        if (box.OutboxId == "") return [];
        if (queued.TryGetValue(box.StoreId, out var known) && clock.GetElapsedTime(known.At) < TimeSpan.FromSeconds(1)) return known.Ids;
        using var io = new Reads();
        HashSet<string> ids = [];
        if (io.Value(OpenFolder(io, box, box.OutboxId), Tag.Total) is not 0)
        {
            var shape = new Shape(Tag.LongId, Tag.EntryId);
            using var table = Open(box.Account.Id, box.OutboxId, shape);
            while (table.Read(200) is { Count: > 0 } rows) foreach (var values in rows) ids.Add(shape.Row(values).Id);
        }
        queued[box.StoreId] = (clock.GetTimestamp(), ids);
        return ids;
    }

    object OpenItem(Reads io, Mailbox box, string id) => Queued(box).Contains(id)
        ? throw new MailException(MailError.NotSupported, "This message is waiting in the Outbox. Opening it from here could stop it being sent, so read it in Outlook.")
        : io.Fetch(session, "GetItemFromID", id, box.StoreId);

    public Origin Origin(string account, MailFolder folder) =>
        new(account, folder.Id, folder.Kind, clock.LocalTimeZone, Mailbox(account).Mine, path => directory.GetValueOrDefault(path));

    /// <summary>Headers straight from the next table rows. Quick, but with display names only for recipients.</summary>
    public (int Rows, List<MessageHeader> Headers) Quick(OutlookTable table, string account, MailFolder folder, int limit, Func<string, bool> wanted)
    {
        var rows = table.Read(limit);
        var origin = Origin(account, folder);
        List<MessageHeader> headers = [];
        foreach (var values in rows)
        {
            var row = Shape.Header.Row(values);
            if (!wanted(row.Id)) continue;
            Learn(null, row, Tag.SenderType, Tag.SenderAddress, Tag.SenderSmtp, Tag.SenderEntry);
            Learn(null, row, Tag.FromType, Tag.FromAddress, Tag.FromSmtp, Tag.FromEntry);
            headers.Add(Mapping.Header(row, row.Id, origin, null));
        }
        return (rows.Count, headers);
    }

    /// <summary>A complete header from the item itself, with real addresses and attachment names. Null when Outlook can't open the item.</summary>
    public MessageHeader? Header(string account, MailFolder folder, string id, CancellationToken cancel)
    {
        var box = Mailbox(account);
        if (Queued(box).Contains(id)) return null;
        using var io = new Reads();
        try
        {
            var item = OpenItem(io, box, id);
            var row = Shape.Header.Row(io.Values(item, Shape.Header.Tags));
            Learn(io, row, Tag.SenderType, Tag.SenderAddress, Tag.SenderSmtp, Tag.SenderEntry);
            Learn(io, row, Tag.FromType, Tag.FromAddress, Tag.FromSmtp, Tag.FromEntry);
            var people = Optional(io, item, "Recipients") is { } list ? People(list, cancel) : null; // reports have no recipient list
            IReadOnlyList<MailAddress>? Role(int type) => people?.Where(p => p.Role == type).Select(p => p.Who).ToArray();
            IReadOnlyList<MailAddress> replyTo = row.Text(Tag.ReplyNames) != "" && Optional(io, item, "ReplyRecipients") is { } reply ? People(reply, cancel).Select(p => p.Who).ToArray() : [];
            var files = row.Is(Tag.HasAttachments) ? Attachments(io, item, cancel).Where(a => a.Listed).Select(a => a.Name).ToArray() : [];
            return Mapping.Header(row, id, Origin(account, folder), new(Role(1), Role(2), Role(3), replyTo, files));
        }
        catch (Exception e) when (e is not (OperationCanceledException or MailException or InvalidOperationException) && !Hr.IsDisconnected(e) && !Hr.IsBusy(e) && !Hr.IsDenied(e)) { return null; }
    }

    static object? Optional(Reads io, object item, string property)
    {
        try { return io.Get(item, property); }
        catch (Exception e) when (Hr.IsAbsent(e)) { return null; }
    }

    /// <summary>Remembers which SMTP address an Exchange path stands for, asking Outlook's address book at most once, and never without a scope.</summary>
    void Learn(Reads? io, Row row, string type, string address, string smtp, string entry)
    {
        string path = row.Text(address);
        if (path == "" || !row.Text(type).Equals("EX", StringComparison.OrdinalIgnoreCase)) return;
        if (Mapping.IsSmtp(row.Text(smtp))) directory[path] = row.Text(smtp);
        else if (io != null && !directory.ContainsKey(path)) directory[path] = row.Bytes(entry) is { Length: > 0 } id ? LookUp(io, id) : null;
    }
    string? LookUp(Reads io, byte[] entry)
    {
        try { return io.Value(io.Fetch(session, "GetAddressEntryFromID", Convert.ToHexString(entry)), Tag.Smtp) as string; }
        catch (Exception e) when (!Hr.IsDisconnected(e) && !Hr.IsBusy(e) && !Hr.IsDenied(e)) { return null; } // people who left the organisation
    }

    List<(int Role, MailAddress Who)> People(object recipients, CancellationToken cancel)
    {
        List<(int, MailAddress)> people = [];
        using var count = new Reads();
        for (int i = 1, n = count.Count(recipients); i <= n; i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var io = new Reads();
            var row = Shape.Recipient.Row(io.Values(io.Fetch(recipients, "Item", i), Shape.Recipient.Tags));
            Learn(io, row, Tag.AddressType, Tag.Address, Tag.Smtp, Tag.EntryId);
            people.Add(((row.Int(Tag.RecipientType) ?? 1) & 0xF, Mapping.Person(row.Text(Tag.Name), row.Text(Tag.AddressType), row.Text(Tag.Address), row.Text(Tag.Smtp), p => directory.GetValueOrDefault(p))));
        }
        return people;
    }

    List<AttachmentInfo> Attachments(Reads io, object item, CancellationToken cancel)
    {
        List<AttachmentInfo> found = [];
        if (Optional(io, item, "Attachments") is not { } list) return found;
        string? body = null;
        string Html() => body ??= Optional(io, item, "HTMLBody") as string ?? "";
        for (int i = 1, n = io.Count(list); i <= n; i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var one = new Reads();
            var row = Shape.Attachment.Row(one.Values(one.Fetch(list, "Item", i), Shape.Attachment.Tags));
            var kind = row.Int(Tag.AttachMethod) switch { 5 => AttachmentKind.Message, 7 => AttachmentKind.CloudLink, _ => AttachmentKind.File };
            string name = First(row, Tag.AttachLongName, Tag.AttachShortName, Tag.Name);
            if (name == "") name = kind == AttachmentKind.Message ? "Message" : "Attachment " + i;
            if (kind == AttachmentKind.Message && !name.EndsWith(".msg", StringComparison.OrdinalIgnoreCase)) name += ".msg";
            string type = kind == AttachmentKind.Message ? "application/vnd.ms-outlook" : row.Text(Tag.AttachType);
            string cid = row.Text(Tag.AttachContentId).Trim('<', '>', ' ');
            found.Add(new((row.Int(Tag.AttachNumber) ?? i - 1).ToString(null, null), name, type == "" ? "application/octet-stream" : type, Math.Max(0, row.Int(Tag.AttachSize) ?? 0),
                Mapping.IsInline(row.Is(Tag.AttachHidden), cid, type, name, Html), cid == "" ? null : cid, kind, row.Text(Tag.AttachUrl) is { Length: > 0 } url ? url : null));
        }
        return found;
    }
    static string First(Row row, params string[] tags) => tags.Select(row.Text).FirstOrDefault(t => t.Trim() != "") ?? "";

    public RawMessage Content(string account, string id, CancellationToken cancel)
    {
        var box = Mailbox(account);
        using var io = new Reads();
        var item = OpenItem(io, box, id);
        var shape = new Shape(Tag.NativeBody, Tag.Transport, Tag.HasAttachments);
        var row = shape.Row(io.Values(item, shape.Tags));
        cancel.ThrowIfCancellationRequested();
        var native = Mapping.Native(row.Int(Tag.NativeBody));
        string? html = native == BodyFormat.Html && Optional(io, item, "HTMLBody") is string markup && !string.IsNullOrWhiteSpace(markup) ? markup : null;
        cancel.ThrowIfCancellationRequested();
        // Meeting items offer no HTML member. Their RTF still wraps the original HTML, so it is the closest thing to the source.
        byte[]? rtf = html == null && native != BodyFormat.PlainText && Optional(io, item, "RTFBody") is byte[] { Length: > 0 } rich ? rich : null;
        string? text = html == null ? Optional(io, item, "Body") as string ?? "" : null;
        return new()
        {
            Native = html != null ? BodyFormat.Html : rtf != null ? BodyFormat.RichText : BodyFormat.PlainText, Html = html, Rtf = rtf, Text = text,
            InternetHeaders = row.Text(Tag.Transport) is { Length: > 0 } headers ? headers : null,
            Attachments = row.Is(Tag.HasAttachments) ? Attachments(io, item, cancel) : []
        };
    }
    public byte[] AttachmentBytes(string account, string id, string attachmentId, CancellationToken cancel)
    {
        var box = Mailbox(account);
        using var io = new Reads();
        var list = io.Object(OpenItem(io, box, id), "Attachments");
        int count = io.Count(list);
        if (!int.TryParse(attachmentId, out int number)) throw Missing();
        // Attachments are normally numbered in order, so the expected position is tried first.
        foreach (int i in Enumerable.Range(1, count).OrderBy(i => i == number + 1 ? 0 : 1))
        {
            cancel.ThrowIfCancellationRequested();
            var attachment = io.Fetch(list, "Item", i);
            var row = Shape.Attachment.Row(io.Values(attachment, Shape.Attachment.Tags));
            if ((row.Int(Tag.AttachNumber) ?? i - 1) != number) continue;
            switch (row.Int(Tag.AttachMethod))
            {
                case 7: throw new MailException(MailError.NotSupported, "This attachment is a link to a file in the cloud. Open the link to get it.");
                case 6: throw new MailException(MailError.NotSupported, "This is an object embedded in the message. Open the message in Outlook to use it.");
                case 5: return io.Export(attachment);
            }
            try { return io.Value(attachment, Tag.AttachData) as byte[] ?? (row.Int(Tag.AttachSize) is > 0 ? io.Export(attachment) : []); }
            catch (Exception e) when (Hr.IsTooBig(e)) { return io.Export(attachment); }
        }
        throw Missing();
        static MailException Missing() => new(MailError.NotFound, "This attachment is no longer part of the message.");
    }

    /// <summary>Address book entries from the mailbox's own contact folders, one per address.</summary>
    public IReadOnlyList<Person> Contacts(string account, CancellationToken cancel)
    {
        var box = Mailbox(account);
        using var io = new Reads();
        List<Person> found = [];
        Walk(io.Fetch(Root(io, box), "GetRootFolder"), 0);
        return found;

        void Walk(object parent, int depth)
        {
            using var level = new Reads();
            var children = level.Object(parent, "Folders");
            for (int i = 1, n = level.Count(children); i <= n; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var folder = level.Fetch(children, "Item", i);
                var row = Shape.Folder.Row(level.Values(folder, Shape.Folder.Tags));
                if (row.Is(Tag.Hidden) || row.Hex(Tag.EntryId) is not { Length: > 0 } id) continue;
                if (row.Text(Tag.FolderClass).Equals("IPF.Contact", StringComparison.OrdinalIgnoreCase) && row.Int(Tag.Total) is not 0)
                {
                    using var table = Open(account, id, Shape.Contact, "[LastModificationTime]");
                    while (table.Read(200) is { Count: > 0 } rows)
                        foreach (var values in rows) found.AddRange(People(Shape.Contact.Row(values), box, cancel));
                }
                if (depth < 60 && row.Raw(Tag.HasSubfolders) is not false) Walk(folder, depth + 1);
            }
        }
    }
    IEnumerable<Person> People(Row row, Mailbox box, CancellationToken cancel)
    {
        string name = row.Text(Tag.Name).Trim(), id = row.Id;
        if (row.Text(Tag.Class).StartsWith("IPM.DistList", StringComparison.OrdinalIgnoreCase))
        {
            yield return new(new(name, ""), Group: true, Members: Members(id, box, cancel), Id: id);
            yield break;
        }
        string? phone = First(row, Tag.Mobile, Tag.BusinessPhone) is { Length: > 0 } p ? p : null;
        string? Optional(string tag) => row.Text(tag) is { Length: > 0 } t ? t : null;
        var addresses = new[] { (Tag.Email1Type, Tag.Email1, Tag.Email1Original), (Tag.Email2Type, Tag.Email2, Tag.Email2Original), (Tag.Email3Type, Tag.Email3, Tag.Email3Original) }
            .Select(e => Mapping.Person(name, row.Text(e.Item1), row.Text(e.Item2), Mapping.IsSmtp(row.Text(e.Item2)) ? "" : row.Text(e.Item3), path => directory.GetValueOrDefault(path)))
            .Where((a, i) => a.Address != "" && (i == 0 || row.Text(i == 1 ? Tag.Email2 : Tag.Email3) != "")).DistinctBy(a => a.Address.ToLowerInvariant()).ToArray();
        if (addresses.Length == 0 && name != "") addresses = [new(name, "")];
        for (int i = 0; i < addresses.Length; i++)
            yield return new(addresses[i], Optional(Tag.Title), Optional(Tag.Company), Optional(Tag.Department), phone, Id: i == 0 ? id : $"{id}#{i + 1}");
    }
    List<MailAddress> Members(string id, Mailbox box, CancellationToken cancel)
    {
        using var io = new Reads();
        var list = OpenItem(io, box, id);
        List<MailAddress> members = [];
        for (int i = 1, n = io.Get(list, "MemberCount") as int? ?? 0; i <= n; i++)
        {
            cancel.ThrowIfCancellationRequested();
            using var one = new Reads();
            var row = Shape.Recipient.Row(one.Values(one.Fetch(list, "GetMember", i), Shape.Recipient.Tags));
            Learn(one, row, Tag.AddressType, Tag.Address, Tag.Smtp, Tag.EntryId);
            members.Add(Mapping.Person(row.Text(Tag.Name), row.Text(Tag.AddressType), row.Text(Tag.Address), row.Text(Tag.Smtp), p => directory.GetValueOrDefault(p)));
        }
        return members;
    }

    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        foreach (var table in tables.ToArray()) table.Dispose();
        Reads.Release(session);
        Reads.Release(application);
    }
}

/// <summary>A read position in one folder's rows. Must be used and closed on the Outlook thread.</summary>
internal sealed class OutlookTable(Reads io, object table, int columns, Action<OutlookTable> forget) : IDisposable
{
    bool done, closed;

    /// <summary>The next rows, or none at the end. A table that was closed under its reader fails, so half a folder never passes for all of it.</summary>
    public IReadOnlyList<object?[]> Read(int limit)
    {
        if (closed) throw new COMException(null, Hr.Disconnected);
        if (done) return [];
        using var step = new Reads();
        if (step.Get(table, "EndOfTable") is true || step.Call(table, "GetArray", limit) is not Array { Rank: 2, Length: > 0 } block) { done = true; return []; }
        return Rows(block, columns);
    }

    /// <summary>Outlook returns [row, column]. Its documentation has said the opposite, so the column count decides.</summary>
    public static IReadOnlyList<object?[]> Rows(Array block, int columns)
    {
        int across = block.GetLength(1) == columns ? 1 : 0, down = 1 - across;
        var rows = new object?[block.GetLength(down)][];
        for (int r = 0; r < rows.Length; r++)
        {
            rows[r] = new object?[columns];
            for (int c = 0; c < columns && c < block.GetLength(across); c++)
            {
                int i = r + block.GetLowerBound(down), j = c + block.GetLowerBound(across);
                rows[r][c] = across == 1 ? block.GetValue(i, j) : block.GetValue(j, i);
            }
        }
        return rows;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        forget(this);
        io.Dispose();
    }
}
