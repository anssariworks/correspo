namespace Correspo;

/// <summary>
/// One word of a search: its letters, and what a text may write onto their front. Arabic joins "and", "in", "for", "like" and "the" to the
/// word that follows, so whoever types the plain word means those forms too. The index, the lines under the results, the marks in the rows
/// and those in the open email all go by this.
/// </summary>
/// <param name="Leads">Only the empty one for a word that stands as it is written.</param>
internal sealed record Stem(string Core, string[] Leads)
{
    const string Article = "ال";
    static readonly string[] none = [""];
    /// <summary>"And" and "so" may stand before all the others.</summary>
    static string[] Joined(params string[] inner) => [.. inner.SelectMany(i => new[] { i, "و" + i, "ف" + i })];
    /// <summary>For a word without its article, for a word of two letters, and for what follows an article that was typed. There the article may also be the word's own beginning, as in التزام.</summary>
    static readonly string[] plain = Joined("", "ب", "ك", "ل", "ال", "لل", "بال", "كال"), brief = ["", .. Joined("ال", "لل", "بال", "كال")], definite = Joined("ال", "لل", "بال", "كال", "الال", "لال", "للال", "بالال", "كالال");

    /// <param name="exact">In quotation marks a word is meant as it stands.</param>
    /// <param name="alone">Two letters with one more in front are often another word. Beside others that can't mislead.</param>
    public static Stem Of(string word, bool exact, bool alone) =>
        exact || word.Length < 2 || !word.All(c => c is >= '\u0620' and <= '\u06FF' && char.IsLetter(c)) ? new(word, none)
        : word.Length > 3 && word.StartsWith(Article, StringComparison.Ordinal) ? new(word[Article.Length..], definite)
        : new(word, word.Length == 2 && alone ? brief : plain);

    public bool Varies => Leads.Length > 1;
    /// <summary>Where this word ends if it begins at <paramref name="start"/> of a folded text, or -1.</summary>
    /// <param name="open">It may be only the start of a word there.</param>
    public int Ends(string folded, int start, bool open)
    {
        foreach (string lead in Leads)
        {
            int core = start + lead.Length, end = core + Core.Length;
            if (end <= folded.Length && string.CompareOrdinal(folded, start, lead, 0, lead.Length) == 0 && string.CompareOrdinal(folded, core, Core, 0, Core.Length) == 0
                && (open || end == folded.Length || !Folding.IsWord(folded, end))) return end;
        }
        return -1;
    }
}
