using System.Runtime.InteropServices;
using System.Text;

namespace Correspo;

/// <summary>
/// The words that follow one to four others, with how often, as a table that is looked up by a hash of the words before. It is the n-gram table that phone keyboards predict with, plus three rules for whole phrases: a phrase is
/// continued only while the words to come hold together ("Effective phrase prediction", Nandi and Jagadish, 2007), a rare long context leans on the shorter ones, and an email counts half as much for every year that has passed.
/// </summary>
internal static class PhraseModel
{
    /// <summary>The words before that are looked at, and the most words suggested at once.</summary>
    const int Order = 4, Longest = 8;
    /// <summary>How sure the first word has to be, and all of them together. More likely right than wrong, with some to spare for the word that interrupts.</summary>
    const double Open = .6, Keep = .5;
    /// <summary>Fresh emails that have to say the same. One never counts. Without the words before, a word has to be a habit.</summary>
    const double Enough = 1.6, Habit = 4;
    /// <summary>Rows kept, and the share of them that goes when there are more. The file stays under 20 MB with them.</summary>
    internal const int MostRows = 380_000;
    const int MostPieces = 800, MostAnswers = 4000;

    // Weights only ever grow with the date of an email, so the order of learning doesn't matter and no row has to be aged.
    static readonly DateTimeOffset landmark = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static double Weight(DateTimeOffset at) => 256 * Math.Pow(2, (at - landmark).TotalDays / 365);

    public static readonly DatabaseKind Kind = new("words.db",
    [
        """
        PRAGMA auto_vacuum=NONE;
        CREATE TABLE word(id INTEGER PRIMARY KEY, text TEXT NOT NULL UNIQUE, n INTEGER NOT NULL);
        CREATE INDEX word_start ON word(text COLLATE NOCASE);
        INSERT INTO word(id, text, n) VALUES(1, char(3), 0), (2, char(4), 0);
        -- context is a hash of the words before, word the one that followed them, n the weight of the emails that say so.
        CREATE TABLE follow(context INTEGER NOT NULL, word INTEGER NOT NULL, n INTEGER NOT NULL, PRIMARY KEY(context, word)) WITHOUT ROWID;
        CREATE TABLE learned(id INTEGER PRIMARY KEY);
        CREATE TABLE answer(id INTEGER PRIMARY KEY, taken REAL NOT NULL, passed REAL NOT NULL, day INTEGER NOT NULL);
        -- Mail sent between these times stays unknown: suggestions were off, or everything was forgotten. A row without an end is still going on.
        CREATE TABLE gap(since INTEGER NOT NULL, until INTEGER);
        """,
    ], 2, 1500, ThreadPriority.Lowest);

    /// <summary>FNV-1a, cut to six bytes, which SQLite stores in six.</summary>
    public static long Hash(params ReadOnlySpan<string> parts)
    {
        ulong hash = 14695981039346656037;
        foreach (var part in parts) { foreach (char c in part) hash = (hash ^ c) * 1099511628211; hash = (hash ^ 0x1F) * 1099511628211; }
        return (long)((hash ^ hash >> 47) & 0x7FFF_FFFF_FFFF);
    }

    // ---- Learning ----------------------------------------------------------------------------------------------------

    /// <summary>Phrases counted in memory, to be added to the table in one go. The table is ordered by hash, so adding a few at a time would write nearly all of the file each time.</summary>
    internal sealed class Harvest
    {
        internal record struct Phrase(int Order, long Shorter, long Weight, int Mails, bool Known);
        internal readonly Dictionary<string, int> Words = new(StringComparer.Ordinal);
        internal readonly List<long> Weights = [];
        internal readonly Dictionary<(long Context, int Word), Phrase> Phrases = [];
        internal readonly List<long> Mails = [];
        public bool Full => Phrases.Count > 80_000;

        /// <summary>Remembers an email as read without learning anything from it.</summary>
        public void Skip(long id) => Mails.Add(id);

        /// <summary>Counts one email. Each phrase counts once in it, however often it stands there.</summary>
        public void Add(OwnMail mail, string own, IReadOnlySet<string> signatures, DateTimeOffset now)
        {
            Mails.Add(mail.Id); long weight = (long)Weight(mail.Sent < now ? mail.Sent : now); if (weight == 0) return;
            var names = Names.Of(mail.To); var seen = new HashSet<(long, int)>(); int left = MostPieces; bool opening = true;
            foreach (var line in PhraseText.Own(own, mail.From, signatures))
            {
                foreach (var run in PhraseText.Runs(line, names, opening))
                {
                    if ((left -= run.Count) < 0) return;
                    var folds = Folds(run);
                    for (int i = run is [PhraseText.Start, ..] ? 1 : 0; i < run.Count; i++)
                    {
                        if (!Words.TryGetValue(run[i], out int word)) { Words[run[i]] = word = Weights.Count; Weights.Add(0); }
                        if (seen.Add((0, word))) Weights[word] += weight;
                        long shorter = 0;
                        for (int k = 1; k <= Math.Min(Order, i); k++)
                        {
                            long context = Hash(folds.AsSpan(i - k, k));
                            if (seen.Add((context, word))) { ref var p = ref CollectionsMarshal.GetValueRefOrAddDefault(Phrases, (context, word), out _); p = new(k, shorter, p.Weight + weight, p.Mails + 1, false); }
                            shorter = context;
                        }
                    }
                }
                opening = false;
            }
        }
    }

    public static void Save(Db db, Harvest harvest)
    {
        foreach (long id in harvest.Mails) db.Run("INSERT OR IGNORE INTO learned(id) VALUES($1)", id);
        var ids = new long[harvest.Words.Count];
        foreach (var (text, i) in harvest.Words) ids[i] = text is PhraseText.First ? 1 : text is PhraseText.Last ? 2
            : db.Number("INSERT INTO word(text, n) VALUES($1, $2) ON CONFLICT(text) DO UPDATE SET n=n+excluded.n RETURNING id", text, harvest.Weights[i]);
        for (int k = 1; k <= Order; k++)
            foreach (var key in harvest.Phrases.Where(p => p.Value.Order == k).Select(p => p.Key).OrderBy(p => p.Context).ToList())
            {
                ref var p = ref CollectionsMarshal.GetValueRefOrNullRef(harvest.Phrases, key); long word = ids[key.Word];
                // Three or four words before can't be a habit while the shorter phrase inside them is new.
                if (k <= 2 || p.Mails > 1 || harvest.Phrases[(p.Shorter, key.Word)].Known)
                    p.Known = db.Number("INSERT INTO follow(context, word, n) VALUES($1, $2, $3) ON CONFLICT(context, word) DO UPDATE SET n=n+excluded.n RETURNING n", key.Context, word, p.Weight) > p.Weight;
                else p.Known = db.Run("UPDATE follow SET n=n+$3 WHERE context=$1 AND word=$2", key.Context, word, p.Weight) > 0;
            }
    }
    static string[] Folds(List<string> run) => [.. run.Select(p => p.Length == 1 && p[0] < 5 ? p : Folding.Fold(p))];

    /// <summary>Drops the weakest third when the table is full: what was seen once, long ago first.</summary>
    public static void Prune(Db db, int most = MostRows)
    {
        long rows = db.Number("SELECT count(*) FROM follow");
        if (rows > most)
        {
            db.Run("DELETE FROM follow WHERE n <= $1", db.Number("SELECT n FROM follow ORDER BY n LIMIT 1 OFFSET $1", rows - most * 2 / 3));
            db.Run("DELETE FROM word WHERE id > 2 AND id NOT IN (SELECT word FROM follow)");
        }
        long answers = db.Number("SELECT count(*) FROM answer");
        if (answers > MostAnswers) db.Run("DELETE FROM answer WHERE id IN (SELECT id FROM answer ORDER BY day LIMIT $1)", answers - MostAnswers / 2);
    }

    // ---- Suggesting --------------------------------------------------------------------------------------------------

    public static string? Next(Db db, DateTimeOffset now, string line, IReadOnlyList<MailAddress> to)
    {
        var names = Names.Of(to);
        if (PhraseText.Before(line, names) is not var (run, typed) || typed.Length == 1 || typed.Length == 0 && !(run.Count > 0 && run[^1] != PhraseText.Start)) return null;
        double sure = 1, one = Weight(now); var made = new StringBuilder(); bool spaced = typed.Length == 0; int least = spaced ? 4 : 3;
        for (int words = 0; ;)
        {
            if (Likely(db, run, typed, names, one) is not var (piece, text, share)) break;
            bool mark = PhraseText.IsMark(piece), first = made.Length == 0; if (words == Longest && !mark) break;
            var add = typed.Length > 0 ? text[typed.Length..] : mark || first && spaced ? text : " " + text;
            if (first && add.Length > 0) { if (mark && spaced) return null; share *= Trust(db, run, piece, now); }
            sure *= share;
            if (sure < (first ? Open : Keep)) break;
            made.Append(add); run.Add(piece); typed = "";
            if (PhraseText.Ends(piece)) break;
            if (!mark && add.Length > 0) words++;
        }
        return made.Length >= least ? made.ToString() : null;
    }

    /// <summary>The word that most often comes next, and its share among all that came next. Each longer context corrects the shorter one, and corrects it more the more often it was seen.</summary>
    static (string Piece, string Text, double Share)? Likely(Db db, List<string> run, string typed, Names names, double one)
    {
        var folds = Folds(run); var all = new Dictionary<string, (string Piece, double Share, double Count)>(StringComparer.Ordinal); int deep = 0;
        if (typed.Length >= 4)
        {
            var words = db.All("SELECT text, n FROM word WHERE text COLLATE NOCASE >= $1 AND text COLLATE NOCASE < $2 ORDER BY n DESC LIMIT 40", r => (r.GetString(0), (double)r.GetInt64(1)), typed, typed + "\uFFFF");
            Weigh(words, words.Sum(w => w.Item2), Habit / Enough);
        }
        for (int k = 1; k <= Math.Min(Order, folds.Length); k++)
        {
            long context = Hash(folds.AsSpan(folds.Length - k, k)); List<(string, double)> rows; double total;
            if (typed.Length == 0)
            {
                rows = db.All("SELECT w.text, f.n FROM (SELECT word, n FROM follow WHERE context=$1 ORDER BY n DESC LIMIT 8) f JOIN word w ON w.id=f.word", r => (r.GetString(0), (double)r.GetInt64(1)), context);
                total = rows.Count == 0 ? 0 : db.Number("SELECT sum(n) FROM follow WHERE context=$1", context);
            }
            else
            {
                rows = db.All("SELECT w.text, f.n FROM word w CROSS JOIN follow f ON f.context=$1 AND f.word=w.id WHERE w.text COLLATE NOCASE >= $2 AND w.text COLLATE NOCASE < $3", r => (r.GetString(0), (double)r.GetInt64(1)), context, typed, typed + "\uFFFF");
                foreach (var (stand, id) in ((string, int)[])[(PhraseText.First, 1), (PhraseText.Last, 2)])
                    if (Said(stand, names).StartsWith(typed, StringComparison.OrdinalIgnoreCase) && db.Number("SELECT n FROM follow WHERE context=$1 AND word=$2", context, id) is > 0 and var n) rows.Add((stand, n));
                total = rows.Sum(r => r.Item2);
            }
            // A longer context can't have been seen where this one never was.
            if (rows.Count == 0) break;
            Weigh(rows, total, 1); deep = k;
        }
        // After a whole word that word alone says too little about the next one. The start of a sentence counts as a word before it.
        if (all.Count == 0 || typed.Length == 0 && deep < 2) return null;
        var (piece, share, count) = all.Values.MaxBy(c => c.Share); var text = Said(piece, names);
        return count >= Enough && text.Length >= typed.Length && text.Length > 0 && !(typed.Length > 1 && typed.All(char.IsUpper) && text.Any(char.IsLower)) ? (piece, text, share) : null;

        void Weigh(List<(string Text, double N)> rows, double total, double hurdle)
        {
            total /= one;
            foreach (var key in all.Keys.ToArray()) all[key] = all[key] with { Share = all[key].Share / (total + 1) };
            foreach (var same in rows.GroupBy(r => r.Text.Length == 1 && r.Text[0] < 5 ? r.Text : Folding.Fold(r.Text)))
            {
                var known = all.GetValueOrDefault(same.Key); double n = same.Sum(r => r.N) / one;
                // Of two spellings the one written more often in this place stands for both.
                all[same.Key] = (same.MaxBy(r => r.N).Text, known.Share + n / (total + 1), Math.Max(known.Count, n / hurdle));
            }
        }
    }
    static string Said(string piece, Names names) => piece is PhraseText.First ? names.First : piece is PhraseText.Last ? names.Last : piece;

    // ---- What became of a suggestion ---------------------------------------------------------------------------------

    const double Fades = 90;
    static long Place(List<string> run, string piece) => Hash([.. Folds(run).TakeLast(2), "\u0001", .. Folds([piece])]);
    /// <summary>1 where nobody objected. Something passed over two or three times stays away for some weeks, longer the less often it was taken before.</summary>
    static double Trust(Db db, List<string> run, string piece, DateTimeOffset now)
    {
        var known = db.All("SELECT taken, passed, day FROM answer WHERE id=$1", r => (Taken: r.GetDouble(0), Passed: r.GetDouble(1), Day: r.GetInt64(2)), Place(run, piece));
        if (known is not [var a]) return 1;
        double passed = a.Passed * Math.Pow(.5, Math.Max(0, Day(now) - a.Day) / Fades);
        return (a.Taken + 4) / (a.Taken + 4 + passed);
    }
    static long Day(DateTimeOffset at) => (long)(at - landmark).TotalDays;

    public static void Answer(Db db, DateTimeOffset now, string line, string words, int taken, IReadOnlyList<MailAddress> to)
    {
        var names = Names.Of(to);
        if (PhraseText.Before(line, names) is not var (run, typed)) return;
        // The same sentence with the words behind it. A suggestion never goes past its end.
        int sentence = PhraseText.Runs(line.AsSpan(0, line.Length - typed.Length), names, true).Count - 1;
        List<string> With(string text) => PhraseText.Runs(line + text, names, true).ElementAtOrDefault(sentence) ?? [];
        var whole = With(words); int first = run.Count;
        if (typed.Length > 0 && whole.Count > first + 1 && Folding.Fold(whole[first]) == Folding.Fold(typed)) first++;
        if (whole.Count <= first) return;
        long id = Place(whole[..first], whole[first]);
        db.Run("""
            INSERT INTO answer(id, taken, passed, day) VALUES($1, $2, $3, $4)
            ON CONFLICT(id) DO UPDATE SET taken=taken+$2, passed=passed*$5+$3, day=$4
            """, id, taken > 0 ? 1 : 0, taken > 0 ? 0 : 1, Day(now), Math.Pow(.5, Math.Max(0, Day(now) - db.Number("SELECT day FROM answer WHERE id=$1", id)) / Fades));
        if (taken <= 0) return;
        var said = With(words[..Math.Min(taken, words.Length)]); var folds = Folds(said); long weight = (long)Weight(now);
        for (int i = first; i < said.Count; i++)
            for (int k = 1; k <= Math.Min(Order, i); k++)
                db.Run("UPDATE follow SET n=n+$3 WHERE context=$1 AND word=(SELECT id FROM word WHERE text=$2)", Hash(folds.AsSpan(i - k, k)), said[i], weight);
    }
}
