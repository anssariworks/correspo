using System.Text;
using System.Text.Json;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// Reads the text of a message and what its files are, in one request and without their bytes. A long chain with its pictures weighs many megabytes, and its text a few hundred kilobytes.
/// Whatever this form can't tell faithfully is left to the complete message: invitations, sealed mail, and plain text, which the service would turn into a page of its own.
/// </summary>
internal sealed class GraphMailText(GraphClient client)
{
    /// <summary>Marks the id of a file that the service named, in contrast to a place in the complete message.</summary>
    public const char Named = '~';
    /// <summary>Below this the complete message costs no more than a second question.</summary>
    const long Light = 256 << 10;
    /// <summary>Without the second, the service takes out of the text what it finds unsafe, and some of the look with it. The reader cleans every text itself.</summary>
    const string AsWritten = GraphClient.LastingIds + ", outlook.allow-unsafe-html";
    const string Files = "/attachments?$select=id,name,contentType,size,isInline,microsoft.graph.fileAttachment/contentId&$top=100";
    volatile bool refused;

    /// <returns>Null when the complete message has to be read.</returns>
    public async Task<RawMessage?> ReadAsync(string id, CancellationToken cancel, bool opened)
    {
        if (refused) return null;
        string path = "me/messages/" + Id(id);
        var replies = await client.BatchAsync([Call.Get(path + "?$select=id,body,internetMessageHeaders", AsWritten), Call.Get(path + Files)], cancel, opened).ConfigureAwait(false);
        foreach (var reply in replies)
            if (reply.Problem is { } problem)
            {
                if (problem.Error is MailError.NotFound or MailError.Offline or MailError.SignInRequired) throw problem;
                refused |= problem.Status == 400;
                return null;
            }
        JsonElement message = replies[0].Body; var files = List(replies[1].Body, "value").ToArray();
        if (Text(message, "@odata.type").Contains("eventMessage", StringComparison.OrdinalIgnoreCase) || Part(message, "body") is not { } body || Known(replies[1].Body, "@odata.nextLink") != null) return null;
        string text = Text(body, "content"); bool plain = Text(body, "contentType").Equals("text", StringComparison.OrdinalIgnoreCase);
        if (text.Length == 0 || files.Any(Odd) || !plain && Formats.MessageFormats.Empty(text)) return null;
        if ((plain || text.AsSpan(0, Math.Min(text.Length, 4000)).Contains("converted from text", StringComparison.OrdinalIgnoreCase)) && files.Sum(Size) < Light) return null;
        return new()
        {
            Native = plain ? BodyFormat.PlainText : BodyFormat.Html, Html = plain ? null : text, Text = plain ? text : null, InternetHeaders = Headers(message), Attachments = [.. files.Select(File)]
        };
    }

    public Task<byte[]> FileAsync(string id, string file, CancellationToken cancel) =>
        client.SendAsync(HttpMethod.Get, $"me/messages/{Id(id)}/attachments/{Id(file.TrimStart(Named))}/$value", null, cancel, GraphClient.LastingIds, opened: true);

    static long Size(JsonElement file) => Part(file, "size") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out long size) ? size : 0;
    static bool Is(JsonElement file, string kind) => Text(file, "@odata.type").EndsWith(kind, StringComparison.OrdinalIgnoreCase);
    /// <summary>A link to a file has its address only in the complete message, and what is sealed has to be told so.</summary>
    static bool Odd(JsonElement file) => Text(file, "id").Length == 0 || Is(file, "referenceAttachment")
        || Text(file, "contentType") is var type && (type.Contains("pkcs7", StringComparison.OrdinalIgnoreCase) || type.Contains("pgp-encrypted", StringComparison.OrdinalIgnoreCase) || type.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) || type.Contains("ms-tnef", StringComparison.OrdinalIgnoreCase))
        || Text(file, "name").Equals("winmail.dat", StringComparison.OrdinalIgnoreCase) || Text(file, "name").EndsWith(".p7m", StringComparison.OrdinalIgnoreCase);

    static AttachmentInfo File(JsonElement file, int number)
    {
        bool message = Is(file, "itemAttachment"); string type = message ? "message/rfc822" : Known(file, "contentType")?.ToLowerInvariant() ?? "application/octet-stream", name = Text(file, "name").Trim();
        if (message) name = (name.Length > 0 ? name.Replace('/', '-').Replace('\\', '-') : "message") + (name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? "" : ".eml");
        name = Formats.MessageFormats.FileName(name, type, number + 1);
        if (type == "application/octet-stream") type = MimeKit.MimeTypes.GetMimeType(name);
        return new(Named + Text(file, "id"), name, type, Size(file), ContentId: message ? null : Known(file, "contentId")?.Trim('<', '>', ' '), Kind: message || type == "message/rfc822" ? AttachmentKind.Message : AttachmentKind.File);
    }

    static string? Headers(JsonElement message)
    {
        var lines = new StringBuilder();
        foreach (var header in List(message, "internetMessageHeaders")) lines.Append(Text(header, "name")).Append(": ").Append(Text(header, "value")).Append("\r\n");
        return lines.Length > 0 ? lines.ToString() : null;
    }
}
