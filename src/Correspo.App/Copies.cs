using Correspo;

namespace Correspo.Shell;

/// <summary>The copies of mail, attachments and internet pictures on this PC: how much room they take, how much they may, and clearing them.</summary>
sealed class Copies(Mailbox mail, KeptPictures pictures)
{
    /// <summary>In megabytes, as the settings offer them.</summary>
    internal static readonly int[] Rooms = [250, 500, 1024, 2048, 5120], Ages = [0, 30, 90, 365];
    internal const int Usual = 1024;

    internal readonly record struct Sizes(long Mail, long Files, long Pictures, long Index) { public long All => Mail + Files + Pictures; }

    public async Task<Sizes> SizesAsync(CancellationToken cancel)
    {
        var here = await mail.CopiesAsync(cancel); return new(here.Mail, here.Files, await Task.Run(pictures.Size, cancel), here.Index);
    }
    public async Task ClearAsync(CancellationToken cancel) { await mail.ClearCopiesAsync(cancel); await Task.Run(pictures.Clear, cancel); }

    /// <summary>More than half of the room is for emails, since they are what has to be there at once.</summary>
    public void Limit(int megabytes, int days)
    {
        long room = (long)megabytes << 20; TimeSpan? age = days > 0 ? TimeSpan.FromDays(days) : null;
        mail.LimitCopies(room * 56 / 100, room * 37 / 100, age);
        pictures.Budget = room * 7 / 100; pictures.Lasting = age is { } a && a < KeptPictures.Longest ? a : KeptPictures.Longest; _ = Task.Run(pictures.Tidy);
    }
}
