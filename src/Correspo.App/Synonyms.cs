using System.Reflection;

namespace Correspo.Shell;

/// <summary>
/// Other words for a word, from a small list that is part of Correspo. The list is read when somebody asks and forgotten right after, so it takes no memory
/// while mail is read or written, and no word leaves the PC.
/// </summary>
static class Synonyms
{
    enum Form { Plain, Plural, Third, Past, Ing }
    const int PerKind = 7;

    /// <summary>A page about the word on the web, for the times when the list is not enough.</summary>
    public static Uri Page(string word) => new("https://www.merriam-webster.com/thesaurus/" + Uri.EscapeDataString(word.ToLowerInvariant()));

    /// <param name="before">The word before it, which often tells a verb from a noun and "chose" from "chosen".</param>
    /// <returns>Words in the same form and with the same capitals, one group for each kind of word.</returns>
    public static IReadOnlyList<IReadOnlyList<string>> For(string word, string before = "")
    {
        string low = word.ToLowerInvariant().Replace('’', '\''); if (low.Length is < 2 or > 30) return [];
        var found = Search(low, before.ToLowerInvariant());
        if (found.Count == 0 && low.Contains("iz")) found = [.. Search(low.Replace("iz", "is"), before.ToLowerInvariant()).Select(g => (IReadOnlyList<string>)[.. g.Select(American)])];
        bool loud = word.Length > 1 && word.All(c => !char.IsLower(c)), tall = char.IsUpper(word[0]);
        return loud || tall ? [.. found.Select(g => (IReadOnlyList<string>)[.. g.Select(w => loud ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]) + w[1..])])] : found;
    }

    static List<IReadOnlyList<string>> Search(string word, string before)
    {
        // What the word could be a form of. A line of the list starts with the kind of its words: v, n, a or d.
        var readings = new Dictionary<(char Kind, string Word), Form>();
        foreach (char kind in "vnad") readings[(kind, word)] = Form.Plain;
        void Could(char kind, Form form, params string[] bases) { foreach (string b in bases) if (b.Length > 1) readings.TryAdd((kind, b), form); }
        if (word.EndsWith('s')) foreach (var (kind, form) in new[] { ('v', Form.Third), ('n', Form.Plural) }) { Could(kind, form, word[..^1]); if (word.EndsWith("es")) Could(kind, form, word[..^2]); if (word.EndsWith("ies")) Could(kind, form, word[..^3] + "y"); }
        if (word.EndsWith("ed")) { Could('v', Form.Past, word[..^1], word[..^2]); if (word.EndsWith("ied")) Could('v', Form.Past, word[..^3] + "y"); if (word.Length > 4 && word[^3] == word[^4]) Could('v', Form.Past, word[..^3]); }
        if (word.EndsWith("ing")) { Could('v', Form.Ing, word[..^3], word[..^3] + "e"); if (word.Length > 5 && word[^4] == word[^5]) Could('v', Form.Ing, word[..^4]); }
        foreach (var (verb, forms) in irregular) if (forms.Past == word || forms.Done == word) Could('v', Form.Past, verb);
        foreach (var (one, many) in plurals) if (many == word) Could('n', Form.Plural, one);

        bool done = before is "is" or "are" or "was" or "were" or "be" or "been" or "being" or "has" or "have" or "had" or "get" or "got" || before.EndsWith("'ve") || before.EndsWith("’ve");
        Dictionary<char, (List<string> Own, List<string> Others)> groups = [];
        using var list = Assembly.GetExecutingAssembly().GetManifestResourceStream("Synonyms.txt"); if (list == null) return [];
        using var text = new StreamReader(list);
        while (text.ReadLine() is { } line)
        {
            if (line.Length < 3) continue; char kind = line[0]; var words = line[2..].Split(", ");
            for (int i = 0; i < words.Length; i++)
            {
                if (!readings.TryGetValue((kind, words[i]), out var form)) continue;
                if (!groups.TryGetValue(kind, out var group)) groups[kind] = group = ([], []);
                // The line that is about the word itself comes first. From the others only the word that the line is about is close enough.
                foreach (string other in i == 0 ? words.Skip(1) : [words[0]]) if (Shape(other, form, done) is { } shaped) (i == 0 ? group.Own : group.Others).Add(shaped);
            }
        }
        // "The change" is a thing, "to change" is something one does.
        string order = before is "the" or "a" or "an" or "this" or "that" or "these" or "those" or "our" or "your" or "my" or "their" or "his" or "her" or "its" or "any" or "some" or "no" ? "nvad"
            : before is "to" or "will" or "can" or "could" or "would" or "should" or "may" or "might" or "must" or "please" or "we" or "i" or "you" or "they" ? "vnad" : readings.ContainsKey(('v', word)) && !word.EndsWith("ing") ? "avnd" : "vnad";
        return [.. order.Where(groups.ContainsKey).Select(k => (IReadOnlyList<string>)[.. groups[k].Own.Concat(groups[k].Others).Where(w => w != word).Distinct().Take(PerKind)]).Where(g => g.Count > 0)];
    }

    static string? Shape(string phrase, Form form, bool done)
    {
        if (form == Form.Plain) return phrase;
        int gap = phrase.IndexOf(' ');
        if (form == Form.Plural)
        {
            if (single.Contains(phrase)) return null;
            int of = phrase.IndexOf(" of "); if (of < 0) of = phrase.IndexOf(" in "); string head = of > 0 ? phrase[..of] : phrase;
            int last = head.LastIndexOf(' ') + 1; string one = head[last..]; return single.Contains(one) ? null : head[..last] + Many(one) + (of > 0 ? phrase[of..] : "");
        }
        string verb = gap > 0 ? phrase[..gap] : phrase, rest = gap > 0 ? phrase[gap..] : "";
        if (verb is "would" or "ask" && rest == " oneself") return null;
        return (form switch { Form.Third => Third(verb), Form.Ing => Ing(verb), _ => Past(verb, done) }) + rest;
    }
    static bool Vowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';
    static bool Hisses(string w) => w[^1] is 's' or 'x' or 'z' || w.EndsWith("ch") || w.EndsWith("sh");
    static bool Consonantal(string w) => w.Length > 1 && w[^1] == 'y' && !Vowel(w[^2]);
    static string Many(string w) => plurals.TryGetValue(w, out var many) ? many : Consonantal(w) ? w[..^1] + "ies" : Hisses(w) ? w + "es" : w + "s";
    static string Third(string v) => v == "be" ? "is" : v == "have" ? "has" : Consonantal(v) ? v[..^1] + "ies" : Hisses(v) || v[^1] == 'o' ? v + "es" : v + "s";
    static string Ing(string v) => v == "be" ? "being" : v.EndsWith("ie") ? v[..^2] + "ying" : v[^1] == 'e' && !v.EndsWith("ee") ? v[..^1] + "ing" : doubled.Contains(v) ? v + v[^1] + "ing" : v + "ing";
    static string Past(string v, bool done) => irregular.TryGetValue(v, out var own) ? done ? own.Done : own.Past : v[^1] == 'e' ? v + "d" : Consonantal(v) ? v[..^1] + "ied" : doubled.Contains(v) ? v + v[^1] + "ed" : v + "ed";
    static string American(string w) => System.Text.RegularExpressions.Regex.Replace(w, "(organ|real|recogn|author|priorit|emphas|summar|final|apolog|util|modern)is(?=e|i|a)", "$1iz");

    static readonly Dictionary<string, (string Past, string Done)> irregular = """
        be was been|become became become|begin began begun|bring brought brought|build built built|buy bought bought|choose chose chosen|come came come|cut cut cut|deal dealt dealt|do did done|draw drew drawn|fall fell fallen|feel felt felt
        fight fought fought|find found found|forget forgot forgotten|get got got|give gave given|go went gone|grow grew grown|hand handed handed|have had had|hear heard heard|hit hit hit|hold held held|keep kept kept|know knew known|lead led led
        leave left left|lend lent lent|let let let|lose lost lost|make made made|mean meant meant|meet met met|outdo outdid outdone|overcome overcame overcome|oversee oversaw overseen|pay paid paid|put put put|read read read|rise rose risen|run ran run
        say said said|see saw seen|seek sought sought|sell sold sold|send sent sent|set set set|show showed shown|shut shut shut|speak spoke spoken|spell spelled spelled|spend spent spent|split split split|spread spread spread|stand stood stood|strive strove striven
        sum summed summed|take took taken|teach taught taught|tell told told|think thought thought|understand understood understood|undertake undertook undertaken|uphold upheld upheld|win won won|withdraw withdrew withdrawn|write wrote written|foresee foresaw foreseen|forbid forbade forbidden|break broke broken|drive drove driven|hide hid hidden|steer steered steered
        """.Split(['|', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).ToDictionary(p => p[0], p => (p[1], p[2]));
    static readonly HashSet<string> doubled = [.. "stop plan drop cut get set put run begin admit submit permit refer prefer occur commit omit skip trim ship plug scrap swap spot chat let hit win sit step map flag pin bar grab trip wrap transfer defer cap split log tag tip sum shut cancel label model travel fulfil control top".Split(' ')];
    static readonly Dictionary<string, string> plurals = new() { ["person"] = "people", ["analysis"] = "analyses", ["basis"] = "bases", ["crisis"] = "crises", ["hypothesis"] = "hypotheses", ["emphasis"] = "emphases", ["life"] = "lives", ["leaf"] = "leaves", ["man"] = "men", ["series"] = "series", ["means"] = "means", ["human being"] = "human beings" };
    /// <summary>Words that have no plural, or are one already.</summary>
    static readonly HashSet<string> single = [.. """
        advice|information|feedback|staff|help|money|cash|equipment|gear|kit|news|knowledge|research|support|access|permission|consent|assistance|aid|guidance|counsel|data|facts|figures|details|people|public|personnel|workforce|goods|funds|earnings|wages|rubbish|litter|luck|trouble|progress|headway|work|labour|time off|leave|input|content|material|training|coaching|teaching|instruction
        expertise|know-how|machinery|technology|management|administration|leadership|governance|patience|tolerance|calm|privacy|secrecy|seclusion|safety|security|protection|well-being|trust|faith|honesty|respect|regard|esteem|admiration|significance|importance|weight|evidence|proof|attention|care|caution|energy|vigour|money|capital|income|revenue|turnover|pay|existence|presence|attendance|software
        awareness|understanding|cooperation|collaboration|participation|involvement|dedication|rivalry|rivals|actions|conduct|comments|contacts|results|standards|requirements|measures|circumstances|surroundings|nature|tools|words|wording|text|employees|viewers|readers|listeners|thoughts|persons|individuals|circulation|stability|equilibrium|joy|delight|enjoyment|comfort|ease|relief|fear|confusion|uncertainty|correspondence|consumption|usage
        """.Split(['|', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
}
