using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Correspo.Verify.GraphMail;

/// <summary>What happens to a request. Unsent: no connection was made. Before: it was cut off on its way and did nothing. After: it did its work and the answer was lost. A caller can't tell the last two apart.</summary>
enum Loss { None, Unsent, Before, After }
/// <param name="Done">The work was done although the status says otherwise, as a failing gateway may do.</param>
/// <param name="Say">Answers with this and success, whatever was asked.</param>
sealed record Mishap(Loss Loss = Loss.None, int Status = 0, string Code = "", int? Wait = null, bool Done = false, string? Say = null)
{
    public bool Refuses => Status > 0 && !Done;
}

/// <param name="Inner">The request was one of several in a batch.</param>
sealed record Asked(string Method, string Path, string Query, JsonNode? Body, string Text, string Prefer, bool Inner, bool Signed, string Range)
{
    public bool Is(string method, string pattern) => Method == method && Regex.IsMatch(Path, "^" + pattern + "$");
}

/// <summary>
/// A stand-in for the mail part of Microsoft Graph that lives inside the checks. It keeps what a mailbox would keep and is as strict as the service where that matters: ids that change when a message moves
/// unless lasting ones are asked for, links that expire, a sent copy that takes its time, sizes, waiting times and answers that get lost. It talks to nobody else.
/// </summary>
sealed partial class FakeGraph(TestClock clock) : HttpMessageHandler
{
    public const string UploadHost = "upload.cove.example";
    static readonly HashSet<string> hop = ["Bcc", "Resent-Bcc"];

    readonly Lock gate = new();
    int inside, last;
    public TestClock Clock => clock;
    public readonly List<Asked> Requests = [];
    /// <summary>Decides about each request, inside a batch too. The list above already holds it.</summary>
    public Func<Asked, Mishap?> Trouble = _ => null;
    /// <summary>The secret that is accepted at the moment.</summary>
    public string Secret = "first";
    public int Peak { get; private set; }
    /// <summary>Holds every request back until it is completed.</summary>
    public Task Gate = Task.CompletedTask;
    public int Inside => Volatile.Read(ref inside);
    public bool Idle => Volatile.Read(ref inside) - Volatile.Read(ref resting) == 0;
    int resting;
    /// <summary>How long the answer to a request takes. The work itself is done at once, as in a service that is busy: whoever asked doesn't know yet.</summary>
    public Func<Asked, TimeSpan> Slowness = _ => TimeSpan.Zero;
    /// <summary>Requests that went to a wrong place, showed the sign-in to the upload address, or asked about messages without lasting ids.</summary>
    public readonly List<string> Offences = [];

    /// <summary>The service outlives the program that talks to it.</summary>
    protected override void Dispose(bool disposing) { }

    public Asked[] All(string method, string pattern) { lock (gate) return [.. Requests.Where(r => r.Is(method, pattern))]; }
    public int Count(string method, string pattern) => All(method, pattern).Length;
    public T Locked<T>(Func<T> look) { lock (gate) return look(); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        int now = Interlocked.Increment(ref inside);
        try
        {
            lock (gate) Peak = Math.Max(Peak, now);
            // Leaves the caller's thread, as a network does.
            await Task.Yield();
            await Gate;
            var bytes = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancel);
            var uri = request.RequestUri!;
            string Header(string name) => request.Headers.TryGetValues(name, out var v) || request.Content?.Headers.TryGetValues(name, out v) == true ? string.Join(", ", v!) : "";
            bool upload = uri.Host == UploadHost, signed = request.Headers.Authorization != null, json = Header("Content-Type").StartsWith("application/json");
            var asked = new Asked(request.Method.Method, upload ? "upload" + uri.AbsolutePath : Decoded(uri), uri.Query, json ? JsonNode.Parse(bytes) : null, json || upload ? "" : Encoding.ASCII.GetString(bytes), Header("Prefer"), false, signed, Header("Content-Range"));
            Mishap? mishap;
            lock (gate)
            {
                Requests.Add(asked);
                if (uri.Scheme != "https" || !upload && uri.Host != "graph.microsoft.com") Offences.Add("Another address was asked: " + uri.Host);
                if (upload && signed) Offences.Add("The upload address was shown the sign-in");
                Leave(); Stir(); mishap = Trouble(asked);
            }
            if (mishap?.Loss == Loss.Unsent) throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection.");
            if (mishap?.Loss == Loss.Before) throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.");
            Answer answer;
            if (mishap?.Say != null) answer = new(200, Raw: Encoding.UTF8.GetBytes(mishap.Say));
            else if (mishap?.Refuses == true) answer = Refuse(mishap.Status, mishap.Code, mishap.Wait);
            else if (!upload && request.Headers.Authorization?.Parameter != Secret) answer = Refuse(401, "InvalidAuthenticationToken");
            else lock (gate)
                try { answer = upload ? Upload(asked, bytes) : asked.Path == "$batch" ? Batch(asked) : Work(asked); }
                catch (Exception ex) { Offences.Add("The stand-in itself failed: " + ex); throw; }
            if (Slowness(asked) is { Ticks: > 0 } wait) { var nap = Task.Delay(wait, clock, cancel); Interlocked.Increment(ref resting); try { await nap; } finally { Interlocked.Decrement(ref resting); } }
            if (mishap?.Loss == Loss.After) throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.");
            if (mishap is { Status: > 0, Done: true }) answer = Refuse(mishap.Status, mishap.Code, mishap.Wait);
            var response = new HttpResponseMessage((HttpStatusCode)answer.Status) { Content = answer.Raw != null ? new ByteArrayContent(answer.Raw) : answer.Body == null ? new ByteArrayContent([]) : new StringContent(answer.Body.ToJsonString(), Encoding.UTF8, "application/json") };
            if (answer.Wait is { } later) response.Headers.TryAddWithoutValidation("Retry-After", later.ToString(CultureInfo.InvariantCulture));
            return response;
        }
        finally { Interlocked.Decrement(ref inside); }
    }

    /// <summary>A path without the usual version in front. The preview keeps its name, so that nothing is asked there unnoticed.</summary>
    static string Decoded(Uri uri) => Uri.UnescapeDataString(uri.AbsolutePath) is var path && path.StartsWith("/v1.0/") ? path["/v1.0/".Length..] : path[1..];

    sealed record Answer(int Status, JsonNode? Body = null, byte[]? Raw = null, int? Wait = null);
    static Answer Ok(JsonNode? body, int status = 200) => new(status, body);
    static Answer Refuse(int status, string code = "", int? wait = null) => new(status, new JsonObject { ["error"] = new JsonObject { ["code"] = code.Length > 0 ? code : status == 404 ? "ErrorItemNotFound" : "Error" + status, ["message"] = "Practice refusal." } }, Wait: wait);
    static Answer Missing() => Refuse(404);

    Answer Batch(Asked whole)
    {
        var requests = whole.Body?["requests"]?.AsArray() ?? [];
        if (requests.Count is 0 or > 20) return Refuse(400, "BadRequest");
        var answers = new List<JsonNode>();
        foreach (var one in requests)
        {
            var url = new Uri("https://graph.microsoft.com/v1.0" + (string)one!["url"]!);
            var asked = new Asked((string)one["method"]!, Decoded(url), url.Query, one["body"]?.DeepClone(), "", (string?)one["headers"]?["Prefer"] ?? "", true, true, "");
            if (one["body"] != null && (string?)one["headers"]?["Content-Type"] != "application/json") { answers.Add(Inner(one, Refuse(400, "BadRequest"))); continue; }
            Requests.Add(asked);
            var mishap = Trouble(asked);
            var answer = mishap?.Say != null ? new(200, JsonNode.Parse(mishap.Say)) : mishap?.Refuses == true ? Refuse(mishap.Status, mishap.Code, mishap.Wait) : Work(asked);
            if (mishap is { Status: > 0, Done: true }) answer = Refuse(mishap.Status, mishap.Code, mishap.Wait);
            answers.Add(Inner(one, answer));
        }
        // The service promises no order.
        answers.Reverse();
        return Ok(new JsonObject { ["responses"] = new JsonArray([.. answers]) });

        static JsonNode Inner(JsonNode one, Answer answer)
        {
            var reply = new JsonObject { ["id"] = (string)one["id"]!, ["status"] = answer.Status, ["headers"] = answer.Wait is { } wait ? new JsonObject { ["Retry-After"] = wait.ToString(CultureInfo.InvariantCulture) } : [] };
            if (answer.Body != null) reply["body"] = answer.Body;
            return reply;
        }
    }

    /// <summary>What another device does in the moment before a request is worked on.</summary>
    public Action<Asked>? Meanwhile;
    Answer Work(Asked a)
    {
        Meanwhile?.Invoke(a);
        var query = a.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p.ElementAtOrDefault(1) ?? ""));
        foreach (var item in Items.Where(i => i.Late && Visible(i))) { item.Late = false; Note(item, item.Folder); }
        bool lasting = a.Prefer.Contains("IdType=\"ImmutableId\"");
        if (!lasting && a.Path.Contains("messages")) Offences.Add("Messages were asked for without lasting ids: " + a.Method);
        // Ids contain slashes, so the known words around them are matched.
        Match m;
        if ((m = Regex.Match(a.Path, "^beta/me/mailFolders/sentitems/messages/(?<id>.+)/recall$")).Success) return Recall(a, m.Groups["id"].Value);
        if ((m = Regex.Match(a.Path, "^me/mailFolders/inbox/messageRules(?:/(?<id>.+))?$")).Success) return Rule(a, m.Groups["id"].Value);
        if ((m = Regex.Match(a.Path, "^me/mailFolders(?:/(?<id>.+?))?(?<rest>/childFolders|/messages/delta|/messages)?$")).Success) return Folder(a, m.Groups["id"].Value, m.Groups["rest"].Value, query, lasting);
        if (a.Path == "me/messages") return a.Method == "POST" ? Import(a, lasting) : List(Items.Where(i => Visible(i) && !Hidden(i)), query, lasting, a.Path);
        if (a.Method == "GET" && (m = Regex.Match(a.Path, @"^me/messages/(?<id>.+?)/attachments/(?<file>.+)/\$value$")).Success) return File(m.Groups["id"].Value, m.Groups["file"].Value);
        if ((m = Regex.Match(a.Path, @"^me/messages/(?<id>.+?)(?<rest>/\$value|/move|/copy|/send|/attachments/createUploadSession|/attachments)?$")).Success) return Message(a, m.Groups["id"].Value, m.Groups["rest"].Value, query, lasting);
        return Refuse(400, "BadRequest");
    }
}

/// <summary>Signs in with whatever secret it is told, and counts how often a new one was asked for.</summary>
sealed class TestSignIn(FakeGraph graph) : ICredentials
{
    public string Held = "first";
    public int Renewed;
    /// <summary>What the sign-in service itself says instead of handing out a secret.</summary>
    public MailException? Refusal;
    /// <summary>Whether asking for a new secret brings one that works.</summary>
    public bool Renews = true;
    public Task<MailCredential> GetAsync(bool renew, CancellationToken cancel)
    {
        if (Refusal != null) throw Refusal;
        if (renew) { Interlocked.Increment(ref Renewed); if (Renews) Held = graph.Secret; }
        return Task.FromResult(new MailCredential("mira@cove.example", Held, true));
    }
}

/// <summary>Time that passes only when a check says so.</summary>
sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    readonly List<Timer> timers = [];
    DateTimeOffset now = start;
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.CreateCustomTimeZone("Test+4", TimeSpan.FromHours(4), "Test+4", "Test+4");
    public override TimeZoneInfo LocalTimeZone => Zone;
    public override DateTimeOffset GetUtcNow() { lock (timers) return now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => GetUtcNow().UtcTicks;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(due, period);
        return timer;
    }

    /// <summary>Goes on to the next moment at which anything is due, but not further than this.</summary>
    public void Step(TimeSpan most)
    {
        DateTimeOffset target;
        lock (timers) target = timers.Where(t => t.Due != null).Select(t => t.Due!.Value).Append(now + most).Min();
        Advance(target - GetUtcNow());
    }
    public void Advance(TimeSpan by)
    {
        var target = GetUtcNow() + by;
        while (true)
        {
            Timer? next;
            lock (timers)
            {
                next = timers.Where(t => t.Due <= target).MinBy(t => t.Due);
                now = next == null ? target : next.Due > now ? next.Due.Value : now;
                next?.Reschedule(now);
            }
            if (next == null) return;
            next.Fire();
        }
    }

    sealed class Timer(TestClock clock, TimerCallback callback, object? state) : ITimer
    {
        TimeSpan period;
        public DateTimeOffset? Due { get; private set; }
        public void Reschedule(DateTimeOffset at) => Due = period > TimeSpan.Zero ? at + period : null;
        public void Fire() => callback(state);
        public bool Change(TimeSpan due, TimeSpan every)
        {
            lock (clock.timers)
            {
                period = every;
                Due = due == Timeout.InfiniteTimeSpan ? null : clock.now + due;
                if (!clock.timers.Contains(this)) clock.timers.Add(this);
            }
            return true;
        }
        public void Dispose() { lock (clock.timers) clock.timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}
