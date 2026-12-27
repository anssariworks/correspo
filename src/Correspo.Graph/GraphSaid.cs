using System.Text.Json;

namespace Correspo.Graph;

/// <summary>Reads Microsoft's answers without minding what is missing, and writes values into addresses. For the calendar, people, replies and rules.</summary>
static class Said
{
    public static JsonElement? Part(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? p : null;
    public static string Text(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.String } p ? p.GetString()! : "";
    public static string? Known(JsonElement e, string name) => Text(e, name).Trim() is { Length: > 0 } text ? text : null;
    public static bool Yes(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.True };
    public static int Number(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.Number } p && p.TryGetInt32(out var n) ? n : 0;
    public static IEnumerable<JsonElement> List(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.Array } p ? p.EnumerateArray() : [];
    public static MailAddress Address(JsonElement? holder) => holder is { } h && Part(h, "emailAddress") is { } a ? new(Text(a, "name"), Text(a, "address")) : new("", "");

    public static string Id(string id) => Uri.EscapeDataString(id);
    /// <summary>A text value inside a filter, where a quotation mark is written twice.</summary>
    public static string Quoted(string value) => Uri.EscapeDataString("'" + value.Replace("'", "''") + "'");

    /// <summary>Every request goes to the mailbox that is signed in, so a question about another one must not be answered from it.</summary>
    public static void Meant(string own, string asked) { if (asked != own) throw new MailException(MailError.NotFound, "That account isn't connected here."); }

    /// <summary>The one way out for problems: the sentence and its kind, as the rest of Correspo expects them.</summary>
    public static async Task<T> Told<T>(Func<Task<T>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (GraphException ex) { throw ex.Told(); }
    }
    /// <summary>What a question brought after a lost answer. Asked is false when the question itself failed, and then nothing may be repeated.</summary>
    public static async Task<(bool Asked, T? Found)> Ask<T>(Func<Task<T?>> question)
    {
        try { return (true, await question().ConfigureAwait(false)); }
        catch (GraphException) { return (false, default); }
    }
    /// <summary>Null when the service says it isn't there.</summary>
    public static async Task<JsonElement?> Find(Func<Task<JsonElement>> question)
    {
        try { return await question().ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound) { return null; }
    }
}
