namespace Correspo.Formats;

/// <summary>
/// One limit for the whole preparation of an email, whatever it is made of. Work that is part of it asks here as it goes along and stops when the time is up, so a crafted email
/// keeps no processor busy. A large email gets more time than a small one.
/// </summary>
static class Patience
{
    /// <summary>The time is up. Whoever began the watch says what is shown instead.</summary>
    public sealed class Over() : Exception("This email takes too long to prepare.");

    /// <summary>For an email of any size. The checks set it to nothing.</summary>
    internal static TimeSpan Limit = TimeSpan.FromSeconds(12);
    const double LettersPerSecond = 150_000;
    [ThreadStatic] static long until;

    /// <summary>Begins the watch for this thread. Inside another one it changes nothing, so an email has one limit and not several.</summary>
    public static Watch Begin(long letters)
    {
        if (until != 0) return default;
        until = Math.Max(1, Environment.TickCount64 + (long)(Limit.TotalMilliseconds * (1 + letters / LettersPerSecond / 12)));
        return new(true);
    }

    public static bool Spent => until != 0 && Environment.TickCount64 >= until;
    public static void Check() { if (Spent) throw new Over(); }

    public readonly struct Watch(bool mine) : IDisposable { public void Dispose() { if (mine) until = 0; } }
}
