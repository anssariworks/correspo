using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <param name="Receipt">Where the question about a read receipt stands, in the words of <see cref="Extra"/>.</param>
/// <param name="Read">It was read here, and Microsoft 365 wasn't told, because it would have answered the sender by itself.</param>
/// <param name="Seen">The reminder Microsoft 365 had when the one below took its place. Once that is another, the one below no longer counts.</param>
/// <param name="Recalled">When a recall was requested. Microsoft 365 doesn't say so anywhere.</param>
internal sealed record Note(string? Receipt = null, bool Read = false, string? Seen = null, DateTimeOffset? Reminder = null, DateTimeOffset? Recalled = null);

/// <summary>
/// What Correspo keeps about a message when Microsoft 365 won't keep it. From the end of 2026 the service takes changes to the read mark, the flag and the categories of a message that isn't a draft,
/// and may refuse everything else. So what Correspo writes into a message goes there as long as the service takes it, and otherwise into one small file on this PC.
/// When that file is lost, a reminder is gone or a question comes back. No receipt goes out because of it.
/// </summary>
internal sealed class GraphMailNotes
{
    static readonly Note nothing = new();
    readonly Lock gate = new();
    readonly string? path;
    Dictionary<string, Note> kept = new(StringComparer.Ordinal);
    /// <summary>The service turned a note away and took the same change without it. For the rest of the session it isn't offered one.</summary>
    volatile bool refused;

    /// <param name="folder">A folder for this account alone. Without one, notes last as long as the session.</param>
    public GraphMailNotes(string? folder)
    {
        if (folder == null) return;
        path = Path.Combine(folder, "notes.json"); Load();
    }
    /// <summary>The file is there and couldn't be read yet. It is read again before anything is written to it.</summary>
    bool unread;
    void Load() { if (SafeFile.Read<Dictionary<string, Note>>(path!, null, out unread) is { } found) kept = new(found, StringComparer.Ordinal); }

    public Note? this[string id] { get { lock (gate) return kept.GetValueOrDefault(id); } }
    public string[] ReadHere { get { lock (gate) return [.. kept.Where(n => n.Value.Read).Select(n => n.Key)]; } }

    public void Change(IEnumerable<string> ids, Func<string, Note, Note> change)
    {
        lock (gate)
        {
            if (unread) Load(); if (unread) throw new MailException(MailError.Invalid, "Another program holds a file that Correspo needs for this. Try again in a minute.");
            var next = new Dictionary<string, Note>(kept, StringComparer.Ordinal);
            foreach (var id in ids) if (change(id, next.GetValueOrDefault(id) ?? nothing) is var note && note != nothing) next[id] = note; else next.Remove(id);
            if (next.Count == kept.Count && next.All(n => kept.GetValueOrDefault(n.Key) == n.Value)) return;
            if (path != null)
                try
                {
                    SafeFile.Write(path, next);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MailException(MailError.Invalid, "Correspo couldn't write to its own folder. Check that the disk isn't full.", ex); }
            kept = next;
        }
    }

    /// <summary>The service won't have this change, now or later. Not finding the message, or not answering, is something else.</summary>
    public static bool IsRefused(Reply reply) => reply.Problem is { Lost: false, Error: MailError.Invalid or MailError.AccessDenied or MailError.NotSupported or MailError.Rejected or MailError.Conflict };

    /// <summary>
    /// Changes messages and leaves a note in each. A service that refuses gets the same change without the note, and the note stays here.
    /// </summary>
    /// <param name="keep">Called for the messages whose note has to stay here, whatever the service then says about the change itself.</param>
    public async Task<Reply[]> SendAsync(GraphClient client, string[] ids, Func<int, JsonObject> bare, Func<int, JsonArray> note, Func<int[], Task> keep, CancellationToken cancel)
    {
        Call Change(int i, bool noted)
        {
            var set = bare(i);
            if (noted) set["singleValueExtendedProperties"] = note(i);
            return new(HttpMethod.Patch, "me/messages/" + Id(ids[i]), set);
        }
        int[] all = [.. Enumerable.Range(0, ids.Length)], left = all;
        var replies = new Reply[ids.Length];
        if (!refused)
        {
            replies = await client.BatchAsync([.. all.Select(i => Change(i, true))], cancel).ConfigureAwait(false);
            left = [.. all.Where(i => IsRefused(replies[i]))];
        }
        if (left.Length == 0) return replies;
        var again = await client.BatchAsync([.. left.Select(i => Change(i, false))], cancel).ConfigureAwait(false);
        if (again.Any(r => r.Problem == null)) refused = true;
        foreach (var (i, reply) in left.Zip(again)) replies[i] = reply;
        await keep([.. left.Where(i => replies[i].Problem == null || IsRefused(replies[i]))]).ConfigureAwait(false);
        return replies;
    }

    /// <summary>Takes the request for a receipt off messages, and notes how the question stands.</summary>
    public Task<Reply[]> SettleAsync(GraphClient client, string[] ids, Func<int, string> receipt, CancellationToken cancel) =>
        SendAsync(client, ids, _ => new() { ["isReadReceiptRequested"] = false }, i => new(Extra.Set(Extra.Receipt, receipt(i))),
            kept => { Change(kept.Select(i => ids[i]), (id, note) => note with { Receipt = receipt(Array.IndexOf(ids, id)) }); return Task.CompletedTask; }, cancel);
}
