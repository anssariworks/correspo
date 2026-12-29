using System.Text.Json;
using System.Text.RegularExpressions;

namespace Correspo.SignIn;

public enum MailService { Microsoft, Google, Other }
public enum Security { None, Tls, StartTls }
public sealed record ServerAddress(string Host, int Port, Security Security)
{
    /// <summary>The name to sign in with here, where it isn't the account's.</summary>
    public string? User { get; init; }
    /// <summary>The certificate a server on this PC showed the first time, as its SHA-256. No other is accepted from it afterwards.</summary>
    public string? Certificate { get; init; }
}

/// <summary>One account the user added. It holds what is needed to open the mailbox again, and no password or token: those are in the vault.</summary>
/// <param name="User">The name to sign in with, which some services keep apart from the address.</param>
/// <param name="Browser">Signed in on the service's own page. Otherwise with a password.</param>
public sealed record MailAccount(string Id, MailService Service, string Address, string Name, string User, bool Browser)
{
    /// <summary>Which of the services known by name it is, as in <see cref="KnownServices"/>. Null for any other, and in accounts from before.</summary>
    public string? Brand { get; init; }
    public ServerAddress? Incoming { get; init; }
    public ServerAddress? Outgoing { get; init; }
    /// <summary>Other addresses this person may send from, such as a shared mailbox. The service has the last word on each of them.</summary>
    public IReadOnlyList<MailAddress> Also { get; init; } = [];
    /// <summary>The registration this sign-in was made with. A token of one registration is worth nothing to another.</summary>
    public string? Client { get; init; }
    public DateTimeOffset Added { get; init; }
    public Account Mailbox => new(Id, Name.Length > 0 ? Name : Address, new(Name, Address), new Senders(this));
}

/// <summary>The addresses an account sends from. The list can change while the mailbox is open, and everything that holds the account sees it at once.</summary>
public sealed class Senders(MailAccount account) : IReadOnlyList<Identity>
{
    volatile Identity[] all = Of(account);
    static Identity[] Of(MailAccount a) => [new(new MailAddress(a.Name, a.Address), true), .. a.Also.Select(o => new Identity(o))];
    public void Change(MailAccount next) => all = Of(next);
    public int Count => all.Length;
    public Identity this[int index] => all[index];
    public IEnumerator<Identity> GetEnumerator() => ((IEnumerable<Identity>)all).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The accounts of this profile. Written in one piece, so a crash leaves the list as it was or as it became.</summary>
public sealed partial class AccountBook
{
    static readonly JsonSerializerOptions json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    readonly string folder, file;
    readonly Lock gate = new();
    public Vault Vault { get; }
    public event Action? Changed;

    public AccountBook(string profile)
    {
        folder = Path.Combine(profile, "accounts"); file = Path.Combine(folder, "accounts.json"); Vault = new(folder);
    }
    /// <summary>True when the list on disk can't be read. It is put aside, not written over, when somebody adds an account again.</summary>
    public bool Damaged { get; private set; }
    public IReadOnlyList<MailAccount> All { get { lock (gate) return Load(); } }
    public MailAccount? Find(string id) => All.FirstOrDefault(a => a.Id == id);
    public MailAccount? ByAddress(string address) => All.FirstOrDefault(a => a.Address.Equals(address.Trim(), StringComparison.OrdinalIgnoreCase));
    /// <summary>Everything this account keeps on this PC: its index, drafts and what waits to be sent.</summary>
    public string FolderOf(string id) => IdForm().IsMatch(id) ? Path.Combine(folder, id) : throw new ArgumentException("Not an account id.");
    /// <summary>What several accounts keep together: one index, one set of drafts and one Outbox. It is there from the second account on, and stays when one of them goes.</summary>
    public string Shared => Path.Combine(folder, "together");
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public void Save(MailAccount account)
    {
        lock (gate)
        {
            _ = FolderOf(account.Id);
            var all = Load().ToList(); int at = all.FindIndex(a => a.Id == account.Id);
            if (at < 0) all.Add(account); else all[at] = account;
            Write(all);
        }
        Changed?.Invoke();
    }
    /// <summary>Forgets the account and its secret, and removes what was kept of its mail on this PC. The mailbox itself stays as it is.</summary>
    public void Remove(string id)
    {
        string kept = FolderOf(id);
        lock (gate) { Vault.Remove(id); Write([.. Load().Where(a => a.Id != id)]); }
        Changed?.Invoke();
        if (Directory.Exists(kept)) Directory.Delete(kept, true);
        if (All.Count == 0 && !Damaged) foreach (string all in new[] { Shared, Shared + ".new" }) if (Directory.Exists(all)) Directory.Delete(all, true);
    }

    List<MailAccount> Load()
    {
        Damaged = false;
        if (!File.Exists(file)) return [];
        try { return JsonSerializer.Deserialize<List<MailAccount>>(SafeFile.Text(file), json) is { } all ? [.. all.Where(a => a.Id != null && IdForm().IsMatch(a.Id))] : []; }
        catch (JsonException) { Damaged = true; return []; }
    }
    void Write(List<MailAccount> all)
    {
        Directory.CreateDirectory(folder); string part = file + ".new";
        using (var f = new FileStream(part, FileMode.Create, FileAccess.Write)) { f.Write(JsonSerializer.SerializeToUtf8Bytes(all, json)); f.Flush(true); }
        if (Damaged) File.Move(file, $"{file}.unreadable", true);
        File.Move(part, file, true); Damaged = false;
    }
    [GeneratedRegex(@"^[0-9a-f]{12}\z")] private static partial Regex IdForm();
}
