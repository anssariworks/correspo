using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>One request inside a batch.</summary>
/// <param name="Again">Done twice it comes to the same as once, so it may be repeated when an answer is lost.</param>
internal sealed record Call(HttpMethod Method, string Path, JsonNode? Body = null, bool Again = true, string Prefer = GraphClient.LastingIds)
{
    public static Call Get(string path, string prefer = GraphClient.LastingIds) => new(HttpMethod.Get, path, Prefer: prefer);
}

/// <param name="Doubt">An earlier attempt may already have done the work, so "not found" can mean "done".</param>
internal sealed record Reply(int Status, JsonElement Body, GraphException? Problem, bool Doubt = false)
{
    public bool Missing => Problem?.Error == MailError.NotFound;
    public JsonElement Need() => Problem == null ? Body : throw Problem;
}

/// <summary>Up to twenty requests in one, each with an outcome of its own. Trouble is reported per request and never thrown, so what did work stays visible.</summary>
internal static class GraphMailBatch
{
    const int Size = 20, Rounds = 4;

    public static async Task<Reply[]> BatchAsync(this GraphClient client, IReadOnlyList<Call> calls, CancellationToken cancel, bool opened = false)
    {
        var replies = new Reply?[calls.Count];
        var doubt = new bool[calls.Count];
        int[] open = [.. Enumerable.Range(0, calls.Count)];
        for (int round = 1; open.Length > 0; round++)
        {
            var again = new List<int>();
            GraphException? down = null;
            foreach (var chunk in open.Chunk(Size))
            {
                if (down != null)
                {
                    // Without a connection the rest would only fail more slowly. None of it was sent.
                    foreach (int i in chunk) if (round == 1 && down.Lost) again.Add(i); else Settle(i, new(down.Error, down.Message, down.Status, down.Code));
                    continue;
                }
                JsonElement whole;
                try { whole = await client.PostAsync("$batch", Pack(calls, chunk), cancel, opened: opened && round == 1).ConfigureAwait(false); }
                catch (GraphException ex)
                {
                    if (ex.Error is MailError.Offline or MailError.SignInRequired) down = ex;
                    foreach (int i in chunk)
                    {
                        doubt[i] |= ex.Lost && calls[i].Method != HttpMethod.Get;
                        if (ex.Lost && calls[i].Again && round == 1) again.Add(i); else Settle(i, ex);
                    }
                    continue;
                }
                var found = List(whole, "responses").GroupBy(r => Text(r, "id")).ToDictionary(g => g.Key, g => g.First());
                foreach (int i in chunk)
                {
                    bool asking = calls[i].Method == HttpMethod.Get;
                    if (!found.TryGetValue(Key(i), out var answer) || Number(answer, "status") is not (>= 100 and var status))
                    {
                        doubt[i] |= !asking;
                        if (calls[i].Again && round < Rounds) again.Add(i); else Settle(i, GraphClient.Unreadable(!asking));
                        continue;
                    }
                    var body = Part(answer, "body") ?? default;
                    if (status < 300) { replies[i] = new(status, body, null, doubt[i]); continue; }
                    // 501 is a plain no: the service doesn't know how to do this, and never will.
                    bool failed = status >= 500 && status != 501; doubt[i] |= failed && !asking;
                    if (status == 401 && round == 1) { again.Add(i); continue; } // The sign-in ran out on the way. The batch itself renews it.
                    if (status == 429 && round < Rounds || failed && calls[i].Again && round < 3)
                    {
                        client.Hold(Wait(answer) ?? TimeSpan.FromSeconds(Math.Pow(2, round)));
                        again.Add(i);
                    }
                    // The batch was accepted, so the sign-in is good and the service is there. Whatever still goes wrong inside concerns this one request.
                    else Settle(i, GraphClient.Refusal(status == 401 ? 403 : failed ? 500 : status, Part(body, "error") is { } e ? Text(e, "code") : "", Part(body, "error") is { } w ? Text(w, "message") : "", calls[i].Method));
                }
            }
            open = [.. again];
        }
        return replies!;

        void Settle(int i, GraphException problem) => replies[i] = new(problem.Status, default, problem, doubt[i]);
    }

    static string Key(int i) => i.ToString(CultureInfo.InvariantCulture);

    static JsonObject Pack(IReadOnlyList<Call> calls, int[] chunk) => new()
    {
        ["requests"] = new JsonArray([.. chunk.Select(i =>
        {
            // The header of the batch itself doesn't reach the requests in it.
            var one = new JsonObject { ["id"] = Key(i), ["method"] = calls[i].Method.Method, ["url"] = Inside(calls[i].Path), ["headers"] = new JsonObject { ["Prefer"] = calls[i].Prefer } };
            if (calls[i].Body is { } body) { one["body"] = body.DeepClone(); one["headers"]!["Content-Type"] = "application/json"; }
            return (JsonNode)one;
        })])
    };

    /// <summary>A batch takes addresses without the service's own, also from the links it handed out.</summary>
    static string Inside(string path)
    {
        var address = new Uri(GraphClient.Service, path);
        return address.AbsoluteUri.StartsWith(GraphClient.Service.AbsoluteUri, StringComparison.Ordinal) ? address.AbsoluteUri[(GraphClient.Service.AbsoluteUri.Length - 1)..]
            : throw new GraphException(MailError.Rejected, "Microsoft 365 pointed to an address Correspo doesn't trust.");
    }

    static TimeSpan? Wait(JsonElement answer)
    {
        if (Part(answer, "headers") is not { ValueKind: JsonValueKind.Object } headers) return null;
        var value = headers.EnumerateObject().FirstOrDefault(h => h.NameEquals("Retry-After") || h.NameEquals("retry-after")).Value;
        return int.TryParse(value.ValueKind is JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "", CultureInfo.InvariantCulture, out int seconds) && seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null;
    }

    /// <summary>For a change that may be made twice: a lost answer is worth one more try.</summary>
    public static async Task<T> TwiceAsync<T>(Func<Task<T>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Lost) { return await work().ConfigureAwait(false); }
    }
}
