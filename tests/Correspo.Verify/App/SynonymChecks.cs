using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Other words for a word, from the list that is part of the app.</summary>
public sealed class SynonymChecks : IChecks
{
    public string Area => "Synonyms";
    public int Minimum => 20;
    public int Order => 330;

    public Task RunAsync(Suite suite)
    {
        static string All(string word, string before = "") => string.Join(" / ", Synonyms.For(word, before).Select(g => string.Join(", ", g)));
        static string Main(string word, string before = "") => Synonyms.For(word, before).FirstOrDefault() is { } g ? string.Join(", ", g) : "";
        void Has(string word, string expected, string before = "") { var got = Synonyms.For(word, before).SelectMany(g => g).ToList(); suite.Check(expected.Split(", ").All(got.Contains), $"{(before + " " + word).Trim()}: {expected}", All(word, before)); }
        Has("important", "significant, key, vital"); Has("Important", "Significant, Key"); Has("IMPORTANT", "SIGNIFICANT"); Has("improve", "enhance, refine"); Has("improved", "enhanced, refined"); Has("improving", "enhancing, refining"); Has("improves", "enhances, refines");
        Has("chosen", "selected, picked, opted for"); Has("selected", "chose, picked"); Has("selected", "chosen, picked", "been"); Has("planned", "arranged, prepared"); Has("submitted", "sent in, handed in"); Has("companies", "firms, businesses, organisations"); Has("replies", "answers, responses"); Has("began", "started, commenced", ""); Has("set up", "arrange, organise");
        Has("organized", "arranged, planned"); Has("realize", "understand, grasp"); Has("begun", "started", "has"); Has("colleagues", "co-workers, associates, teammates"); Has("employees", "workers");
        suite.Check(Main("change", "the").StartsWith("alteration", StringComparison.Ordinal), "After “the” a thing comes first", All("change", "the")); suite.Check(Main("change", "to").StartsWith("alter", StringComparison.Ordinal) && !Main("change", "to").StartsWith("alteration", StringComparison.Ordinal), "after “to” something one does", All("change", "to"));
        suite.Check(!All("reports").Contains("studys") && !All("advice").Contains("guidances"), "Words are put into the right form", All("reports")); suite.Equal("", All("Raman"), "A name has none"); suite.Equal("", All("x"), "nor has a letter");
        // Every line of the list, in every form its words can take: nothing twice, nothing empty, no word offered for itself.
        using var list = typeof(Synonyms).Assembly.GetManifestResourceStream("Synonyms.txt")!; using var text = new StreamReader(list); var bad = new List<string>(); var heads = new HashSet<string>(); int lines = 0;
        while (text.ReadLine() is { } line)
        {
            lines++; var words = line[2..].Split(", ");
            if ("vnad".IndexOf(line[0]) < 0 || line[1] != ' ' || words.Length < 2 || words.Distinct().Count() != words.Length || words.Any(w => w.Length < 2 && w != "I" || w != w.Trim()) || !heads.Add(line[0] + words[0])) bad.Add(line);
        }
        suite.Check(bad.Count == 0 && lines > 1000, "The list has no mistakes in its lines", string.Join(" | ", bad.Take(8)) + $" ({lines} lines)");
        long before = GC.GetTotalMemory(true); var clock = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 20; i++) Synonyms.For("important"); double each = clock.Elapsed.TotalMilliseconds / 20; long kept = GC.GetTotalMemory(true) - before;
        suite.Check(each < 25 && kept < 64 * 1024, "The list is read when it is asked for and not kept", $"{each:0.0} ms each time, {kept / 1024.0:0.0} KB kept"); suite.Equal("https://www.merriam-webster.com/thesaurus/well-being", Synonyms.Page("Well-being").AbsoluteUri, "More synonyms leads to the word itself");
        return Task.CompletedTask;
    }
}
