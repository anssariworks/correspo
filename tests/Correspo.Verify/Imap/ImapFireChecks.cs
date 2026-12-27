using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>Syncing while everything goes wrong: cut connections, refusals, empty and impossible answers. An error may cost time, never a message.</summary>
sealed class ImapFireChecks : IChecks
{
    public string Area => "Imap sync under fire";
    public int Minimum => 17;

    static readonly (string Name, Traits Traits)[] Servers = [("modern", new()), ("simple", new() { CondStore = false, ESearch = false, ListStatus = false, Move = false, UidPlus = false }), ("Gmail", new() { Gmail = true })];
    static readonly (string Name, Fault What, string Answer)[] Faults =
    [
        ("cut before", Fault.CutBefore, ""), ("cut after", Fault.CutAfter, ""), ("cut in the answer", Fault.CutInAnswer, ""), ("busy", Fault.Refuse, "NO [UNAVAILABLE] busy"), ("refused", Fault.Refuse, "NO no"), ("not understood", Fault.Refuse, "BAD what"), ("empty", Fault.Refuse, "OK nothing to say")
    ];
    static readonly string[] Commands = ["LIST", "STATUS", "EXAMINE", "UID SEARCH", "UID FETCH", "BODYSTRUCTURE", "AUTHENTICATE", "NAMESPACE"];

    public Task RunAsync(Suite s) => Task.WhenAll([.. Servers.SelectMany(x => new[] { EachAsync(s, x.Name, x.Traits), RandomAsync(s, x.Name, x.Traits) }), ImpossibleAsync(s)]);

    static void Fill(ImapWorld w)
    {
        w.Server.Mail.Create("Work");
        for (int i = 0; i < 70; i++) w.Post("INBOX", $"Mail {i}", minute: i, labels: "\\Inbox", flags: i % 2 == 0 ? "" : "\\Seen");
        for (int i = 0; i < 20; i++) w.Post("Archive", $"Old {i}", minute: i - 900, flags: "\\Seen");
        for (int i = 0; i < 5; i++) w.Post("Work", $"Work {i}", minute: i - 500, flags: "\\Seen", labels: "Work");
    }
    static void Elsewhere(ImapWorld w, int n)
    {
        var mail = w.Server.Mail;
        mail.Move(w.Letter($"Mail {n}"), mail.Box("INBOX"), mail.Box("Work")); mail.Move(w.Letter($"Mail {n + 1}"), mail.Box("INBOX"), w.Server.Traits.Gmail ? mail.Used("\\Trash") : mail.Box("Trash"));
        mail.Remove(w.Letter($"Mail {n + 2}")); mail.Flag(w.Letter($"Mail {n + 3}"), "\\Flagged", true);
        w.Post("INBOX", $"New {n}", minute: 100 + n, labels: "\\Inbox");
    }
    /// <summary>One sync that may fail, but only in the ways a provider may.</summary>
    static async Task<string?> TryAsync(ImapWorld w) { try { await w.SyncAsync(); return null; } catch (MailException ex) { return ex.Error.ToString(); } catch (Exception ex) when (ex is not InvalidOperationException) { return ex.GetType().Name; } }

    /// <summary>Each command with each fault, once during the first sync and once while catching up.</summary>
    static async Task EachAsync(Suite s, string name, Traits traits)
    {
        List<string> wrong = []; int tried = 0, failed = 0;
        foreach (string command in Commands)
            foreach (var (what, fault, answer) in Faults)
            {
                if (command is "AUTHENTICATE" or "NAMESPACE" && answer.StartsWith("OK", StringComparison.Ordinal)) continue;
                await using var w = new ImapWorld(s, $"fire-{name}", traits);
                Fill(w);
                string label = $"{command} {what}";
                for (int round = 0; round < 2; round++)
                {
                    w.Server.Break(command, fault, times: 2, skip: round, answer: answer);
                    string? trouble = await TryAsync(w);
                    tried++; if (trouble != null) failed++;
                    // Twice a list without All Mail, on two connections: then the user is told how to show it.
                    bool hidden = traits.Gmail && what == "empty" && trouble == nameof(MailError.AccessDenied);
                    if (!hidden && trouble is not (null or nameof(MailError.Offline) or nameof(MailError.Rejected) or nameof(MailError.SignInRequired))) wrong.Add($"{label}: {trouble}");
                    w.Server.Mend();
                    if (command == "AUTHENTICATE") { await w.RestartAsync(); }
                    for (int i = 0; i < 3 && (i == 0 || w.Differences() != ""); i++) if (await TryAsync(w) is { } again) wrong.Add($"{label}: still {again}");
                    // A message that couldn't be read is tried again with the next start.
                    if (w.Shown.Values.Any(h => h.Subject.Contains("couldn't be read", StringComparison.Ordinal))) { await w.RestartAsync(); await TryAsync(w); }
                    if (w.Differences() is { Length: > 0 } d) wrong.Add($"{label} round {round}: {d}");
                    if (w.Flickered.Count > 0) { wrong.Add($"{label}: lost {string.Join(',', w.Flickered.Take(3))}"); w.Flickered.Clear(); }
                    if (round == 0) Elsewhere(w, 10);
                }
            }
        s.Check(wrong.Count == 0, $"{name}: no single fault costs a message, and all heal", $"{tried} tried, {wrong.Count} wrong: {string.Join("; ", wrong.Take(5))}");
        s.Check(failed > 10, $"{name}: the faults were felt", $"{failed} of {tried} syncs failed");
    }

    /// <summary>Many passes with several faults each, changes by another program and restarts in between.</summary>
    static async Task RandomAsync(Suite s, string name, Traits traits)
    {
        List<string> wrong = [];
        for (int seed = 0; seed < 3; seed++)
        {
            var random = new Random(seed);
            await using var w = new ImapWorld(s, $"random-{name}", traits);
            Fill(w);
            for (int round = 0; round < 14; round++)
            {
                for (int n = random.Next(4); n > 0; n--) { var (_, fault, answer) = Faults[random.Next(5)]; w.Server.Break(Commands[random.Next(6)], fault, skip: random.Next(4), answer: answer); }
                await TryAsync(w);
                if (round < 12) Elsewhere(w, round * 5);
                if (random.Next(4) == 0) { w.Server.Mend(); await w.RestartAsync(); }
                if (random.Next(6) == 0) w.Server.Mail.Renumber(traits.Gmail ? "[Gmail]/All Mail" : "INBOX");
            }
            w.Server.Mend();
            await w.RestartAsync();
            for (int i = 0; i < 4; i++) if (await TryAsync(w) is { } trouble) wrong.Add($"seed {seed}: {trouble}");
            if (w.Differences() is { Length: > 0 } d) wrong.Add($"seed {seed}: {d}");
            if (w.Flickered.Count > 0) wrong.Add($"seed {seed}: lost {string.Join(',', w.Flickered.Take(3))}");
        }
        s.Check(wrong.Count == 0, $"{name}: after a storm of faults everything agrees, and nothing was ever missing", string.Join("; ", wrong.Take(4)));
    }

    static async Task ImpossibleAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "impossible", new Traits());
        Fill(w);
        await w.SyncAsync();
        var inbox = w.Server.Mail.Box("INBOX");
        // The server lost its place: numbers that were given out are announced as future ones, and the folder seems empty.
        uint next = inbox.Next; var slots = inbox.Slots.ToArray();
        lock (w.Server.Mail.Gate) { inbox.Next = 1; inbox.Slots.Clear(); }
        s.Check(await TryAsync(w) == nameof(MailError.Offline) && w.Shown.Values.Count(h => h.Subject.StartsWith("Mail", StringComparison.Ordinal)) == 70, "an Inbox that claims to be new and empty is not believed");
        lock (w.Server.Mail.Gate) { inbox.Next = next; inbox.Slots.AddRange(slots); }
        s.Check(await TryAsync(w) == null && w.Differences() == "" && w.Flickered.Count == 0, "and all is well when the server has found itself again", w.Differences());
        w.Server.Mail.Unlisted.UnionWith(["INBOX", "Archive", "Work", "Sent", "Trash", "Junk", "Drafts"]);
        s.Check(await TryAsync(w) is null or nameof(MailError.Offline) && w.Shown.Count == 95, "a server that lists nothing removes nothing", w.Shown.Count.ToString());
        w.Server.Mail.Unlisted.Clear();
        await w.SyncAsync();
        w.Server.Mail.Flag(w.Letter("Mail 5"), "\\Flagged", true);
        w.Server.Break("BODYSTRUCTURE", Fault.Refuse, times: 100, answer: "OK nothing to say");
        await TryAsync(w);
        s.Check(w.Shown.Values.Any(h => h.Subject == "Mail 5"), "a message the server suddenly can't describe keeps what is known of it");
        w.Server.Mend();
        await w.SyncAsync();
        s.Equal("", w.Differences(), "and gets its flag as soon as the server can");

        var clock = new ImapClock(ImapWorld.Day);
        await using var restored = new ImapWorld(s, "restored", new Traits(), clock);
        Fill(restored);
        await restored.SyncAsync();
        // Restored from a backup without the newest messages, and without a new numbering. That breaks the rules, and happens.
        var box = restored.Server.Mail.Box("INBOX");
        lock (restored.Server.Mail.Gate) { box.Slots.RemoveRange(60, 10); box.Next = 61; }
        s.Check(await TryAsync(restored) == nameof(MailError.Offline) && restored.Shown.Count == 95, "a restored server is doubted first");
        for (int i = 0; i < 50; i++) { clock.Advance(TimeSpan.FromSeconds(15)); await Task.Delay(5); }
        string? later = await TryAsync(restored);
        for (int i = 0; i < 2; i++) await TryAsync(restored);
        s.Check(later == null && restored.Differences() == "", "and believed when it stays that way", later + restored.Differences());
        restored.Post("INBOX", "After", minute: 900);
        await restored.SyncAsync();
        s.Equal("", restored.Differences(), "new mail is found again under numbers that were used before");
    }
}
