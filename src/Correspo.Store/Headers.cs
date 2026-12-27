using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Correspo;

/// <summary>
/// Stored headers, decoded once. An entry counts only for the exact version that the current snapshot names, so a reader never
/// sees a header from before or after its own transaction.
/// </summary>
internal sealed class Headers
{
    const int Limit = 60_000;
    static readonly JsonSerializerOptions json = new()
    {
        IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    readonly ConcurrentDictionary<long, (long Version, MessageHeader Header)> cache = [];

    public void Clear() => cache.Clear();
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, json);
    public static T Parse<T>(string text) => JsonSerializer.Deserialize<T>(text, json)!;

    public MessageHeader Get(Db db, long id, long version)
    {
        if (cache.TryGetValue(id, out var known) && known.Version == version) return known.Header;
        var header = Parse<MessageHeader>(db.Text("SELECT json FROM header WHERE id=$1", id)!);
        if (cache.Count >= Limit) cache.Clear();
        cache[id] = (version, header);
        return header;
    }
}
