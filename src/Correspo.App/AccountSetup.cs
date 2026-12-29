using System.Net.Http;
using System.Reflection;
using Correspo.Graph;
using Correspo.Imap;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>
/// Adds an account, or signs an existing one in again. The mailbox answers before anything is written down, so a wrong password or a mailbox that isn't there never becomes an account.
/// </summary>
sealed class AccountSetup(Desk desk)
{
#if CHECKS
    /// <summary>Stand-ins for the services, so that a check never leaves this PC.</summary>
    internal static HttpMessageHandler? Service; internal static Action<Uri>? Browser; internal static Func<Account, ICredentials, TimeProvider, IMailProvider>? Provider; internal static Func<MailAccount, ICredentials, Task<string?>>? Probe;
    internal static HttpMessageHandler? Beyond => Service;
#else
    internal static HttpMessageHandler? Beyond => null;
#endif
    /// <summary>Whether Gmail offers Google's own sign-in page. Google lets only programs it has approved use that page without limits, so until then an app password is the one way. The switch is GoogleSignIn in Correspo.App.csproj.</summary>
    internal static bool GooglePage
    {
        get;
#if CHECKS
        set;
#endif
    } = typeof(AccountSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == "GoogleSignIn" && a.Value == "true");
    /// <summary>The page that is open in the browser, for somebody who closed it by accident.</summary>
    public Uri? Page { get; private set; }

    public static IMailProvider Open(MailAccount account, Account box, ICredentials key, string root, TimeProvider clock)
    {
#if CHECKS
        if (Provider != null) return Provider(box, key, clock);
#endif
        return account.Service == MailService.Microsoft ? new GraphProvider(box, key, clock, Path.Combine(root, "service")) : new ImapProvider(box, Servers(account), key, Path.Combine(root, "service"), clock);
    }
    internal static ImapSettings Servers(MailAccount a)
    {
        static MailServer Of(ServerAddress s) => new(s.Host, s.Port, s.Security switch { Security.Tls => Encryption.Tls, Security.StartTls => Encryption.StartTls, _ => Encryption.None }) { User = s.User, Certificate = s.Certificate };
        var usual = MailServices.Servers(a.Address, a.Service);
        var known = KnownServices.Of(a);
        return new(Of(a.Incoming ?? usual.Incoming), Of(a.Outgoing ?? usual.Outgoing), a.Service == MailService.Google) { FilesSent = known?.FilesSent == true, Advice = known is { } s ? new(s.Speaker ?? s.Name, s.Wrong, s.NeedsApp, s.Off, s.Away) : null };
    }

    /// <summary>Signs in on the service's own page.</summary>
    /// <param name="checking">The person is done in the browser, and the mailbox is being tried.</param>
    /// <param name="known">The service that was chosen by name.</param>
    public async Task<MailAccount> BrowserAsync(MailService service, string? hint, MailAccount? again, Action checking, CancellationToken cancel, KnownService? known = null)
    {
        var client = desk.Registrations.For(service, known == KnownServices.OutlookCom) ?? throw new MailException(MailError.Invalid, "Correspo isn't registered with this service yet.");
        HttpMessageHandler? handler = null;
#if CHECKS
        handler = Service;
#endif
        using var page = new BrowserSignIn(service, client, desk.Clock, handler);
        var tokens = await page.RunAsync(hint, Show, cancel); checking();
        string address = tokens.Address ?? "", name = tokens.Name ?? "", user = address;
        if (service == MailService.Microsoft)
        {
            // The sign-in name of a company account can differ from its mail address, so the directory is asked.
            var me = await GraphProfile.ReadAsync(new FreshKey(address, tokens.Access, true), handler, cancel);
            if (me.Address.Length > 0) address = me.Address; if (me.Name.Length > 0) name = me.Name;
        }
        if (address.Length == 0) throw new MailException(MailError.Rejected, "The service didn't say which address this is, so the account can't be added.");
        return await KeepAsync(new(AccountBook.NewId(), service, address, name, user.Length > 0 ? user : address, true) { Client = client.Client, Brand = known?.Id }, again, tokens, null, cancel);
    }
    void Show(Uri page)
    {
        Page = page;
#if CHECKS
        if (Browser != null) { Browser(page); return; }
#endif
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new MailException(MailError.Invalid, "Windows couldn't open your browser for the sign-in page.", ex); }
    }
    public void ShowAgain() { if (Page != null) Show(Page); }

    /// <summary>Signs in with a password, over encrypted connections only.</summary>
    public Task<MailAccount> PasswordAsync(MailService service, string address, string name, string user, string password, ServerAddress incoming, ServerAddress outgoing, MailAccount? again, CancellationToken cancel, KnownService? known = null) =>
        KeepAsync(new(AccountBook.NewId(), service, address, name, user, false) { Incoming = incoming, Outgoing = outgoing, Brand = known?.Id }, again, null, password, cancel);

    async Task<MailAccount> KeepAsync(MailAccount made, MailAccount? again, Tokens? tokens, string? password, CancellationToken cancel)
    {
        if (again != null && !again.Address.Equals(made.Address, StringComparison.OrdinalIgnoreCase)) throw new MailException(MailError.Conflict, $"You signed in as {made.Address}, and this account is {again.Address}. Sign in with that one, or add the other as an account of its own.");
        var known = again ?? desk.Accounts.ByAddress(made.Address);
        if (known != null) made = made with { Id = known.Id, Address = known.Address, Also = known.Also, Name = known.Name.Length > 0 ? known.Name : made.Name, Added = known.Added }; else made = made with { Added = desk.Clock.GetUtcNow() };
        made = await RememberAsync(made, cancel);
        if (made.Service != MailService.Microsoft && await TryAsync(made, new FreshKey(made.User, tokens?.Access ?? password!, tokens != null), cancel) is { } why) throw new MailException(MailError.AccessDenied, why);
        await Task.Run(() => desk.Accounts.Keep(made, tokens, password), cancel);
        // The mailbox that is open goes on by itself with the new sign-in.
        if (desk.Work?.Renewed(made, tokens) == true) _ = desk.Guard(() => desk.Work.Mailbox.SyncAsync(desk.Work.Life), "Could not check for mail.");
        return made;
    }
    /// <summary>A server on this PC, such as Proton Mail Bridge, shows a certificate it made itself. Each sign-in remembers it, and from then on nothing else may take its place.</summary>
    static async Task<MailAccount> RememberAsync(MailAccount made, CancellationToken cancel)
    {
        if (made is not { Incoming: { } i, Outgoing: { } o }) return made;
#if CHECKS
        if (Probe != null) return made;
#endif
        var (first, second) = await Task.Run(() => ImapProvider.CertificatesAsync(Servers(made), cancel), cancel);
        return made with { Incoming = i with { Certificate = first }, Outgoing = o with { Certificate = second } };
    }
    static Task<string?> TryAsync(MailAccount account, ICredentials key, CancellationToken cancel)
    {
#if CHECKS
        if (Probe != null) return Probe(account, key);
#endif
        return Task.Run(() => ImapProvider.TryAsync(Servers(account), key, cancel), cancel);
    }
}
