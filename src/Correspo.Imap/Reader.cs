using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace Correspo.Imap;

/// <summary>Finds a message by its key and reads it on a connection that no sync holds up. Reading never marks it as read.</summary>
internal sealed class Reader(Line line, Folders folders, Mapping mapping, Whereabouts where, bool gmail)
{
    static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    /// <param name="section">HEADER for the header alone, empty for the complete message.</param>
    public Task<byte[]> BytesAsync(string key, string section, CancellationToken cancel) => AtAsync(key, async (folder, uid, token) =>
    {
        using var stream = await folder.GetStreamAsync(uid, section, token).ConfigureAwait(false);
        if (stream is MemoryStream whole) return whole.ToArray();
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, token).ConfigureAwait(false);
        return copy.ToArray();
    }, cancel);

    /// <summary>The text of a large message and what its files are. Null when it has to be read whole.</summary>
    public Task<RawMessage?> TextAsync(string key, CancellationToken cancel) => AtAsync(key, Divided.ReadAsync, cancel);
    public Task<byte[]> FileAsync(string key, string id, CancellationToken cancel) => AtAsync(key, (folder, uid, token) => Divided.FileAsync(folder, uid, id, token), cancel);

    Task<T> AtAsync<T>(string key, Func<ImapFolder, UniqueId, CancellationToken, Task<T>> read, CancellationToken cancel) => line.RunAsync(async (client, token) =>
    {
        var at = gmail ? Position.Number(key) is { } number && (await FindAsync(client, [number], token).ConfigureAwait(false)).TryGetValue(number, out var found) ? found : throw Failures.Missing() : Position.Parse(key) ?? throw Failures.Missing();
        for (bool afresh = false; ; afresh = true)
        {
            var folder = await Line.OpenAsync(client, folders.PathOf(at.Shelf), false, at.Validity, token, afresh).ConfigureAwait(false);
            try { return await read(folder, new UniqueId(at.Uid), token).ConfigureAwait(false); }
            // A session may not have heard of the newest mail until the folder is opened again.
            catch (MessageNotFoundException) when (!afresh) { }
            catch (MessageNotFoundException) { throw Failures.Missing(); }
        }
    }, cancel, limit: Long);

    /// <summary>Where these Gmail messages are now. What was known about them is checked against their number, and the rest is searched for in the three folders that hold everything.</summary>
    public async Task<Dictionary<ulong, Position>> FindAsync(ImapClient client, IReadOnlyCollection<ulong> messages, CancellationToken cancel)
    {
        if (folders.Last.Count == 0) await folders.ListAsync(client, cancel).ConfigureAwait(false);
        Dictionary<ulong, Position> found = [];
        foreach (var group in messages.Select(m => (Message: m, At: where[m])).Where(m => m.At != null).GroupBy(m => (m.At!.Value.Shelf, m.At.Value.Validity)))
        {
            var folder = await Line.OpenAsync(client, folders.PathOf(group.Key.Shelf), false, null, cancel).ConfigureAwait(false);
            if (folder.UidValidity != group.Key.Validity) continue;
            foreach (var m in await Line.FetchAsync(folder, [.. group.Select(g => g.At!.Value.Uid)], mapping.Light(), cancel).ConfigureAwait(false))
                if (m.GMailMessageId is { } number) found[number] = new(group.Key.Shelf, group.Key.Validity, m.UniqueId.Id);
        }
        foreach (string shelf in new[] { Folders.All, Folders.Trash, Folders.Junk })
        {
            var missing = messages.Where(m => !found.ContainsKey(m)).ToArray();
            if (missing.Length == 0) break;
            var folder = await Line.OpenAsync(client, folders.PathOf(shelf), false, null, cancel, afresh: true).ConfigureAwait(false);
            foreach (ulong number in missing)
                if ((await folder.SearchAsync(SearchQuery.GMailMessageId(number), cancel).ConfigureAwait(false)).LastOrDefault() is { IsValid: true } uid) where[number] = found[number] = new(shelf, folder.UidValidity, uid.Id);
        }
        foreach (ulong number in messages) if (!found.ContainsKey(number)) where[number] = null;
        return found;
    }

    /// <summary>Numbers of the messages with this id in one folder, the newest last.</summary>
    public async Task<IReadOnlyList<uint>> WithIdAsync(ImapFolder folder, string id, CancellationToken cancel) =>
        [.. (await folder.SearchAsync(gmail ? SearchQuery.GMailRawSearch("rfc822msgid:" + id) : SearchQuery.HeaderContains("Message-ID", id), cancel).ConfigureAwait(false)).Select(u => u.Id).Order()];
}
