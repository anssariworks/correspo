using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Correspo.Graph;

namespace Correspo.Verify;

sealed class OtherSignIn : ICredentials
{
    public Task<MailCredential> GetAsync(bool renew, CancellationToken cancel) => Task.FromResult(new MailCredential("ann@cove.example", "practice", true));
}

sealed class OtherClock(DateTimeOffset now, string zone = "Asia/Dubai") : TimeProvider
{
    public DateTimeOffset Now = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(zone);
}

/// <summary>What happens to a request besides being answered. Before: there was no connection. Gone: it was cut off on its way and did nothing. After: it did its work and the answer was lost. The caller can't tell the last two apart.</summary>
enum Mishap { None, Before, Gone, After }

/// <summary>A stand-in for the parts of Microsoft Graph the calendar, people, replies and rules use. It answers inside this process and keeps what a real mailbox would keep.</summary>
sealed partial class FakeGraphOther : HttpMessageHandler
{
    public sealed record Asked(string Method, string Path, string Query, JsonObject? Body, string Prefer, string Consistency);
    public readonly List<Asked> Requests = [];
    /// <summary>Decides per request. The list above already holds the request.</summary>
    public Func<Asked, Mishap> Trouble = _ => Mishap.None;
    public Func<Asked, HttpStatusCode?> Refuse = _ => null;
    public readonly Dictionary<string, JsonObject> Contacts = [], Rules = [];
    public readonly Dictionary<string, byte[]> Photos = [];
    public JsonArray People = [], Users = [];
    public JsonObject Replies = new() { ["status"] = "disabled", ["externalAudience"] = "none", ["internalReplyMessage"] = "", ["externalReplyMessage"] = "" }, Me = [];
    /// <summary>Whether a part of a rule that is sent takes the place of the old one or is added to it. The documentation doesn't say.</summary>
    public bool MergeRules;
    /// <summary>A service that is stubborn about old conditions, whatever it is told.</summary>
    public bool KeepRules;
    /// <summary>How long every answer takes, for what has to overlap.</summary>
    public TimeSpan Slow;
    int last;

    public int Count(string method, string part) { lock (Requests) return Requests.Count(r => r.Method == method && r.Path.Contains(part, StringComparison.Ordinal)); }
    public Asked Last(string method, string part) { lock (Requests) return Requests.Last(r => r.Method == method && r.Path.Contains(part, StringComparison.Ordinal)); }
    string NewId(string kind) => $"{kind}AAMk/{Interlocked.Increment(ref last)}+x==";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var uri = request.RequestUri!;
        if (uri.Host == "upload.example" && request.Content!.Headers.ContentRange is { } range)
        {
            var piece = await request.Content.ReadAsByteArrayAsync(cancel); var ticket = Uri.UnescapeDataString(uri.AbsolutePath[1..]); var sent = new Asked("PUT", ticket, "", null, "", "");
            lock (Requests) Requests.Add(sent);
            var trouble = Trouble(sent); if (trouble is Mishap.Before or Mishap.Gone) throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.");
            HttpResponseMessage done; lock (Requests) done = Piece(ticket, range.From!.Value, range.Length!.Value, piece, request.Headers.Authorization != null);
            return trouble == Mishap.After ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.") : done;
        }
        if (uri.Host != "graph.microsoft.com" || request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "practice" }) throw new InvalidOperationException("A request went somewhere else, or without the sign-in.");
        var text = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancel);
        string Header(string name) => request.Headers.TryGetValues(name, out var v) || request.Content?.Headers.TryGetValues(name, out v) == true ? string.Join(",", v!) : "";
        var asked = new Asked(request.Method.Method, Uri.UnescapeDataString(uri.AbsolutePath)["/v1.0/".Length..], Uri.UnescapeDataString(uri.Query), text.Length > 0 ? JsonNode.Parse(text)!.AsObject() : null, Header("Prefer"), Header("ConsistencyLevel"));
        lock (Requests) Requests.Add(asked);
        if (Slow > TimeSpan.Zero) await Task.Delay(Slow, cancel);
        var mishap = Trouble(asked);
        if (mishap == Mishap.Before) throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection.");
        if (mishap == Mishap.Gone) throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.");
        if (Refuse(asked) is { } status) return Problem(status, "Refused", "The request was refused.");
        HttpResponseMessage answer;
        lock (Requests) answer = Answer(asked, Query(uri));
        return mishap == Mishap.After ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "The connection was cut.") : answer;
    }

    static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p.ElementAtOrDefault(1) ?? ""));
    static HttpResponseMessage Problem(HttpStatusCode status, string code, string message) => Json(new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }, status);
    static HttpResponseMessage Json(JsonNode? body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = body == null ? new ByteArrayContent([]) : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    static HttpResponseMessage None(HttpStatusCode status) => Json(null, status);
    static HttpResponseMessage Missing() => Problem(HttpStatusCode.NotFound, "ErrorItemNotFound", "The specified object was not found in the store.");
    static JsonObject Page(IEnumerable<JsonNode?> items) => new() { ["value"] = new JsonArray([.. items.Select(i => i!.DeepClone())]) };
    static void Merge(JsonObject into, JsonObject changes) { foreach (var (name, value) in changes) into[name] = value?.DeepClone(); }

    HttpResponseMessage Answer(Asked a, Dictionary<string, string> query)
    {
        if (a.Path == "me") return Json(Me.DeepClone());
        if (a.Path == "me/people") return Json(Page(Matching(People, query)));
        if (a.Path == "users") return query.ContainsKey("$search") && a.Consistency != "eventual" ? Problem(HttpStatusCode.BadRequest, "Request_UnsupportedQuery", "Request with $search query parameter only works with ConsistencyLevel: eventual.") : Json(Page(Matching(Users, query)));
        if (a.Path.EndsWith("/photos/48x48/$value")) return Photos.TryGetValue(a.Path[..^"/photos/48x48/$value".Length].Replace("users/", ""), out var bytes) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) } : Missing();
        if (a.Path == "me/mailboxSettings/automaticRepliesSetting") return Json(Replies.DeepClone());
        if (a.Path == "me/mailboxSettings") { Merge(Replies, a.Body!["automaticRepliesSetting"]!.AsObject()); return Json(new JsonObject { ["automaticRepliesSetting"] = Replies.DeepClone() }); }
        if (Kept(a, "me/contacts", Contacts, "c", Merge) is { } contact) return contact;
        if (Kept(a, "me/mailFolders/inbox/messageRules", Rules, "r", ChangeRule) is { } rule) return rule;
        return Calendar(a, query) ?? Problem(HttpStatusCode.BadRequest, "BadRequest", "Nothing answers to " + a.Path);
    }
    static IEnumerable<JsonNode?> Matching(JsonArray all, Dictionary<string, string> query)
    {
        var words = query.GetValueOrDefault("$search", "").Split(" OR ")[0].Trim('"').Replace("displayName:", "");
        return all.Where(p => p!.ToJsonString().Contains(words, StringComparison.OrdinalIgnoreCase)).Take(int.Parse(query["$top"], CultureInfo.InvariantCulture));
    }
    HttpResponseMessage? Kept(Asked a, string root, Dictionary<string, JsonObject> all, string kind, Action<JsonObject, JsonObject> change)
    {
        if (a.Path == root && a.Method == "GET") return Json(Page(all.Values));
        if (a.Path == root)
        {
            var made = a.Body!.DeepClone().AsObject(); made["id"] = NewId(kind); all[made["id"]!.GetValue<string>()] = made;
            return Json(made.DeepClone(), HttpStatusCode.Created);
        }
        if (!a.Path.StartsWith(root + "/")) return null;
        var id = a.Path[(root.Length + 1)..];
        if (!all.TryGetValue(id, out var item)) return Missing();
        if (a.Method == "DELETE") { all.Remove(id); return None(HttpStatusCode.NoContent); }
        if (a.Method == "PATCH") change(item, a.Body!);
        return Json(item.DeepClone());
    }
    void ChangeRule(JsonObject rule, JsonObject changes)
    {
        foreach (var (name, value) in changes)
            if (value is JsonObject part && rule[name] is JsonObject old && (MergeRules || KeepRules))
                foreach (var (key, v) in part) { if (v != null || !KeepRules) old[key] = v?.DeepClone(); }
            else rule[name] = value is JsonObject whole ? new JsonObject(whole.Where(p => p.Value != null).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))) : value?.DeepClone();
    }
}

/// <summary>One mailbox and everything that talks to it.</summary>
sealed class OtherLab
{
    public const string Self = "ann@cove.example";
    public static readonly Account Account = new("ann", "Ann", new("Ann Reed", Self), [new(new("Ann Reed", Self), true), new(new("Ann Reed", "a.reed@cove.example"))]);
    public readonly FakeGraphOther Graph = new();
    public readonly OtherClock Clock;
    public readonly GraphPlanner Calendar;
    public readonly GraphPeople People;
    public readonly GraphReplies Replies;
    public readonly GraphRules Rules;
    public OtherLab(string zone = "Asia/Dubai")
    {
        Clock = new(new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero), zone);
        var client = new GraphClient(new OtherSignIn(), Clock, Graph);
        (Calendar, People, Replies, Rules) = (new(client, Account, Clock), new(client, Account, Clock), new(client, Account, Clock), new(client, Account, Clock));
    }
    /// <summary>The kind of refusal and its sentence, or "none".</summary>
    public static async Task<string> Refusal(Func<Task> act)
    {
        try { await act(); return "none"; }
        catch (MailException ex) { return ex.Error + ": " + ex.Message; }
    }
}
