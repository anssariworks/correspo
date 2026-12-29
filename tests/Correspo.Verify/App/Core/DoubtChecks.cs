using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>An email whose answer never came, at a service that can't say what became of it: what the window says, and the two ways out.</summary>
sealed class DoubtChecks : IChecks
{
    public string Area => "Nobody can tell";
    public int Minimum => 11;
    public int Order => 18;

    public async Task RunAsync(Suite s)
    {
        var clock = new ShiftedClock(); Mute mute = null!;
        await using var w = await World.OpenAsync(s, "doubt", prefs: p => p.Theme = "Light", clock: clock, wrap: p => { var made = Mute.Around(p); mute = made.Mute; return made.Provider; }); await w.IndexedAsync(); var main = w.Main;
        SendProgress? Waits(Guid id) => w.Desk.Work.Outbox.Pending.FirstOrDefault(p => p.Draft == id); string Bottom() => World.All<TextBlock>(main).FirstOrDefault(t => t.IsVisible && t.Text.StartsWith("Nobody can tell whether", StringComparison.Ordinal))?.Text ?? "";
        async Task<Guid> SendAsync(string subject)
        {
            var v = await main.WriteAsync(subject); var id = v.Id; mute.Silent = true; World.Click(v.SendButton);
            await World.UntilAsync(() => Waits(id)?.State == DraftState.Checking && main.Drafts.All(d => d.Id != id), "the lost answer", 20); return id;
        }
        async Task OpenedAsync(Guid id) { for (int i = 0; i < 40 && Waits(id) is not { Open: true }; i++) { clock.Advance(TimeSpan.FromMinutes(1)); w.Service.Faults.Offline = true; await World.SettleAsync(60); w.Service.Faults.Offline = false; await World.SettleAsync(250); } }

        var first = await SendAsync("Lost on the way"); s.Check(Waits(first) is { Open: false } && Bottom() == "", "for the first minutes Correspo looks for it itself, and asks nothing"); await OpenedAsync(first);
        s.Check(Waits(first) is { Open: true }, "after ten minutes it says that nobody can tell", Waits(first)?.ToString()); await World.SettleAsync(300); s.Equal("Nobody can tell whether 1 message was sent", Bottom(), "the line at the bottom says so");
        World.Click(World.ById<Button>(main, "Status.CancelSend")); await World.UntilAsync(() => World.ById<TextBlock>(main, "Waiting.Title").IsVisible, "the pane", 10); await World.SettleAsync(300);
        s.Equal("Nobody can tell whether this was sent", World.ById<TextBlock>(main, "Waiting.Title").Text, "Show leads to that email"); string words = Writing.Words(main);
        s.Check(words.Contains("Lost on the way\nTo ", StringComparison.Ordinal) && words.Contains("doesn't send it again by itself", StringComparison.Ordinal), "it says which one, to whom, and why nothing happens by itself");
        s.Check(new[] { "Waiting.Went", "Waiting.Back" }.All(b => World.ById<Button>(main, b).IsVisible) && new[] { "Waiting.Now", "Waiting.Time", "Waiting.Edit" }.All(b => !World.ById<Button>(main, b).IsVisible), "it offers only the two answers");
        s.Equal("Sent?", main.Row(h => h.Subject == "Lost on the way", "its row").Stage, "and its row in Drafts isn't called a draft"); await Writing.BothAsync(s, w, main, "nobody-can-tell");
        World.Click(World.ById<Button>(main, "Waiting.Went")); await World.UntilAsync(() => Waits(first) == null, "the end of it", 20); await World.SettleAsync(500);
        s.Check(await w.Desk.Work.Drafts.GetAsync(first, default) == null && mute.Submitted == 1 && Bottom() == "", "\"It arrived\" ends it, and nothing is sent again", $"{mute.Submitted} submissions");

        var second = await SendAsync("Lost as well"); await OpenedAsync(second); await World.SettleAsync(300); World.Click(World.ById<Button>(main, "Status.CancelSend")); await World.UntilAsync(() => World.ById<Button>(main, "Waiting.Back").IsVisible, "the pane", 10); await World.SettleAsync(200);
        World.Click(World.ById<Button>(main, "Waiting.Back")); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == second, "the draft", 20); await World.SettleAsync(300);
        s.Check(Waits(second) == null && mute.Submitted == 2 && (await w.Desk.Work.Drafts.GetAsync(second, default))?.State == DraftState.Editing, "\"Make it a draft again\" opens it, and nobody got it a second time");
        mute.Silent = false; World.Click(main.Compose!.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Lost as well").Count > 0, "the delivery", 20); await World.SettleAsync(500); s.Equal(1, w.Received(Mail.Dana, "Lost as well").Count, "sent again by hand it arrives once");
        s.Equal(0, World.Unhandled.Count, "nothing went wrong unnoticed");
    }

    /// <summary>Takes an email and never says what became of it.</summary>
    class Mute : DispatchProxy
    {
        IMailProvider inner = null!; readonly HashSet<string> lost = [];
        public bool Silent; public int Submitted;
        public static (IMailProvider Provider, Mute Mute) Around(IMailProvider provider) { var p = Create<IMailProvider, Mute>(); var m = (Mute)(object)p; m.inner = provider; return (p, m); }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IMailProvider.SubmitAsync) && Silent) { Submitted++; lock (lost) lost.Add(args!.OfType<Submission>().Single().Token); return Task.FromResult(new SubmitResult(SubmitOutcome.Unknown)); }
            if (method.Name == nameof(IMailProvider.SubmissionAsync)) lock (lost) if (lost.Contains((string)args![1]!)) return Task.FromResult(SubmissionState.Pending);
            return method.Invoke(inner, args);
        }
    }
}
