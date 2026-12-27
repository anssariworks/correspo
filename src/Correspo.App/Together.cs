using Correspo.Outgoing;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>
/// The mailbox of a person with several accounts. All of them share one index, one set of drafts and one Outbox, so their mail can be listed, searched and counted together or one by one.
/// With one account nothing of this exists, and the account keeps its own folder.
/// </summary>
static class Together
{
    /// <summary>What a service remembers of its own mailbox. It stays with the account.</summary>
    const string Service = "service";
    const string Note = "from.txt";
    public static bool Applies(AccountBook book) => book.All.Count > 1 || Directory.Exists(book.Shared) || Directory.Exists(book.Shared + ".new");

    /// <summary>
    /// Makes the shared folder the first time, out of the one of the account that was used last: its files are moved, so nothing is fetched again. The drafts and signatures of the others are copied.
    /// The mailboxes must be closed. A crash on the way loses nothing, and the next start goes on from there.
    /// </summary>
    public static async Task PrepareAsync(AccountBook book, TimeProvider clock, CancellationToken cancel)
    {
        var ids = book.All.Select(a => a.Id).ToList(); string home = book.Shared, part = home + ".new", note = Path.Combine(part, Note);
        if (!Directory.Exists(home))
        {
            Directory.CreateDirectory(part);
            if (!File.Exists(note)) File.WriteAllText(note, ids.Where(id => Directory.Exists(Path.Combine(book.FolderOf(id), "index"))).MaxBy(id => Directory.EnumerateFiles(Path.Combine(book.FolderOf(id), "index")).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max()) ?? "");
            if (File.ReadAllText(note) is { Length: > 0 } first && Directory.Exists(book.FolderOf(first)))
            {
                List<(string From, string To)> moved = [];
                try { foreach (var entry in Directory.GetFileSystemEntries(book.FolderOf(first)).Where(e => Path.GetFileName(e) != Service)) { string to = Path.Combine(part, Path.GetFileName(entry)); Directory.Move(entry, to); moved.Add((entry, to)); } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Something still holds a file. The account goes back to where it was and works alone as before.
                    foreach (var (from, to) in Enumerable.Reverse(moved)) try { Directory.Move(to, from); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return; }
                    File.Delete(note); throw new MailException(MailError.Conflict, "Windows is still using some files of this mailbox, so the accounts can't be shown together yet. Close Correspo and open it again.", ex);
                }
            }
            File.Delete(note); Directory.Move(part, home);
        }
        foreach (string folder in ids.Select(book.FolderOf).Where(f => Directory.Exists(Path.Combine(f, "drafts"))))
        {
            using (var here = new DraftStore(Path.Combine(home, "drafts"), clock)) using (var there = new DraftStore(Path.Combine(folder, "drafts"), clock))
                await here.TakeAsync(there, "This message was waiting to be sent when your accounts were put together. Look in Sent Items first, and send it again if it isn't there.", cancel).ConfigureAwait(false);
            string events = Path.Combine(folder, "events"), all = Path.Combine(home, "events");
            if (Directory.Exists(events)) { Directory.CreateDirectory(all); foreach (var e in Directory.GetFileSystemEntries(events)) if (Path.Combine(all, Path.GetFileName(e)) is var to && !Path.Exists(to)) Directory.Move(e, to); }
            // The index and the learned words are made anew from the mail. What only existed here is kept beside it.
            foreach (string made in new[] { "index", "typing" }) if (Path.Combine(folder, made) is var gone && Directory.Exists(gone)) Directory.Delete(gone, true);
            foreach (string own in new[] { "outbox", "drafts" }) if (Path.Combine(folder, own) is var old && Directory.Exists(old)) Directory.Move(old, old + ".moved-" + clock.GetUtcNow().ToString("yyyyMMddHHmmss"));
        }
    }
    /// <summary>Removes an account with everything it kept here, while no mailbox is open.</summary>
    public static async Task RemoveAsync(AccountBook book, string id, TimeProvider clock)
    {
        if (book.All.Any(a => a.Id != id) && Directory.Exists(book.Shared))
        {
            if (Directory.Exists(Path.Combine(book.Shared, "drafts"))) using (var drafts = new DraftStore(Path.Combine(book.Shared, "drafts"), clock)) await drafts.ForgetAsync(id, CancellationToken.None).ConfigureAwait(false);
            // Nothing of the person may stay: not their drafts of events, not what the company directory said of them, and no word learned from their mail.
            UnsavedEvent.Forget(book.Shared, id); File.Delete(Path.Combine(book.Shared, CompanySignatures.DetailsFile)); await PhraseBook.AnewAsync(SuggestedWords.FolderIn(book.Shared)).ConfigureAwait(false);
            await Mailbox.KeepOnlyAsync(Path.Combine(book.Shared, "index"), [.. book.All.Where(a => a.Id != id).Select(a => a.Mailbox)]).ConfigureAwait(false);
        }
        book.Remove(id);
    }
}
