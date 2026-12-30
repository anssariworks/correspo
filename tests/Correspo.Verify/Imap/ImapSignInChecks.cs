using Correspo.Imap;
using Correspo.SignIn;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>Signing in to both servers: what is never sent, what is tried once and only once, and what the user is told.</summary>
sealed class ImapSignInChecks : IChecks
{
    public string Area => "Imap sign-in";
    public int Minimum => 80;

    static readonly MailCredential Password = new("mira@cove.example", "correct horse", false), Token = new("mira@cove.example", "fresh", true), Old = Token with { Secret = "stale" };
    static ImapSettings At(StandIn server, Encryption how = Encryption.None, bool? gmail = null) => new(new("127.0.0.1", server.ImapPort, how), new("127.0.0.1", server.SmtpPort, how), gmail ?? server.Traits.Gmail);
    static Task<string?> TryAsync(StandIn server, MailCredential who, Encryption how = Encryption.None, bool? gmail = null) => ImapProvider.TryAsync(At(server, how, gmail), new ImapKeys(who), default);

    public async Task RunAsync(Suite s)
    {
        await TryingAsync(s);
        await EncryptionAsync(s);
        await RefusalsAsync(s);
        await RenewingAsync(s);
        await ProviderAsync(s);
        await ServicesAsync(s);
        await HereAsync(s);
    }

    /// <summary>What real services say when they turn a program away, and what the user reads instead. The words of the services are the real ones.</summary>
    static async Task ServicesAsync(Suite s)
    {
        await using var server = new StandIn(new Traits()); await using var gmail = new StandIn(new Traits { Gmail = true });
        async Task Told(string id, string said, Func<KnownService, string?> want, string what, StandIn? at = null)
        {
            var known = KnownServices.All.Single(k => k.Id == id); at ??= server; at.Break("AUTHENTICATE", Fault.Refuse, answer: "NO " + said);
            string? told = await ImapProvider.TryAsync(At(at) with { Advice = Of(known) }, new ImapKeys(Password), default); at.Mend(); s.Check(told != null && told == want(known), $"{known.Name}: {what}", told);
        }
        const string Refused = "[AUTHENTICATIONFAILED] ";
        await Told("gmail", Refused + "Invalid credentials (Failure)", k => k.Wrong, "a wrong app password, or the normal one", gmail);
        await Told("gmail", "[ALERT] Application-specific password required: https://support.google.com/accounts/answer/185833 (Failure)", k => k.NeedsApp, "the normal password of an account with 2-Step Verification", gmail);
        await Told("yahoo", Refused + "AUTHENTICATE Invalid credentials", k => k.Wrong, "a wrong password"); await Told("icloud", Refused + "Authentication Failed", k => k.Wrong, "a wrong password"); await Told("aol", Refused + "AUTHENTICATE Invalid credentials", k => k.Wrong, "a wrong password");
        await Told("gmx", "authentication failed", k => k.Wrong, "a wrong password or IMAP switched off, which GMX doesn't tell apart"); await Told("yandex", Refused + "AUTHENTICATE Invalid credentials or IMAP is disabled", k => k.Wrong, "the same at Yandex");
        await Told("zoho", "[ALERT] You are yet to enable IMAP for your account. Please contact your administrator (Failure)", k => k.Off, "IMAP switched off"); await Told("zoho", "[ALERT] Invalid credentials (Failure)", k => k.Wrong, "a wrong password");
        await Told("proton", "no such user", k => k.Wrong, "Bridge isn't signed in, or the password is another"); await Told("proton", "too many login attempts", _ => "Proton Mail Bridge doesn't let anyone in right now. Correspo will try again.", "too many tries");
        await Told("posteo", Refused + "Authentication failed.", _ => "Posteo didn't accept the address or the password. Check both, then sign in again.", "a service without a sentence of its own gets the general one");
        server.Break("AUTH ", Fault.Refuse, answer: "534 5.7.9 Application-specific password required"); s.Check((await TryAsync(server, Password))?.Contains("wants an app password") == true, "an outgoing server that wants one is understood too"); server.Mend();
        server.Break("AUTH ", Fault.Refuse, answer: "535 5.7.139 Authentication unsuccessful, basic authentication is disabled. [CO2PR01CA0066.example]"); s.Equal("Microsoft no longer lets mail programs in with a password. Add this account as Microsoft 365 or Outlook.com instead.", await TryAsync(server, Password), "Microsoft's refusal of every password leads to Microsoft's own page"); server.Mend();
        s.Equal("Microsoft no longer lets mail programs in with a password. Add this account as Microsoft 365 or Outlook.com instead.", Failures.Refused("The incoming mail server", "A1 NO LOGIN failed.", "outlook.office365.com", false, null).Message, "also where its server gives no reason");
        s.Check(Failures.Refused("The incoming mail server", "NO [AUTHENTICATIONFAILED] AUTHENTICATE Invalid credentials or IMAP is disabled", "mail.cove.example", false, null).Message.Contains("Either the address or the password is wrong, or IMAP is switched off"), "a server that names both reasons is believed");

        // iCloud's two servers know the same person by two names.
        server.Names.Clear(); var own = At(server); s.Equal(null, await ImapProvider.TryAsync(own with { Outgoing = own.Outgoing with { User = "mira@icloud.example" } }, new ImapKeys(Password with { User = "mira" }), default), "an outgoing server can want another name");
        s.Equal("in mira, out mira@icloud.example", string.Join(", ", server.Names), "and each gets its own");
    }
    static Advice Of(KnownService k) => new(k.Speaker ?? k.Name, k.Wrong, k.NeedsApp, k.Off, k.Away);

    /// <summary>A server on this PC with a certificate of its own, as Proton Mail Bridge is.</summary>
    static async Task HereAsync(Suite s)
    {
        var bridge = Of(KnownServices.Proton); using var first = StandIn.SelfSigned(); using var second = StandIn.SelfSigned();
        foreach (var (how, immediate) in new[] { (Encryption.StartTls, false), (Encryption.Tls, true) })
        {
            await using var server = new StandIn(new Traits()) { Certificate = first, Immediate = immediate }; var plain = At(server, how) with { Advice = bridge };
            var (incoming, outgoing) = await ImapProvider.CertificatesAsync(plain, default); string print = first.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
            s.Check(incoming == print && outgoing == print && server.Said("AUTH") == 0 && server.Said("LOGIN") == 0, $"{how}: the certificate is looked at before anything is said"); ImapSettings kept = plain with { Incoming = plain.Incoming with { Certificate = incoming }, Outgoing = plain.Outgoing with { Certificate = outgoing } };
            s.Equal(null, await ImapProvider.TryAsync(kept, new ImapKeys(Password), default), $"{how}: once remembered, it is accepted at both servers"); s.Equal("The certificate of Proton Mail Bridge isn't trusted, so Correspo didn't sign in. If this goes on, ask whoever runs the server.", await ImapProvider.TryAsync(plain, new ImapKeys(Password), default), $"{how}: without that it isn't");
            server.Certificate = second; server.ClearLog(); string? told = await ImapProvider.TryAsync(kept, new ImapKeys(Password), default);
            s.Check(told?.StartsWith("Proton Mail Bridge shows another certificate than the one Correspo remembers", StringComparison.Ordinal) == true && server.Said("AUTH") == 0 && server.Said("LOGIN") == 0, $"{how}: another one in its place gets no password", told);
        }
        s.Check(await ImapProvider.CertificatesAsync(new(new("192.0.2.7", 993, Encryption.Tls), new("localhost", 1, Encryption.Tls), false), default) is (null, null), "nothing is looked at outside this PC, or at a name that could be elsewhere");
        s.Check(new[] { "192.0.2.7", "localhost", "127.0.0.1.cove.example" }.All(h => !new MailServer(h, 993, Encryption.Tls) { Certificate = "00" }.Here), "and a remembered certificate counts only for this PC's own number");

        // Bridge isn't running, then starts, then is ready. The mailbox comes back by itself.
        var clock = new ImapClock(ImapWorld.Day); await using var w = new ImapWorld(s, "bridge", new Traits(), clock, advice: bridge); w.Post("INBOX", "Hello"); await w.SyncAsync(); s.Equal(Connection.Online, w.Provider.Connection, "a mailbox behind Bridge opens");
        var nowhere = new ImapSettings(new("127.0.0.1", 1, Encryption.None), new("127.0.0.1", 1, Encryption.None), false) { Advice = bridge }; s.Equal(bridge.Away, await ImapProvider.TryAsync(nowhere, new ImapKeys(Password), default), "while Bridge isn't running, it says to open it");
        w.Server.Closed = "no such user"; w.Server.CutAll(); s.Equal(MailError.SignInRequired, (await ImapChecks.Trouble(() => w.SyncAsync()))?.Error, "while it starts, it knows nobody"); w.Server.Closed = null;
        s.Check(await ImapChecks.Trouble(() => w.SyncAsync()) != null, "that isn't asked again at once"); clock.Advance(TimeSpan.FromSeconds(70)); s.Check(await ImapChecks.Trouble(() => w.SyncAsync()) == null && w.Provider.Connection == Connection.Online, "but a minute later, and then all is well");
        // Signing in again can bring other servers. The open mailbox goes on with them.
        await using var moved = new StandIn(new Traits()); moved.Mail.Deliver("INBOX", StandInStore.Mail("Lena Ortiz <lena@cove.example>", "Mira Chen <mira@cove.example>", "Hello", "Hello.", ImapWorld.Id("Hello"), "", ImapWorld.Day), ImapWorld.Day, "", "", 0); w.Provider.Use(At(moved)); w.Server.Down = true; MailException? last = null; for (int i = 0; i < 5 && (i == 0 || last != null); i++) last = await ImapChecks.Trouble(() => w.SyncAsync());
        s.Check(last == null && moved.Said("AUTHENTICATE") > 0, "after signing in again an open mailbox uses the new servers", last?.Message);
    }

    static async Task TryingAsync(Suite s)
    {
        await using var plain = new StandIn(new Traits());
        await using var gmail = new StandIn(new Traits { Gmail = true });
        await using var bearer = new StandIn(new Traits { TokensOnly = true });
        s.Equal(null, await TryAsync(plain, Password), "both servers let the user in with a password");
        s.Check(plain.Deliveries.Count == 0 && plain.Said("MAIL FROM") == 0, "trying sends nothing");
        s.Check(plain.Said("QUIT") == 1 && plain.Said("LOGOUT") == 1, "and says goodbye to both");
        s.Equal(null, await TryAsync(gmail, Token), "Gmail lets the user in with a token");
        s.Check(gmail.Said("AUTHENTICATE XOAUTH2") == 1 && gmail.Said("AUTH XOAUTH2") == 1, "by XOAUTH2");
        s.Equal(null, await TryAsync(bearer, Token), "a server that knows only OAUTHBEARER");
        s.Check(plain.Log.Where(l => l.Contains("EHLO", StringComparison.Ordinal)).All(l => l.EndsWith("[127.0.0.1]", StringComparison.Ordinal)), "the name of this PC isn't told", string.Join(',', plain.Log.Where(l => l.Contains("EHLO", StringComparison.Ordinal))));

        string? wrong = await TryAsync(plain, Password with { Secret = "wrong" });
        s.Equal("The incoming mail server didn't accept the address or the password. Check both, then sign in again.", wrong, "a wrong password");
        s.Equal("Gmail no longer accepts the sign-in. Sign in again.", await TryAsync(gmail, Old), "an old token");
        s.Equal("The incoming mail server doesn't offer this way to sign in. Use a password made for mail programs.", await TryAsync(plain, Token), "a token where only passwords are known");
        s.Equal("The incoming mail server doesn't accept passwords. Sign in through the browser instead.", await TryAsync(bearer, Password), "a password where only tokens are known");
        s.Equal("This is a Gmail account. Set it up as Gmail.", await TryAsync(gmail, Token, gmail: false), "Gmail set up as an ordinary account");
        s.Equal("The incoming mail server isn't Gmail's. Set the account up as another mail account.", await TryAsync(plain, Password, gmail: true), "an ordinary account set up as Gmail");

        plain.Break("AUTH ", Fault.Refuse, answer: "535 5.7.8 Username and Password not accepted");
        s.Equal("The outgoing mail server didn't accept the address or the password. Check both, then sign in again.", await TryAsync(plain, Password), "only the outgoing server refuses");
        var nowhere = new ImapSettings(new("127.0.0.1", 1, Encryption.None), new("127.0.0.1", 1, Encryption.None), false);
        s.Equal("The incoming mail server doesn't accept connections right now. Check the port number if this goes on.", await ImapProvider.TryAsync(nowhere, new ImapKeys(Password), default), "nobody listens there");
        s.Untested("a server name that doesn't exist, on a network", "Looking one up would leave this PC. Only its sentence is checked.");
        s.Untested("a complete sign-in over TLS", "It takes a certificate that this PC trusts, and trusting one for a check would change the PC.");
        s.Check(Failures.Offline("The incoming mail server", new System.Net.Sockets.SocketException(11001)).Message == "The incoming mail server wasn't found. Check the internet connection and the name of the server.", "the sentence for a server that isn't found");
    }

    static async Task EncryptionAsync(Suite s)
    {
        await using var open = new StandIn(new Traits());
        string? sentence = await TryAsync(open, Password, Encryption.StartTls);
        s.Check(sentence == "The incoming mail server doesn't offer an encrypted connection on this port, so Correspo didn't sign in." && open.Said("AUTH") == 0 && open.Said("LOGIN") == 0, "no encryption offered, no password sent", sentence);
        sentence = await TryAsync(open, Password, Encryption.Tls);
        s.Check(sentence?.StartsWith("The incoming mail server", StringComparison.Ordinal) == true && open.Said("AUTH") == 0, "a plain port asked for TLS", sentence);

        using var certificate = StandIn.SelfSigned();
        foreach (var (how, immediate) in new[] { (Encryption.Tls, true), (Encryption.StartTls, false) })
        {
            await using var secure = new StandIn(new Traits()) { Certificate = certificate, Immediate = immediate };
            sentence = await TryAsync(secure, Password, how);
            s.Check(sentence == "The certificate of the incoming mail server isn't trusted, so Correspo didn't sign in. If this goes on, ask whoever runs the server." && secure.Said("AUTH") == 0 && secure.Said("LOGIN") == 0, $"{how}: an untrusted certificate, no password sent", sentence);
        }
        foreach (string host in new[] { "mail.cove.example", "localhost", "192.0.2.7", "127.0.0.1.cove.example" })
        {
            var trouble = await ImapChecks.Trouble(() => ImapProvider.TryAsync(new(new(host, 143, Encryption.None), new(host, 25, Encryption.None), false), new ImapKeys(Password), default).ContinueWith(t => t.Result is { } text ? throw new MailException(MailError.Invalid, text) : 0));
            s.Equal("Correspo only signs in over an encrypted connection.", trouble?.Message, "no plain connection to " + host);
        }
        bool refused = false;
        try { await using var never = new ImapProvider(ImapWorld.Mira, new(new("127.0.0.1", 143, Encryption.None), new("mail.cove.example", 25, Encryption.None), false), new ImapKeys(Password), s.Folder("imap-plain"), TimeProvider.System); } catch (MailException ex) { refused = ex.Error == MailError.Invalid; }
        s.Check(refused, "a provider with a plain connection isn't even made");
    }

    static async Task RefusalsAsync(Suite s)
    {
        await using var server = new StandIn(new Traits { Gmail = true });
        foreach (var (said, error, part) in new[]
        {
            ("NO [ALERT] Your account is not enabled for IMAP use. Please visit your Gmail settings page.", MailError.SignInRequired, "IMAP is switched off"),
            ("NO [ALERT] IMAP access is disabled for your domain. Please contact your domain administrator.", MailError.SignInRequired, "Your organisation has switched off"),
            ("NO [ALERT] Application-specific password required", MailError.SignInRequired, "app password"),
            ("NO [WEBALERT https://accounts.example/x] Web login required.", MailError.SignInRequired, "web browser"),
            ("NO [ALERT] Too many simultaneous connections. (Failure)", MailError.Offline, "doesn't let anyone in right now"),
            ("NO [UNAVAILABLE] Temporary System Error", MailError.Offline, "doesn't let anyone in right now"),
            ("NO [LIMIT] slow down", MailError.Offline, "doesn't let anyone in right now"),
            ("NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)", MailError.SignInRequired, "no longer accepts the sign-in")
        })
        {
            server.Break("AUTHENTICATE", Fault.Refuse, times: 5, answer: said);
            var signIn = new Imap.SignIn(At(server), new ImapKeys(Token), TimeProvider.System);
            var trouble = await ImapChecks.Trouble(async () => (await signIn.IncomingAsync(default)).Dispose());
            server.Mend();
            s.Check(trouble?.Error == error && trouble.Message.Contains(part, StringComparison.Ordinal), "told apart: " + said[3..Math.Min(60, said.Length)], trouble?.Message);
            s.Check(trouble != null && !trouble.ToString().Contains("mira", StringComparison.OrdinalIgnoreCase) && !trouble.ToString().Contains("fresh", StringComparison.Ordinal), "no address or secret in it: " + said[3..Math.Min(60, said.Length)]);
        }
        await using var ordinary = new StandIn(new Traits());
        ordinary.Break("AUTH ", Fault.Refuse, answer: "454 4.7.0 Temporary authentication failure");
        s.Equal(MailError.Offline, (await ImapChecks.Trouble(async () => (await new Imap.SignIn(At(ordinary), new ImapKeys(Password), TimeProvider.System).OutgoingAsync(default)).Dispose()))?.Error, "a busy outgoing server isn't a wrong password");
    }

    static async Task RenewingAsync(Suite s)
    {
        await using var server = new StandIn(new Traits { Gmail = true });
        var clock = new ImapClock(ImapWorld.Day);
        var keys = new ImapKeys(Old) { Renewed = Token };
        var signIn = new Imap.SignIn(At(server), keys, clock);
        (await signIn.IncomingAsync(default)).Dispose();
        s.Equal(1, keys.Renewals, "an expired token is renewed once, and then it works");
        (keys.Now, keys.Renewed) = (Old, null);
        server.ClearLog();
        for (int i = 0; i < 4; i++) await ImapChecks.Trouble(async () => (await signIn.IncomingAsync(default)).Dispose());
        s.Check(keys.Renewals == 2 && server.Said("AUTHENTICATE") == 2, "a token that stays refused isn't tried over and over", $"{keys.Renewals} renewals, {server.Said("AUTHENTICATE")} tries");
        keys.Now = Token;
        s.Equal(null, await ImapChecks.Trouble(async () => (await signIn.IncomingAsync(default)).Dispose()), "a new sign-in is tried at once");

        await using var plain = new StandIn(new Traits());
        var words = new ImapKeys(Password with { Secret = "wrong" });
        var other = new Imap.SignIn(At(plain), words, clock);
        for (int i = 0; i < 5; i++) await ImapChecks.Trouble(async () => (await other.IncomingAsync(default)).Dispose());
        s.Check(plain.Said("AUTHENTICATE") == 1 && words.Renewals == 0, "a wrong password counts once with the server, and nobody asks to renew it", plain.Said("AUTHENTICATE").ToString());
        clock.Advance(TimeSpan.FromMinutes(16));
        plain.Password = "wrong";
        s.Equal(null, await ImapChecks.Trouble(async () => (await other.IncomingAsync(default)).Dispose()), "after a while it is tried again");
        words.Trouble = new(MailError.SignInRequired, "Sign in again.");
        s.Equal("Sign in again.", (await ImapChecks.Trouble(async () => (await other.IncomingAsync(default)).Dispose()))?.Message, "no credential at all");
    }

    static async Task ProviderAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "states", new Traits { Gmail = true });
        w.Post("", "Hello", labels: "\\Inbox");
        await w.SyncAsync();
        s.Equal(Connection.Online, w.Provider.Connection, "online after the first answer");
        lock (w.Server.Tokens) w.Server.Tokens.Clear();
        w.Server.CutAll();
        var trouble = await ImapChecks.Trouble(() => w.SyncAsync());
        // The other connection was cut as well. When it says so a moment later the account is offline first, and signing in is what is missing as soon as it has tried again.
        for (int i = 0; i < 400 * Suite.Patience && w.Provider.Connection != Connection.SignInRequired; i++) await Task.Delay(10);
        s.Check(trouble?.Error == MailError.SignInRequired && w.Provider.Connection == Connection.SignInRequired, "a sign-in that ended", $"{trouble?.Message} {w.Provider.Connection}");
        s.Equal(1, w.Shown.Count, "keeps what is shown");
        lock (w.Server.Tokens) w.Server.Tokens.Add("second");
        w.Keys.Now = Token with { Secret = "second" };
        s.Check(await ImapChecks.Trouble(() => w.SyncAsync()) == null && w.Provider.Connection == Connection.Online, "goes on after the user signed in again");
        w.Server.Down = true;
        s.Check((await ImapChecks.Trouble(() => w.SyncAsync()))?.Error == MailError.Offline && w.Provider.Connection == Connection.Offline, "without a network");
        w.Server.Down = false;
        await s.Until(() => w.Provider.Connection == Connection.Online, "back without anybody asking", 20);
        s.Check(w.States.Zip(w.States.Skip(1)).All(p => p.First != p.Second), "each state is told once", string.Join(',', w.States));
        s.Check(w.Provider.Info is { Id: "gmail", Name: "Gmail", Live: true } info && !info.Can(Capability.Directory) && !info.Can(Capability.Calendar) && info.Can(Capability.Send), "what it says about itself");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.FoldersAsync("else", default)))?.Error, "another account's id");
    }
}
