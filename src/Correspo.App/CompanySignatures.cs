using System.Text.Json;
using Correspo.Outgoing;

namespace Correspo.Shell;

/// <summary>
/// The company signatures this person has been given, one file each, and the directory details that fill them in. The details come from the company's directory and are kept for a day.
/// When the directory can't be asked, the last ones that were read are used. Whoever changes a signature by hand has a version of their own from then on, for that address.
/// </summary>
public sealed class CompanySignatures(string profile, TimeProvider clock)
{
    internal static readonly TimeSpan Age = TimeSpan.FromDays(1), Patience = TimeSpan.FromSeconds(4);
    readonly string folder = Path.Combine(profile, "company-signatures");
    readonly SemaphoreSlim gate = new(1, 1);
    List<CompanySignature>? all;
    sealed record Kept(DateTimeOffset Read, PersonDetails Details);

    public event Action? Changed;
    /// <summary>A file that can't be read any more is left out rather than kept from starting anything.</summary>
    public IReadOnlyList<CompanySignature> All
    {
        get
        {
            if (all != null) return all;
            var found = new List<CompanySignature>();
            if (Directory.Exists(folder))
                foreach (var path in Directory.GetFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
                    try { found.Add(CompanySignature.Read(File.ReadAllText(path))); }
                    catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException) { }
            return all = found;
        }
    }
    public CompanySignature? Find(string? id) => CompanySignature.Behind(id) is { } known ? All.FirstOrDefault(s => s.Id == known) : null;
    public static bool Owns(string? id) => CompanySignature.Behind(id) != null;
    /// <summary>What a message says right above a company signature, which has no such line itself.</summary>
    internal Func<string> Above = () => "";
    /// <summary>The version of it that was changed by hand for this address, or null.</summary>
    internal static async Task<Signature?> ChangedAsync(Workspace work, string id, string address, CancellationToken cancel)
    {
        string own = CompanySignature.ChangedFor(id, address); return (await work.Drafts.SignaturesAsync(cancel).ConfigureAwait(false)).FirstOrDefault(s => s.Id == own);
    }

    /// <summary>Takes a signature in from its file, or a newer version of one that is here already.</summary>
    public CompanySignature Add(string path) => AddText(File.ReadAllText(path));
    /// <summary>The files as they are, for the settings file.</summary>
    internal IReadOnlyList<string> Texts { get { var texts = new List<string>(); foreach (var s in All) try { texts.Add(File.ReadAllText(FileOf(s.Id))); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } return texts; } }
    internal CompanySignature AddText(string text)
    {
        var made = CompanySignature.Read(text);
        Directory.CreateDirectory(folder);
        string file = FileOf(made.Id), part = file + ".new"; File.WriteAllText(part, text); File.Move(part, file, true);
        all = null; Changed?.Invoke(); return made;
    }
    public void Remove(string id) { File.Delete(FileOf(id)); all = null; Changed?.Invoke(); }
    string FileOf(string id) => Path.Combine(folder, id[CompanySignature.Prefix.Length..] + ".json");

    /// <summary>The signatures messages start with. An address the company signs for starts with its signature unless the person chose otherwise there.</summary>
    public SignatureDefaults Defaults(Settings pref, string kind, Account? account)
    {
        if (account == null || pref.Signatures.ContainsKey(kind + "|" + account.Id)) return pref.SignedBy(kind, account?.Id ?? "");
        return All.FirstOrDefault(s => s.Covers(account.Address)) is { } own ? new(own.Id, own.Id) : pref.SignedBy(kind, account.Id);
    }
    public bool Shows(Uri picture) => All.Any(s => s.Shows(picture.AbsoluteUri));
    /// <summary>The name a shared address goes by. Mail from there must never carry the name of whoever writes it.</summary>
    public MailAddress Named(MailAddress sender) => All.Select(s => s.FixedFor(sender.Address)).FirstOrDefault(f => f != null) is { } known ? sender with { Name = known.Name } : sender;

    /// <summary>This signature for mail from this address, or null when it has none there.</summary>
    /// <exception cref="MailException">The directory has never answered, so there is nothing true to fill in.</exception>
    public async Task<Signature?> ForAsync(Workspace work, string id, Account account, MailAddress from, CancellationToken cancel)
    {
        if (Find(id) is not { } made) return null;
        if (made.Personal(from) && await ChangedAsync(work, made.Id, from.Address, cancel).ConfigureAwait(false) is { } mine) return mine with { Name = made.Name, Above = Above() };
        var own = made.Personal(from) ? await DetailsAsync(work, account, cancel).ConfigureAwait(false)
            ?? throw new MailException(MailError.Offline, $"The signature “{made.Name}” couldn't be added, because your details in the company directory can't be read yet.") : null;
        return made.For(from, own) is { } text ? new(made.Id, made.Name, text.Html, []) { Sealed = text, Above = Above() } : null;
    }

    internal const string DetailsFile = "company-details.json";
    /// <summary>What the directory says about the person who signed in to this account, at most a day old where it can be asked.</summary>
    internal async Task<PersonDetails?> DetailsAsync(Workspace work, Account account, CancellationToken cancel, bool now = false)
    {
        string file = Path.Combine(work.Root, DetailsFile);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var known = Load(file); var kept = known.GetValueOrDefault(account.Id);
            if (kept != null && !now && clock.GetUtcNow() - kept.Read < Age) return kept.Details;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, work.Life); limit.CancelAfter(kept == null ? Patience * 3 : Patience);
                if (await AskAsync(work, account, limit.Token).LetGo().WaitAsync(limit.Token).ConfigureAwait(false) is not { } fresh) return kept?.Details;
                known[account.Id] = new(clock.GetUtcNow(), fresh);
                Directory.CreateDirectory(work.Root); File.WriteAllText(file, JsonSerializer.Serialize(known));
                return fresh;
            }
            catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException || ex is OperationCanceledException && !cancel.IsCancellationRequested) { return kept?.Details; }
        }
        finally { gate.Release(); }
    }
    static async Task<PersonDetails?> AskAsync(Workspace work, Account account, CancellationToken cancel)
    {
        if (work.Provider.ServiceOf(account.Id) is IProfile profile) return await profile.ProfileAsync(account.Id, cancel).ConfigureAwait(false);
        // The practice mailbox has a directory of its own, which stands for the company's.
        if (work.Kind != Workspace.Practice || work.Provider is not IDirectory people) return null;
        return (await people.FindPeopleAsync(account.Id, account.Address.Address, 5, cancel).ConfigureAwait(false)).FirstOrDefault(p => p.Address.Same(account.Address.Address)) is { } me
            ? new(me.Address.Name, me.Title ?? "", me.Phone ?? "", me.Address.Address) : null;
    }
    static Dictionary<string, Kept> Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Kept>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
}
