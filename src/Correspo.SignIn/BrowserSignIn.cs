using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Correspo.SignIn;

/// <summary>What the service gave after a sign-in.</summary>
public sealed record Tokens(string Access, string? Refresh, DateTimeOffset Expires, string? Address, string? Name)
{
    public override string ToString() => "tokens";
}

/// <summary>
/// Signing in on the service's own page, in the user's own browser (RFC 8252 with PKCE). Correspo never sees the password: the page hands a one-time code to this PC, and only the program that asked can use it.
/// </summary>
public sealed class BrowserSignIn : IDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);
    /// <summary>Everything Correspo does in a Microsoft 365 mailbox, and nothing beyond the person who signs in and what is shared with them.</summary>
    public static readonly string[] MicrosoftScopes = ["User.Read", "User.ReadBasic.All", "People.Read", "Contacts.ReadWrite", "Mail.ReadWrite", "Mail.Send", "Mail.Send.Shared", "MailboxSettings.ReadWrite", "Calendars.ReadWrite"];
    /// <summary>What only work and school accounts have: a company directory and mailboxes shared by colleagues. A private account isn't asked for it.</summary>
    static readonly string[] companyOnly = ["User.ReadBasic.All", "Mail.Send.Shared"];
    readonly MailService service; readonly Registration client; readonly TimeProvider clock; readonly HttpClient http;
    readonly Uri page, exchange; readonly string scope, name; readonly bool personal;

    public BrowserSignIn(MailService service, Registration client, TimeProvider clock, HttpMessageHandler? handler = null)
    {
        (this.service, this.client, this.clock) = (service, client, clock);
        string tenant = string.IsNullOrWhiteSpace(client.Tenant) ? "common" : client.Tenant.Trim(); personal = tenant == Registration.Private;
        (page, exchange, scope, name) = service switch
        {
            MailService.Microsoft => (new Uri($"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize"), new Uri($"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token"),
                "openid profile email offline_access " + string.Join(' ', MicrosoftScopes.Where(s => !personal || !companyOnly.Contains(s)).Select(s => "https://graph.microsoft.com/" + s)), "Microsoft"),
            MailService.Google => (new Uri("https://accounts.google.com/o/oauth2/v2/auth"), new Uri("https://oauth2.googleapis.com/token"), "openid email profile https://mail.google.com/", "Google"),
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Correspo");
    }

    /// <summary>Opens the page and waits for the person to finish there.</summary>
    /// <param name="hint">The address to fill in on the page, when it is known.</param>
    /// <param name="open">Shows a web address in the user's browser.</param>
    public async Task<Tokens> RunAsync(string? hint, Action<Uri> open, CancellationToken cancel)
    {
        string verifier = Random(), state = Random(), nonce = Random();
        using var door = new TcpListener(IPAddress.Loopback, 0); door.Start(4);
        int port = ((IPEndPoint)door.LocalEndpoint).Port;
        // Browsers look for "localhost" at the newer kind of address first, and Windows lets them wait two seconds when nobody is there.
        using var newer = new TcpListener(IPAddress.IPv6Loopback, port); bool both = Socket.OSSupportsIPv6;
        if (both) try { newer.Start(4); } catch (SocketException) { both = false; }
        // Microsoft accepts any port only for the name, Google asks for the number.
        string back = service == MailService.Microsoft ? $"http://localhost:{port}" : $"http://127.0.0.1:{port}";
        var ask = new Dictionary<string, string>
        {
            ["client_id"] = client.Client, ["response_type"] = "code", ["redirect_uri"] = back, ["scope"] = scope, ["state"] = state, ["nonce"] = nonce,
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), ["code_challenge_method"] = "S256"
        };
        if (!string.IsNullOrWhiteSpace(hint)) ask["login_hint"] = hint.Trim();
        // Without this Google gives no lasting sign-in the second time.
        if (service == MailService.Google) { ask["access_type"] = "offline"; ask["prompt"] = "consent"; } else ask["prompt"] = "select_account";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel); limit.CancelAfter(Patience);
        try
        {
            open(new Uri(page + "?" + Form(ask)));
            string code = await CodeAsync(both ? [door, newer] : [door], state, limit.Token).ConfigureAwait(false);
            return await TradeAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = back, ["code_verifier"] = verifier }, nonce, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new MailException(MailError.Timeout, "The sign-in page was open for ten minutes without an answer. Start again when you are ready."); }
        finally { door.Stop(); newer.Stop(); }
    }

    /// <summary>A fresh token from a kept sign-in.</summary>
    public Task<Tokens> RenewAsync(string refresh, CancellationToken cancel) => TradeAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh }, null, cancel);

    async Task<string> CodeAsync(TcpListener[] doors, string state, CancellationToken cancel)
    {
        var knocks = doors.Select(d => d.AcceptTcpClientAsync(cancel).AsTask()).ToArray();
        try
        {
            while (true)
            {
                var knock = await Task.WhenAny(knocks).ConfigureAwait(false); using var visitor = await knock.ConfigureAwait(false);
                int at = Array.IndexOf(knocks, knock); knocks[at] = doors[at].AcceptTcpClientAsync(cancel).AsTask();
                Dictionary<string, string>? said = null;
                try
                {
                    using var brief = CancellationTokenSource.CreateLinkedTokenSource(cancel); brief.CancelAfter(TimeSpan.FromSeconds(10));
                    var stream = visitor.GetStream(); said = Query(await LineAsync(stream, brief.Token).ConfigureAwait(false));
                    // Any page and any program on this PC can knock here. Only the answer to this very question counts.
                    bool mine = said != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(said.GetValueOrDefault("state", "")), Encoding.UTF8.GetBytes(state));
                    if (!mine) said = null;
                    await AnswerAsync(stream, mine ? 200 : 404, !mine ? "Nothing here" : said!.ContainsKey("code") ? "You are signed in" : "Sign-in was not finished", !mine ? "This address belongs to Correspo while it waits for a sign-in."
                        : said!.ContainsKey("code") ? "You can close this tab and go back to Correspo." : "Go back to Correspo to see what to do next.", brief.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !cancel.IsCancellationRequested) { }
                if (said == null) continue;
                if (said.GetValueOrDefault("code") is { Length: > 0 } code) return code;
                throw Refused(said.GetValueOrDefault("error", ""), said.GetValueOrDefault("error_description", ""));
            }
        }
        finally { foreach (var knock in knocks) _ = LeaveAsync(knock); }
    }
    /// <summary>Nobody is expected at this door any more. Closing it ends the wait, and whoever slipped in at the last moment is sent away.</summary>
    static async Task LeaveAsync(Task<TcpClient> knock)
    {
        try { (await knock.ConfigureAwait(false)).Dispose(); }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
    }
    static async Task<string> LineAsync(NetworkStream stream, CancellationToken cancel)
    {
        var bytes = new byte[16 << 10]; int n = 0;
        while (n < bytes.Length)
        {
            int more = await stream.ReadAsync(bytes.AsMemory(n), cancel).ConfigureAwait(false);
            if (more == 0) break;
            n += more;
            // The whole head is taken, so that the browser isn't cut off while it still speaks.
            if (bytes.AsSpan(0, n).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        string head = Encoding.ASCII.GetString(bytes, 0, n); int end = head.IndexOf('\r'); return end < 0 ? "" : head[..end];
    }
    static Dictionary<string, string>? Query(string line)
    {
        var parts = line.Split(' ');
        if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/?", StringComparison.Ordinal)) return null;
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in parts[1][2..].Split('&')) { int eq = pair.IndexOf('='); if (eq > 0) found.TryAdd(Clear(pair[..eq]), Clear(pair[(eq + 1)..])); }
        return found;
        static string Clear(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    }
    static async Task AnswerAsync(NetworkStream stream, int status, string title, string text, CancellationToken cancel)
    {
        var body = Encoding.UTF8.GetBytes($$"""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>{{title}}</title><style>
            :root{color-scheme:light dark}body{margin:0;min-height:100vh;display:grid;place-items:center;font:16px/1.5 "Segoe UI",sans-serif;background:light-dark(#f7f7f7,#1c1c1c);color:light-dark(#1b1b1b,#f2f2f2)}
            main{padding:40px 48px;max-width:26em}h1{font-size:28px;line-height:1.25;font-weight:600;margin:0 0 8px}p{margin:0;color:light-dark(#595959,#b8b8b8)}</style></head><body><main><h1>{{title}}</h1><p>{{text}}</p></main></body></html>
            """);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, cancel).ConfigureAwait(false); await stream.WriteAsync(body, cancel).ConfigureAwait(false); await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    async Task<Tokens> TradeAsync(Dictionary<string, string> form, string? nonce, CancellationToken cancel)
    {
        form["client_id"] = client.Client; if (service == MailService.Google && client.Secret != null) form["client_secret"] = client.Secret;
        if (service == MailService.Microsoft) form["scope"] = scope;
        JsonElement said; int status;
        try
        {
            using var answer = await http.PostAsync(exchange, new FormUrlEncodedContent(form), cancel).ConfigureAwait(false); status = (int)answer.StatusCode;
            using var parsed = JsonDocument.Parse(await answer.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false)); said = parsed.RootElement.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is OperationCanceledException && !cancel.IsCancellationRequested) { throw new MailException(MailError.Offline, $"{name}'s sign-in service can't be reached.", ex); }
        if (status is >= 500 or 429) throw new MailException(MailError.Offline, $"{name}'s sign-in service is busy.");
        string? Text(JsonElement at, string key) => at.ValueKind == JsonValueKind.Object && at.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (status != 200) throw Refused(Text(said, "error") ?? "", Text(said, "error_description") ?? "");
        if (Text(said, "access_token") is not { Length: > 0 } access) throw new MailException(MailError.Rejected, $"{name} answered the sign-in with something Correspo can't read.");
        int seconds = said.TryGetProperty("expires_in", out var life) && life.TryGetInt32(out int s) ? s : 3600;
        // It came straight from the service over an encrypted connection, so its signature needs no second check.
        var about = Claims(Text(said, "id_token"));
        if (nonce != null && about.ValueKind == JsonValueKind.Object && Text(about, "nonce") != nonce) throw new MailException(MailError.Rejected, "The answer belongs to another sign-in. Please start again.");
        // A person may take permissions away on the page. Without the mailbox there is nothing to open.
        if (service == MailService.Google && Text(said, "scope") is { } given && !given.Split(' ').Contains("https://mail.google.com/")) throw new MailException(MailError.AccessDenied, "Google signed you in without access to Gmail. Start again and leave the box for Gmail ticked.");
        return new(access, Text(said, "refresh_token"), clock.GetUtcNow().AddSeconds(seconds), Text(about, "email") ?? Text(about, "preferred_username"), Text(about, "name"));
    }
    static JsonElement Claims(string? token)
    {
        if (token?.Split('.') is not [_, var middle, _]) return default;
        try { using var parsed = JsonDocument.Parse(Base64Url.DecodeFromChars(middle)); return parsed.RootElement.Clone(); } catch (Exception ex) when (ex is FormatException or JsonException) { return default; }
    }

    /// <summary>The service's reason in words a person can act on. Its own text names ids and never reaches the screen.</summary>
    MailException Refused(string error, string words)
    {
        bool Has(params string[] codes) => codes.Any(c => words.Contains("AADSTS" + c, StringComparison.Ordinal));
        if (Has("90094", "90095", "90093", "65001")) return new(MailError.AccessDenied, "Your organisation has to approve Correspo first. Ask the person who looks after Microsoft 365 there.");
        if (Has("50020")) return new(MailError.AccessDenied, "This is a private Microsoft account, and the registration here is for one company. Go back and choose Outlook.com.");
        if (personal && error == "unauthorized_client") return new(MailError.Invalid, "Microsoft doesn't know Correspo's registration, or it isn't open to private accounts. Check the ID, and that its account type is “Personal accounts only”.");
        if (Has("700016", "90002", "50194") || error is "unauthorized_client" or "invalid_client") return new(MailError.Invalid, $"{name} doesn't know Correspo's registration, or it isn't open to this account. Check its two IDs.");
        if (Has("50011", "7000218", "700025") || error == "redirect_uri_mismatch") return new(MailError.Invalid, "The registration isn't set up for a desktop app yet. Add the platform “Mobile and desktop applications” with http://localhost.");
        return error switch
        {
            "client_user_mismatch" => new(MailError.AccessDenied, "This Google registration belongs to another Google account. Sign in with the account that made it, or use an app password for this one."),
            "access_denied" => new(MailError.AccessDenied, $"The sign-in was cancelled on {name}'s page, or access was refused there."),
            "invalid_grant" or "interaction_required" or "login_required" or "consent_required" => new(MailError.SignInRequired, $"{name} asks you to sign in again."),
            "temporarily_unavailable" or "server_error" => new(MailError.Offline, $"{name}'s sign-in service is busy."),
            _ => new(MailError.Rejected, $"{name} refused the sign-in.")
        };
    }

    static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    static string Form(Dictionary<string, string> values) => string.Join('&', values.Select(v => v.Key + "=" + Uri.EscapeDataString(v.Value)));
    public void Dispose() => http.Dispose();
}
