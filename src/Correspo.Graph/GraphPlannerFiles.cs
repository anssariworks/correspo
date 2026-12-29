using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Files on events, and passing an invitation on. Putting a file on an event tells nobody, so a meeting with files is made without its people, given the files, and only then sent.</summary>
internal sealed partial class GraphPlanner
{
    /// <summary>What goes up in one request, and the pieces of what doesn't. Microsoft takes pieces of less than 4 MB, in multiples of 320 KB.</summary>
    const int Small = 3 << 20, Chunk = 10 * 320 << 10, Tries = 3;
    public MeetingAbility Abilities => MeetingAbility.HideAttendees | MeetingAbility.RequestResponses | MeetingAbility.RefuseProposals | MeetingAbility.Forward | MeetingAbility.Categories;
    public long LargestFile => 150L << 20;
    /// <summary>New files that are up already, for a save that is repeated because it stopped halfway.</summary>
    readonly ConditionalWeakTable<EventFile, string> carried = [];
    /// <summary>The same files by their ids, with the event they went to. Until that save is complete they count as this person's and not as somebody else's.</summary>
    readonly Dictionary<string, string> brought = [];
    void Settled(string id) { untold.Remove(id); foreach (var file in brought.Where(b => b.Value == id).Select(b => b.Key).ToList()) brought.Remove(file); }

    async Task<List<EventFile>> FilesAsync(string id, CancellationToken cancel)
    {
        List<EventFile> found = [];
        await foreach (var page in client.PagesAsync($"me/events/{Id(id)}/attachments?$select=id,name,contentType,size,isInline&$top=100", cancel).ConfigureAwait(false))
            foreach (var a in List(page, "value"))
                if (Text(a, "@odata.type").EndsWith("fileAttachment", StringComparison.OrdinalIgnoreCase) && !Yes(a, "isInline")) found.Add(new(Text(a, "id"), Text(a, "name"), Text(a, "contentType"), Number(a, "size")));
        return found;
    }
    public Task<IReadOnlyList<EventFile>> EventFilesAsync(CalendarEvent value, CancellationToken cancel) => Told<IReadOnlyList<EventFile>>(async () => { Meant(account.Id, value.Account); return await FilesAsync(value.Id, cancel).ConfigureAwait(false); });
    public Task<byte[]> EventFileAsync(CalendarEvent value, EventFile file, CancellationToken cancel) => Told(() => { Meant(account.Id, value.Account); return client.SendAsync(HttpMethod.Get, $"me/events/{Id(value.Id)}/attachments/{Id(file.Id)}/$value", null, cancel); });

    /// <summary>What has to go up and what has to go, to leave the files that are wanted, and whether any are there then.</summary>
    /// <param name="opened">The files the person saw. One that came since from elsewhere stays, and one that went stays away. Without it exactly the wanted files are left.</param>
    async Task<(List<EventFile> Add, List<EventFile> Remove, bool Any)> PlanAsync(string id, bool any, IReadOnlyList<EventFile>? wanted, IReadOnlyList<EventFile>? opened, CancellationToken cancel)
    {
        if (wanted == null || !any && wanted.Count == 0) return ([], [], any);
        var there = await FilesAsync(id, cancel).ConfigureAwait(false);
        string At(EventFile f) => f.Id.Length > 0 ? f.Id : carried.TryGetValue(f, out var known) ? known : "";
        bool Seen(string file) => opened == null || opened.Any(o => o.Id == file) || brought.ContainsKey(file);
        if (opened == null && wanted.FirstOrDefault(f => f.Id.Length > 0 && !there.Any(t => t.Id == f.Id)) is { } lost) throw new MailException(MailError.NotFound, $"“{lost.Name}” is no longer on the event.");
        List<EventFile> add = [.. wanted.Where(f => f.Id.Length == 0 && !there.Any(t => t.Id == At(f)))], remove = [.. there.Where(t => Seen(t.Id) && !wanted.Any(f => At(f) == t.Id))];
        return (add, remove, there.Count - remove.Count + add.Count > 0);
    }
    async Task CarryAsync(string id, List<EventFile> add, List<EventFile> remove, CancellationToken cancel)
    {
        foreach (var file in add)
            try { var given = await PutAsync(id, file, cancel).ConfigureAwait(false); carried.AddOrUpdate(file, given); brought[given] = id; }
            catch (GraphException ex) { throw new MailException(ex.Told().Error, $"“{file.Name}” could not be added. {(ex.Error == MailError.Offline ? "Microsoft 365 can't be reached." : ex.Told().Message)}", ex); }
        foreach (var file in remove) await Find(async () => { await client.DeleteAsync($"me/events/{Id(id)}/attachments/{Id(file.Id)}", cancel).ConfigureAwait(false); return default; }).ConfigureAwait(false);
    }
    /// <summary>One file, and the Id it got. When an answer is lost, what is there says whether the file arrived.</summary>
    async Task<string> PutAsync(string id, EventFile file, CancellationToken cancel)
    {
        var path = $"me/events/{Id(id)}/attachments"; var before = (await FilesAsync(id, cancel).ConfigureAwait(false)).Select(f => f.Id).ToHashSet(); var type = file.ContentType.Length > 0 ? file.ContentType : "application/octet-stream";
        for (int attempt = 1; ; attempt++)
            try
            {
                using var from = file.Open?.Invoke() ?? throw new MailException(MailError.Invalid, $"“{file.Name}” has no content.");
                if (file.Size < Small)
                {
                    using var all = new MemoryStream(); await from.CopyToAsync(all, cancel).ConfigureAwait(false);
                    var made = await client.PostAsync(path, new JsonObject { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = file.Name, ["contentType"] = type, ["contentBytes"] = Convert.ToBase64String(all.ToArray()) }, cancel).ConfigureAwait(false);
                    if (Known(made, "id") is { } given) return given;
                }
                else await UploadAsync(path, file, type, from, cancel).ConfigureAwait(false);
                return await Arrived().ConfigureAwait(false) ?? throw GraphClient.Unreadable(true);
            }
            catch (GraphException ex) when (attempt < Tries && (ex.Lost || ex.Error == MailError.Timeout))
            {
                if (await Arrived().ConfigureAwait(false) is { } there) return there;
            }
        async Task<string?> Arrived() => (await FilesAsync(id, cancel).ConfigureAwait(false)).FirstOrDefault(f => f.Name == file.Name && !before.Contains(f.Id))?.Id;
    }
    async Task UploadAsync(string path, EventFile file, string type, Stream from, CancellationToken cancel)
    {
        var session = await client.PostAsync(path + "/createUploadSession", new JsonObject { ["AttachmentItem"] = new JsonObject { ["attachmentType"] = "file", ["name"] = file.Name, ["size"] = file.Size, ["contentType"] = type } }, cancel).ConfigureAwait(false);
        var address = Known(session, "uploadUrl") ?? throw GraphClient.Unreadable(true); var piece = new byte[Chunk];
        for (long at = 0; at < file.Size;)
        {
            int length = await from.ReadAtLeastAsync(piece, (int)Math.Min(Chunk, file.Size - at), false, cancel).ConfigureAwait(false); long begin = at;
            if (length == 0) throw new MailException(MailError.Invalid, $"“{file.Name}” changed while it was being added.");
            try
            {
                // The address of the upload carries its own right, and Microsoft refuses it with a second one.
                await client.SendAsync(HttpMethod.Put, address, () => new ByteArrayContent(piece, 0, length) { Headers = { ContentType = new("application/octet-stream"), ContentRange = new ContentRangeHeaderValue(begin, begin + length - 1, file.Size) } }, cancel, signed: false).ConfigureAwait(false);
            }
            // A refusal here is about the upload, which may have run out, and not about the file. A new one can still work.
            catch (GraphException ex) when (ex.Status is >= 400 and < 500 and not (413 or 429)) { throw new GraphException(MailError.Timeout, ex.Message, ex.Status, ex.Code, inner: ex); }
            at += length;
        }
    }

    public Task ForwardEventAsync(CalendarEvent value, SeriesScope scope, IReadOnlyList<MailAddress> to, string? comment, CancellationToken cancel) => ChangeAsync(value.Account, async () =>
    {
        if (to.Count == 0) throw new MailException(MailError.Invalid, "Add at least one person.");
        var found = await OneAsync(value.Id, cancel).ConfigureAwait(false) ?? await ByUidAsync(value.Uid, value.Occurrence, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        bool one = scope == SeriesScope.ThisOccurrence && value.Occurrence != null && Text(found, "type") is not ("singleInstance" or "");
        var target = await TargetAsync(found, one ? value.Occurrence : null, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        try
        {
            await client.PostAsync($"me/events/{Id(Text(target, "id"))}/forward", new JsonObject { ["Comment"] = comment ?? "", ["ToRecipients"] = new JsonArray([.. to.Select(p => new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = p.Address, ["name"] = p.Display } })]) }, cancel).ConfigureAwait(false);
        }
        // Nothing in the calendar says whether it went, and asking again would invite them twice.
        catch (GraphException ex) when (ex.Lost) { throw new MailException(MailError.Timeout, "It isn't certain that the invitation was forwarded. Look in Sent Items before you try again.", ex); }
        return true;
    }, cancel);
}
