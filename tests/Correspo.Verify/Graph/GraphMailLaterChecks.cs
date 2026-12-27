using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>
/// Messages that wait in Microsoft 365 until their time. Where Exchange keeps them isn't documented, so everything here holds for both ways that are possible: among the drafts, and in the Outbox.
/// </summary>
public sealed class GraphMailLaterChecks : GraphMailLater, IChecks
{
    public string Area => "Graph mail · sending later";
    public int Minimum => 30;
    public Task RunAsync(Suite suite) => PlainAsync(suite);
}

public sealed class GraphMailLaterTroubleChecks : GraphMailLater, IChecks
{
    public string Area => "Graph mail · sending later in trouble";
    public int Minimum => 1;
    public Task RunAsync(Suite suite) => TroubleAsync(suite);
}

public sealed class GraphMailLaterBackChecks : GraphMailLater, IChecks
{
    public string Area => "Graph mail · taking a later one back";
    public int Minimum => 1;
    public Task RunAsync(Suite suite) => BackAsync(suite);
}

public abstract class GraphMailLater : GraphMailLost
{
    static readonly (string Name, Action<FakeGraph> Set)[] ways = [("among the drafts", _ => { }), ("in the Outbox", g => g.WaitsInOutbox = true), ("in the Outbox of a slow service", g => (g.WaitsInOutbox, g.SentDelay, g.DraftDelay, g.DeleteToBin) = (true, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(3), true))];
    static Task Wait(Desk desk, TimeSpan time) => desk.World.Run(Task.Delay(time, desk.World.Clock).ContinueWith(_ => true, TaskScheduler.Default), 600); // Nothing happens meanwhile, so the clock takes long steps.
    static bool Waits(Desk desk) => desk.Last is { State: DraftState.Queued, Scheduled: true };

    protected static async Task PlainAsync(Suite suite)
    {
        await Task.WhenAll(ways.Select((way, n) => Task.Run(() => OneAsync(way, n))));
        async Task OneAsync((string Name, Action<FakeGraph> Set) way, int n)
        {
            await using var desk = new Desk(suite.Folder("later" + n)); var graph = desk.World.Graph; way.Set(graph); var due = desk.World.Clock.GetUtcNow().AddHours(5);
            var id = await desk.SendAsync(false, due); await desk.World.Until(() => Waits(desk), "the schedule");
            suite.Check(graph.Deliveries.Count == 0 && desk.Last is { CanCancel: true, Here: false, Due: { } said } && said == due, $"Waiting {way.Name}: it is held until its time and can be taken back");
            await desk.World.SyncAsync(); suite.Check(desk.World.View.Count == 0, $"Waiting {way.Name}: the copy that waits isn't shown a second time in the mailbox", string.Join(", ", desk.World.View.Values.Select(v => v.FolderId)));
            // The PC is off when its time comes.
            await desk.World.Provider.DisposeAsync(); desk.Outbox.Dispose(); desk.World.Clock.Advance(TimeSpan.FromHours(9)); var gone = graph.In("sentitems").Single();
            suite.Check(graph.Deliveries.Count == 1 && (string)gone.Fields["receivedDateTime"]! == due.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), $"Waiting {way.Name}: it goes out at its time although Correspo is closed");
            await desk.RestartAsync(); await desk.World.Until(() => desk.Last?.State == DraftState.Sent, "sent"); suite.Equal(null, await VerdictAsync(desk, id), $"Waiting {way.Name}: Correspo sees afterwards that it went, and nothing is left"); await desk.World.SyncAsync(); suite.Check(desk.World.View.Values.Single().FolderId == "sentitems", $"Waiting {way.Name}: the sent copy is in the mailbox");

            await using var second = new Desk(suite.Folder("back" + n)); way.Set(second.World.Graph); id = await second.SendAsync(false, second.World.Clock.GetUtcNow().AddHours(5)); await second.World.Until(() => Waits(second), "the schedule");
            await second.RestartAsync(); suite.Check(await second.World.Run(second.Outbox.CancelAsync(id, None)) && await second.Drafts.GetAsync(id, None) is { State: DraftState.Editing }, $"Waiting {way.Name}: taken back after a restart, it is a draft again");
            await Wait(second, TimeSpan.FromHours(9)); suite.Equal(null, await VerdictAsync(second, id, 0), $"Waiting {way.Name}: it never goes out, and nothing is left in the mailbox");
            // The same draft for another time is another message.
            await second.Drafts.SaveAsync((await second.Drafts.GetAsync(id, None))! with { DeferUntil = second.World.Clock.GetUtcNow().AddHours(1) }, None); await second.Outbox.QueueAsync(id, TimeSpan.Zero, None); await second.World.Until(() => Waits(second), "the new schedule");
            // Seconds before its time nobody can say which comes first.
            second.World.Clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(12)); suite.Check(!await second.World.Provider.CancelDeferredAsync("m365", (await second.Drafts.GetAsync(id, None))!.Token!, None), $"Waiting {way.Name}: seconds before its time it is too late to take it back");
            await second.World.Until(() => second.Last?.State == DraftState.Sent, "sent"); suite.Equal(null, await VerdictAsync(second, id), $"Waiting {way.Name}: and then it does go out, once");

            await using var third = new Desk(suite.Folder("outlook" + n)); way.Set(third.World.Graph); id = await third.SendAsync(false, third.World.Clock.GetUtcNow().AddHours(2)); await third.World.Until(() => Waits(third), "the schedule");
            third.World.Graph.Shift(third.World.Graph.Items.Single(i => i.Due != null), "deleteditems"); await Wait(third, TimeSpan.FromHours(2)); await third.World.Until(() => third.Last?.State is DraftState.Failed or DraftState.Sent, "the end", 240);
            suite.Check(third.Last is { State: DraftState.Failed, Message: { } why } && why.Contains("wasn't sent") && third.World.Graph.Deliveries.Count == 0 && await third.Drafts.GetAsync(id, None) is { State: DraftState.Failed }, $"Waiting {way.Name}: deleted in Outlook, it counts as not sent, and its text is kept", third.Last?.ToString());
        }
    }

    /// <summary>An answer is lost at every step of handing over a message for later.</summary>
    protected static async Task TroubleAsync(Suite suite)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<string>(); var folder = suite.Folder("trouble"); int count = 0;
        var runs = from m in mishaps from way in ways from step in Enumerable.Range(1, 6) from closed in new[] { false, true } select (m, way, step, closed);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 48 }, async (run, _) =>
        {
            await using var desk = new Desk(Path.Combine(folder, Guid.NewGuid().ToString("N")[..8])); var graph = desk.World.Graph; run.way.Set(graph); int seen = 0; string? wrong; var due = desk.World.Clock.GetUtcNow().AddMinutes(40);
            graph.Trouble = a => Counts(a) && ++seen == run.step ? run.m.Mishap : null; Interlocked.Increment(ref count);
            try
            {
                var id = await desk.SendAsync(false, due);
                if (run.closed) { await desk.World.Until(() => seen >= run.step || Waits(desk) || desk.Last?.State == DraftState.Failed, "the loss"); await desk.RestartAsync(); }
                await desk.World.Until(() => Waits(desk) || desk.Last?.State is DraftState.Sent or DraftState.Failed, "the schedule"); if (due - desk.World.Clock.GetUtcNow() is { Ticks: > 0 } left) await Wait(desk, left);
                await desk.World.Until(() => desk.Last?.State is DraftState.Sent or DraftState.Failed, "sent", 400); wrong = await VerdictAsync(desk, id);
                if (wrong == null && graph.In("sentitems") is [var copy] && DateTimeOffset.Parse((string)copy.Fields["receivedDateTime"]!) < due) wrong = "it went out too early";
            }
            catch (TimeoutException) { wrong = "it never came to an end: " + desk.Last?.Message; }
            if (wrong != null) results.Add($"{run.m.Name} at step {run.step}, {run.way.Name}{(run.closed ? ", closed" : "")}: {wrong}");
        });
        suite.Check(results.IsEmpty, "With trouble at any step, also when Correspo is closed right then, exactly one message goes out, and not before its time", $"{results.Count} of {count}: " + string.Join(" | ", results.Order().Take(6)));
    }

    /// <summary>Taking one back while answers get lost. "Taken back" has to be the truth.</summary>
    protected static async Task BackAsync(Suite suite)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<(bool Back, string? Wrong)>(); var folder = suite.Folder("taken");
        var runs = from m in mishaps from way in ways from step in Enumerable.Range(1, 6) from restart in new[] { false, true } select (m, way, step, restart);
        await Parallel.ForEachAsync(runs, new ParallelOptions { MaxDegreeOfParallelism = 48 }, async (run, _) =>
        {
            await using var desk = new Desk(Path.Combine(folder, Guid.NewGuid().ToString("N")[..8])); var graph = desk.World.Graph; run.way.Set(graph);
            var id = await desk.SendAsync(false, desk.World.Clock.GetUtcNow().AddMinutes(40)); await desk.World.Until(() => Waits(desk), "the schedule"); if (run.restart) await desk.RestartAsync();
            int seen = 0; graph.Trouble = a => !a.Inner && ++seen == run.step ? run.m.Mishap : null; bool back = false;
            try { back = await desk.World.Run(desk.Outbox.CancelAsync(id, None)); } catch (MailException) { }
            await Wait(desk, TimeSpan.FromMinutes(42)); await desk.World.Run(Task.Delay(TimeSpan.FromMinutes(20), desk.World.Clock).ContinueWith(_ => true, TaskScheduler.Default)); string? wrong;
            // Told that it didn't work, although it did, the message may be reported as not sent. It must never go out after "taken back", and never vanish.
            if (back) wrong = await VerdictAsync(desk, id, 0);
            else if (graph.Deliveries.Count == 1) wrong = await VerdictAsync(desk, id);
            else wrong = graph.Deliveries.Count == 0 && await desk.Drafts.GetAsync(id, None) is { State: DraftState.Failed } ? null : $"{graph.Deliveries.Count} went out, and the draft says {(await desk.Drafts.GetAsync(id, None))?.State}, last {desk.Last}, outbox {graph.In("outbox").Length} sent {graph.In("sentitems").Length} seen {seen} now {desk.World.Clock.GetUtcNow():HH:mm:ss}";
            results.Add((back, wrong == null ? null : $"{run.m.Name} at step {run.step}, {run.way.Name}, taken back {back}: {wrong}"));
        });
        var bad = results.Where(r => r.Wrong != null).ToArray(); suite.Check(bad.Length == 0 && results.Any(r => r.Back), "Taken back means that it never goes out, whatever is lost on the way", $"{bad.Length} of {results.Count}: " + string.Join(" | ", bad.Select(b => b.Wrong).Order().Take(6)));
    }
}
