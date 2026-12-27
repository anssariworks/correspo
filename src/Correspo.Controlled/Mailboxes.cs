using System.Globalization;

namespace Correspo.Controlled;

/// <summary>One copy to deliver. <paramref name="Direct"/> is false when the person was only reached through a distribution group.</summary>
sealed record Drop(string? Mailbox, MailAddress Recipient, bool Direct);

enum SendRight { None, Own, As, OnBehalf }

/// <summary>Mailboxes, aliases, delegates, distribution groups and folders.</summary>
static class Mailboxes
{
    static readonly (string Name, FolderKind Kind)[] Standard =
    [
        ("Inbox", FolderKind.Inbox), ("Drafts", FolderKind.Drafts), ("Sent Items", FolderKind.Sent), ("Deleted Items", FolderKind.Deleted),
        ("Junk Email", FolderKind.Junk), ("Archive", FolderKind.Archive), ("Outbox", FolderKind.Outbox)
    ];

    public static void Create(Work w, Person person, string accountName, bool shared = false, params string[] aliases)
    {
        var id = person.Address.Address.ToLowerInvariant();
        if (!Reserved.Allows(id) || aliases.Any(a => !Reserved.Allows(a))) throw new MailException(MailError.Invalid, Reserved.Refusal);
        w.Run("INSERT INTO mailbox(id, position, name, shared, service_signature, person) VALUES($1, (SELECT COUNT(*) FROM mailbox), $2, $3, 0, $4)",
            id, accountName, shared, Work.Pack(person));
        foreach (var address in aliases.Prepend(id)) w.Run("INSERT INTO address VALUES($1, $2)", address.ToLowerInvariant(), id);
        foreach (var (name, kind) in Standard) AddFolder(w, id, null, name, kind);
    }

    public static void Grant(Work w, string mailbox, string person, bool onBehalf) =>
        w.Run("INSERT INTO delegate VALUES($1, $2, $3) ON CONFLICT(mailbox, person) DO UPDATE SET on_behalf=excluded.on_behalf", mailbox, person, onBehalf);

    public static void Group(Work w, MailAddress address, params IReadOnlyList<MailAddress> members)
    {
        var id = address.Address.ToLowerInvariant();
        w.Run("INSERT INTO list VALUES($1, $2)", id, address.Name);
        for (int i = 0; i < members.Count; i++) w.Run("INSERT INTO list_member VALUES($1, $2, $3, $4)", id, i, members[i].Name, members[i].Address.ToLowerInvariant());
    }

    public static List<string> All(Work w) => w.Rows("SELECT id FROM mailbox ORDER BY position", r => r.GetString(0));
    public static string? Find(Work w, string? address) => address == null ? null : w.Text("SELECT mailbox FROM address WHERE address=$1", address.ToLowerInvariant());
    public static string Organisation(string mailbox) => mailbox[(mailbox.IndexOf('@') + 1)..].ToLowerInvariant();
    public static Person PersonOf(Work w, string mailbox) => Work.Unpack<Person>(w.Text("SELECT person FROM mailbox WHERE id=$1", mailbox)!);
    public static MailAddress AddressOf(Work w, string mailbox) => PersonOf(w, mailbox).Address;

    public static Account Account(Work w, string mailbox)
    {
        var (name, shared, signature) = w.Rows("SELECT name, shared, service_signature FROM mailbox WHERE id=$1", r => (r.GetString(0), r.GetBoolean(1), r.GetBoolean(2)), mailbox).Single();
        var self = AddressOf(w, mailbox);
        List<Identity> identities = [new(self, true)];
        identities.AddRange(w.Rows("SELECT address FROM address WHERE mailbox=$1 AND address<>$1 ORDER BY address", r => new Identity(self with { Address = r.GetString(0) }), mailbox));
        foreach (var (store, onBehalf) in w.Rows("SELECT d.mailbox, d.on_behalf FROM delegate d JOIN mailbox m ON m.id=d.mailbox WHERE d.person=$1 ORDER BY m.position", r => (r.GetString(0), r.GetBoolean(1)), mailbox))
            identities.Add(new(AddressOf(w, store), SharedMailbox: store, OnBehalf: onBehalf));
        return new(mailbox, name, self, identities) { Shared = shared, ServiceSignature = signature };
    }

    public static (SendRight Right, string? Mailbox) RightToSend(Work w, string account, string from)
    {
        if (Find(w, from) is not { } owner) return (SendRight.None, null);
        if (owner == account) return (SendRight.Own, owner);
        return w.Rows("SELECT on_behalf FROM delegate WHERE mailbox=$1 AND person=$2", r => r.GetBoolean(0), owner, account) is [var onBehalf]
            ? (onBehalf ? SendRight.OnBehalf : SendRight.As, owner) : (SendRight.None, owner);
    }

    /// <summary>Turns envelope recipients into copies: one per mailbox, however many aliases and groups lead there.</summary>
    public static List<Drop> Route(Work w, IEnumerable<MailAddress> recipients)
    {
        Dictionary<string, Drop> drops = [];
        HashSet<string> opened = [];
        Queue<(MailAddress Address, bool Direct)> open = new(recipients.Select(r => (r, true)));
        // Groups go to the back of the queue, so someone named directly keeps that as their envelope address.
        while (open.TryDequeue(out var next))
        {
            var address = next.Address.Address.ToLowerInvariant();
            if (Find(w, address) is { } mailbox) drops.TryAdd(mailbox, new(mailbox, next.Address, next.Direct));
            else if (w.Text("SELECT address FROM list WHERE address=$1", address) != null)
            {
                if (opened.Add(address)) foreach (var member in Members(w, address)) open.Enqueue((member, false));
            }
            else drops.TryAdd("?" + address, new(null, next.Address, next.Direct));
        }
        return [.. drops.Values];
    }

    public static List<MailAddress> Members(Work w, string list) =>
        w.Rows("SELECT name, address FROM list_member WHERE list=$1 ORDER BY position", r => new MailAddress(r.GetString(0), r.GetString(1)), list);

    // Folders

    public static string AddFolder(Work w, string mailbox, string? parent, string name, FolderKind kind = FolderKind.Other)
    {
        var id = w.NewId("f", mailbox);
        w.Run("INSERT INTO folder VALUES($1, $2, $3, $4, $5, (SELECT COUNT(*) FROM folder WHERE mailbox=$2))", id, mailbox, parent, name, kind);
        return id;
    }

    public static MailFolder CreateFolder(Work w, string mailbox, string? parent, string name)
    {
        if (parent != null && FolderOf(w, parent)?.Account != mailbox) throw new MailException(MailError.NotFound, "The parent folder no longer exists.");
        name = FreeName(w, mailbox, parent, name);
        return new(mailbox, AddFolder(w, mailbox, parent, name), parent, name, FolderKind.Other);
    }

    static string FreeName(Work w, string mailbox, string? parent, string name, string? self = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 255 || name.Any(char.IsControl)) throw new MailException(MailError.Invalid, "Give the folder a name of up to 255 characters.");
        return Folders(w, mailbox).Any(f => f.Id != self && f.ParentId == parent && string.Compare(f.Name, name, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase) == 0)
            ? throw new MailException(MailError.Conflict, "There's already a folder with that name here.") : name;
    }

    static MailFolder Own(Work w, string mailbox, string id) => FolderOf(w, id) is { } f && f.Account == mailbox
        ? f.Kind == FolderKind.Other ? f : throw new MailException(MailError.Invalid, "Folders that belong to the mailbox itself can't be renamed or deleted.")
        : throw new MailException(MailError.NotFound, "That folder no longer exists.");

    public static MailFolder RenameFolder(Work w, string mailbox, string id, string name)
    {
        var folder = Own(w, mailbox, id);
        name = FreeName(w, mailbox, folder.ParentId, name, id);
        w.Run("UPDATE folder SET name=$1 WHERE id=$2", name, id);
        w.Touched.Add(mailbox);
        return Folders(w, mailbox).Single(f => f.Id == id);
    }

    public static void DeleteFolder(Work w, string mailbox, string id)
    {
        Own(w, mailbox, id);
        List<string> going = [id];
        var all = Folders(w, mailbox);
        for (int i = 0; i < going.Count; i++) going.AddRange(all.Where(f => f.ParentId == going[i]).Select(f => f.Id));
        foreach (var rule in Rules.All(w, mailbox).Where(r => r.Enabled && (going.Contains(r.Then.MoveTo ?? "") || going.Contains(r.Then.CopyTo ?? ""))))
            w.Run("UPDATE rule SET body=$1 WHERE id=$2", Work.Pack(rule with { Enabled = false }), rule.Id);
        var deleted = Folder(w, mailbox, FolderKind.Deleted);
        foreach (var folder in going)
        {
            foreach (var item in Items.Where(w, "folder=$1", folder))
            {
                Items.Set(w, item.Key, "folder", deleted);
                w.Edits.Add((item.Key.Id, Aspect.Folder, w.Change));
            }
            w.Run("DELETE FROM folder WHERE id=$1", folder);
        }
        w.Touched.Add(mailbox);
    }

    public static List<MailFolder> Folders(Work w, string mailbox) => w.Rows("""
        SELECT f.id, f.parent, f.name, f.kind, (SELECT COUNT(*) FROM item WHERE folder=f.id), (SELECT COUNT(*) FROM item WHERE folder=f.id AND unread=1)
        FROM folder f WHERE f.mailbox=$1 ORDER BY f.position
        """, r => new MailFolder(mailbox, r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), (FolderKind)r.GetInt32(3), r.GetInt32(4), r.GetInt32(5)), mailbox);

    public static MailFolder? FolderOf(Work w, string? id) => w.First("SELECT mailbox, parent, name, kind FROM folder WHERE id=$1",
        r => new MailFolder(r.GetString(0), id!, r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), (FolderKind)r.GetInt32(3)), id);

    public static string Folder(Work w, string mailbox, FolderKind kind) => w.Text("SELECT id FROM folder WHERE mailbox=$1 AND kind=$2 ORDER BY position LIMIT 1", mailbox, kind)!;
}
