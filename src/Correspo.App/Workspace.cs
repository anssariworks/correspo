using Correspo.Controlled;
using Correspo.Formats;
using Correspo.Live;
using Correspo.Outgoing;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>Everything the shell needs for one connected mailbox. The practice and Outlook workspaces never share a folder.</summary>
public sealed class Workspace : IAsyncDisposable
{
    /// <summary>The kinds of mailbox. Together holds all of the user's own accounts, from the second on.</summary>
    public const string Practice = "practice", Outlook = "outlook", Together = "accounts";
    const string OfAccount = "account:";
    /// <summary>How settings and menus name the mailbox of an account the user added.</summary>
    public static string KindOf(string account) => OfAccount + account;
    public static string? AccountIn(string kind) => kind.StartsWith(OfAccount, StringComparison.Ordinal) ? kind[OfAccount.Length..] : null;
    public string Kind { get; private init; } = Practice;
    public string Root { get; private init; } = "";
    public ControlledService? Service { get; private init; }
    /// <summary>One of the user's own accounts behind this mailbox, with what keeps it signed in and the addresses it sends from.</summary>
    internal sealed record Opened(MailAccount Account, AccountKey Key, Senders Senders, IMailProvider Box);
    volatile IReadOnlyList<Opened> own = [];
    /// <summary>The user's own accounts in this mailbox. None for the practice mailbox and for Outlook.</summary>
    public IReadOnlyList<MailAccount> Owners => [.. own.Select(o => o.Account)];
    public bool Own => own.Count > 0;
    public MailAccount? OwnerOf(string account) => own.FirstOrDefault(o => o.Account.Id == account)?.Account;
    /// <summary>One of the accounts was signed in again, perhaps with other servers. It goes on with that, without being opened anew.</summary>
    /// <returns>False when the account isn't open here.</returns>
    public bool Renewed(MailAccount made, Tokens? tokens)
    {
        if (own.FirstOrDefault(o => o.Account.Id == made.Id) is not { } now) return false;
        if (now.Box is Correspo.Imap.ImapProvider mail) mail.Use(AccountSetup.Servers(made));
        now.Key.Renewed(made, tokens); own = [.. own.Select(o => o == now ? o with { Account = made } : o)]; return true;
    }
    /// <summary>The first account that can't go on without a new sign-in. The others are not held up by it.</summary>
    public MailAccount? Asking => own.FirstOrDefault(o => Provider.ConnectionOf(o.Account.Id) == Connection.SignInRequired)?.Account;
    /// <summary>The account may send from other addresses than before.</summary>
    public Task ChangeAsync(MailAccount owner) { foreach (var o in own.Where(o => o.Account.Id == owner.Id)) o.Senders.Change(owner); own = [.. own.Select(o => o.Account.Id == owner.Id ? o with { Account = owner } : o)]; return Mailbox.SyncAsync(Life); }
    public string Title => own.Count == 1 ? own[0].Account.Address : own.Count > 1 ? $"{own.Count} accounts" : (Provider.Info.Live ? "Outlook, read-only" : "Practice mailbox");
    public required IMailProvider Provider { get; init; }
    public required IMailbox Mailbox { get; init; }
    public required IDraftStore Drafts { get; init; }
    public required IOutbox Outbox { get; init; }
    /// <summary>Keeps the drafts in the mailbox as well, where the mailbox can.</summary>
    public required OnlineDrafts Online { get; init; }
    /// <summary>Whether Correspo itself sends scheduled mail, also where the service could.</summary>
    public Func<bool>? KeepsScheduled { get; set; }
    /// <summary>Whether new text is to have a little space after every paragraph.</summary>
    public Func<bool>? SpacesParagraphs { get; set; }
    public required IReplyPlanner Planner { get; init; }
    public required IMessageFormats Formats { get; init; }
    /// <summary>The words suggested while writing. It starts once the desk says whether they are wanted.</summary>
    public required IPhrases Phrases { get; init; }
    public required TimeProvider Clock { get; init; }
    /// <summary>The company signatures of this person, the same ones for every mailbox.</summary>
    public CompanySignatures? Company { get; internal set; }
    /// <summary>Fetches one internet picture the user asked for. The practice mailbox draws a fictional one and goes outside only for the logo of a company signature that was imported here.</summary>
    internal Func<Uri, CancellationToken, Task<byte[]>> Pictures { get; set; } = (uri, _) => Task.FromResult(PracticeWorld.Picture(uri));
    /// <summary>What lies on this PC only so that it is there at once.</summary>
    internal Copies Copies { get; private set; } = null!;
    WebPictures? web;
    readonly CancellationTokenSource life = new();
    public CancellationToken Life => life.Token;

    /// <summary>Whether one of the accounts here can do this at all.</summary>
    public bool Can(Capability c) => Provider.Info.Can(c);
    public bool Can(Capability c, string account) => Provider.InfoOf(account).Can(c);
    public Account? AccountOf(string id) => Mailbox.Accounts.FirstOrDefault(a => a.Id == id);
    public Account? Primary => Mailbox.Accounts.FirstOrDefault(a => !a.Shared) ?? Mailbox.Accounts.FirstOrDefault();
    /// <summary>A mailbox is only open once it knows its accounts: writing, rules, automatic replies and the calendar all begin with one.
    /// It takes a moment the very first time. Later the index knows them. A service that doesn't answer doesn't keep the window waiting.</summary>
    async Task KnownAsync(CancellationToken cancel)
    {
        long limit = Environment.TickCount64 + 3000;
        while (Primary == null && Mailbox.Status.Problem == null && Environment.TickCount64 < limit) await Task.Delay(15, cancel);
    }
    /// <summary>The account to write from. When a mailbox is opened for the very first time, the mail service names its accounts only after a moment.</summary>
    public async Task<Account> OwnAsync()
    {
        for (int i = 0; Primary == null && i < 200; i++) await Task.Delay(100, Life);
        return Primary ?? throw new MailException(MailError.Offline, "No account is available yet.");
    }
    public DateTimeOffset Now => Clock.GetLocalNow();
    public MailAddress Named(MailAddress from) => Company?.Named(from) ?? from;
    public MailFolder? Folder(string account, FolderKind kind) => Mailbox.Folders.FirstOrDefault(f => f.Account == account && f.Kind == kind);

    public static async Task<Workspace> OpenAsync(string profile, string kind, TimeProvider clock, CancellationToken cancel = default)
    {
        if (kind == Together || AccountIn(kind) != null)
        {
            var book = new AccountBook(profile); var owners = AccountIn(kind) is { } id ? [.. book.All.Where(a => a.Id == id)] : book.All;
            if (owners.Count == 0) throw new MailException(MailError.NotFound, "That account isn't on this PC any more.");
            if (kind == Together) await Shell.Together.PrepareAsync(book, clock, cancel);
            string home = kind == Together ? book.Shared : book.FolderOf(owners[0].Id); List<Opened> opened = []; List<JoinedProvider.Part> parts = [];
            try
            {
                foreach (var owner in owners)
                {
                    string folder = book.FolderOf(owner.Id); Directory.CreateDirectory(folder);
                    // Two accounts of one person have the same name, so with several each goes by its address.
                    var box = owner.Mailbox; if (owners.Count > 1) box = box with { Name = owner.Address };
                    var key = new AccountKey(owner, book, new Registrations(profile), clock, AccountSetup.Beyond); IMailProvider mail;
                    try { mail = AccountSetup.Open(owner, box, key, folder, clock); } catch { key.Dispose(); throw; }
                    opened.Add(new(owner, key, (Senders)box.Identities, mail)); parts.Add(new(owner.Id, mail));
                }
                return await OpenAsync(home, kind, null, parts.Count == 1 ? parts[0].Provider : new JoinedProvider(parts), clock, cancel, opened);
            }
            catch { foreach (var o in opened) o.Key.Dispose(); throw; }
        }
        string root = Path.Combine(profile, kind == Outlook ? Outlook : Practice);
        Directory.CreateDirectory(root);
        if (kind == Outlook) return await OpenAsync(root, kind, null, new OutlookProvider(clock), clock, cancel);
        var service = await PracticeWorld.CreateAsync(Path.Combine(root, "service"), clock);
        // Without names this opens the practice owner's own mailboxes. The service also holds everyone else's.
        return await OpenAsync(root, Practice, service, service.Connect(), clock, cancel);
    }

    /// <summary>Tests pass a provider wrapped with delays or faults. Everything above the provider is the production code.</summary>
    internal static async Task<Workspace> OpenAsync(string root, string kind, ControlledService? service, IMailProvider provider, TimeProvider clock, CancellationToken cancel, IReadOnlyList<Opened>? own = null)
    {
        Workspace? made = null; var formats = new MessageFormats();
        var drafts = new DraftStore(Path.Combine(root, "drafts"), clock);
        var mailbox = new Mailbox(provider, formats, drafts, Path.Combine(root, "index"), clock);
        var outbox = new Outbox(provider, drafts, formats, Path.Combine(root, "outbox"), clock);
        var planner = new ReplyPlanner(mailbox, drafts, formats, clock,
            (id, account, from, cancel) => made?.Company?.ForAsync(made, id, account, from, cancel) ?? Task.FromResult<Signature?>(null), from => made?.Named(from) ?? from, () => made?.SpacesParagraphs?.Invoke() == true);
        var kept = new KeptPictures(Path.Combine(root, "web-pictures"), (uri, cancel) => (made!.web ??= new()).FetchAsync(uri, cancel), clock); outbox.KeepHere = _ => made?.KeepsScheduled?.Invoke() == true;
        var workspace = made = new Workspace
        {
            Kind = kind, Root = root, own = own ?? [], Service = service, Provider = provider, Mailbox = mailbox, Drafts = drafts, Outbox = outbox,
            Planner = planner, Online = new OnlineDrafts(mailbox, drafts, planner, formats, clock), Formats = formats, Clock = clock,
            Phrases = new PhraseBook(mailbox, formats, drafts, SuggestedWords.FolderIn(root), clock)
        };
        workspace.Copies = new(mailbox, kept);
        outbox.Objection = workspace.Online.ObjectionAsync;
        if (kind != Practice && service == null) workspace.Pictures = kept.GetAsync;
        else workspace.Pictures = (uri, cancel) =>
        {
            try { return Task.FromResult(PracticeWorld.Picture(uri)); }
            catch (MailException) when (workspace.Company?.Shows(uri) == true) { return kept.GetAsync(uri, cancel); }
        };
        try
        {
            await mailbox.StartAsync(cancel);
            await outbox.StartAsync(cancel);
            workspace.Online.Start();
            await workspace.KnownAsync(cancel);
            return workspace;
        }
        catch { await workspace.DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        if (life.IsCancellationRequested) return;
        // What was written a moment ago is still taken to the mailbox, as long as that doesn't keep anybody waiting.
        await Online.FlushAsync(TimeSpan.FromSeconds(6)); await Online.DisposeAsync();
        await life.CancelAsync();
        Outbox.Dispose();
        await Phrases.DisposeAsync();
        await Mailbox.DisposeAsync();
        await Provider.DisposeAsync();
        Drafts.Dispose(); web?.Dispose(); foreach (var o in own) o.Key.Dispose();
        Service?.Dispose();
    }
}
