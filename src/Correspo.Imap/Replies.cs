using MailKit;
using MimeKit;

namespace Correspo.Imap;

/// <summary>What an answer means for the message it answers: the marks replied and forwarded, and the read receipt somebody asked for.</summary>
internal sealed class Replies(Account account, bool gmail, Line line, Folders folders, Reader reader, Whereabouts where, Notes notes, Sending sending, TimeProvider clock)
{
    const int MostFolders = 40;

    /// <summary>Marks the original once an answer went out. A reply names it in In-Reply-To. A forwarded message has no such line, and names it last in References.</summary>
    public async Task MarkAsync(byte[] mime, CancellationToken cancel)
    {
        using var stream = new MemoryStream(mime, false);
        var headers = await HeaderList.LoadAsync(stream, cancel).ConfigureAwait(false);
        string reply = Mapping.Id(headers[HeaderId.InReplyTo]), forward = Mapping.Id(MimeKit.Utils.MimeUtils.EnumerateReferences(headers[HeaderId.References] ?? "").LastOrDefault()), id = reply.Length > 0 ? reply : forward;
        if (id.Length == 0) return;
        var request = reply.Length > 0 ? new StoreFlagsRequest(StoreAction.Add, MessageFlags.Answered) { Silent = true } : new StoreFlagsRequest(StoreAction.Add, [Mapping.Forwarded]) { Silent = true };
        var shelves = gmail ? folders.Last.Where(s => s.Id == Folders.All) : folders.Last.Where(s => s.Holds && s.Kind is FolderKind.Inbox or FolderKind.Archive or FolderKind.Other).OrderBy(s => s.Kind == FolderKind.Other).Take(MostFolders);
        foreach (var shelf in shelves.ToArray())
            if (await line.RunAsync(async (client, token) =>
            {
                var folder = await Line.OpenAsync(client, shelf.Path, true, null, token).ConfigureAwait(false);
                if (folder.Count == 0 || await reader.WithIdAsync(folder, id, token).ConfigureAwait(false) is not { Count: > 0 } found) return false;
                await folder.StoreAsync([.. found.Select(u => new UniqueId(u))], request, token).ConfigureAwait(false);
                return true;
            }, cancel).ConfigureAwait(false)) return;
    }

    /// <summary>Sends one receipt, or never any. The token follows from the message, so asking twice can't send a second one, even after a restart.</summary>
    public async Task<ItemResult> ReceiptAsync(MessageKey key, bool send, CancellationToken cancel)
    {
        try
        {
            var headers = await reader.BytesAsync(key.Id, "HEADER", cancel).ConfigureAwait(false);
            using var stream = new MemoryStream(headers, false);
            var list = await HeaderList.LoadAsync(stream, cancel).ConfigureAwait(false);
            string id = Mapping.Id(list[HeaderId.MessageId]), known = Mapping.ReceiptKey(id.Length > 0 ? id : key.Id);
            if (notes[known] == null && send && Formats.Receipts.AskedBy(headers) is { } asked)
            {
                if ((Position.Number(key.Id) is { } number ? where[number] : Position.Parse(key.Id)) is { } at && folders.Of(FolderKind.Junk)?.Id == at.Shelf) return new(key, false, MailError.Invalid, "Receipts aren't sent for junk mail.");
                // The address the message was written to answers, as far as it is one of the user's own.
                var written = new[] { HeaderId.To, HeaderId.Cc }.SelectMany(h => InternetAddressList.TryParse(list[h] ?? "", out var people) ? people.Mailboxes : []).FirstOrDefault(m => account.IsSelf(m.Address));
                var self = account.Identities.Select(i => i.Address).FirstOrDefault(a => a.Same(written?.Address)) ?? account.Address;
                string token = "mdn-" + Notes.Digest(account.Id + "\n" + (id.Length > 0 ? id : key.Id)), domain = self.Domain.Length > 0 ? self.Domain : "correspo.invalid";
                var mime = Formats.Receipts.Build(self, asked, id, list[HeaderId.Subject] ?? "", clock.GetLocalNow(), token);
                var result = await sending.SubmitAsync(new(account.Id, token, self, [asked], [], [], mime, $"<{token}@{domain}>"), false, cancel).ConfigureAwait(false);
                if (result.Outcome == SubmitOutcome.Rejected) return new(key, false, MailError.Rejected, result.Message);
                if (result.Outcome == SubmitOutcome.Unknown) return new(key, false, MailError.Timeout, "The connection broke while the receipt was being sent. It may have gone out, so Correspo won't send it again.");
            }
            notes.Write([(known, send ? "sent" : "refused")], [key.Id]);
            await TellAsync(key, cancel).ConfigureAwait(false);
            return new(key, true);
        }
        catch (MailException ex) { return new(key, false, ex.Error, ex.Message); }
        catch (Exception ex) when (ex is MailKit.Net.Imap.ImapCommandException or UnreadableException or FormatException) { return new(key, false, MailError.Rejected, "The mail service refused this."); }
    }

    /// <summary>Other mail programs learn from a keyword that the question was answered. Not every server keeps one, and here it is noted anyway.</summary>
    async Task TellAsync(MessageKey key, CancellationToken cancel)
    {
        try
        {
            await line.RunAsync(async (client, token) =>
            {
                var at = gmail ? Position.Number(key.Id) is { } number && (await reader.FindAsync(client, [number], token).ConfigureAwait(false)).TryGetValue(number, out var found) ? found : default : Position.Parse(key.Id) ?? default;
                if (at.Uid == 0) return;
                var folder = await Line.OpenAsync(client, folders.PathOf(at.Shelf), true, at.Validity, token).ConfigureAwait(false);
                if (folder.PermanentFlags.HasFlag(MessageFlags.UserDefined) || folder.PermanentKeywords?.Contains(Mapping.ReceiptSent) == true)
                    await folder.StoreAsync(new UniqueId(at.Uid), new StoreFlagsRequest(StoreAction.Add, [Mapping.ReceiptSent]) { Silent = true }, token).ConfigureAwait(false);
            }, cancel).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MailException or MailKit.Net.Imap.ImapCommandException or UnreadableException) { }
    }
}
