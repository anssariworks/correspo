using System.Diagnostics;
using System.Globalization;
using System.Text;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>What 20,000 sent emails cost: the time to learn them, the time of one suggestion, the file and the memory.</summary>
public sealed class PhrasePerformanceChecks : IChecks
{
    const int Mails = 20_000, Bite = 12;
    public string Area => "Writing suggestions performance";
    public int Minimum => 6;

    public async Task RunAsync(Suite suite)
    {
        var folder = Path.Combine(suite.Folder("large"), "typing"); var now = new DateTimeOffset(2026, 3, 18, 9, 0, 0, TimeSpan.Zero); var nobody = new HashSet<string>();
        var mail = Texts().Select((t, i) => new OwnMail(i + 1, now.AddHours(-i * 1.7), Me, [Nora], t)).ToList(); suite.Metric("words in 20,000 emails", mail.Sum(m => m.Text.Split(' ').Length).ToString("N0", CultureInfo.InvariantCulture));
        var open = await Database.OpenAsync(folder, PhraseModel.Kind); double counting = 0, start = Memory(); var bites = new List<double>(); var saves = new List<double>(); var clock = new Stopwatch(); var harvest = new PhraseModel.Harvest();
        for (int at = 0; at < Mails; at += Bite)
        {
            clock.Restart(); foreach (var m in mail.GetRange(at, Math.Min(Bite, Mails - at))) harvest.Add(m, m.Text, nobody, now); bites.Add(clock.Elapsed.TotalMilliseconds);
            if (!harvest.Full && at + Bite < Mails) continue;
            if (counting == 0) counting = Memory() - start;
            var full = harvest; harvest = new(); clock.Restart(); await open.WriteAsync(db => { PhraseModel.Save(db, full); PhraseModel.Prune(db); return true; }, None); saves.Add(clock.Elapsed.TotalMilliseconds);
        }
        double work = bites.Sum() + saves.Sum(); bites.Sort(); saves.Sort();
        suite.Metric("learning 20,000 emails", $"{Show(work / 1000)} s of work: {bites.Count:N0} bites of {Bite}, {Show(bites[bites.Count / 2])} ms median, {Show(bites[^1])} ms longest; {saves.Count} times saved, {Show(saves[saves.Count / 2])} ms median, {Show(saves[^1])} ms longest; with the rests between them {Show((work / 1000 + bites.Count * .2) / 60)} minutes");
        var (rows, words) = await open.ReadAsync((db, _) => (db.Number("SELECT count(*) FROM follow"), db.Number("SELECT count(*) FROM word")), None); suite.Metric("rows kept", $"{rows:N0} and {words:N0} words");
        double size = Directory.EnumerateFiles(folder).Sum(f => new FileInfo(f).Length) / 1048576.0;
        await open.DisposeAsync(); start = Memory(); open = await Database.OpenAsync(folder, PhraseModel.Kind); await using var closing = open;
        suite.Check(size < 20, "the files stay under 20 MB", Show(size)); suite.Check(rows <= PhraseModel.MostRows, "the table stays within its limit");

        string[] lines = ["Th", "Tha", "Thank you", "Please let me ", "Hi", "Hi No", "I have attached the ", "We would like to", "Could you please c", "If you have any q", "co", "the ", "Best", "Following our call, we have updated the "];
        int found = 0; foreach (var line in lines) if (await Ask(line) != null) found++;
        suite.Check(found >= 6, "typical openings are continued", $"{found} of {lines.Length}");
        var times = new List<double>(); for (int round = 0; round < 40; round++) foreach (var line in lines) { clock.Restart(); await Ask(line); times.Add(clock.Elapsed.TotalMilliseconds); }
        times.Sort(); double median = times[times.Count / 2], late = times[(int)(times.Count * .95)]; suite.Metric("one suggestion", $"{Show(median, "N2")} ms median, {Show(late, "N2")} ms at 95%, {Show(times[^1], "N2")} ms longest of {times.Count}");
        suite.Check(late < 5, "a suggestion takes under 5 ms", Show(late, "N2"));

        double memory = Memory() - start; suite.Metric("files", Show(size) + " MB"); suite.Metric("memory", $"{Show(memory)} MB for suggestions, {Show(counting)} MB more while it learns"); suite.Check(memory < 6 && counting < 16, "it takes a few MB of memory", Show(memory) + " and " + Show(counting));

        // While it learns: the reader neither waits for the writer nor for the clean-up.
        times.Clear(); var more = new PhraseModel.Harvest(); foreach (var m in mail.Take(600)) more.Add(m with { Id = m.Id + Mails }, m.Text, nobody, now);
        bool done = false; var busy = Task.Run(async () => { while (!done) await open.WriteAsync(db => { PhraseModel.Save(db, more); return true; }, None); });
        for (int round = 0; round < 20; round++) foreach (var line in lines) { clock.Restart(); await Ask(line); times.Add(clock.Elapsed.TotalMilliseconds); }
        done = true; await busy; times.Sort(); late = times[(int)(times.Count * .95)]; suite.Metric("one suggestion while it learns", $"{Show(times[times.Count / 2], "N2")} ms median, {Show(late, "N2")} ms at 95%");
        suite.Check(late < 10, "learning doesn't hold suggestions up", Show(late, "N2"));

        Task<string?> Ask(string line) => open.ReadAsync((db, _) => PhraseModel.Next(db, now, line, [Nora]), None);
    }

    /// <summary>What the program and SQLite hold, in MB.</summary>
    static double Memory() { GC.Collect(); GC.WaitForPendingFinalizers(); return (GC.GetTotalMemory(true) + SQLitePCL.raw.sqlite3_memory_used()) / 1048576.0; }
    static string Show(double value, string format = "N1") => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Fictional emails: half of the sentences are ones people keep writing, half are put together from 12,000 invented words, a few of them common and most of them rare.</summary>
    static List<string> Texts()
    {
        string[] usual = ["Thank you for your patience.", "Thank you for the quick reply.", "Please let me know if you have any questions.", "Please find the updated file attached.", "I have attached the latest version for your review.", "We would like to move the deadline to next week.",
            "Could you please confirm the page count?", "Could you please check the highlighted parts?", "I will come back to you by the end of the day.", "We are waiting for the final comments from the client.", "If you have any questions, please call me.", "Following our call, we have updated the layout.",
            "The proof is ready for approval.", "It would be great to have your feedback by Monday.", "Sorry for the late reply.", "We have made all the changes you asked for.", "Please go ahead with the print file.", "Let us talk about this tomorrow.", "The Arabic version will follow next week.", "Looking forward to hearing from you."];
        string[] joining = "the of and to in for on with is are we you it that this will be by from at as our your not have has can all new more".Split(' '), parts = "ba be bi bo da de di do ka ke ki ko la le li lo ma me mi mo na ne ni no ra re ri ro sa se si so ta te ti to va ve vi vo".Split(' ');
        var random = new Random(20); var invented = Enumerable.Range(0, 12_000).Select(_ => string.Concat(Enumerable.Range(0, 2 + random.Next(3)).Select(_ => parts[random.Next(parts.Length)]))).ToArray();
        string Word() => random.Next(5) < 2 ? joining[(int)(Math.Pow(random.NextDouble(), 2) * joining.Length)] : invented[(int)(Math.Pow(random.NextDouble(), 5) * invented.Length)];
        var all = new List<string>(Mails); var text = new StringBuilder();
        for (int i = 0; i < Mails; i++)
        {
            text.Clear().Append(random.Next(3) == 0 ? "Dear Nora,\n\n" : "Hi Nora,\n\n");
            for (int s = 1 + random.Next(8); s >= 0; s--)
            {
                if (random.Next(2) == 0) { text.Append(usual[random.Next(usual.Length)]).Append(' '); continue; }
                var word = Word(); text.Append(char.ToUpperInvariant(word[0])).Append(word, 1, word.Length - 1); for (int n = 6 + random.Next(14); n > 0; n--) text.Append(' ').Append(Word()); text.Append(". ");
            }
            all.Add(text.Append("\n\nBest regards,\nSara Mansour").ToString());
        }
        return all;
    }
}
