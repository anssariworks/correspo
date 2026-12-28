using Correspo.Formats;
using Correspo.Outgoing;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>
/// The real Outbox and draft store on top of the provider, with an answer lost at every single step. However it happens, exactly one message goes out, to exactly the people it names, and nothing is left over.
/// </summary>
public abstract class GraphMailLost
{
    /// <summary>The app's own side of sending. It can be closed and opened again over the same files.</summary>
    private protected sealed class Desk : IAsyncDisposable
    {
        readonly string folder;
        public readonly World World = new(TimeSpan.FromSeconds(30));
        DraftStore drafts = null!;
        Outbox outbox = null!;
        volatile SendProgress? last;
        public SendProgress? Last => last;
        public Outbox Outbox => outbox;
        public DraftStore Drafts => drafts;

        public Desk(string folder) { this.folder = folder; Open(); }
        void Open()
        {
            drafts = new(Path.Combine(folder, "drafts"), World.Clock);
            outbox = new(World.Provider, drafts, new MessageFormats(), Path.Combine(folder, "outbox"), World.Clock);
            outbox.Progress += p => last = p;
        }
        public async Task RestartAsync()
        {
            outbox.Dispose(); drafts.Dispose();
            await World.RestartAsync();
            Open();
            await World.Run(outbox.StartAsync(None));
        }
        public async Task<Guid> SendAsync(bool large, DateTimeOffset? later = null)
        {
            var draft = new Draft { Id = Guid.NewGuid(), Account = "m365", From = Mira, To = [Layla], Cc = [Omar], Bcc = [Hidden], Subject = "Proof", Html = "<p>Good morning</p>", DeferUntil = later };
            if (large) draft = draft with { Attachments = [await drafts.AttachBytesAsync("plan.pdf", "application/pdf", new byte[3_400_000], false, null, None), await drafts.AttachBytesAsync("model.bin", "application/octet-stream", new byte[1_200_000], false, null, None)] };
            await drafts.SaveAsync(draft, None);
            await outbox.QueueAsync(draft.Id, TimeSpan.Zero, None);
            return draft.Id;
        }
        public async ValueTask DisposeAsync() { outbox.Dispose(); drafts.Dispose(); await World.DisposeAsync(); }
    }

    private protected static readonly (string Name, Mishap Mishap)[] mishaps = [("no connection", new(Loss.Unsent)), ("cut off before the work", new(Loss.Before)), ("answer lost after the work", new(Loss.After)), ("error 503 before the work", new(Status: 503)), ("error 503 after the work", new(Status: 503, Done: true)),
        ("error 500 before the work", new(Status: 500)), ("error 500 after the work", new(Status: 500, Done: true)), ("told to wait", new(Status: 429, Wait: 12)), ("signed out for a moment", new(Status: 401)), ("changed elsewhere", new(Status: 409)), ("not found", new(Status: 404))];
    static readonly (string Name, Action<FakeGraph> Set)[] manners = [("an ordinary service", _ => { }), ("a slow service", g => (g.SentDelay, g.DraftDelay) = (TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(3))), ("a service with its own ways", g => (g.DeleteToBin, g.KeepsMessageId, g.SentDelay) = (true, false, TimeSpan.FromSeconds(2)))];

    private protected static bool Counts(Asked a) => !a.Inner && a.Path != "me/mailFolders/inbox";

    /// <summary>What is wrong at the end, once everything has had time to settle.</summary>
    private protected static async Task<string?> VerdictAsync(Desk desk, Guid id, int expected = 1)
    {
        var graph = desk.World.Graph;
        await desk.World.Run(Task.Delay(TimeSpan.FromMinutes(12), desk.World.Clock));
        List<string> wrong = [];
        if (graph.Deliveries.Count != expected) wrong.Add($"{graph.Deliveries.Count} messages went out");
        if (graph.Deliveries.Any(d => !d.Everybody.SequenceEqual([Hidden.Address, Layla.Address, Omar.Address]) || !d.Bcc.SequenceEqual([Hidden.Address]) || d.From != Mira.Address)) wrong.Add("somebody was left out or added");
        if (graph.Deliveries.Any(d => d.Copy.Files.Count is not (0 or 2))) wrong.Add($"{graph.Deliveries[0].Copy.Files.Count} files");
        if (graph.In("drafts").Length > 0) wrong.Add($"{graph.In("drafts").Length} drafts were left");
        if (graph.In("outbox").Length > 0) wrong.Add("something was left in the Outbox");
        if (graph.In("deleteditems").Length > 0) wrong.Add("something was left in Deleted Items");
        if (graph.BccInMime > 0 || graph.Offences.Count > 0) wrong.Add("a rule was broken: " + graph.Offences.FirstOrDefault());
        if (expected == 1 && await desk.Drafts.GetAsync(id, None) is { State: not DraftState.Sent } draft) wrong.Add($"the draft says {draft.State}: {draft.Problem}");
        return wrong.Count == 0 ? null : string.Join(", ", wrong);
    }

    const double Patience = 360;
    protected static async Task SweepAsync(Suite suite, bool large)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<(string Mishap, string Manner, int Step, string? Wrong)>();
        var folder = suite.Folder(large ? "large" : "small"); List<(TimeSpan Clock, TimeSpan Real, string What)> spent = [];
        var runs = from m in mishaps from way in manners.Take(large ? 1 : 3) from step in Enumerable.Range(1, large ? 12 : 6) select (m, way, step);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 48 }, async (run, _) =>
        {
            await using var desk = new Desk(Path.Combine(folder, Guid.NewGuid().ToString("N")[..8]));
            run.way.Set(desk.World.Graph);
            int seen = 0;
            desk.World.Graph.Trouble = a => Counts(a) && ++seen == run.step ? run.m.Mishap : null;
            var id = await desk.SendAsync(large); var began = desk.World.Clock.GetUtcNow(); var real = System.Diagnostics.Stopwatch.StartNew();
            string? wrong;
            // The clock of the checks also runs while this PC is busy with real work, so on a full PC one case used 42 minutes of it. Only one that never ends reaches this limit.
            try { await desk.World.Until(() => desk.Last?.State is DraftState.Sent or DraftState.Failed, "sent", Patience); lock (spent) spent.Add((desk.World.Clock.GetUtcNow() - began, real.Elapsed, $"{run.m.Name}, {run.way.Name}, step {run.step}")); wrong = await VerdictAsync(desk, id); }
            catch (TimeoutException) { wrong = "it never came to an end: " + desk.Last?.Message; }
            results.Add((run.m.Name, run.way.Name, run.step, wrong));
        });
        foreach (var m in mishaps)
        {
            var wrong = results.Where(r => r.Mishap == m.Name && r.Wrong != null).OrderBy(r => r.Step).ToArray();
            suite.Check(wrong.Length == 0, $"{(large ? "A large message" : "A message")}, {m.Name} at any step: exactly one arrives, and nothing is left", string.Join(" | ", wrong.Take(5).Select(w => $"step {w.Step}, {w.Manner}: {w.Wrong}")));
        }
        suite.Metric(large ? "longest until a large message was settled" : "longest until a message was settled", string.Join("; ", spent.OrderByDescending(s => s.Clock).Take(3).Select(s => $"{s.Clock.TotalMinutes:N1} minutes on the clock of the checks, {s.Real.TotalSeconds:N1} s in truth ({s.What})")));
        suite.Metric(large ? "large messages sent through trouble" : "messages sent through trouble", results.Count.ToString());
    }

    /// <summary>The app is closed at the very moment an answer is lost, and started again.</summary>
    protected static async Task ClosedAsync(Suite suite)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<string>();
        var folder = suite.Folder("closed");
        var runs = from loss in new[] { Loss.Before, Loss.After } from way in manners from step in Enumerable.Range(1, 5) from minutes in new[] { 0, 30 } select (loss, way, step, minutes);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 48 }, async (run, _) =>
        {
            await using var desk = new Desk(Path.Combine(folder, Guid.NewGuid().ToString("N")[..8]));
            run.way.Set(desk.World.Graph);
            int seen = 0;
            desk.World.Graph.Trouble = a => Counts(a) && ++seen >= run.step ? seen == run.step ? new(run.loss) : new(Loss.Unsent) : null;
            var id = await desk.SendAsync(false);
            await desk.World.Until(() => seen >= run.step || desk.Last?.State is DraftState.Sent, "the loss");
            desk.World.Clock.Advance(TimeSpan.FromMinutes(run.minutes));
            desk.World.Graph.Trouble = a => null;
            await desk.RestartAsync();
            string? wrong;
            try { await desk.World.Until(() => desk.Last?.State is DraftState.Sent or DraftState.Failed || seen < run.step, "sent", Patience); wrong = await VerdictAsync(desk, id); }
            catch (TimeoutException) { wrong = "it never came to an end: " + desk.Last?.Message; }
            if (wrong != null) results.Add($"{run.loss} at step {run.step}, {run.way.Name}, {run.minutes} minutes: {wrong}");
        });
        suite.Check(results.IsEmpty, "Closed in the middle of any step and started again, exactly one message arrives", string.Join(" | ", results.Take(5)));
    }

    /// <summary>The user takes a message back while its fate is unknown. "Taken back" has to be the truth.</summary>
    protected static async Task CancelledAsync(Suite suite)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<(bool Back, string? Wrong)>();
        var folder = suite.Folder("cancelled");
        var runs = from loss in new Mishap[] { new(Loss.Before), new(Loss.After), new(Status: 503, Done: true) } from way in manners from step in Enumerable.Range(1, 5) from seconds in new[] { 2, 45, 200 } select (loss, way, step, seconds);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 48 }, async (run, _) =>
        {
            await using var desk = new Desk(Path.Combine(folder, Guid.NewGuid().ToString("N")[..8]));
            run.way.Set(desk.World.Graph);
            int seen = 0;
            // Only the first try has bad luck, and then the connection is gone until the user has decided.
            bool gone = false;
            desk.World.Graph.Trouble = a => { if (Counts(a) && ++seen == run.step) { gone = true; return run.loss; } return gone && a.Is("POST", "me/messages") ? new(Loss.Unsent) : null; };
            var id = await desk.SendAsync(false);
            await desk.World.Until(() => seen >= run.step || desk.Last?.State is DraftState.Sent, "the loss");
            await desk.World.Run(Task.Delay(TimeSpan.FromSeconds(run.seconds), desk.World.Clock));
            bool back = false;
            for (int i = 0; i < 20 && !back && desk.Last?.State is not DraftState.Sent; i++)
            {
                try { back = await desk.World.Run(desk.Outbox.CancelAsync(id, None)); } catch (MailException) { }
                if (!back) await desk.World.Run(Task.Delay(TimeSpan.FromSeconds(30), desk.World.Clock));
            }
            gone = false;
            results.Add((back, await VerdictAsync(desk, id, back ? 0 : 1) is { } wrong ? $"{run.loss.Loss}{run.loss.Status} at step {run.step}, {run.way.Name}, after {run.seconds} s, taken back {back}: {wrong}" : null));
        });
        var bad = results.Where(r => r.Wrong != null).ToArray();
        suite.Check(bad.Length == 0 && results.Any(r => r.Back) && results.Any(r => !r.Back), "Taken back means it never goes out, and not taken back means it did, once", $"{bad.Length}: {string.Join(" | ", bad.Take(5).Select(b => b.Wrong))}");
    }

    protected static async Task LongAsync(Suite suite)
    {
        await using var desk = new Desk(suite.Folder("long"));
        // Everything answers with errors for twenty minutes, in every way in turn.
        int seen = 0;
        var until = desk.World.Clock.GetUtcNow().AddMinutes(20);
        desk.World.Graph.Trouble = a => !a.Inner && desk.World.Clock.GetUtcNow() < until ? mishaps[++seen % 7].Mishap : null;
        var id = await desk.SendAsync(false);
        await desk.World.Until(() => desk.Last?.State is DraftState.Sent, "sent", 120);
        suite.Check(await VerdictAsync(desk, id) is null && seen > 10, "After twenty minutes of nothing but trouble, one message arrives", await VerdictAsync(desk, id));
    }
}

public sealed class GraphMailLostChecks : GraphMailLost, IChecks
{
    public string Area => "Graph mail · sending with lost answers";
    public int Minimum => 22;
    public async Task RunAsync(Suite suite)
    {
        await SweepAsync(suite, false);
        await SweepAsync(suite, true);
    }
}

public sealed class GraphMailClosedChecks : GraphMailLost, IChecks
{
    public string Area => "Graph mail · sending, closed or taken back";
    public int Minimum => 3;
    public async Task RunAsync(Suite suite)
    {
        await ClosedAsync(suite);
        await CancelledAsync(suite);
        await LongAsync(suite);
    }
}
