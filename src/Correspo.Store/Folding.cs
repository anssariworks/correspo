using System.Globalization;
using System.Text;

namespace Correspo;

/// <summary>
/// The one folding used for indexed text, queries and snippets: case, accents, tashkeel, tatweel, alef and hamza forms,
/// Arabic digits, width, invisible marks and runs of white space. It works a character at a time so that every folded
/// position maps back to the original spelling.
/// </summary>
internal static class Folding
{
    static readonly string?[] table = new string?[0x10000];

    public static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        Run(text, 0, text.Length, folded, null);
        return folded.ToString();
    }

    /// <summary>Map[i] is the index in <paramref name="text"/> that produced folded character i.</summary>
    public static (string Text, List<int> Map) FoldWithMap(string text, int start, int length)
    {
        var folded = new StringBuilder(length);
        var map = new List<int>(length);
        Run(text, start, start + length, folded, map);
        return (folded.ToString(), map);
    }

    static void Run(string text, int start, int end, StringBuilder folded, List<int>? map)
    {
        int gap = -1;
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            int at = i;
            string? many = null;
            if (c < 128)
            {
                if (c <= ' ' || c == 127) { if (gap < 0) gap = i; continue; }
                if (c is >= 'A' and <= 'Z') c = (char)(c | 0x20);
            }
            else
            {
                if (char.IsHighSurrogate(c) && i + 1 < end && char.IsLowSurrogate(text[i + 1])) many = FoldPair(text.Substring(i++, 2));
                else many = table[c] ??= FoldOne(c);
                if (many.Length == 0) continue;
                if (many == " ") { if (gap < 0) gap = at; continue; }
            }
            if (gap >= 0)
            {
                if (folded.Length > 0) { folded.Append(' '); map?.Add(gap); }
                gap = -1;
            }
            if (many == null) { folded.Append(c); map?.Add(at); }
            else { folded.Append(many); for (int n = 0; n < many.Length; n++) map?.Add(at); }
        }
    }

    static string FoldOne(char c)
    {
        var category = CharUnicodeInfo.GetUnicodeCategory(c);
        if (char.IsSurrogate(c) || char.IsControl(c) || char.IsWhiteSpace(c) || category == UnicodeCategory.OtherNotAssigned) return " ";
        if (IsInvisible(c) || (category == UnicodeCategory.NonSpacingMark && c < 0x900)) return "";
        if (CharUnicodeInfo.GetDecimalDigitValue(c) is >= 0 and var digit) return digit.ToString(CultureInfo.InvariantCulture);
        switch (c)
        {
            case '\u0629': return "\u0647"; // teh marbuta, heh
            case '\u0649' or '\u06CC': return "\u064A"; // alef maksura and Farsi yeh, yeh
            case '\u06A9': return "\u0643"; // keheh, kaf
            case '\u0671': return "\u0627"; // alef wasla, alef
        }
        string parts = c.ToString().Normalize(NormalizationForm.FormKD);
        if (parts.Length == 1 && parts[0] == c) return char.ToLowerInvariant(c).ToString();
        var folded = new StringBuilder();
        foreach (char part in parts) folded.Append(part == c ? part.ToString() : part == ' ' ? " " : FoldOne(part));
        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    static string FoldPair(string pair)
    {
        if (CharUnicodeInfo.GetUnicodeCategory(pair, 0) == UnicodeCategory.OtherNotAssigned) return " ";
        string parts = pair.Normalize(NormalizationForm.FormKD);
        return parts == pair ? pair.ToLowerInvariant() : Fold(parts);
    }

    /// <summary>Bidirectional controls, joiners, soft hyphens and tatweel. They change how text looks, not what it says.</summary>
    public static bool IsInvisible(char c) =>
        c == '\u0640' || (c >= 128 && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format);

    /// <summary>The same word characters as the FTS5 unicode61 tokeniser: letters, numbers and private use.</summary>
    static bool IsWord(string text, int i)
    {
        if (char.IsLowSurrogate(text[i]) && i > 0 && char.IsHighSurrogate(text[i - 1])) i--;
        return CharUnicodeInfo.GetUnicodeCategory(text, i) is <= UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.PrivateUse;
    }

    public static string[] Words(string folded)
    {
        var words = new List<string>();
        int start = -1;
        for (int i = 0; i <= folded.Length; i++)
        {
            bool inside = i < folded.Length && IsWord(folded, i);
            if (inside && start < 0) start = i;
            else if (!inside && start >= 0) { words.Add(folded[start..i]); start = -1; }
        }
        return [.. words];
    }

    /// <summary>Finds consecutive words the way an FTS5 phrase does, whatever punctuation lies between them.</summary>
    /// <param name="prefix">The last word may be only the start of a word in the text.</param>
    public static (int Start, int End)? Find(string folded, string[] words, bool prefix)
    {
        for (int from = 0; from < folded.Length;)
        {
            int start = folded.IndexOf(words[0], from, StringComparison.Ordinal);
            if (start < 0) return null;
            from = start + 1;
            if (start > 0 && IsWord(folded, start - 1)) continue;
            int end = start + words[0].Length;
            bool matched = true;
            for (int n = 1; n < words.Length && matched; n++)
            {
                int next = end;
                while (next < folded.Length && !IsWord(folded, next)) next++;
                matched = next > end && string.CompareOrdinal(folded, next, words[n], 0, words[n].Length) == 0;
                end = next + words[n].Length;
            }
            if (matched && (prefix || end >= folded.Length || !IsWord(folded, end))) return (start, end);
        }
        return null;
    }
}
