using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace Correspo.Imap;

/// <summary>
/// The user's own copy of what was sent. Gmail files one by itself. On other servers it is stored in Sent exactly once: the copy waits on the disk until the server has it, and before storing it the folder is
/// searched, because an earlier attempt or the server itself may already have put it there. A service that is known to do that gets a few seconds for it.
/// </summary>
internal sealed class SentCopies(string directory, Account account, bool gmail, bool files, Line line, Folders folders, Reader reader, TimeProvider clock, Action changed)
{
    static readonly TimeSpan Wait = TimeSpan.FromSeconds(20), Least = TimeSpan.FromMinutes(2), Kept = TimeSpan.FromDays(30);
    readonly SemaphoreSlim turn = new(1);
    readonly string waiting = Path.Combine(directory, "sent");
    string At(string digest) => Path.Combine(waiting, digest + ".eml");

    /// <summary>Whether the message with this token stands in the mailbox, which proves that it was accepted.</summary>
    public async Task<bool> FindAsync(string token, CancellationToken cancel)
    {
        if (folders.Last.Count == 0) await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
        string[] ids = [.. account.Identities.Select(i => i.Address.Domain).Append(account.Address.Domain).Append("correspo.invalid").Where(d => d.Length > 0).Distinct().Select(d => $"{token}@{d}")];
        // A message to oneself comes back into the Inbox, which proves the same.
        foreach (string shelf in gmail ? [Folders.All, Folders.Trash] : new[] { folders.Of(FolderKind.Sent)?.Id, Folders.Inbox }.OfType<string>())
            if (await line.RunAsync((client, token) => SeekAsync(client, shelf, ids, token), cancel).ConfigureAwait(false) != null) return true;
        return false;
    }

    async Task<Position?> SeekAsync(ImapClient client, string shelf, IReadOnlyList<string> ids, CancellationToken cancel)
    {
        var folder = await Line.OpenAsync(client, folders.PathOf(shelf), false, null, cancel, afresh: true).ConfigureAwait(false);
        if (folder.Count == 0) return null;
        foreach (string id in ids) if (await reader.WithIdAsync(folder, id, cancel).ConfigureAwait(false) is [.., var uid]) return new(shelf, folder.UidValidity, uid);
        // A search index may lag behind, so the newest messages are looked at directly. Gmail notes the id a message came with if it replaces it.
        var newest = await folder.FetchAsync(Math.Max(0, folder.Count - 50), -1, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ["X-Google-Original-Message-ID"]), cancel).ConfigureAwait(false);
        return newest.LastOrDefault(m => ids.Contains(Mapping.Id(m.Envelope?.MessageId)) || ids.Contains(Mapping.Id(m.Headers?["X-Google-Original-Message-ID"]))) is { } found ? new(shelf, folder.UidValidity, found.UniqueId.Id) : null;
    }

    public void Prepare(string digest, Submission s)
    {
        if (gmail) return;
        try
        {
            Directory.CreateDirectory(waiting);
            using var input = new MemoryStream(s.Mime, false);
            using var message = MimeMessage.Load(input);
            // Only the sender's own copy says who got it in secret.
            message.Bcc.Clear(); message.Bcc.AddRange(s.Bcc.Select(b => new MailboxAddress(b.Name, b.Address)));
            using var output = new FileStream(At(digest), FileMode.Create, FileAccess.Write);
            message.WriteTo(output);
            output.Flush(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MailException(MailError.Invalid, "Correspo couldn't write to its own folder, so nothing was sent. Check that the disk isn't full.", ex); }
    }
    public void Discard(string digest) { try { File.Delete(At(digest)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    /// <summary>Stores the copy right away if the server answers soon. Otherwise it is stored later, and the message counts as sent all the same.</summary>
    public async Task<MessageKey?> KeepAsync(string digest, Action stored)
    {
        try { return await StoreAsync(digest, stored, CancellationToken.None).LetGo().WaitAsync(Wait).ConfigureAwait(false); }
        catch (Exception ex) when (ex is MailException or ImapCommandException or UnreadableException or OperationCanceledException or IOException or TimeoutException or ObjectDisposedException) { return null; }
    }

    async Task<MessageKey?> StoreAsync(string digest, Action stored, CancellationToken cancel)
    {
        await turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (!File.Exists(At(digest))) { stored(); return null; }
            using var stream = new MemoryStream(await File.ReadAllBytesAsync(At(digest), cancel).ConfigureAwait(false), false);
            using var message = await MimeMessage.LoadAsync(stream, cancel).ConfigureAwait(false);
            if (folders.Last.Count == 0) await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
            string sent = folders.Of(FolderKind.Sent)?.Id ?? (await line.RunAsync((client, token) => folders.CreateAsync(client, null, "Sent", token), cancel).ConfigureAwait(false)).Id;
            string[] ids = [Mapping.Id(message.MessageId)];
            foreach (int seconds in files ? new[] { 1, 2, 4 } : [])
            {
                if (await line.RunAsync((client, token) => SeekAsync(client, sent, ids, token), cancel).ConfigureAwait(false) != null) break;
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancel).ConfigureAwait(false);
            }
            var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos;
            // Searched on every attempt, so one whose answer was lost isn't repeated.
            var at = await line.RunAsync(async (client, token) =>
            {
                if (await SeekAsync(client, sent, ids, token).ConfigureAwait(false) is { } there) return there;
                var folder = await client.GetFolderAsync(folders.PathOf(sent), token).ConfigureAwait(false);
                var made = await folder.AppendAsync(format, new AppendRequest(message, MessageFlags.Seen, clock.GetUtcNow()), token).ConfigureAwait(false);
                return made is { } uid ? new Position(sent, uid.Validity, uid.Id) : await SeekAsync(client, sent, ids, token).ConfigureAwait(false);
            }, cancel, limit: Least + TimeSpan.FromSeconds(stream.Length / 50_000)).ConfigureAwait(false);
            stored(); Discard(digest); changed();
            return at is { Validity: > 0 } known ? new(account.Id, known.Key) : null;
        }
        finally { turn.Release(); }
    }

    /// <summary>Stores what an earlier session or a lost connection left waiting, and clears away copies of messages that never went out.</summary>
    public async Task ResumeAsync(Func<string, Trace> trace, Action<string> stored, CancellationToken cancel)
    {
        if (!Directory.Exists(waiting)) return;
        foreach (string file in Directory.GetFiles(waiting, "*.eml"))
        {
            string digest = Path.GetFileNameWithoutExtension(file);
            if (trace(digest) == Trace.Accepted) await StoreAsync(digest, () => stored(digest), cancel).ConfigureAwait(false);
            else if (trace(digest) is Trace.Stored or Trace.Refused || clock.GetUtcNow() - File.GetLastWriteTimeUtc(file) > Kept) Discard(digest);
        }
    }
}
