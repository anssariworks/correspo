using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>Signing in without any real service: the browser is a client on this PC and the service answers in this process.</summary>
sealed class SignInChecks : IChecks
{
    public string Area => "Signing in";
    public int Minimum => 74;

    sealed class Moving : TimeProvider { public DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }
    /// <summary>The service's side of the exchange. It keeps the rules a real one keeps, so a wrong request fails here too.</summary>
    sealed class Service(Func<Dictionary<string, string>, (int Status, object Body)> answer) : HttpMessageHandler
    {
        public readonly List<(Uri To, Dictionary<string, string> Form)> Asked = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var form = (await request.Content!.ReadAsStringAsync(cancel)).Split('&').Select(p => p.Split('=')).ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
            lock (Asked) Asked.Add((request.RequestUri!, form)); var (status, body) = answer(form);
            return new((HttpStatusCode)status) { Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        }
    }
    static string Token(object claims) => "e30." + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims)) + ".c2ln";
    static Dictionary<string, string> Asked(Uri page) => page.Query[1..].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
    static readonly Registration Company = new("11111111-2222-3333-4444-555555555555", null, "cove.example"), Public = new("fictional.apps.googleusercontent.com", "not-a-real-secret");

    public async Task RunAsync(Suite suite)
    {
        await PageAsync(suite); await RefusalsAsync(suite); await KeyAsync(suite); await PrivateAsync(suite); Books(suite); Services(suite);
    }

    static async Task PageAsync(Suite suite)
    {
        var clock = new Moving(); using var browser = new HttpClient();
        foreach (var kind in new[] { MailService.Microsoft, MailService.Google })
        {
            string challenge = "", nonce = "", back = ""; string? shown = null; int strangers = 0;
            var service = new Service(form =>
            {
                bool right = form["code"] == "one-time/code+1" && form["redirect_uri"] == back && Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))) == challenge;
                return right ? (200, new { access_token = "first", refresh_token = "lasting", expires_in = 3600, scope = "openid https://mail.google.com/", id_token = Token(new { nonce, email = "sara@cove.example", name = "Sara Example" }) }) : (400, new { error = "invalid_grant" });
            });
            using var page = new BrowserSignIn(kind, kind == MailService.Microsoft ? Company : Public, clock, service); Dictionary<string, string> asked = []; Task visit = Task.CompletedTask; Uri? address = null;
            var tokens = await page.RunAsync("sara@cove.example", to =>
            {
                address = to; asked = Asked(to); challenge = asked["code_challenge"]; nonce = asked["nonce"]; back = asked["redirect_uri"];
                visit = Task.Run(async () =>
                {
                    // Others knock first: a browser's own request, another program, and a page that guesses.
                    foreach (var path in new[] { "/favicon.ico", "/?code=stolen", "/?code=stolen&state=guess", "/?error=access_denied&state=" }) if ((await browser.GetAsync(back + path)).StatusCode == HttpStatusCode.NotFound) strangers++;
                    var answer = await browser.GetAsync($"{back}/?code={Uri.EscapeDataString("one-time/code+1")}&state={asked["state"]}"); shown = await answer.Content.ReadAsStringAsync();
                    if (answer.Headers.CacheControl?.NoStore != true) shown = null;
                });
            }, default); await visit;
            suite.Equal("first lasting sara@cove.example Sara Example", $"{tokens.Access} {tokens.Refresh} {tokens.Address} {tokens.Name}", $"{kind}: the page's answer becomes a sign-in");
            suite.Equal(4, strangers, $"{kind}: anybody else who knocks is turned away and changes nothing");
            suite.Check(shown?.Contains("You are signed in", StringComparison.Ordinal) == true && !shown.Contains("one-time", StringComparison.Ordinal), $"{kind}: the browser says that it worked and shows no code");
            suite.Equal(clock.Now.AddHours(1), tokens.Expires, $"{kind}: it knows how long the token lasts");
            suite.Check(asked["code_challenge_method"] == "S256" && asked["state"].Length >= 43 && asked["response_type"] == "code" && !address!.Query.Contains("secret", StringComparison.OrdinalIgnoreCase), $"{kind}: the question carries a proof and no secret");
            suite.Check(kind == MailService.Microsoft ? address!.AbsoluteUri.StartsWith("https://login.microsoftonline.com/cove.example/oauth2/v2.0/authorize?", StringComparison.Ordinal) && back.StartsWith("http://localhost:", StringComparison.Ordinal) && asked["scope"].Contains("offline_access", StringComparison.Ordinal)
                : address!.AbsoluteUri.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", StringComparison.Ordinal) && back.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && asked["access_type"] == "offline", $"{kind}: it asks at the service's own address", address!.GetLeftPart(UriPartial.Path));
            suite.Check(!await Reachable(browser, back), $"{kind}: nothing listens on this PC afterwards");
            suite.Check(!tokens.ToString().Contains("first", StringComparison.Ordinal) && !tokens.ToString().Contains("lasting", StringComparison.Ordinal), $"{kind}: the tokens don't show in a log");
        }
    }
    static async Task<bool> Reachable(HttpClient browser, string address) { try { await browser.GetAsync(address); return true; } catch (HttpRequestException) { return false; } }

    static async Task RefusalsAsync(Suite suite)
    {
        var clock = new Moving(); using var browser = new HttpClient();
        async Task<MailException> Page(string query, MailService kind = MailService.Microsoft, Func<Dictionary<string, string>, (int, object)>? trade = null)
        {
            using var page = new BrowserSignIn(kind, kind == MailService.Microsoft ? Company : Public, clock, new Service(trade ?? (_ => (500, "{}"))));
            try { await page.RunAsync(null, to => _ = browser.GetAsync($"{Asked(to)["redirect_uri"]}/?{query}&state={Asked(to)["state"]}"), default); return new(MailError.Invalid, "It went through"); } catch (MailException ex) { return ex; }
        }
        var no = await Page("error=access_denied"); suite.Check(no.Error == MailError.AccessDenied && no.Message.Contains("cancelled", StringComparison.Ordinal), "closing the question on the page is told as that", no.Message);
        no = await Page("error=access_denied&error_description=" + Uri.EscapeDataString("AADSTS90094: The grant requires admin permission. Trace 0000 for sara@cove.example")); suite.Check(no.Message.Contains("organisation has to approve", StringComparison.Ordinal) && !no.Message.Contains("AADSTS", StringComparison.Ordinal) && !no.Message.Contains("sara", StringComparison.Ordinal), "a missing approval says who can help, without codes", no.Message);
        no = await Page("code=x", trade: _ => (400, new { error = "unauthorized_client", error_description = "AADSTS700016: Application not found" })); suite.Check(no.Error == MailError.Invalid && no.Message.Contains("registration", StringComparison.Ordinal), "a wrong registration is named", no.Message);
        no = await Page("code=x", trade: _ => (401, new { error = "invalid_client", error_description = "AADSTS7000218: The request body must contain client_secret" })); suite.Check(no.Message.Contains("Mobile and desktop applications", StringComparison.Ordinal) || no.Message.Contains("registration", StringComparison.Ordinal), "a registration of the wrong kind too", no.Message);
        suite.Equal(MailError.Offline, (await Page("code=x", trade: _ => (503, "{}"))).Error, "a busy service is not a wrong sign-in");
        suite.Equal(MailError.Offline, (await Page("code=x", trade: _ => (200, "<html>hotel login"))).Error, "nor is a network that answers for the service");
        no = await Page("code=x", trade: _ => (200, new { access_token = "a", id_token = Token(new { nonce = "another" }) })); suite.Check(no.Error == MailError.Rejected, "an answer to another question is refused", no.Message);
        no = await Page("code=x", MailService.Google, _ => (200, new { access_token = "a", refresh_token = "b", scope = "openid email" })); suite.Check(no.Error == MailError.AccessDenied && no.Message.Contains("ticked", StringComparison.Ordinal), "Gmail left out on Google's page is told", no.Message);
        no = await Page("error=client_user_mismatch", MailService.Google); suite.Check(no.Error == MailError.AccessDenied && no.Message.Contains("another Google account", StringComparison.Ordinal), "a Google registration for one account says so to every other", no.Message);
        using (var weekly = new BrowserSignIn(MailService.Google, Public, clock, new Service(_ => (400, new { error = "invalid_grant", error_description = "Token has been expired or revoked." })))) { no = null!; try { await weekly.RenewAsync("lasting", default); } catch (MailException ex) { no = ex; } suite.Check(no is { Error: MailError.SignInRequired, Message: "Google asks you to sign in again." }, "a sign-in that Google ended after its week asks for a new one in plain words"); }
        using var stop = new CancellationTokenSource(); using var waiting = new BrowserSignIn(MailService.Microsoft, Company, clock, new Service(_ => (500, "{}"))); var run = waiting.RunAsync(null, _ => { }, stop.Token); stop.CancelAfter(50); bool stopped = false; try { await run; } catch (OperationCanceledException) { stopped = true; } suite.Check(stopped, "the user can give up waiting");
    }

    static async Task KeyAsync(Suite suite)
    {
        string profile = suite.Folder("sign-in-key"); var clock = new Moving(); var book = new AccountBook(profile); var registrations = new Registrations(profile, suite.Folder("sign-in-program")); registrations.Save(MailService.Microsoft, Company);
        var account = new MailAccount(AccountBook.NewId(), MailService.Microsoft, "sara@cove.example", "Sara Example", "sara@cove.example", true) { Client = Company.Client };
        book.Keep(account, new("first", "lasting-0", clock.Now.AddHours(1), account.Address, account.Name), null);
        int n = 0; Func<(int, object)>? wrong = null;
        var service = new Service(form => wrong?.Invoke() ?? (form["refresh_token"] == "lasting-" + n ? (200, new { access_token = "token-" + ++n, refresh_token = "lasting-" + n, expires_in = 3600 }) : (400, (object)new { error = "invalid_grant" })));
        using (var key = new AccountKey(account, book, registrations, clock, service))
        {
            var many = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => key.GetAsync(false, default))));
            suite.Check(service.Asked.Count == 1 && many.All(c => c is { Secret: "token-1", Token: true, User: "sara@cove.example" }), "twenty requests at once renew the sign-in once", service.Asked.Count.ToString());
            await key.GetAsync(false, default); clock.Now += TimeSpan.FromMinutes(50); await key.GetAsync(false, default); suite.Equal(1, service.Asked.Count, "a token is used for as long as it lasts");
            clock.Now += TimeSpan.FromMinutes(6); suite.Equal("token-2", (await key.GetAsync(false, default)).Secret, "and renewed before it runs out");
            suite.Equal("token-3", (await key.GetAsync(true, default)).Secret, "or when the service doesn't take it any more");
            suite.Check(service.Asked.All(a => a.To.Host == "login.microsoftonline.com" && !a.Form.ContainsKey("client_secret")), "it is only ever shown to the sign-in service");
            wrong = () => (503, "{}"); clock.Now += TimeSpan.FromHours(2); var ex = await Fails(() => key.GetAsync(false, default)); suite.Equal(MailError.Offline, ex?.Error, "a service that is down doesn't sign anybody out"); wrong = null;
            suite.Equal("token-4", (await key.GetAsync(false, default)).Secret, "it goes on when the service is back");
        }
        using (var later = new AccountKey(account, new AccountBook(profile), registrations, clock, service))
        {
            suite.Equal("token-5", (await later.GetAsync(false, default)).Secret, "after a restart the newest lasting token is the one on file");
            int asked = service.Asked.Count; clock.Now += TimeSpan.FromMinutes(51); var soon = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => later.GetAsync(false, default)));
            suite.Check(soon.All(c => c.Secret == "token-5"), "shortly before its end nobody waits for the next one"); await suite.Until(() => service.Asked.Count > asked, "the renewal ahead of time");
            await suite.Until(() => later.GetAsync(false, default).GetAwaiter().GetResult().Secret == "token-6", "the new token"); suite.Equal(asked + 1, service.Asked.Count, "which is fetched meanwhile, and once");
            clock.Now += TimeSpan.FromMinutes(51); wrong = () => (503, "{}"); suite.Equal("token-6", (await later.GetAsync(false, default)).Secret, "a service that is down then troubles nobody while the old one lasts"); await suite.Until(() => service.Asked.Count > asked + 1, "the try"); wrong = null;
            clock.Now += TimeSpan.FromMinutes(2); await suite.Until(() => later.GetAsync(false, default).GetAwaiter().GetResult().Secret == "token-7", "the next try");
        }
        using (var taken = new AccountKey(account, book, registrations, clock, new Service(_ => (400, new { error = "invalid_grant", error_description = "AADSTS50173: The provided grant has expired" }))))
        {
            var ex = await Fails(() => taken.GetAsync(false, default)); suite.Check(ex?.Error == MailError.SignInRequired, "a sign-in that was withdrawn asks for a new one", ex?.Message);
            taken.Renewed(account, new("again", "lasting-9", clock.Now.AddHours(1), null, null)); suite.Equal("again", (await taken.GetAsync(false, default)).Secret, "and goes on with it at once");
        }
        registrations.Save(MailService.Microsoft, Company with { Client = "99999999-2222-3333-4444-555555555555" });
        using (var other = new AccountKey(account, book, registrations, clock, service)) { int before = service.Asked.Count; suite.Check((await Fails(() => other.GetAsync(false, default)))?.Error == MailError.SignInRequired && service.Asked.Count == before, "a sign-in of another registration is never shown to this one"); }

        var plain = new MailAccount(AccountBook.NewId(), MailService.Google, "sara@gmail.com", "Sara", "sara@gmail.com", false); book.Keep(plain, null, "abcd efgh");
        using (var key = new AccountKey(plain, book, registrations, clock))
        {
            suite.Check(await key.GetAsync(false, default) is { Secret: "abcd efgh", Token: false }, "a password is given as it was kept");
            suite.Check((await key.GetAsync(true, default)).Secret == "abcd efgh" && (await Fails(() => key.GetAsync(true, default)))?.Error == MailError.SignInRequired, "refused twice within minutes it isn't tried again, so the account isn't locked");
            clock.Now += TimeSpan.FromHours(1); suite.Equal("abcd efgh", (await key.GetAsync(true, default)).Secret, "a single refusal hours later is not held against it");
            // From the app password to Google's own page and back, while the mailbox stays open.
            registrations.Save(MailService.Google, Public); var paged = plain with { Browser = true, Client = Public.Client }; var signedIn = new Tokens("page-1", "lasting", clock.Now.AddHours(1), null, null);
            using var changed = new AccountKey(plain, book, registrations, clock, new Service(_ => (200, new { access_token = "page-2", expires_in = 3600 })));
            book.Keep(paged, signedIn, null); changed.Renewed(paged, signedIn); suite.Check(await changed.GetAsync(false, default) is { Secret: "page-1", Token: true }, "an open mailbox takes over a sign-in on Google's page");
            clock.Now += TimeSpan.FromHours(2); suite.Check(await changed.GetAsync(false, default) is { Secret: "page-2", Token: true }, "and renews it later like any other");
            book.Keep(plain, null, "efgh abcd"); changed.Renewed(plain, null); suite.Check(await changed.GetAsync(false, default) is { Secret: "efgh abcd", Token: false }, "and goes back to an app password the same way");
        }
        static async Task<MailException?> Fails(Func<Task> run) { try { await run(); return null; } catch (MailException ex) { return ex; } }
    }

    static void Books(Suite suite)
    {
        string profile = suite.Folder("sign-in-book"); var book = new AccountBook(profile); const string Password = "horse battery staple";
        var one = new MailAccount(AccountBook.NewId(), MailService.Other, "mira@studio.example", "Mira", "mira", false) { Incoming = new("imap.studio.example", 993, Security.Tls), Outgoing = new("smtp.studio.example", 587, Security.StartTls), Also = [new("Desk", "desk@studio.example")] };
        book.Keep(one, null, Password); var again = new AccountBook(profile);
        suite.Check(again.All.Single() is var read && read with { Also = one.Also } == one && read.Also.SequenceEqual(one.Also) && again.ByAddress("MIRA@studio.example") != null, "an account is there again after a restart");
        suite.Equal("mira@studio.example,desk@studio.example", string.Join(",", one.Mailbox.Identities.Select(i => i.Address.Address)), "it can write from its other addresses");
        string all = string.Join("\n", Directory.GetFiles(profile, "*", SearchOption.AllDirectories).Select(f => Encoding.Latin1.GetString(File.ReadAllBytes(f)) + Encoding.Unicode.GetString(File.ReadAllBytes(f))));
        suite.Check(!all.Contains("battery", StringComparison.Ordinal) && again.Vault.Load(one.Id)!.Password == Password, "the password is on this PC only in encrypted form");
        var two = one with { Id = AccountBook.NewId(), Address = "omar@studio.example" }; book.Keep(two, null, "other"); File.Copy(Path.Combine(profile, "accounts", one.Id + ".key"), Path.Combine(profile, "accounts", two.Id + ".key"), true);
        suite.Check(book.Vault.Load(two.Id) == null, "one account's secret is of no use to another");
        Directory.CreateDirectory(Path.Combine(book.FolderOf(one.Id), "drafts")); File.WriteAllText(Path.Combine(book.FolderOf(one.Id), "drafts", "a.txt"), "x"); book.Remove(one.Id);
        suite.Check(new AccountBook(profile).All.Single().Id == two.Id && !book.Vault.Has(one.Id) && !Directory.Exists(book.FolderOf(one.Id)), "a removed account leaves nothing behind, and the others stay");
        bool kept = false; try { book.FolderOf("..\\practice"); } catch (ArgumentException) { kept = true; } suite.Check(kept, "an id can't lead out of the folder");
        string list = Path.Combine(profile, "accounts", "accounts.json"); File.WriteAllText(list, "[{ half"); var hurt = new AccountBook(profile); bool empty = hurt.All.Count == 0 && hurt.Damaged; hurt.Keep(one, null, "x");
        suite.Check(empty && hurt.All.Single().Id == one.Id && !hurt.Damaged && File.ReadAllText(list + ".unreadable") == "[{ half", "a damaged list is said to be damaged, and when an account is added again it is put aside, not written over");
        MailException? hour = null; try { new AccountBook(suite.Folder("sign-in-hour")).Keep(one with { Browser = true }, new("a", null, default, null, null), null); } catch (MailException ex) { hour = ex; } suite.Check(hour != null, "a sign-in that can't last isn't kept as if it could", hour?.Message);

        var program = suite.Folder("sign-in-shipped"); File.WriteAllText(Path.Combine(program, "sign-in.json"), JsonSerializer.Serialize(new { microsoft = new { client = Company.Client, tenant = "common" } })); string mine = suite.Folder("sign-in-own"); var r = new Registrations(mine, program);
        suite.Check(r.For(MailService.Microsoft)?.Tenant == "common" && !r.Own(MailService.Microsoft) && r.For(MailService.Google) == null, "a published Correspo brings its registration along");
        r.Save(MailService.Microsoft, Company); suite.Check(r.For(MailService.Microsoft)?.Tenant == "cove.example" && r.Own(MailService.Microsoft), "a company's own one comes first"); r.Save(MailService.Microsoft, null); suite.Equal("common", r.For(MailService.Microsoft)?.Tenant, "and can be taken back");
        suite.Check(Registrations.Problem(MailService.Microsoft, new("1234")) != null && Registrations.Problem(MailService.Microsoft, Company with { Tenant = "x y" }) != null && Registrations.Problem(MailService.Google, new("abc", "s")) != null && Registrations.Problem(MailService.Google, Public with { Secret = " " }) != null && Registrations.Problem(MailService.Google, Public) == null, "half an ID is noticed before anything is asked");
        suite.Check(KnownServices.For("Sara@Gmail.com") == KnownServices.Gmail && KnownServices.For("a@outlook.com") == KnownServices.OutlookCom && KnownServices.For("a@cove.example") == null && KnownServices.For("gmail.com") == null, "an address says which service it is with only when that is certain");
        suite.Check(MailServices.Servers("a@gmail.com", MailService.Google) is { Incoming: { Host: "imap.gmail.com", Port: 993 }, Outgoing: { Host: "smtp.gmail.com", Port: 465, Security: Security.Tls } } && MailServices.Servers("a@cove.example", MailService.Other) is { Incoming.Host: "imap.cove.example", Outgoing: { Port: 587, Security: Security.StartTls } }, "and brings the servers to try, all of them encrypted");
    }

    static void Services(Suite suite)
    {
        var all = KnownServices.All; string Name(string address) => KnownServices.For(address)?.Id ?? "nobody"; string Pair(string address, string? place = null) => (KnownServices.For(address) ?? all.Single(s => s.Id == "zoho")).Servers(address, place) is var (i, o) ? $"{i.Host}:{i.Port} {o.Host}:{o.Port}" : "";
        suite.Equal("outlook.com outlook.com yahoo yahoo icloud proton aol gmx gmx.net mail.com yandex tuta microsoft365", string.Join(" ", new[] { "a@hotmail.co.uk", "a@live.nl", "a@yahoo.co.uk", "a@ymail.com", "a@me.com", "a@pm.me", "a@aim.com", "a@gmx.com", "a@gmx.de", "a@usa.com", "a@ya.ru", "a@keemail.me", "a@cove.onmicrosoft.com" }.Select(Name)), "every service is known by its own domains");
        suite.Equal("nobody nobody nobody nobody nobody", string.Join(" ", new[] { "a@yahoo.co.jp", "a@notgmail.com", "a@mail.gmail.com", "a@onmicrosoft.com", "a@b@gmail.com" }.Select(Name)), "and by nothing that only looks like them");
        var twice = all.SelectMany(s => s.Domains).GroupBy(d => d).Where(g => g.Count() > 1).Select(g => g.Key).ToArray(); suite.Check(twice.Length == 0 && all.Select(s => s.Id).Distinct().Count() == all.Count, "no domain belongs to two services", string.Join(" ", twice));
        var links = all.SelectMany(s => s.Steps.Append(s.More)).Where(s => s?.Link != null).Select(s => s!).ToArray(); suite.Check(links.Length > 14 && links.All(l => Uri.TryCreate(l.Link, UriKind.Absolute, out var u) && u.Scheme == "https" && l.Label is { Length: > 0 }), "every page of a service opens over an encrypted connection");
        var mail = all.Where(s => s.Kind != MailService.Microsoft && s.Closed == null).ToArray(); suite.Check(mail.All(s => s is { Incoming: { Security: not Security.None }, Outgoing: { Security: not Security.None }, Lead.Length: > 0 }), "every service has two servers, both encrypted, and says how it lets Correspo in"); suite.Check(mail.Where(s => s.Wrong == null).Select(s => s.Id).SequenceEqual(["posteo"]), "and what to do when it doesn't");
        suite.Equal("imap.gmx.com:993 mail.gmx.com:587 | imap.gmx.net:993 mail.gmx.net:587", Pair("a@gmx.com") + " | " + Pair("a@gmx.ch"), "GMX has two families of servers");
        suite.Equal("imap.zoho.com:993 smtp.zoho.com:465 | imappro.zoho.eu:993 smtppro.zoho.eu:465 | imap.zoho.jp:993 smtp.zoho.jp:465", string.Join(" | ", Pair("a@zohomail.com"), Pair("a@cove.example", "zoho.eu"), Pair("a@cove.example", "zoho.jp")), "Zoho has them by place, and for companies apart");
        var cloud = KnownServices.For("sara@icloud.com")!; suite.Check(cloud.Login("sara@icloud.com") == "sara" && cloud.Servers("sara@icloud.com") is { Incoming.User: null, Outgoing.User: "sara@icloud.com" }, "iCloud's incoming server wants the name alone, and its outgoing one the whole address"); suite.Equal("a@cove.example", all.Single(s => s.Id == "yandex").Login("a@cove.example"), "an own domain signs in with its whole address");
        suite.Check(KnownServices.Proton is { Incoming: { Host: "127.0.0.1", Port: 1143 }, Outgoing: { Host: "127.0.0.1", Port: 1025 } }, "Proton Mail is reached through Bridge on this PC");
        MailAccount Old(MailService kind, string address, string? server = null) => new(AccountBook.NewId(), kind, address, "", address, false) { Incoming = server == null ? null : new(server, 993, Security.Tls) };
        suite.Equal("gmail outlook.com microsoft365 yahoo icloud none none", string.Join(" ", new[] { Old(MailService.Google, "a@cove.example"), Old(MailService.Microsoft, "a@live.com"), Old(MailService.Microsoft, "a@cove.example"), Old(MailService.Other, "a@yahoo.fr"), Old(MailService.Other, "a@cove.example", "imap.mail.me.com"), Old(MailService.Other, "a@cove.example", "127.0.0.1"), Old(MailService.Other, "a@hotmail.com", "imap.cove.example") }.Select(a => KnownServices.Of(a)?.Id ?? "none")), "accounts from before are recognised too");
    }

    /// <summary>Outlook.com and Hotmail: Microsoft's page for private accounts, with a registration of their own.</summary>
    static async Task PrivateAsync(Suite suite)
    {
        var clock = new Moving(); string profile = suite.Folder("sign-in-private"); var r = new Registrations(profile, suite.Folder("sign-in-private-program")); var mine = new Registration("22222222-2222-3333-4444-555555555555");
        r.Save(MailService.Microsoft, Company); suite.Check(r.For(MailService.Microsoft, true) == null, "a company's registration isn't used for private accounts");
        r.Save(MailService.Microsoft, mine, true); suite.Check(r.For(MailService.Microsoft, true) is { Tenant: "consumers" } own && own.Client == mine.Client && r.For(MailService.Microsoft)?.Client == Company.Client && r.Own(MailService.Microsoft, true), "they have one of their own beside it");
        r.Save(MailService.Microsoft, null, true); r.Save(MailService.Microsoft, Company with { Tenant = "common" }); suite.Check(r.For(MailService.Microsoft, true) is { Tenant: "consumers" } open && open.Client == Company.Client, "a registration that is open to all serves both"); r.Save(MailService.Microsoft, Company); r.Save(MailService.Microsoft, mine, true); var client = r.For(MailService.Microsoft, true)!;
        Dictionary<string, string> asked = []; Uri? page = null; using var browser = new HttpClient();
        async Task<MailException?> Ask(Registration by, string query) { using var sign = new BrowserSignIn(MailService.Microsoft, by, clock, new Service(_ => (500, "{}"))); try { await sign.RunAsync(null, to => { page = to; asked = Asked(to); _ = browser.GetAsync($"{asked["redirect_uri"]}/?{query}&state={asked["state"]}"); }, default); return null; } catch (MailException ex) { return ex; } }
        var no = await Ask(client, "error=unauthorized_client&error_description=" + Uri.EscapeDataString("The client does not exist or is not enabled for consumers.")); suite.Check(page!.AbsolutePath == "/consumers/oauth2/v2.0/authorize" && asked["scope"].Contains("graph.microsoft.com/Mail.ReadWrite") && !asked["scope"].Contains("Shared") && !asked["scope"].Contains("ReadBasic"), "a private account is asked on its own page, and for nothing that only companies have", asked["scope"]);
        suite.Check(no?.Message.Contains("Personal accounts only", StringComparison.Ordinal) == true, "a registration that isn't open to private accounts is explained", no?.Message);
        no = await Ask(Company, "error=access_denied&error_description=" + Uri.EscapeDataString("AADSTS50020: User account from identity provider 'live.com' does not exist in tenant")); suite.Check(no?.Message.Contains("choose Outlook.com", StringComparison.Ordinal) == true && !no.Message.Contains("live.com"), "a private account at a company's registration is sent to the right place", no?.Message);
        var book = new AccountBook(profile); var account = new MailAccount(AccountBook.NewId(), MailService.Microsoft, "sara@outlook.com", "Sara", "sara@outlook.com", true) { Client = client.Client, Brand = KnownServices.OutlookCom.Id }; book.Keep(account, new("first", "lasting", clock.Now, null, null), null);
        var service = new Service(_ => (200, new { access_token = "second", expires_in = 3600 })); using var key = new AccountKey(book.All.Single(), book, r, clock, service); suite.Check((await key.GetAsync(false, default)).Secret == "second" && service.Asked is [{ To.AbsolutePath: "/consumers/oauth2/v2.0/token" }], "its sign-in is renewed there, after a restart too");
    }
}
