using System.Globalization;

namespace Correspo.Shell;

public enum Hours { TwentyFour, Twelve }

/// <summary>
/// How a time of day is written in all of Correspo: "14:30" or "2:30 PM". It is decided here and nowhere else, in the culture that every part of the program writes with.
/// So a place that shows a time asks for the usual forms of .NET, "t" above all, and follows by itself. A pattern of its own, such as "HH:mm", would not.
/// What is stored and what is sent is written with the invariant culture and never hears of this.
/// </summary>
public static class DayClock
{
    static CultureInfo own = CultureInfo.CurrentCulture;
    public static Hours Now { get; private set; }
    /// <summary>The other way of writing was chosen while windows are open.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Gives the program a culture of its own, the one of Windows in everything but the time. Before the first window, because WPF keeps the culture it finds at its start.
    /// That is also why the choice changes this one object from then on, and never puts another in its place.
    /// </summary>
    internal static void Begin(CultureInfo? region = null)
    {
        own = (CultureInfo)(region ?? CultureInfo.CurrentCulture).Clone(); Write();
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = own;
    }
    internal static void Use(Hours hours)
    {
        // A number that a later version wrote counts as the clock everybody starts with.
        var next = hours == Hours.Twelve ? Hours.Twelve : Hours.TwentyFour; if (next == Now) return;
        Now = next; Write(); Changed?.Invoke();
    }
    /// <summary>A full hour beside the calendar, where there is no room for more: "14:00" or "2 PM".</summary>
    public static string Hour(DateTime time) => time.ToString(Now == Hours.Twelve ? "h tt" : "t", CultureInfo.CurrentCulture);
    /// <summary>What a field for a time takes, for the line that says so: "09:30 or 14:00".</summary>
    public static string Example => $"{CalendarTime.Clock(DateTime.Today.AddHours(9.5))} or {CalendarTime.Clock(DateTime.Today.AddHours(14))}";
    /// <summary>Has a part of an open window write its times anew when the other clock is chosen, for texts that are otherwise written once.</summary>
    /// <param name="now">Whether they are written right away as well.</param>
    internal static T Timed<T>(this T view, Action write, bool now = false) where T : FrameworkElement
    {
        var written = Now; void Again() { if (written == Now) return; written = Now; write(); }
        view.Loaded += (_, _) => { Changed -= Again; Changed += Again; Again(); }; view.Unloaded += (_, _) => Changed -= Again;
        if (now) write(); return view;
    }
    static void Write()
    {
        if (own.IsReadOnly) return;
        var form = own.DateTimeFormat; bool half = Now == Hours.Twelve;
        // The words of Correspo are English, so these two are as well. Some regions have none at all, and "2:30" alone would be either half of the day.
        form.AMDesignator = "AM"; form.PMDesignator = "PM";
        form.ShortTimePattern = half ? "h:mm tt" : "HH:mm"; form.LongTimePattern = half ? "h:mm:ss tt" : "HH:mm:ss";
    }
}
