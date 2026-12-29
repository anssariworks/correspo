using System.Collections.Concurrent;
using Correspo.Outgoing;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>The real outbox and drafts on top of the provider. Whatever breaks, each message goes out once, or the outbox says that it can't know.</summary>
sealed class ImapOutboxChecks : IChecks
{
    public string Area => "Imap with the outbox on top";
    public int Minimum => 20;

    sealed class Post(ImapWorld world, string folder) : IAsyncDisposable
    {
        public readonly ImapClock Clock = new(ImapWorld.Day);
        public DraftStore Drafts = null!;
        public Outbox Outbox = null!;
        public readonly ConcurrentDictionary<Guid, SendProgress> Last = [];

        public async Task OpenAsync()
        {
            Drafts = new(Path.Combine(folder, "drafts"), Clock);
            Outbox = new(world.Provider, Drafts, new Formats.MessageFormats(), Path.Combine(folder, "outbox"), Clock);
            Outbox.Progress += p => Last[p.Draft] = p;
            await Outbox.StartAsync(default);
        }
        public void Close() { Outbox.Dispose(); Drafts.Dispose(); }
        public async Task<Guid> SendAsync(string subject, string to = "lena@cove.example", string body = "<p>Hello</p>")
        {
            var draft = await Drafts.SaveAsync(new() { Id = Guid.NewGuid(), Account = "mira", From = ImapWorld.Self, To = [new("", to)], Bcc = [new("", "quiet@reef.example")], Subject = subject, Html = body }, default);
            await Outbox.QueueAsync(draft.Id, TimeSpan.Zero, default);
            return draft.Id;
        }
        /// <summary>Lets the time of the outbox pass until nothing is left to decide, or for that long.</summary>
        public async Task PassAsync(TimeSpan time, Func<bool> until)
        {
            for (var left = time; left > TimeSpan.Zero && !until(); left -= TimeSpan.FromSeconds(1)) { await Task.Delay(8); Clock.Advance(TimeSpan.FromSeconds(1)); }
        }
        public bool Settled(Guid draft) => Last.GetValueOrDefault(draft)?.State is DraftState.Sent or DraftState.Failed;
        public async ValueTask DisposeAsync() { Close(); await Task.CompletedTask; }
    }

    static int Delivered(ImapWorld w, string subject) { lock (w.Server.Deliveries) return w.Server.Deliveries.Count(d => d.Text.Contains("Subject: " + subject + "\r\n", StringComparison.Ordinal)); }

    public async Task RunAsync(Suite s)
    {
        await Task.WhenAll(StepsAsync(s, "ordinary", new Traits()), StepsAsync(s, "Gmail", new Traits { Gmail = true }), SelfAsync(s), StormAsync(s, "ordinary", new Traits(), 5), StormAsync(s, "Gmail", new Traits { Gmail = true }, 6));
    }

    static async Task StepsAsync(Suite s, string name, Traits traits)
    {
        foreach (var (command, fault) in new[] { ("EHLO", Fault.CutBefore), ("AUTH ", Fault.CutAfter), ("MAIL FROM", Fault.CutBefore), ("RCPT TO", Fault.CutBefore), ("DATA", Fault.CutBefore), ("DOT", Fault.CutBefore), ("DOT", Fault.CutAfter), ("DOT", Fault.Slow), ("QUIT", Fault.CutBefore), ("APPEND", Fault.CutAfter), ("UID SEARCH", Fault.CutBefore) })
        {
            if (traits.Gmail && command == "APPEND") continue;
            await using var w = new ImapWorld(s, "outbox", traits);
            await w.SyncAsync();
            await using var post = new Post(w, s.Folder("imap-post"));
            await post.OpenAsync();
            w.Server.Break(command, fault, times: 2);
            var id = await post.SendAsync("Tide");
            bool unsure = command == "DOT" && (fault == Fault.CutBefore || fault == Fault.CutAfter && !traits.Gmail);
            await post.PassAsync(TimeSpan.FromMinutes(unsure ? 2 : 20), () => post.Settled(id));
            var last = post.Last.GetValueOrDefault(id);
            int count = Delivered(w, "Tide");
            if (unsure)
            {
                w.Server.Mend();
                post.Close(); await w.RestartAsync(); await post.OpenAsync();
                await post.PassAsync(TimeSpan.FromMinutes(2), () => post.Settled(id));
                s.Check(post.Last.GetValueOrDefault(id)?.State == DraftState.Checking && Delivered(w, "Tide") == (fault == Fault.CutAfter ? 1 : 0), $"{name}, {command.Trim()} {fault}: the outbox says that it can't know, and sends nothing twice", $"{post.Last.GetValueOrDefault(id)} {Delivered(w, "Tide")}");
                // After ten minutes nothing more comes from asking. Then the writer decides, and either answer ends it.
                await post.PassAsync(TimeSpan.FromMinutes(20), () => post.Last.GetValueOrDefault(id)?.Open == true); var open = post.Last.GetValueOrDefault(id); int there = Delivered(w, "Tide");
                s.Check(open is { State: DraftState.Checking, Open: true, CanCancel: false } && open.Message.Contains("Nobody can tell", StringComparison.Ordinal), $"{name}, {command.Trim()} {fault}: after a while it says so openly", $"{open}");
                bool went = fault == Fault.CutAfter; s.Check(await post.Outbox.DecideAsync(id, went, default), $"{name}, {command.Trim()} {fault}: the writer can decide");
                await post.PassAsync(TimeSpan.FromMinutes(2), () => post.Last.GetValueOrDefault(id)?.Open != true && (went ? post.Settled(id) : true)); var state = (await post.Drafts.GetAsync(id, default))?.State;
                s.Check(went ? post.Last.GetValueOrDefault(id)?.State == DraftState.Sent && Delivered(w, "Tide") == there : state is DraftState.Editing or DraftState.Failed && Delivered(w, "Tide") == there, $"{name}, {command.Trim()} {fault}: {(went ? "it arrived, so it counts as sent" : "it is a draft again")}, and nothing goes out by that", $"{post.Last.GetValueOrDefault(id)} {state} {Delivered(w, "Tide")}");
                post.Close(); await w.RestartAsync(); await post.OpenAsync(); await post.PassAsync(TimeSpan.FromMinutes(1), () => false); s.Equal(there, Delivered(w, "Tide"), $"{name}, {command.Trim()} {fault}: and that stays so after a restart");
            }
            else s.Check(last?.State == DraftState.Sent && count == 1 && w.Server.Deliveries[^1].To.Count == 2 && !w.Server.Deliveries[^1].Text.Contains("quiet", StringComparison.Ordinal), $"{name}, {command.Trim()} {fault}: sent once", $"{last} {count}");
        }
    }

    static async Task SelfAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "outbox", new Traits());
        await w.SyncAsync();
        await using var post = new Post(w, s.Folder("imap-post"));
        await post.OpenAsync();
        w.Server.Refused.Add("nobody@reef.example");
        var id = await post.SendAsync("Refused", "nobody@reef.example");
        await post.PassAsync(TimeSpan.FromMinutes(2), () => post.Settled(id));
        s.Check(post.Last[id] is { State: DraftState.Failed } failed && failed.Message.Contains("nobody@reef.example", StringComparison.Ordinal) && w.Server.Deliveries.Count == 0, "a refused address comes back with its reason", post.Last[id].Message);
        w.Server.Refused.Clear();
        await post.Outbox.RetryAsync(id, default);
        await post.PassAsync(TimeSpan.FromMinutes(2), () => post.Last[id].State == DraftState.Sent);
        s.Check(post.Last[id].State == DraftState.Sent && w.Server.Deliveries.Count == 1, "and goes out when it is tried again", post.Last[id].ToString());
        w.Server.Down = true;
        await s.Until(() => w.Provider.Connection == Connection.Offline, "offline", 15);
        var waiting = await post.SendAsync("Later");
        await post.PassAsync(TimeSpan.FromMinutes(1), () => post.Settled(waiting));
        s.Check(post.Last[waiting].State == DraftState.Queued, "without a connection it waits", post.Last[waiting].ToString());
        w.Server.Down = false;
        await s.Until(() => w.Provider.Connection == Connection.Online, "online", 15);
        await post.PassAsync(TimeSpan.FromMinutes(2), () => post.Settled(waiting));
        s.Check(post.Last[waiting].State == DraftState.Sent && Delivered(w, "Later") == 1, "and leaves when it is back");
    }

    /// <summary>Thirty messages while connections break at random and the app is closed and opened again and again.</summary>
    static async Task StormAsync(Suite s, string name, Traits traits, int seed)
    {
        await using var w = new ImapWorld(s, "storm-" + name, traits);
        await w.SyncAsync();
        await using var post = new Post(w, s.Folder("imap-storm-" + name));
        await post.OpenAsync();
        var random = new Random(seed);
        string[] steps = ["EHLO", "AUTH ", "MAIL FROM", "RCPT TO", "DATA", "BODY", "DOT", "QUIT", "APPEND", "UID SEARCH", "UID STORE", "EXAMINE"];
        Dictionary<Guid, string> sent = [];
        for (int i = 0; i < 30; i++)
        {
            for (int n = random.Next(3); n > 0; n--) w.Server.Break(steps[random.Next(steps.Length)], random.Next(2) == 0 ? Fault.CutBefore : Fault.CutAfter);
            string subject = $"Storm {i} end";
            sent[await post.SendAsync(subject)] = subject;
            await post.PassAsync(TimeSpan.FromSeconds(random.Next(20)), () => false);
            if (random.Next(5) != 0) continue;
            post.Close(); await w.RestartAsync(); await post.OpenAsync();
        }
        w.Server.Mend();
        await s.Until(() => w.Provider.Connection == Connection.Online, name + ": online after the storm", 15);
        await post.PassAsync(TimeSpan.FromMinutes(12), () => sent.Keys.All(post.Settled));
        var wrong = sent.Where(x => Delivered(w, x.Value) > 1 || post.Last.GetValueOrDefault(x.Key)?.State is var state && state == DraftState.Sent && Delivered(w, x.Value) != 1 || state is not (DraftState.Sent or DraftState.Checking)).Select(x => $"{x.Value}: {Delivered(w, x.Value)} {post.Last.GetValueOrDefault(x.Key)?.State}").ToArray();
        int unsure = sent.Keys.Count(k => post.Last.GetValueOrDefault(k)?.State == DraftState.Checking);
        s.Check(wrong.Length == 0, $"{name}: after a storm no message went out twice, and every sent one went out", string.Join("; ", wrong.Take(5)));
        s.Metric($"{name}: messages in a storm", $"{sent.Count}, of which nobody can know about {unsure}");
        if (!traits.Gmail)
        {
            string[] certain = [.. sent.Where(x => post.Last.GetValueOrDefault(x.Key)?.State == DraftState.Sent).Select(x => x.Value)];
            int Copies(string subject) { lock (w.Server.Mail.Gate) return w.Server.Mail.Box("Sent").Slots.Count(x => x.Letter.Mime.Subject == subject); }
            await w.RestartAsync();
            await s.Until(() => certain.All(c => Copies(c) == 1), $"{name}: and each has exactly one copy in Sent", 20);
        }
    }
}
