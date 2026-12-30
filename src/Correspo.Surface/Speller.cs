using System.Globalization;
using System.Runtime.InteropServices;

namespace Correspo.Surface;

/// <summary>
/// Asks the spell checker of Windows what a misspelt word could be. The browser marks such a word with the same checker, but the menu it hands over has room for the proposals and never their words.
/// Nothing of it is loaded before somebody opens the menu on a marked word, and nothing stays afterwards.
/// </summary>
static class Speller
{
    const int Most = 5;
    /// <summary>Loading a language for the first time takes a moment. A menu that waits longer than this is worse than one without proposals.</summary>
    static readonly TimeSpan patience = TimeSpan.FromMilliseconds(900);

    /// <returns>The proposals, best first. Empty when there are none or Windows has no checker for any language of this PC.</returns>
    public static async Task<IReadOnlyList<string>> ForAsync(string word)
    {
        if (word.Length == 0) return [];
        // The keyboards of this PC are known to the window's thread only.
        var languages = Languages(word);
        try { return await Task.Run(() => Ask(word, languages)).LetGo().WaitAsync(patience).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { return []; }
    }
    /// <summary>Adds a word to the dictionary of this person on this PC, for every program.</summary>
    public static async Task<bool> LearnAsync(string word)
    {
        var languages = Languages(word);
        try
        {
            return await Task.Run(() =>
            {
                var factory = Factory(); bool done = false;
                foreach (string language in languages.Where(l => Knows(factory, l))) { factory.CreateSpellChecker(language, out var checker); try { checker.Add(word); done = true; } finally { Marshal.ReleaseComObject(checker); } }
                Marshal.ReleaseComObject(factory); return done;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether a word is wrong in every language this person writes in, which is when the text marks it.</summary>
    public static async Task<bool> WrongAsync(string word)
    {
        // A dictionary has nothing to say about a word in other letters, and takes it for right.
        bool arabic = Arabic(word); var languages = Languages(word).Where(l => l.StartsWith("ar", StringComparison.OrdinalIgnoreCase) == arabic).ToArray();
        try
        {
            return await Task.Run(() =>
            {
                var factory = Factory(); bool asked = false;
                try
                {
                    foreach (string language in languages.Where(l => Knows(factory, l)))
                    {
                        factory.CreateSpellChecker(language, out var checker);
                        try { asked = true; checker.Check(word, out var errors); try { if (errors.Next(out var error) != 0) return false; Marshal.Release(error); } finally { Marshal.ReleaseComObject(errors); } }
                        finally { Marshal.ReleaseComObject(checker); }
                    }
                    return asked;
                }
                finally { Marshal.ReleaseComObject(factory); }
            }).LetGo().WaitAsync(patience).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    static IReadOnlyList<string> Ask(string word, IReadOnlyList<string> languages)
    {
        var factory = Factory();
        try
        {
            foreach (string language in languages.Where(l => Knows(factory, l)))
            {
                factory.CreateSpellChecker(language, out var checker);
                try
                {
                    checker.Suggest(word, out var found); List<string> all = [];
                    try { var one = new string[1]; while (all.Count < Most && found.Next(1, one, IntPtr.Zero) == 0) if (!string.IsNullOrWhiteSpace(one[0]) && one[0] != word) all.Add(one[0]); }
                    finally { Marshal.ReleaseComObject(found); }
                    if (all.Count > 0) return all;
                }
                finally { Marshal.ReleaseComObject(checker); }
            }
            return [];
        }
        finally { Marshal.ReleaseComObject(factory); }
    }
    static bool Knows(ISpellCheckerFactory factory, string language) { factory.IsSupported(language, out int yes); return yes != 0; }
    /// <summary>The languages this person writes in: the one of Windows, those of the keyboards, and English last. A word in Arabic letters is asked of Arabic first.</summary>
    static IReadOnlyList<string> Languages(string word)
    {
        var all = new[] { CultureInfo.CurrentUICulture }.Concat(System.Windows.Input.InputLanguageManager.Current.AvailableInputLanguages?.OfType<CultureInfo>() ?? []).Select(c => c.Name).Append("en-US").Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        bool arabic = Arabic(word); return [.. all.OrderBy(n => n.StartsWith("ar", StringComparison.OrdinalIgnoreCase) == arabic ? 0 : 1)];
    }
    static bool Arabic(string word) => word.Any(c => c is >= '\u0600' and <= '\u06FF');
    static ISpellCheckerFactory Factory() => (ISpellCheckerFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"), true)!)!;

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISpellCheckerFactory
    {
        void SupportedLanguages(out IEnumString languages);
        void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language, out int supported);
        void CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language, out ISpellChecker checker);
    }
    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISpellChecker
    {
        void LanguageTag([MarshalAs(UnmanagedType.LPWStr)] out string tag);
        void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError errors);
        void Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString proposals);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
    }
    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumSpellingError { [PreserveSig] int Next(out IntPtr error); }
    [ComImport, Guid("00000101-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumString
    {
        [PreserveSig] int Next(int count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] strings, IntPtr fetched);
    }
}
