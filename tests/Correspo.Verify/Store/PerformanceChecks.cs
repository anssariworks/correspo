using System.Diagnostics;
using System.Globalization;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StorePerformanceChecks : IChecks
{
    const int Messages = 12_000, Subjects = 600, Chain = 150;
    public string Area => "Store performance";
    public int Minimum => 11;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);

    public async Task RunAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "large");
        Fill(w);
        w.Provider.PageSize = 400;
        var clock = Stopwatch.StartNew();
        await w.OpenAsync(suite, indexed: false);
        suite.Metric("first sync of 12,000 headers", Show(clock.Elapsed.TotalMilliseconds));
        await suite.Until(() => w.Box.Status.IndexComplete, "12,000 bodies to be indexed", 200);
        suite.Metric("first sync and 12,000 bodies", Show(clock.Elapsed.TotalMilliseconds));
        suite.Metric("index size", (new FileInfo(Path.Combine(w.Directory, "index.db")).Length / 1048576.0).ToString("N0", CultureInfo.InvariantCulture) + " MB");

        // Start again, so the first list is read from disk as it is after a launch.
        await w.Box.DisposeAsync();
        clock.Restart();
        await w.Create().StartAsync(None);
        var cold = await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None);
        suite.Metric("start and first list", Show(clock.Elapsed.TotalMilliseconds));
        suite.Equal(Messages, cold.Rows.Count, "the first list after a restart holds every message");
        await suite.Until(() => !w.Box.Status.Busy && w.Box.Status.LastSync != null, "the start-up sync");

        await Measure(suite, "latest list", 120, async () => (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows.Count == Messages);
        await Measure(suite, "subject folders", 80, async () => (await w.Subjects()).Count == Subjects);
        string chain = (await w.Subjects()).Single(f => f.Count == Chain).Id;
        await Measure(suite, "150-message subject", 20, async () => (await w.Box.ListAsync(ListScope.Subject(chain), BoxFilter.All, None)).Rows.Count == Chain);
        await Measure(suite, "two-word search", 100, async () => (await w.Box.ListAsync(ListScope.Search("divider approval"), BoxFilter.All, None)) is { Complete: true, Rows.Count: > 50 });
        // Arabic words are looked for in every form that occurs, and the smallest words of all stand in every email.
        await Measure(suite, "two Arabic words", 100, async () => (await w.Box.ListAsync(ListScope.Search("تقرير سنوي"), BoxFilter.All, None)).Rows.Count > 0);
        await Measure(suite, "one-letter search", 200, async () => (await w.Box.ListAsync(ListScope.Search("d"), BoxFilter.All, None)).Rows.Count > 1000);
        var key = new MessageKey("a", "p0");
        bool unread = false;
        await Measure(suite, "mark as read", 100, async () => (await w.Box.ApplyAsync(new MailChange.SetUnread([key], unread = !unread), None))[0].Ok);

        // Typing: each letter replaces the search before it.
        clock.Restart();
        Task<MessageList>? last = null;
        CancellationTokenSource? previous = null;
        var dropped = new List<Task>();
        foreach (int length in Enumerable.Range(1, 8))
        {
            previous?.Cancel();
            if (last != null) dropped.Add(last);
            previous = new();
            last = w.Box.ListAsync(ListScope.Search("approval"[..length]), BoxFilter.All, previous.Token);
        }
        int found = (await last!).Rows.Count;
        double typed = clock.Elapsed.TotalMilliseconds;
        await Task.WhenAll(dropped.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
        suite.Metric("eight keystrokes to the last result", Show(typed));
        suite.Check(found > 50 && typed < 900, "abandoned searches don't hold up the last one", Show(typed));
        await OlderAsync(suite);
    }

    /// <summary>Long chains in an index of an earlier version: what telling own words from quoted ones costs, once, and what a search among them costs afterwards.</summary>
    static async Task OlderAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "chains"); const int count = 1_000; var random = new Random(7);
        string[] words = "the year in review of our pages and what to print for a chapter that is ready with its cover table margin proof".Split(' ');
        string Text(int length) => string.Join(' ', Enumerable.Range(0, length).Select(_ => words[random.Next(words.Length)]));
        for (int i = 0; i < count; i++)
            w.Mail($"RE: Client {i % 50} | AR26", Nora, body: Text(40) + string.Concat(Enumerable.Range(1, 8).Select(n => $"\n\nFrom: Omar Nasser <omar@meridian.example>\nSent: Tuesday, {n} March 2026 10:12\nTo: Sara Mansour\nSubject: Pages\n\n{Text(150)}{(n == 5 && i % 2 == 0 ? " The year in review." : "")}")));
        await w.OpenAsync(suite); double Size() => new FileInfo(Path.Combine(w.Directory, "index.db")).Length / 1048576.0;
        await Measure(suite, "words in long chains", 100, async () => await w.Box.ListAsync(ListScope.Search("the year in review"), BoxFilter.All, None) is { Rows.Count: >= count / 2 } all && all.Own < all.Rows.Count);
        await w.Box.DisposeAsync(); using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False")) { c.Open(); using var command = c.CreateCommand(); command.CommandText = Undivided + " VACUUM;"; command.ExecuteNonQuery(); }
        double before = Size(); await w.OpenAsync(suite); w.Clock.Advance(TimeSpan.FromSeconds(31)); var clock = Stopwatch.StartNew();
        while (w.Stored("SELECT count(*) FROM message WHERE quoted < 0") > 0 && clock.Elapsed.TotalSeconds < 60) { w.Clock.Advance(TimeSpan.FromMilliseconds(150)); await Task.Delay(1); }
        double each = clock.Elapsed.TotalMilliseconds / (count / 20); await w.Box.DisposeAsync();
        suite.Metric("own words of 20 older emails with long chains", $"{Show(each)}, and a pause of 150 ms after them. {Size() - before:N1} MB more for {count:N0} emails, on {before:N0} MB");
        suite.Check(each < 400, "older emails are looked at in small pieces", Show(each));
    }

    static async Task Measure(Suite suite, string name, double target, Func<Task<bool>> action)
    {
        bool right = await action();
        var times = new List<double>();
        for (int i = 0; i < 9; i++)
        {
            var clock = Stopwatch.StartNew();
            right &= await action();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        suite.Metric(name, $"{Show(times[4])} median, {Show(times[^1])} worst of 9, target {target} ms");
        suite.Check(right && times[4] < target * 3, name + " is right and within three times its target", $"right: {right}, median {Show(times[4])}");
    }

    static string Show(double ms) => ms.ToString("N1", CultureInfo.InvariantCulture) + " ms";

    static void Fill(StoreWorld w)
    {
        string[] words = ("layout proof chapter figure table colour margin caption photograph chairman statement governance energy bank water carbon audit revenue profit schedule meeting " +
            "translation Arabic English version page cover typography paragraph footnote summary index review comment change request delivery print paper press divider approval deadline draft " +
            "مراجعة النسخة العربية الفصل المالي التقرير السنوي الاستدامة جدول صفحة غلاف ملاحظات اعتماد تصميم ترجمة").Split(' ');
        var random = new Random(2026);
        var start = new DateTimeOffset(2023, 1, 1, 8, 0, 0, TimeSpan.Zero);
        string Text(int count) => string.Join(' ', Enumerable.Range(0, count).Select(_ => words[(int)(Math.Pow(random.NextDouble(), 1.6) * words.Length)]));
        var people = Enumerable.Range(0, Subjects).Select(i => new MailAddress($"Person {i} {words[i % words.Length]}", $"person{i}@client{i}.example")).ToArray();
        for (int i = 0; i < Messages; i++)
        {
            // Newest first, as a service delivers a first sync. The first subject has exactly 150 messages.
            int subject = i % 80 == 0 ? 0 : 1 + i % (Subjects - 1);
            if (subject == 0 && i / 80 >= Chain) subject = 1;
            var person = people[subject];
            bool mine = i % 4 == 0;
            string body = Text(120 + random.Next(200));
            w.Mail((i % 3 == 0 ? "Re: " : "") + $"Client {subject} | AR26 | {words[subject % 40]} route {subject:000}", mine ? Me : person, mine ? [person] : [Me, Lina], body, date: start.AddMinutes((Messages - i) * 97), id: "p" + i,
                with: h => h with { Unread = i % 9 == 0, AttachmentNames = i % 6 == 0 ? [$"Client{subject}_AR26_v{i % 7}.pdf"] : [] });
        }
    }
}
