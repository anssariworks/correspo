namespace Correspo.SignIn;

/// <summary>Keeps one account signed in for as long as its mailbox is open. One request renews the token and the others wait for it.</summary>
public sealed class AccountKey(MailAccount account, AccountBook book, Registrations registrations, TimeProvider clock, HttpMessageHandler? handler = null) : ICredentials, IDisposable
{
    /// <summary>A token this close to its end could run out on the way.</summary>
    static readonly TimeSpan Margin = TimeSpan.FromMinutes(5), Early = TimeSpan.FromMinutes(10);
    readonly SemaphoreSlim gate = new(1, 1);
    BrowserSignIn? page; Registration? shown;
    Tokens? now;
    DateTimeOffset? refused;
    DateTimeOffset ahead; int renewing;

    public async Task<MailCredential> GetAsync(bool renew, CancellationToken cancel)
    {
        // Whoever was refused before the last renewal has only to take the new token.
        var seen = Volatile.Read(ref now); var at = clock.GetUtcNow();
        if (!renew && seen != null && at < seen.Expires - Margin)
        {
            // Renewed while the old one still works, so that no email has to wait for it.
            if (at > seen.Expires - Early && at > ahead && Interlocked.Exchange(ref renewing, 1) == 0) { ahead = at + TimeSpan.FromMinutes(1); _ = AheadAsync(seen); }
            return new(account.User, seen.Access, true);
        }
        return await RenewAsync(renew, seen, cancel).ConfigureAwait(false);
    }
    async Task AheadAsync(Tokens seen)
    {
        try { await Task.Run(() => RenewAsync(true, seen, CancellationToken.None)).ConfigureAwait(false); }
        // Whoever needs it next asks again, and hears about it.
        catch (Exception) { }
        finally { Volatile.Write(ref renewing, 0); }
    }
    async Task<MailCredential> RenewAsync(bool renew, Tokens? seen, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (now != null && clock.GetUtcNow() < now.Expires - Margin && (!renew || now != seen)) return new(account.User, now.Access, true);
            var secret = book.Vault.Load(account.Id) ?? throw Again();
            if (!account.Browser)
            {
                // A service that is unwell can refuse a right password once. Twice within minutes means it was changed, and trying on could lock the account.
                if (renew && clock.GetUtcNow() - refused < TimeSpan.FromMinutes(10)) throw Again();
                if (renew) refused = clock.GetUtcNow();
                return new(account.User, secret.Password ?? throw Again(), false);
            }
            var client = registrations.For(account.Service, account.Brand == KnownServices.OutlookCom.Id);
            if (client == null || client.Client != account.Client || secret.Refresh == null) throw Again();
            if (page == null || shown != client) { page?.Dispose(); page = new(account.Service, client, clock, handler); shown = client; }
            var fresh = await page.RenewAsync(secret.Refresh, cancel).ConfigureAwait(false);
            // Microsoft changes the lasting token too. It is written down before anybody uses the new one.
            if (fresh.Refresh is { } next && next != secret.Refresh) book.Vault.Save(account.Id, new(next, null));
            Volatile.Write(ref now, fresh); return new(account.User, fresh.Access, true);
        }
        finally { gate.Release(); }
    }
    /// <summary>The user signed in again, perhaps in the other way or with another registration.</summary>
    public void Renewed(MailAccount made, Tokens? tokens) { account = made; Volatile.Write(ref now, tokens); refused = null; }
    MailException Again() => new(MailError.SignInRequired, $"Sign in to {account.Address} again to go on.");
    public void Dispose() { page?.Dispose(); gate.Dispose(); }
}

/// <summary>A sign-in that was just made and isn't an account yet. It lets the mailbox be tried before anything is written down.</summary>
public sealed class FreshKey(string user, string secret, bool token) : ICredentials
{
    public Task<MailCredential> GetAsync(bool renew, CancellationToken cancel) => renew
        ? Task.FromException<MailCredential>(new MailException(MailError.SignInRequired, "The service didn't accept this sign-in.")) : Task.FromResult(new MailCredential(user, secret, token));
}

public static class MailServices
{
    /// <summary>Writes a tried sign-in down: the secret first, so that an account never appears without one.</summary>
    public static void Keep(this AccountBook book, MailAccount account, Tokens? tokens, string? password)
    {
        if (tokens != null && tokens.Refresh == null && book.Vault.Load(account.Id)?.Refresh == null) throw new MailException(MailError.Rejected, "The service signed you in only for an hour, so Correspo couldn't stay connected. Please start again.");
        if (tokens?.Refresh != null || password != null) book.Vault.Save(account.Id, new(tokens?.Refresh, password));
        book.Save(account);
    }

    /// <summary>The servers to try for an address, from the services' own published settings. For any other domain it is the usual pair of names, which the person can change.</summary>
    public static (ServerAddress Incoming, ServerAddress Outgoing) Servers(string address, MailService service)
    {
        if ((service == MailService.Google ? KnownServices.Gmail : KnownServices.For(address)) is { Incoming: not null } known) return known.Servers(address);
        string domain = KnownServices.DomainOf(address); return (new("imap." + domain, 993, Security.Tls), new("smtp." + domain, 587, Security.StartTls));
    }
}
