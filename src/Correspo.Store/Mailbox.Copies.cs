namespace Correspo;

/// <summary>What of a mailbox lies on this PC only so that it is there at once.</summary>
/// <param name="Mail">The readable form of emails and the pictures in them.</param>
/// <param name="Files">Attachments that were opened.</param>
/// <param name="Index">The list of the mail and its search. It is no copy to be cleared: without it there is nothing to show.</param>
public readonly record struct CopySizes(long Mail, long Files, long Index);

// The copies that make mail open at once: how much there is, how much there may be, and clearing them. Everything else in the folder stays as it is.
public sealed partial class Mailbox
{
    string ClearedFile => Path.Combine(directory, "cleared");
    TimeSpan? age;
    long? cleared;

    /// <summary>Copies of mail from before this moment were cleared, so they come back when somebody opens them and not by themselves.</summary>
    long Cleared => cleared ??= File.Exists(ClearedFile) ? File.GetLastWriteTimeUtc(ClearedFile).Ticks : long.MinValue;
    long Aged => age is { } a ? (clock.GetUtcNow() - a).UtcTicks : long.MinValue;
    /// <summary>Older mail than this isn't kept ahead of anybody opening it.</summary>
    long Since => Math.Max(Cleared, Aged);

    public Task<CopySizes> CopiesAsync(CancellationToken cancel)
    {
        _ = Store;
        return Task.Run(async () =>
        {
            long mail = await Store.ReadAsync((db, _) => Kept.Size(db), cancel).ConfigureAwait(false);
            long whole = new DirectoryInfo(directory).EnumerateFiles("index.db*").Sum(f => f.Length);
            return new CopySizes(mail, files.Size(), Math.Max(0, whole - mail));
        }, cancel);
    }

    public Task ClearCopiesAsync(CancellationToken cancel)
    {
        _ = Store;
        return Task.Run(async () =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            try { await File.WriteAllTextAsync(ClearedFile, "", cancel).ConfigureAwait(false); File.SetLastWriteTimeUtc(ClearedFile, now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // until the next start then
            cleared = now.Ticks;
            await Store.WriteAsync(db => { Kept.Clear(db); return true; }, cancel).ConfigureAwait(false);
            files.Clear();
            await Store.TidyAsync(always: true).ConfigureAwait(false);
        }, cancel);
    }

    /// <param name="older">Copies of older mail, and of files that nobody opened for this long, are cleared even where there is room.</param>
    public void LimitCopies(long mail, long attachments, TimeSpan? older)
    {
        if ((KeptBudget, files.Budget, age) == (mail, attachments, older)) return;
        (KeptBudget, files.Budget, age) = (mail, attachments, older); keeper.Notify();
    }
}
