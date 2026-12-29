using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace Correspo.Imap;

/// <summary>
/// Drafts for the user's other devices. A message on these servers never changes: whoever edits a draft stores a new one and removes the old. So the same number is always the same draft, and a changed one is
/// found under a number of its own.
/// </summary>
internal sealed class MailboxDrafts(bool gmail, Line line, Folders folders, Reader reader, Mapping mapping, TimeProvider clock)
{
    static readonly TimeSpan Least = TimeSpan.FromMinutes(2);

    public Task<(OnlineDraft? Draft, DraftFate Fate)> FindAsync(string? id, string mark, CancellationToken cancel) => line.RunAsync((client, token) => FindAsync(client, id, mark, token), cancel);
    async Task<(OnlineDraft? Draft, DraftFate Fate)> FindAsync(ImapClient client, string? id, string mark, CancellationToken cancel)
    {
        if (folders.Last.Count == 0) await folders.ListAsync(client, cancel).ConfigureAwait(false);
        if (id != null && await SeenAsync(client, id, cancel).ConfigureAwait(false) is { Header: var known } seen)
            return folders.Last.FirstOrDefault(s => s.Id == known.FolderId)?.Kind switch { FolderKind.Deleted or FolderKind.Junk => (null, DraftFate.Deleted), FolderKind.Sent => (null, DraftFate.Sent), _ => known.Draft ? (seen, DraftFate.Here) : (null, DraftFate.Sent) };
        if (mark.Length == 0) return default;
        if (folders.Of(FolderKind.Drafts) is { } drafts && await WithMarkAsync(drafts).ConfigureAwait(false) is { } found) return (found, DraftFate.Here);
        // Its number was only good in the folder it left, but it carries its message id wherever it goes.
        foreach (var kind in id == null ? [] : new[] { FolderKind.Sent, FolderKind.Deleted }) if (folders.Of(kind) is { } other && await WithMarkAsync(other).ConfigureAwait(false) != null) return (null, kind == FolderKind.Sent ? DraftFate.Sent : DraftFate.Deleted);
        return default;

        async Task<OnlineDraft?> WithMarkAsync(Shelf shelf)
        {
            var folder = await Line.OpenAsync(client, folders.PathOf(shelf.Id), false, null, cancel, afresh: true).ConfigureAwait(false);
            if (folder.Count == 0 || await reader.WithIdAsync(folder, mark, cancel).ConfigureAwait(false) is not [.., var uid]) return null;
            return await KeyAsync(folder, shelf, uid, cancel).ConfigureAwait(false) is { } key ? await SeenAsync(client, key, cancel).ConfigureAwait(false) : null;
        }
    }

    /// <summary>Read in the folder that the list of messages is read in, so that both name the same change the same way.</summary>
    async Task<OnlineDraft?> SeenAsync(ImapClient client, string id, CancellationToken cancel)
    {
        Position? at = !gmail ? Position.Parse(id) : Position.Number(id) is { } number && (await reader.FindAsync(client, [number], cancel).ConfigureAwait(false)).TryGetValue(number, out var place) ? place : null;
        if (at is not { } there || folders.Last.FirstOrDefault(s => s.Id == there.Shelf) is not { } shelf) return null;
        var folder = await Line.OpenAsync(client, shelf.Path, false, null, cancel, afresh: true).ConfigureAwait(false); if (folder.UidValidity != there.Validity) return null;
        var m = (await Line.FetchAsync(folder, [there.Uid], mapping.Full(false), cancel).ConfigureAwait(false)).FirstOrDefault();
        return m == null || m.Flags?.HasFlag(MessageFlags.Deleted) == true ? null : new(mapping.Header(m, shelf, id), "the same as ever: " + id);
    }
    async Task<string?> KeyAsync(ImapFolder folder, Shelf shelf, uint uid, CancellationToken cancel) => !gmail ? new Position(shelf.Id, folder.UidValidity, uid).Key
        : (await Line.FetchAsync(folder, [uid], mapping.Light(), cancel).ConfigureAwait(false)).FirstOrDefault()?.GMailMessageId is { } number ? Position.Gmail(number) : null;

    public async Task<OnlineDraft> PutAsync(Submission s, CancellationToken cancel)
    {
        using var stream = new MemoryStream(s.Mime, false); using var message = await MimeMessage.LoadAsync(stream, cancel).ConfigureAwait(false);
        // The mailbox is the only one that may know who gets it in secret.
        message.Bcc.Clear(); message.Bcc.AddRange(s.Bcc.Select(b => new MailboxAddress(b.Name, b.Address)));
        var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos;
        // Never repeated by itself, because nobody knows whether the first one arrived. The caller looks for its mark before it tries again.
        return await line.RunAsync(async (client, token) =>
        {
            if (folders.Last.Count == 0) await folders.ListAsync(client, token).ConfigureAwait(false);
            // Without this, an old version couldn't be taken away without also taking what other programs have marked, and every change would leave one more draft behind.
            if (!gmail && !client.Capabilities.Contains(ImapCapability.UidPlus)) throw new MailException(MailError.NotSupported, "This mail service can't replace a draft, so drafts stay on this PC.");
            var drafts = folders.Of(FolderKind.Drafts) ?? folders.Find((await folders.CreateAsync(client, null, "Drafts", token).ConfigureAwait(false)).Id);
            var folder = (ImapFolder)await client.GetFolderAsync(folders.PathOf(drafts.Id), token).ConfigureAwait(false);
            var made = await folder.AppendAsync(format, new AppendRequest(message, MessageFlags.Draft | MessageFlags.Seen, clock.GetUtcNow()), token).ConfigureAwait(false);
            if (made is { } uid)
            {
                var open = await Line.OpenAsync(client, folders.PathOf(drafts.Id), false, null, token, afresh: true).ConfigureAwait(false);
                if (open.UidValidity == uid.Validity && await KeyAsync(open, drafts, uid.Id, token).ConfigureAwait(false) is { } key && await SeenAsync(client, key, token).ConfigureAwait(false) is { } seen) return seen;
            }
            return (await FindAsync(client, null, s.Token, token).ConfigureAwait(false)).Draft ?? throw new MailException(MailError.Timeout, "The mail service doesn't show the draft yet. Correspo will try again.");
        }, cancel, repeat: false, limit: Least + TimeSpan.FromSeconds(s.Mime.Length / 50_000)).ConfigureAwait(false);
    }
}
