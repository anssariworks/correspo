using MailKit;
using MailKit.Net.Imap;

namespace Correspo.Imap;

/// <summary>One folder as the server listed it just now.</summary>
/// <param name="Id">Stays the same when the folder is renamed here.</param>
/// <param name="Path">What the server calls it. On Gmail this is also the label.</param>
/// <param name="Holds">False for a folder that only groups others.</param>
internal sealed record Shelf(string Id, string Path, string Name, string? ParentId, FolderKind Kind, bool Holds, uint Validity = 0, uint Next = 0, int Count = 0, int Unread = 0, ulong Change = 0);

/// <summary>The folder tree. On Gmail the folders are labels, and three of them together hold every message exactly once: All Mail, Trash and Spam.</summary>
internal sealed class Folders(string account, bool gmail, Notes notes)
{
    public const string Inbox = "INBOX", All = "\\All", Trash = "\\Trash", Junk = "\\Junk", Sent = "\\Sent", Drafts = "\\Drafts";
    const StatusItems Asked = StatusItems.Count | StatusItems.UidNext | StatusItems.UidValidity | StatusItems.Unread | StatusItems.HighestModSeq;
    const string Renamed = "folder:";
    /// <summary>What mail programs call these folders: in English, German, French, Spanish, Italian, Dutch, Portuguese, Turkish, Polish and Arabic.</summary>
    static readonly Dictionary<string, FolderKind> Common = new (FolderKind Kind, string Names)[]
    {
        (FolderKind.Sent, "Sent|Sent Items|Sent Messages|Sent Mail|Gesendet|Gesendete Objekte|Gesendete Elemente|Envoy\u00E9s|Messages envoy\u00E9s|\u00C9l\u00E9ments envoy\u00E9s|Enviados|Elementos enviados|Mensajes enviados|Itens enviados|Inviati|Posta inviata|Verzonden|Verzonden items|G\u00F6nderilmi\u015F \u00D6\u011Feler|G\u00F6nderilenler|Wys\u0142ane|المرسل|المرسلة|البريد المرسل|العناصر المرسلة"),
        (FolderKind.Drafts, "Drafts|Draft|Entw\u00FCrfe|Brouillons|Borradores|Rascunhos|Bozze|Concepten|Taslaklar|Szkice|المسودات|مسودات"),
        (FolderKind.Deleted, "Trash|Deleted Items|Deleted Messages|Bin|Papierkorb|Gel\u00F6scht|Gel\u00F6schte Objekte|Gel\u00F6schte Elemente|Corbeille|\u00C9l\u00E9ments supprim\u00E9s|Messages supprim\u00E9s|Papelera|Elementos eliminados|Lixeira|Itens exclu\u00EDdos|Cestino|Posta eliminata|Prullenbak|Verwijderde items|\u00C7\u00F6p Kutusu|Silinmi\u015F \u00D6\u011Feler|Kosz|المهملات|سلة المهملات|المحذوفات|العناصر المحذوفة"),
        (FolderKind.Junk, "Junk|Spam|Junk Email|Junk E-mail|Bulk Mail|Spamverdacht|Unerw\u00FCnscht|Ind\u00E9sirables|Courrier ind\u00E9sirable|Pourriel|Correo no deseado|Lixo eletr\u00F4nico|Posta indesiderata|Ongewenste e-mail|\u00D6nemsiz|البريد غير الهام|البريد العشوائي"),
        (FolderKind.Archive, "Archive|Archives|Archiv|Archivo|Arquivo|Archivio|Archief|Ar\u015Fiv|Archiwum|الأرشيف|أرشيف")
    }.SelectMany(k => k.Names.Split('|').Select(n => (Name: n, k.Kind))).ToDictionary(n => n.Name, n => n.Kind, StringComparer.OrdinalIgnoreCase);

    volatile IReadOnlyList<Shelf> last = [];
    /// <summary>While a rename is on its way, and until a list shows what came of it, both names lead to the same folder.</summary>
    volatile IReadOnlyList<(string Id, string Old, string New)> renaming = [];
    volatile bool underway;
    /// <summary>One of Gmail's folders was missing from the last list. Another connection has to confirm that before the user is asked to do something about it.</summary>
    volatile bool missed;
    /// <summary>The newest list any connection has seen.</summary>
    public IReadOnlyList<Shelf> Last => last;

    /// <summary>Asks the server for every folder with its counters.</summary>
    public async Task<IReadOnlyList<Shelf>> ListAsync(ImapClient client, CancellationToken cancel)
    {
        var root = client.PersonalNamespaces.Count > 0 ? client.PersonalNamespaces[0] : new FolderNamespace('/', "");
        List<IMailFolder> found;
        try
        {
            bool atOnce = client.Capabilities.Contains(ImapCapability.ListStatus);
            found = [.. (await client.GetFoldersAsync(root, atOnce ? Asked : StatusItems.None, false, cancel).ConfigureAwait(false)).Where(f => !f.Attributes.HasFlag(FolderAttributes.NonExistent))];
            if (!atOnce) await CountAsync(found, cancel).ConfigureAwait(false);
        }
        // The server was busy when this connection asked for its root, and MailKit doesn't ask twice. Another connection does.
        catch (FolderNotFoundException ex) { throw new IOException("The connection has no root folder.", ex); }
        if (!found.Any(IsInbox) && client.Inbox is { } inbox) { await inbox.StatusAsync(Asked, cancel).ConfigureAwait(false); found.Insert(0, inbox); }
        // Every mailbox has an Inbox. A list without one is a server in trouble, not a mailbox without folders.
        if (!found.Any(IsInbox)) throw new MailException(MailError.Offline, "The mail service didn't list its folders. Correspo will try again.");
        if (!underway && renaming.Count > 0) { foreach (var r in renaming) if (found.Any(f => f.FullName == r.New)) Note(r.Id, r.New); renaming = []; }
        var kinds = Kinds(found);
        List<Shelf> shelves = [];
        foreach (var f in found)
        {
            bool holds = !f.Attributes.HasFlag(FolderAttributes.NoSelect);
            var kind = kinds.GetValueOrDefault(f.FullName);
            // Starred, Important and the like show messages that also live elsewhere, and so does a folder of everything outside Gmail.
            if (gmail ? kind == FolderKind.Other && (f.Attributes & (FolderAttributes.Flagged | FolderAttributes.Important)) != 0 || !holds && Fixed(f, found) : (f.Attributes & (FolderAttributes.All | FolderAttributes.Flagged)) != 0) continue;
            string? parent = f.ParentFolder is { FullName.Length: > 0 } above && !IsInbox(above) && found.Any(o => o.FullName == above.FullName) && !(gmail && Fixed(above, found)) ? IdOf(above.FullName) : null;
            shelves.Add(new(gmail && kind != FolderKind.Other ? Constant(kind) : IdOf(f.FullName), f.FullName, kind == FolderKind.Inbox ? "Inbox" : f.Name, parent, kind, holds,
                f.UidValidity, f.UidNext?.Id ?? 0, f.Count, f.Unread, f.HighestModSeq));
        }
        if (gmail) foreach (var (id, name) in new[] { (All, "All Mail"), (Trash, "Trash"), (Junk, "Spam") })
            if (!shelves.Any(s => s.Id == id))
            {
                if (!missed) { missed = true; throw new IOException("The list of folders is incomplete."); }
                throw new MailException(MailError.AccessDenied, $"Gmail hides the label {name} from mail programs, and Correspo needs it. In Gmail's settings, under Labels, tick Show in IMAP beside {name}.");
            }
        missed = false;
        last = [.. shelves.OrderBy(s => s.Kind switch { FolderKind.Inbox => 0, FolderKind.Drafts => 1, FolderKind.Sent => 2, FolderKind.Archive => 3, FolderKind.Deleted => 4, FolderKind.Junk => 5, _ => 6 })];
        return last;
    }

    /// <summary>Asks for the counters folder by folder, where the server can't tell them with the list. One that was deleted in the meantime is left out, and one that keeps its counters to itself is listed without.</summary>
    static async Task CountAsync(List<IMailFolder> found, CancellationToken cancel)
    {
        foreach (var f in found.Where(f => !f.Attributes.HasFlag(FolderAttributes.NoSelect)).ToArray())
            try { await f.StatusAsync(Asked, cancel).ConfigureAwait(false); }
            catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException { ErrorType: CommandErrorType.NotFound }) { found.Remove(f); }
            catch (ImapCommandException ex) when (Failures.Command(ex).Error != MailError.Offline) { }
    }

    static bool IsInbox(IMailFolder f) => f.FullName.Equals(Inbox, StringComparison.OrdinalIgnoreCase);
    /// <summary>The container that Gmail puts its own folders into, whatever it is called.</summary>
    static bool Fixed(IMailFolder f, List<IMailFolder> all) => all.Any(o => o.Attributes.HasFlag(FolderAttributes.All) && o.ParentFolder?.FullName == f.FullName);
    static string Constant(FolderKind kind) => kind switch { FolderKind.Inbox => Inbox, FolderKind.Archive => All, FolderKind.Deleted => Trash, FolderKind.Junk => Junk, FolderKind.Sent => Sent, _ => Drafts };

    /// <summary>One folder for each purpose: what the server says first, and well-known names only for a purpose it says nothing about.</summary>
    Dictionary<string, FolderKind> Kinds(List<IMailFolder> found)
    {
        Dictionary<string, FolderKind> kinds = new(StringComparer.Ordinal);
        void Give(IMailFolder? f, FolderKind kind) { if (f != null && !kinds.ContainsValue(kind)) kinds.TryAdd(f.FullName, kind); }
        Give(found.Find(IsInbox), FolderKind.Inbox);
        foreach (var (attribute, kind) in new[] { (FolderAttributes.Sent, FolderKind.Sent), (FolderAttributes.Drafts, FolderKind.Drafts), (FolderAttributes.Trash, FolderKind.Deleted), (FolderAttributes.Junk, FolderKind.Junk), (gmail ? FolderAttributes.All : FolderAttributes.Archive, FolderKind.Archive) })
            Give(found.Find(f => f.Attributes.HasFlag(attribute)), kind);
        if (!gmail) foreach (var f in found.Where(f => !f.Attributes.HasFlag(FolderAttributes.NoSelect) && (f.ParentFolder is not { FullName.Length: > 0 } above || IsInbox(above))))
            if (Common.TryGetValue(f.Name.Normalize(), out var kind)) Give(f, kind);
        return kinds;
    }

    /// <summary>A folder is known by the name it had when Correspo first saw it. Only a rename has to be noted.</summary>
    public string IdOf(string path)
    {
        foreach (var r in renaming) if (r.Old == path || r.New == path) return r.Id;
        var renamed = notes.Under(Renamed);
        foreach (var (known, now) in renamed) if (now == path) return known;
        if (!renamed.Any(r => r.Key == path)) return path;
        int number = 2;
        while (renamed.Any(r => r.Key == $"{path}#{number}")) number++;
        string id = $"{path}#{number}";
        Note(id, path);
        return id;
    }
    void Note(string id, string path) => notes[Renamed + id] = id == path ? null : path;

    /// <summary>Whether the server still has a folder under the name it was last known by. Its counters are asked for, because MailKit answers from memory whether a folder exists.</summary>
    public async Task<bool> ExistsAsync(ImapClient client, string id, CancellationToken cancel)
    {
        string path = notes[Renamed + id] ?? id;
        // Another folder may have taken the name since.
        if (IdOf(path) != id) return false;
        try { await (await client.GetFolderAsync(path, cancel).ConfigureAwait(false)).StatusAsync(StatusItems.Count, cancel).ConfigureAwait(false); return true; }
        catch (FolderNotFoundException) { return false; }
        catch (ImapCommandException ex) when (Failures.Command(ex) is { Error: MailError.Offline } busy) { throw busy; }
        catch (ImapCommandException) { return false; }
    }

    public MailFolder Tell(Shelf s) =>
        // Gmail counts a message once for each of its labels. The index counts it once, so it only takes the numbers of the Inbox.
        gmail && s.Kind != FolderKind.Inbox ? new(account, s.Id, s.ParentId, s.Name, s.Kind) : new(account, s.Id, s.ParentId, s.Name, s.Kind, s.Count, s.Unread);

    public string PathOf(string id) => last.FirstOrDefault(s => s.Id == id)?.Path ?? notes[Renamed + id] ?? id;
    public Shelf Find(string id) => last.FirstOrDefault(s => s.Id == id) ?? throw new MailException(MailError.NotFound, Failures.NoFolder);
    public Shelf? Of(FolderKind kind) => last.FirstOrDefault(s => s.Kind == kind);

    // Changing the tree

    public async Task<MailFolder> CreateAsync(ImapClient client, string? parentId, string name, CancellationToken cancel)
    {
        await ListAsync(client, cancel).ConfigureAwait(false);
        var parent = parentId == null ? null : Find(parentId);
        if (gmail && parent is { Kind: not FolderKind.Other }) throw new MailException(MailError.Invalid, "Gmail's own folders can't hold others.");
        var above = parent == null ? client.GetFolder(client.PersonalNamespaces[0]) : await client.GetFolderAsync(parent.Path, cancel).ConfigureAwait(false);
        name = Free(name, above.DirectorySeparator, parentId);
        var made = await above.CreateAsync(name, true, cancel).ConfigureAwait(false);
        string path = made?.FullName ?? throw new MailException(MailError.Rejected, "The mail service refused this folder.");
        try { await made.SubscribeAsync(cancel).ConfigureAwait(false); } catch (ImapCommandException) { }
        return Tell((await ListAsync(client, cancel).ConfigureAwait(false)).FirstOrDefault(s => s.Path == path) ?? throw new MailException(MailError.Rejected, "The mail service refused this folder."));
    }

    public async Task<MailFolder> RenameAsync(ImapClient client, string id, string name, CancellationToken cancel)
    {
        await ListAsync(client, cancel).ConfigureAwait(false);
        var shelf = Own(id);
        var folder = await client.GetFolderAsync(shelf.Path, cancel).ConfigureAwait(false);
        name = Free(name, folder.DirectorySeparator, shelf.ParentId, id);
        if (name == shelf.Name) return Tell(shelf);
        var moving = last.Where(s => s.Path == shelf.Path || s.Path.StartsWith(shelf.Path + folder.DirectorySeparator, StringComparison.Ordinal)).ToArray();
        string next = shelf.Path[..^shelf.Name.Length] + name;
        (underway, renaming) = (true, [.. moving.Select(s => (s.Id, s.Path, next + s.Path[shelf.Path.Length..]))]);
        try
        {
            await folder.RenameAsync(folder.ParentFolder ?? client.GetFolder(client.PersonalNamespaces[0]), name, cancel).ConfigureAwait(false);
            foreach (var r in renaming) Note(r.Id, r.New);
        }
        finally { underway = false; }
        return Tell((await ListAsync(client, cancel).ConfigureAwait(false)).FirstOrDefault(s => s.Id == id) ?? throw new MailException(MailError.NotFound, Failures.NoFolder));
    }

    public Shelf Own(string id) => Find(id) is { Kind: FolderKind.Other } own ? own : throw new MailException(MailError.Invalid, "Folders that belong to the mailbox itself can't be renamed or deleted.");
    /// <summary>The folder and everything below it, the deepest first.</summary>
    public IReadOnlyList<Shelf> Branch(string id)
    {
        List<Shelf> found = [Own(id)];
        for (int i = 0; i < found.Count; i++) found.AddRange(last.Where(s => s.ParentId == found[i].Id));
        found.Reverse();
        return found;
    }
    public void Forget(string id) => notes[Renamed + id] = null;

    string Free(string name, char divider, string? parentId, string? self = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 200 || name.Any(char.IsControl)) throw new MailException(MailError.Invalid, "Give the folder a name of up to 200 characters.");
        if (name.Contains(divider)) throw new MailException(MailError.Invalid, $"This mail service doesn't allow {divider} in the name of a folder.");
        return last.Any(s => s.Id != self && s.ParentId == parentId && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? throw new MailException(MailError.Conflict, "There's already a folder with that name here.") : name;
    }
}
