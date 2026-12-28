using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Shell;

namespace Correspo.Shell;

/// <summary>Whose new mail is announced.</summary>
public enum NoticeFrom { Everyone, Known, Direct }

/// <summary>When new mail may be announced, for whom, and what the taskbar button says. All of it is looked at when mail arrives, and nothing runs in between.</summary>
static class Notices
{
    /// <summary>Why it is quiet now, or null. The mail itself arrives all the same.</summary>
    /// <param name="now">The time on this PC's clock.</param>
    internal static string? Quiet(Settings p, DateTimeOffset now, bool meeting)
    {
        if (p.PausedUntil is { } until && now < until) return "paused"; if (p.QuietMeetings && meeting) return "meeting"; var local = now.DateTime;
        if (p.QuietDays.Contains(local.DayOfWeek)) return "day"; return p.QuietHours && Within(TimeOnly.FromDateTime(local), Time(p.QuietFrom, 18), Time(p.QuietTo, 8)) ? "hours" : null;
    }
    /// <summary>From the evening to the morning goes over midnight. The same time twice means the whole day.</summary>
    static bool Within(TimeOnly t, TimeOnly from, TimeOnly to) => from == to || (from < to ? t >= from && t < to : t >= from || t < to);
    internal static TimeOnly Time(string text, int usual) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : new(usual, 0);
    /// <summary>The morning a pause "until tomorrow" ends: when the quiet hours do, and at eight without them.</summary>
    internal static DateTimeOffset Morning(Settings p, DateTimeOffset now) { var at = now.Date.AddDays(1) + (p.QuietHours ? Time(p.QuietTo, 8) : new TimeOnly(8, 0)).ToTimeSpan(); return new(at, now.Offset); }
    internal static string Until(DateTimeOffset until, DateTimeOffset now) => until.Date == now.Date ? $"{until:t}" : until.Date == now.Date.AddDays(1) ? $"{until:t} tomorrow" : $"{until:dddd d MMMM, t}";

    public static void Pause(Desk desk, DateTimeOffset? until)
    {
        desk.Pref.PausedUntil = until; desk.SavePreferences(); desk.Say(until is { } u ? $"No notices of new mail until {Until(u, desk.Work.Now)}." : "Notices of new mail are back.", until == null ? null : "Resume", until == null ? null : () => Pause(desk, null));
    }
    /// <summary>Picks what is worth a notice: from the accounts and the people the user wants to hear of.</summary>
    internal static async Task<List<MessageHeader>> WantedAsync(Desk desk, IReadOnlyList<MessageHeader> fresh)
    {
        var p = desk.Pref; var work = desk.Work; var all = new List<MessageHeader>(); var accounts = work.Mailbox.Accounts;
        foreach (var h in fresh)
        {
            if (accounts.FirstOrDefault(a => a.Id == h.Key.Account) is { } of && p.QuietAccounts.Contains(Account.OwnerOf(accounts, of)?.Id ?? of.Id)) continue;
            if (p.NoticeFrom == NoticeFrom.Direct && !h.To.Any(t => accounts.Any(a => a.IsSelf(t.Address)))) continue;
            if (p.NoticeFrom == NoticeFrom.Known && !await work.Mailbox.WrittenToAsync(h.From.Address, work.Life)) continue;
            all.Add(h);
        }
        return all;
    }

#if CHECKS
    internal static Action? Sounded;
#endif
    /// <summary>The sound Windows itself has for new mail. It is chosen in Windows, and whoever has none there hears none.</summary>
    internal static void Sound()
    {
#if CHECKS
        Sounded?.Invoke();
#else
        _ = PlaySoundW("MailBeep", 0, 0x00010000 | 0x0001 | 0x0002 | 0x00200000);
#endif
    }
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySoundW(string sound, nint module, uint flags);

    /// <summary>The number of unread emails on the taskbar button.</summary>
    internal static ImageSource Count(int n)
    {
        string text = n > 99 ? "99" : n.ToString(CultureInfo.InvariantCulture); var white = Brushes.White; var red = ColorOf("#D13438"); var picture = new DrawingGroup();
        picture.Children.Add(new GeometryDrawing(red, null, new RectangleGeometry(new(0, 0, 16, 16), 8, 8)));
        var letters = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), text.Length > 1 ? 10 : 12, white, 1).BuildGeometry(new()); var box = letters.Bounds;
        letters = letters.Clone(); letters.Transform = new TranslateTransform(8 - box.X - box.Width / 2, 8 - box.Y - box.Height / 2); picture.Children.Add(new GeometryDrawing(white, null, letters)); var image = new DrawingImage(picture); image.Freeze(); return image;
    }
    internal static ImageSource Dot() { var dot = new DrawingImage(new GeometryDrawing(ColorOf("#E8872D"), null, new EllipseGeometry(new Point(8, 8), 7, 7))); dot.Freeze(); return dot; }
}
