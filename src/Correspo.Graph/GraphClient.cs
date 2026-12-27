using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Correspo.Graph;

/// <param name="Lost">The request may have reached Microsoft although no answer came back.</param>
internal sealed class GraphException(MailError error, string message, int status = 0, string code = "", bool lost = false, Exception? inner = null, bool unknown = false) : Exception(message, inner)
{
    public MailError Error { get; } = error;
    public int Status { get; } = status;
    public string Code { get; } = code;
    public bool Lost { get; } = lost;
    /// <summary>Microsoft doesn't know this kind of request, which says nothing about what it was for.</summary>
    public bool Unknown { get; } = unknown;
    public MailException Told() => new(Error, Message, this);
}

/// <summary>
/// The only place that talks to Microsoft Graph. It adds the sign-in, keeps to four requests at a time, waits when Microsoft asks for it, and turns every refusal into one sentence.
/// Reading is repeated after a lost answer. Changing isn't, because the caller has to find out first what happened.
/// </summary>
internal sealed class GraphClient : IDisposable
{
    public static readonly Uri Service = new("https://graph.microsoft.com/v1.0/");
    /// <summary>Ids that stay the same when a message is moved or sent. Every request that names or returns a message carries this.</summary>
    public const string LastingIds = "IdType=\"ImmutableId\"";
    const int AtOnce = 4, Attempts = 4;
    /// <summary>A longer wait than the first is told instead of kept. The second is how long an answer may stay silent, however long it is in all.</summary>
    static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2), Silence = TimeSpan.FromMinutes(2);

    readonly ICredentials who;
    readonly TimeProvider clock;
    readonly HttpClient http;
    /// <summary>One of the four places stays free for the message the user opens, so that it never queues behind a sync or a calendar.</summary>
    readonly SemaphoreSlim slots = new(AtOnce), others = new(AtOnce - 1);
    readonly Lock gate = new();
    Connection connection = Connection.Connecting;
    DateTimeOffset pause;
    Task events = Task.CompletedTask;

    /// <param name="handler">Checks pass a stand-in, so nothing leaves the PC.</param>
    public GraphClient(ICredentials who, TimeProvider clock, HttpMessageHandler? handler = null)
    {
        (this.who, this.clock) = (who, clock);
        http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(20),
            // A new connection costs several trips to Microsoft and back before the first question. So the one there is stays open and warm between two emails.
            PooledConnectionLifetime = TimeSpan.FromMinutes(30), PooledConnectionIdleTimeout = TimeSpan.FromMinutes(10), EnableMultipleHttp2Connections = true, InitialHttp2StreamWindowSize = 4 << 20,
            KeepAlivePingDelay = TimeSpan.FromSeconds(45), KeepAlivePingTimeout = TimeSpan.FromSeconds(15), KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always })
        { BaseAddress = Service, Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Correspo");
    }

    public Connection Connection { get { lock (gate) return connection; } }
    public event Action<Connection>? ConnectionChanged;
    void Become(Connection now)
    {
        lock (gate)
        {
            if (connection == now) return;
            connection = now;
            Raise(() => ConnectionChanged?.Invoke(now));
        }
    }

    /// <summary>Listeners hear what happened in its order, without a lock and never on the thread of a request, so they may call straight back.</summary>
    internal void Raise(Action notify)
    {
        lock (gate) events = events.ContinueWith(_ => notify(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public Task<JsonElement> GetAsync(string path, CancellationToken cancel, string? prefer = null) => JsonAsync(HttpMethod.Get, path, null, cancel, prefer);
    public Task<JsonElement> PostAsync(string path, JsonNode? body, CancellationToken cancel, string? prefer = null, bool opened = false) => JsonAsync(HttpMethod.Post, path, body, cancel, prefer, opened);
    public Task<JsonElement> PatchAsync(string path, JsonNode body, CancellationToken cancel, string? prefer = null) => JsonAsync(HttpMethod.Patch, path, body, cancel, prefer);
    public Task DeleteAsync(string path, CancellationToken cancel) => JsonAsync(HttpMethod.Delete, path, null, cancel);

    public async Task<JsonElement> JsonAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancel, string? prefer = null, bool opened = false)
    {
        var text = body?.ToJsonString();
        var bytes = await SendAsync(method, path, text == null ? null : () => new StringContent(text, Encoding.UTF8, "application/json"), cancel, prefer, opened: opened).ConfigureAwait(false);
        // Nothing is a proper answer to a change. To a question it would look like "there is none".
        if (bytes.Length == 0 && method != HttpMethod.Get) return default;
        try { using var parsed = JsonDocument.Parse(bytes); return parsed.RootElement.Clone(); }
        catch (JsonException ex) { throw Unreadable(method != HttpMethod.Get, ex); }
    }

    internal static GraphException Unreadable(bool lost = false, Exception? inner = null) => new(MailError.Rejected, "Microsoft 365 answered with something Correspo can't read.", lost: lost, inner: inner);

    /// <summary>Every page of a list, in order. The service names the next page itself.</summary>
    public async IAsyncEnumerable<JsonElement> PagesAsync(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel, string? prefer = null)
    {
        for (string? next = path; next != null;)
        {
            var page = await GetAsync(next, cancel, prefer).ConfigureAwait(false);
            yield return page;
            next = page.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
        }
    }

    /// <summary>Sends one request and returns the answer's bytes. Paths are relative to <see cref="Service"/>, or a link the service gave.</summary>
    /// <param name="content">Called for each attempt, because a sent body can't be sent again.</param>
    /// <param name="opened">True for what somebody is waiting for in front of the screen. It has a place of its own, and asks once even while the service wants the others to wait.</param>
    /// <param name="signed">False for an upload address, which carries its own permission and must not be shown the sign-in.</param>
    public async Task<byte[]> SendAsync(HttpMethod method, string path, Func<HttpContent>? content, CancellationToken cancel, string? prefer = null, bool signed = true, bool opened = false)
    {
        var address = Address(path, signed);
        bool renew = false, renewed = false;
        for (int attempt = 1; ; attempt++)
        {
            long begun = Stopwatch.GetTimestamp(), free = 0, signedIn = 0, answered = 0;
            if (!opened || attempt > 1) await PausedAsync(cancel).ConfigureAwait(false);
            HttpResponseMessage? answer = null; byte[] bytes;
            bool reached = false;
            if (!opened) await others.WaitAsync(cancel).ConfigureAwait(false);
            try { await slots.WaitAsync(cancel).ConfigureAwait(false); }
            catch { if (!opened) others.Release(); throw; }
            try
            {
                free = Stopwatch.GetTimestamp();
                using var request = new HttpRequestMessage(method, address) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
                if (content != null) request.Content = content();
                if (prefer != null) request.Headers.TryAddWithoutValidation("Prefer", prefer);
                if (signed) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(renew, cancel).ConfigureAwait(false));
                renew = false; signedIn = Stopwatch.GetTimestamp();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel); limit.CancelAfter(Silence);
                reached = true;
                answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                answered = Stopwatch.GetTimestamp();
                bytes = await ReadAsync(answer.Content, limit).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                answer?.Dispose();
                // Nothing was sent when the address couldn't be found or no connection was made.
                bool lost = reached && ex is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError };
                if (method == HttpMethod.Get && attempt < 2) { await Task.Delay(TimeSpan.FromSeconds(1), clock, cancel).ConfigureAwait(false); continue; }
                Become(Connection.Offline);
                throw new GraphException(MailError.Offline, "Microsoft 365 can't be reached. Correspo will try again.", lost: lost, inner: ex);
            }
            finally { slots.Release(); if (!opened) others.Release(); }
            using (answer)
            {
                int status = (int)answer.StatusCode;
                if (opened) Timed?.Invoke(string.Create(CultureInfo.InvariantCulture, $"asked {(path.EndsWith("/$value", StringComparison.Ordinal) ? path.Contains("/attachments/", StringComparison.Ordinal) ? "file" : "whole" : "text")}, {status}, HTTP {answer.Version}, waited {Ms(begun, free)}, sign-in {Ms(free, signedIn)}, answer {Ms(signedIn, answered)}, rest {Ms(answered, Stopwatch.GetTimestamp())} ms, {bytes.Length / 1024} KB"));
                if (answer.IsSuccessStatusCode) { Become(Connection.Online); return bytes; }
                var (code, words) = Problem(bytes);
                if (status == 401 && signed)
                {
                    if (!renewed) { renew = renewed = true; continue; }
                    Become(Connection.SignInRequired);
                    throw Refusal(status, code, words, method);
                }
                // "Too many requests" is a promise that this one wasn't carried out, so any kind of request may be repeated.
                if (status == 429 || status == 503 && method == HttpMethod.Get)
                {
                    var wait = answer.Headers.RetryAfter is { } after ? after.Delta ?? (after.Date - clock.GetUtcNow()) ?? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
                    Hold(wait);
                    if (attempt < Attempts) continue;
                }
                if (status is 500 or 502 or 504 && method == HttpMethod.Get && attempt < 3) { await Task.Delay(TimeSpan.FromSeconds(attempt * 2), clock, cancel).ConfigureAwait(false); continue; }
                // A gateway that can't reach the mailbox is as good as no connection. The mailbox itself failing over one request isn't.
                Become(status is 502 or 503 or 504 ? Connection.Offline : Connection.Online);
                throw Refusal(status, code, words, method);
            }
        }
    }

    static long Ms(long from, long to) => (long)Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;
    /// <summary>How long each part of a request took that somebody waited for. Figures only.</summary>
    public event Action<string>? Timed;

    async Task<string> TokenAsync(bool renew, CancellationToken cancel)
    {
        try { return (await who.GetAsync(renew, cancel).ConfigureAwait(false)).Secret; }
        catch (MailException ex)
        {
            Become(ex.Error == MailError.SignInRequired ? Connection.SignInRequired : Connection.Offline);
            throw new GraphException(ex.Error, ex.Message, inner: ex);
        }
    }

    static async Task<byte[]> ReadAsync(HttpContent content, CancellationTokenSource limit)
    {
        using var stream = await content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        // An email of twenty megabytes that grows in a stream takes three times its size on the way.
        using var all = content.Headers.ContentLength is > 0 and < 256 << 20 and var known ? new MemoryStream((int)known) : new MemoryStream();
        var part = new byte[81920];
        while (await stream.ReadAsync(part, limit.Token).ConfigureAwait(false) is > 0 and var length) { all.Write(part, 0, length); limit.CancelAfter(Silence); }
        return all.TryGetBuffer(out var whole) && whole.Offset == 0 && whole.Array!.Length == all.Length ? whole.Array : all.ToArray();
    }

    /// <summary>Holds back every request for as long as Microsoft asked.</summary>
    internal void Hold(TimeSpan wait) { lock (gate) if (clock.GetUtcNow() + wait is var until && until > pause) pause = until; }

    async Task PausedAsync(CancellationToken cancel)
    {
        while (true)
        {
            TimeSpan left; lock (gate) left = pause - clock.GetUtcNow();
            if (left <= TimeSpan.Zero) return;
            // Somebody may be waiting in front of the screen, and a sentence serves them better than silence.
            if (left > LongestWait) throw Refusal(429, "", "", HttpMethod.Get);
            await Task.Delay(left, clock, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>A link in an answer is followed only to Microsoft Graph itself, so the sign-in can't be led somewhere else.</summary>
    internal static Uri Address(string path, bool signed = true)
    {
        var address = new Uri(Service, path);
        if (address.Scheme != Uri.UriSchemeHttps || signed && (address.Host != Service.Host || address.Port != Service.Port))
            throw new GraphException(MailError.Rejected, "Microsoft 365 pointed to an address Correspo doesn't trust.");
        return address;
    }

    static (string Code, string Words) Problem(byte[] bytes)
    {
        try
        {
            using var parsed = JsonDocument.Parse(bytes);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object || !parsed.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return ("", "");
            string Said(string name) => error.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            return (Said("code"), Said("message"));
        }
        catch (JsonException) { return ("", ""); }
    }

    /// <summary>Microsoft's own words can quote addresses, so they reach the screen only where they help and never a log.</summary>
    internal static GraphException Refusal(int status, string code, string words, HttpMethod method) => status switch
    {
        400 or 404 or 405 or 501 when status is 405 or 501 || words.Contains("for the segment", StringComparison.OrdinalIgnoreCase) => new(MailError.NotSupported, "Microsoft 365 doesn't offer this to other programs.", status, code, unknown: true),
        400 or 422 => new(MailError.Invalid, "Microsoft 365 didn't accept this. " + Clip(words), status, code),
        401 => new(MailError.SignInRequired, "Microsoft 365 asks you to sign in again.", status, code),
        403 => new(MailError.AccessDenied, "Your organisation hasn't allowed Correspo to do this. An administrator can approve it.", status, code),
        404 => new(MailError.NotFound, "Microsoft 365 no longer has this. It may have been moved or deleted somewhere else.", status, code),
        409 or 412 => new(MailError.Conflict, "This was changed somewhere else at the same time. Try again.", status, code),
        410 => new(MailError.NotFound, "Microsoft 365 asks Correspo to read this folder again.", status, code),
        429 => new(MailError.Timeout, "Microsoft 365 asks Correspo to wait for a while. It will go on by itself.", status, code),
        413 => new(MailError.TooLarge, "This is too large for Microsoft 365.", status, code),
        // A server that failed while it was working may have finished the work.
        >= 500 => new(status is 502 or 503 or 504 ? MailError.Offline : MailError.Timeout, "Microsoft 365 has a problem of its own. Correspo will try again.", status, code, lost: method != HttpMethod.Get),
        _ => new(MailError.Rejected, $"Microsoft 365 refused this ({status}).", status, code)
    };
    static string Clip(string words) => words.Length > 200 ? words[..200] + "…" : words;

    public void Dispose() => http.Dispose();
}
