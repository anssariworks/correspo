using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace Correspo.Imap;

/// <summary>
/// Opens connections and signs in. A password only follows once the connection is encrypted, a certificate has to be a trusted one, and a sign-in that was refused isn't tried over and over,
/// because services lock accounts for that.
/// </summary>
internal sealed class SignIn(ImapSettings first, ICredentials who, TimeProvider clock)
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(40);
    volatile ImapSettings settings = first;
    /// <summary>A program on this PC refuses everybody while it starts, so it is asked again sooner.</summary>
    TimeSpan Rest => TimeSpan.FromMinutes(settings.Advice?.Away != null ? 1 : 15);
    static readonly string[] Passwords = ["PLAIN", "LOGIN", "SCRAM-SHA-256", "SCRAM-SHA-1", "CRAM-MD5"];

    readonly Lock gate = new();
    readonly Dictionary<MailServer, (MailCredential Credential, long At, MailException Answer)> refused = [];

    string Name(string which) => settings.Advice?.Name ?? (settings.Gmail ? "Gmail" : $"The {which} mail server");
    /// <summary>The user signed in again, perhaps with other servers. Connections that are open stay.</summary>
    public void Use(ImapSettings next) => settings = next;

    public async Task<ImapClient> IncomingAsync(CancellationToken cancel)
    {
        var client = await OpenAsync(ear => new ImapClient(ear), settings.Incoming, Name("incoming"), cancel).ConfigureAwait(false);
        if (client.Capabilities.Contains(ImapCapability.GMailExt1) == settings.Gmail) return client;
        client.Dispose();
        throw new MailException(MailError.Invalid, settings.Gmail ? "The incoming mail server isn't Gmail's. Set the account up as another mail account." : "This is a Gmail account. Set it up as Gmail.");
    }

    /// <summary>The name of this PC would end up in every message, so the server is told a neutral one.</summary>
    public Task<SmtpClient> OutgoingAsync(CancellationToken cancel) => OpenAsync(ear => new SmtpClient(ear) { LocalDomain = "127.0.0.1" }, settings.Outgoing, Name("outgoing"), cancel);

    async Task<T> OpenAsync<T>(Func<Ear, T> make, MailServer server, string name, CancellationToken cancel) where T : MailService
    {
        var credential = await who.GetAsync(false, cancel).ConfigureAwait(false);
        lock (gate) if (refused.TryGetValue(server, out var last) && last.Credential == credential && clock.GetElapsedTime(last.At) < Rest) throw new MailException(last.Answer.Error, last.Answer.Message);
        for (bool renewed = false; ; renewed = true)
        {
            var (client, problem) = await EnterAsync(make, server, name, server.User is { } user ? credential with { User = user } : credential, settings.Advice, cancel).ConfigureAwait(false);
            if (client != null) { lock (gate) refused.Remove(server); return client; }
            if (problem!.Error != MailError.SignInRequired) throw problem;
            if (credential.Token && !renewed) { credential = await who.GetAsync(true, cancel).ConfigureAwait(false); continue; }
            lock (gate) refused[server] = (credential, clock.GetTimestamp(), problem);
            throw problem;
        }
    }

    static async Task<(T? Client, MailException? Problem)> EnterAsync<T>(Func<Ear, T> make, MailServer server, string name, MailCredential credential, Advice? advice, CancellationToken cancel) where T : MailService
    {
        bool distrusted = false; string? kept = server.Here ? server.Certificate : null;
        var ear = new Ear();
        var client = make(ear);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel); limit.CancelAfter(Patience);
        try
        {
            client.ServerCertificateValidationCallback = (_, shown, chain, errors) => { bool ok = kept != null ? Print(shown) == kept : Trusted(errors, chain?.ChainStatus.Select(s => s.Status) ?? []); distrusted = !ok; return ok; };
            await client.ConnectAsync(server.Host, server.Port, server.Protection, limit.Token).ConfigureAwait(false);
            if (server.Security != Encryption.None && !client.IsEncrypted) throw new NotSupportedException();
            ear.Listen(true);
            await ProveAsync(client, name, credential, limit.Token).ConfigureAwait(false);
            ear.Listen(false);
            return (client, null);
        }
        catch (Exception ex)
        {
            client.Dispose();
            cancel.ThrowIfCancellationRequested();
            return (null, ex switch
            {
                MailException told => told,
                AuthenticationException => Failures.Refused(name, ear.Heard, server.Host, credential.Token, advice),
                _ when distrusted && kept != null => new(MailError.SignInRequired, $"{name} shows another certificate than the one Correspo remembers, so Correspo didn't sign in. If you installed it anew, sign in again to accept the new one."),
                _ when distrusted => new(MailError.Offline, $"The certificate of {Lower(name)} isn't trusted, so Correspo didn't sign in. If this goes on, ask whoever runs the server."),
                NotSupportedException or SslHandshakeException => new(MailError.Offline, $"{name} doesn't offer an encrypted connection on this port, so Correspo didn't sign in."),
                System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } when advice?.Away is { } away => new(MailError.Offline, away, ex),
                _ when Failures.Broken(ex) || ex is OperationCanceledException or CommandException => Failures.Offline(name, ex),
                _ => new(MailError.Offline, $"{name} answered in a way Correspo doesn't understand.")
            });
        }
    }

    /// <summary>Keeps the server's words while signing in, because MailKit drops the reason of most refusals, and a server that is busy must not look like a wrong password. What the client says isn't looked at.</summary>
    sealed class Ear : IProtocolLogger
    {
        const int Most = 2000;
        readonly StringBuilder heard = new();
        bool listening;
        public string Heard => heard.ToString();
        public void Listen(bool on) { heard.Clear(); listening = on; }
        public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }
        public void LogConnect(Uri uri) { }
        public void LogClient(byte[] buffer, int offset, int count) { }
        public void LogServer(byte[] buffer, int offset, int count) { if (listening && heard.Length < Most) heard.Append(Encoding.ASCII.GetString(buffer, offset, Math.Min(count, Most))); }
        public void Dispose() { }
    }

    static string Lower(string name) => name.StartsWith("The ", StringComparison.Ordinal) ? "t" + name[1..] : name;

    /// <summary>A list of withdrawn certificates that can't be fetched right now is no reason for distrust. Browsers see it the same way. Everything else is.</summary>
    internal static bool Trusted(SslPolicyErrors errors, IEnumerable<X509ChainStatusFlags> chain) => errors == SslPolicyErrors.None
        || errors == SslPolicyErrors.RemoteCertificateChainErrors && chain.ToArray() is { Length: > 0 } reasons && reasons.All(r => (r & ~(X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) == 0);

    static string? Print(X509Certificate? certificate) => certificate?.GetCertHashString(HashAlgorithmName.SHA256);
    /// <summary>Looks at the certificate a server on this PC made for itself. Nothing is said to the server, and a certificate that Windows trusts needs no remembering.</summary>
    /// <returns>Null for that one, for a server elsewhere, and when nobody answers. The sign-in then says why.</returns>
    public static async Task<string?> CertificateAsync(MailService client, MailServer server, CancellationToken cancel)
    {
        using var mine = client; string? own = null;
        if (!server.Here || server.Security == Encryption.None) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel); limit.CancelAfter(TimeSpan.FromSeconds(10));
        client.ServerCertificateValidationCallback = (_, shown, chain, errors) => { if (!Trusted(errors, chain?.ChainStatus.Select(s => s.Status) ?? [])) own = Print(shown); return false; };
        try { await client.ConnectAsync(server.Host, server.Port, server.Protection, limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (Failures.Broken(ex) || ex is SslHandshakeException or NotSupportedException or OperationCanceledException or CommandException) { cancel.ThrowIfCancellationRequested(); }
        return own;
    }

    /// <summary>One way and no second guess, so that a wrong password counts once.</summary>
    static Task ProveAsync(MailService client, string name, MailCredential credential, CancellationToken cancel)
    {
        var offered = client.AuthenticationMechanisms;
        if (credential.Token)
            return offered.Contains("XOAUTH2") ? client.AuthenticateAsync(new SaslMechanismOAuth2(credential.User, credential.Secret), cancel)
                : offered.Contains("OAUTHBEARER") ? client.AuthenticateAsync(new SaslMechanismOAuthBearer(credential.User, credential.Secret), cancel)
                : throw new MailException(MailError.SignInRequired, $"{name} doesn't offer this way to sign in. Use a password made for mail programs.");
        var known = new NetworkCredential(credential.User, credential.Secret);
        if (Passwords.FirstOrDefault(offered.Contains) is { } mechanism) return client.AuthenticateAsync(SaslMechanism.Create(mechanism, known), cancel);
        if (client is not ImapClient imap || imap.Capabilities.Contains("LOGINDISABLED")) throw new MailException(MailError.SignInRequired, $"{name} doesn't accept passwords. Sign in through the browser instead.");
        offered.Clear();
        return client.AuthenticateAsync(known, cancel);
    }

    /// <summary>Signs in to both servers and sends nothing.</summary>
    /// <returns>Null when both work, otherwise one sentence that says what to do.</returns>
    public async Task<string?> TryAsync(CancellationToken cancel)
    {
        try
        {
            using (var incoming = await IncomingAsync(cancel).ConfigureAwait(false)) await LeaveAsync(incoming).ConfigureAwait(false);
            using var outgoing = await OutgoingAsync(cancel).ConfigureAwait(false);
            await LeaveAsync(outgoing).ConfigureAwait(false);
            return null;
        }
        catch (MailException ex) { return ex.Message; }
    }

    /// <summary>Says goodbye if the server listens, so it doesn't count a dead connection against the account.</summary>
    public static async Task LeaveAsync(MailService client)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await client.DisconnectAsync(true, limit.Token).ConfigureAwait(false); }
        catch (Exception ex) when (Failures.Broken(ex) || ex is OperationCanceledException or CommandException) { }
    }
}
