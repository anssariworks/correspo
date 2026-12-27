using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MimeKit;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Drafts for the user's other devices. They carry a mark of their own and never the token of a message on its way, so that neither is taken for the other.</summary>
internal sealed class GraphMailDrafts(GraphClient client, GraphMailFolders tree, GraphMailSending sending, Account owner, TimeProvider clock)
{
    static readonly string whole = GraphMailMapping.Query(false).Replace("$select=", "$select=body,");

    public async Task<(OnlineDraft? Draft, bool Kept)> FindAsync(string? id, string mark, CancellationToken cancel)
    {
        if (id != null)
            try { return await SeenAsync(await client.GetAsync($"me/messages/{Id(id)}?{whole}", cancel, GraphClient.LastingIds).ConfigureAwait(false), cancel).ConfigureAwait(false); }
            catch (GraphException ex) when (ex.Error == MailError.NotFound) { }
        if (mark.Length == 0) return default;
        // Its message id came with it. The other mark was set a moment later, and is only missing when the line broke in between.
        foreach (string filter in new[] { $"internetMessageId eq '<{Quoted(mark)}>'", $"singleValueExtendedProperties/Any(ep: ep/id eq '{Extra.Draft}' and ep/value eq '{Quoted(mark)}')" })
        {
            var found = await client.GetAsync("me/mailFolders/drafts/messages?$select=id&$top=1&$filter=" + Uri.EscapeDataString(filter), cancel, GraphClient.LastingIds).ConfigureAwait(false);
            if (List(found, "value").Select(m => Text(m, "id")).FirstOrDefault(i => i.Length > 0 && i != id) is { } other) return await FindAsync(other, "", cancel).ConfigureAwait(false);
        }
        return default;
        static string Quoted(string text) => text.Replace("'", "''");
    }

    async Task<(OnlineDraft?, bool)> SeenAsync(JsonElement m, CancellationToken cancel)
    {
        if (!GraphMailSending.IsDraft(m)) return (null, true);
        // A draft that was deleted for good can stay readable by its id for a while, in a folder that nobody sees.
        string place = Text(m, "parentFolderId"); if (await tree.KindAsync(place, cancel).ConfigureAwait(false) is not { } kind) return default;
        if (kind is FolderKind.Deleted or FolderKind.Junk) return (null, true);
        List<string> files = []; var said = new StringBuilder();
        if (Yes(m, "hasAttachments"))
            await foreach (var page in client.PagesAsync($"me/messages/{Id(Text(m, "id"))}/attachments?$select=id,name,size,isInline&$top=100", cancel, GraphClient.LastingIds).ConfigureAwait(false))
                foreach (var file in List(page, "value")) { said.Append(Text(file, "name")).Append(' ').Append(Number(file, "size")).Append('\n'); if (!Yes(file, "isInline")) files.Add(Text(file, "name")); }
        foreach (var role in new[] { "toRecipients", "ccRecipients", "bccRecipients" }) said.Append(role).Append(string.Join(',', List(m, role).Select(p => Address(p).Address.ToLowerInvariant()))).Append('\n');
        said.Append(Text(m, "subject")).Append('\n').Append(Part(m, "body") is { } body ? Text(body, "content") : "");
        var header = GraphMailMapping.Header(m, new(owner.Id, place, null, "", kind), owner, clock.LocalTimeZone, files, null);
        return (new(header, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToString())))[..24]), false);
    }

    public async Task<OnlineDraft> PutAsync(Submission s, string? over, CancellationToken cancel)
    {
        var parcel = Parcel.Pack(s); string? id = over; var set = sending.Envelope(s); set["isReadReceiptRequested"] = parcel.ReadReceipt; set["isDeliveryReceiptRequested"] = parcel.DeliveryReceipt; set["from"] = GraphMailSending.Person(s.From);
        if (over != null)
        {
            using var message = MimeMessage.Load(new MemoryStream(s.Mime, false));
            set["subject"] = message.Subject ?? ""; set["importance"] = message.Importance switch { MessageImportance.High => "high", MessageImportance.Low => "low", _ => "normal" };
            set["body"] = message.HtmlBody is { } html ? new JsonObject { ["contentType"] = "html", ["content"] = html } : new JsonObject { ["contentType"] = "text", ["content"] = message.TextBody ?? "" };
            await client.PatchAsync($"me/messages/{Id(over)}", set, cancel, GraphClient.LastingIds).ConfigureAwait(false);
        }
        else
        {
            var bytes = Encoding.ASCII.GetBytes(Convert.ToBase64String(parcel.Mime));
            var made = await client.SendAsync(HttpMethod.Post, "me/messages", () => new ByteArrayContent(bytes) { Headers = { ContentType = new("text/plain") } }, cancel, GraphClient.LastingIds).ConfigureAwait(false);
            try { using var read = JsonDocument.Parse(made); id = Known(read.RootElement, "id"); } catch (JsonException ex) { throw GraphClient.Unreadable(true, ex); }
            if (id == null) throw GraphClient.Unreadable(true);
            string path = "me/messages/" + Id(id);
            try
            {
                set["singleValueExtendedProperties"] = new JsonArray(Extra.Set(Extra.Draft, s.Token)); if (s.InternetMessageId.Length > 0) set["internetMessageId"] = s.InternetMessageId;
                await sending.AddressAsync(path, set, cancel).ConfigureAwait(false);
                if (parcel.Files.Count > 0) { int held = await sending.CountAsync(path, cancel).ConfigureAwait(false); foreach (var file in parcel.Files) await sending.AttachAsync(path, file, held++, cancel).ConfigureAwait(false); }
            }
            catch (GraphException)
            {
                // Half a draft helps nobody. If it can't be taken away now, its mark still finds it later.
                try { await tree.EraseAsync([id], cancel).ConfigureAwait(false); } catch (GraphException) { }
                throw;
            }
        }
        return (await FindAsync(id, "", cancel).ConfigureAwait(false)).Draft ?? throw new GraphException(MailError.Timeout, "Microsoft 365 doesn't show the draft yet. Correspo will try again.");
    }
}
