using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>What another program does to the mailbox reaches the index, on servers of different abilities. Nothing disappears that is still there.</summary>
sealed class ImapSyncChecks : IChecks
{
    public string Area => "Imap sync";
    public int Minimum => 90;

    static readonly (string Name, Traits Traits)[] Servers =
    [
        ("modern", new()), ("simple", new() { CondStore = false, ESearch = false, ListStatus = false, Move = false, Idle = false }), ("bare", new() { CondStore = false, ESearch = false, ListStatus = false, Move = false, UidPlus = false, Idle = false, SpecialUse = false, Keywords = false }),
        ("Gmail", new() { Gmail = true })
    ];

    public async Task RunAsync(Suite s)
    {
        foreach (var (name, traits) in Servers)
        {
            await FirstAsync(s, name, traits);
            await OthersAsync(s, name, traits);
            await ResumeAsync(s, name, traits);
            await RenumberAsync(s, name, traits);
        }
        await TreeAsync(s);
        await FlagsWithoutNumbersAsync(s);
        await BusyAsync(s);
        await UnreadableAsync(s);
        await LostLabelAsync(s);
        await NamespaceAsync(s);
    }

    static void Fill(ImapWorld w, int inbox, int others = 12)
    {
        bool gmail = w.Server.Traits.Gmail;
        for (int i = 0; i < others; i++) { w.Post("Archive", $"Old {i}", minute: i - 5000, flags: "\\Seen", labels: i % 2 == 0 ? "Work" : ""); w.Post("Sent", $"Mine {i}", minute: i - 4000, from: "Mira Chen <mira@cove.example>", to: "omar@reef.example", flags: "\\Seen", labels: "\\Sent"); }
        for (int i = 0; i < inbox; i++) w.Post("INBOX", $"Mail {i}", minute: i, flags: i % 3 == 0 ? "" : "\\Seen", labels: "\\Inbox");
        if (gmail) for (int i = 0; i < 5; i++) { var letter = w.Post("", $"Waste {i}", minute: i); w.Server.Mail.Move(letter, w.Server.Mail.Used("\\All"), w.Server.Mail.Used("\\Trash")); }
        else for (int i = 0; i < 5; i++) w.Post(w.Server.Traits.Trash, $"Waste {i}", minute: i);
    }

    static async Task FirstAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "first", traits);
        w.Server.Mail.Create("Work");
        Fill(w, 330);
        await w.SyncAsync();
        s.Equal("", w.Differences(), $"{name}: a first sync shows every message once");
        var first = w.Pages[0].Upserts;
        s.Check(first.Count is > 0 and <= 50 && first.All(h => h.FolderId == w.Folder(FolderKind.Inbox).Id) && first.Any(h => h.Subject == "Mail 329"), $"{name}: the newest of the Inbox comes first", $"{first.Count} {first[0].Subject}");
        s.Check(w.Pages.All(p => p.Upserts.Count <= 200), $"{name}: pages are bounded", w.Pages.Max(p => p.Upserts.Count).ToString());
        s.Check(w.Pages.Skip(1).All(p => !p.Reset) && w.Pages[0].Reset && !w.Pages[^1].More, $"{name}: one start, one end");
        s.Check(w.Pages[^1] is { } last && last.Done == last.Total && last.Total == w.Shown.Count, $"{name}: progress ends at the total", $"{w.Pages[^1].Done}/{w.Pages[^1].Total}");

        (string? cursor, int pages) = (w.Cursor, w.Pages.Count);
        w.Server.ClearLog();
        await w.SyncAsync();
        s.Check(w.Pages.Count == pages + 1 && w.Pages[^1].Upserts.Count == 0 && (w.Cursor == cursor || !traits.CondStore), $"{name}: nothing new is one empty page");
        s.Check(w.Server.Said("BODYSTRUCTURE") == 0 && (!traits.CondStore || w.Server.Said("FETCH") == 0), $"{name}: nothing new costs almost nothing", string.Join(" / ", w.Server.Log.Take(12)));

        w.Post("INBOX", "Fresh", minute: 999, labels: "\\Inbox");
        w.Server.ClearLog();
        await w.SyncAsync();
        s.Check(w.Pages[^2].Upserts is [{ Subject: "Fresh" }] && w.Differences() == "", $"{name}: only the new message is fetched", w.Differences());
        await w.RestartAsync();
        w.Post("INBOX", "Fresher", minute: 1000, labels: "\\Inbox");
        int before = w.Pages.Count;
        await w.SyncAsync();
        s.Check(w.Pages.Skip(before).SelectMany(p => p.Upserts).Count() == 1 && !w.Pages[before].Reset && w.Differences() == "", $"{name}: a restart goes on from the cursor alone");
        await w.RestartAsync(forget: true);
        await w.SyncAsync();
        s.Equal("", w.Differences(), $"{name}: losing the local notes loses no mail");
    }

    static async Task OthersAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "others", traits);
        w.Server.Mail.Create("Work");
        Fill(w, 40);
        await w.SyncAsync();
        var mail = w.Server.Mail;
        mail.Flag(w.Letter("Mail 3"), "\\Seen", true); mail.Flag(w.Letter("Mail 4"), "\\Seen", false); mail.Flag(w.Letter("Mail 5"), "\\Flagged", true);
        if (traits.Keywords) mail.Flag(w.Letter("Mail 6"), "Tide", true);
        await w.SyncAsync();
        s.Equal("", w.Differences(), $"{name}: flags set elsewhere");
        s.Check(!traits.Keywords || w.Header("Mail 6").Categories is ["Tide"], $"{name}: a keyword set elsewhere");

        mail.Remove(w.Letter("Mail 7")); mail.Remove(w.Letter("Old 2"));
        await w.SyncAsync();
        s.Check(w.Differences() == "" && !w.Shown.Values.Any(h => h.Subject is "Mail 7" or "Old 2"), $"{name}: messages deleted elsewhere are gone", w.Differences());

        var inbox = mail.Box("INBOX");
        var (all, trash) = traits.Gmail ? (mail.Used("\\All"), mail.Used("\\Trash")) : (mail.Box("Archive"), mail.Box("Trash"));
        mail.Move(w.Letter("Mail 8"), inbox, trash); mail.Move(w.Letter("Mail 9"), inbox, mail.Box("Work")); mail.Move(w.Letter("Mail 10"), inbox, all); mail.Move(w.Letter("Waste 1"), trash, inbox);
        for (int i = 20; i < 40; i++) mail.Move(w.Letter($"Mail {i}"), inbox, mail.Box("Work"));
        await w.SyncAsync();
        s.Equal("", w.Differences(), $"{name}: messages moved elsewhere");
        s.Check(w.FolderOf("Mail 8") == "Trash" && w.FolderOf("Mail 9") == "Work" && w.FolderOf("Mail 10") == (traits.Gmail ? "All Mail" : "Archive") && w.FolderOf("Waste 1") == "Inbox", $"{name}: each is where it was put", $"{w.FolderOf("Mail 8")} {w.FolderOf("Mail 9")} {w.FolderOf("Mail 10")} {w.FolderOf("Waste 1")}");
        s.Equal("", string.Join(',', w.Flickered), $"{name}: a moved message is never away in between");

        // The move happens while the sync has already looked at the target.
        w.Server.Break(traits.Gmail ? "All Mail (" : "EXAMINE INBOX", Fault.Watch, then: () => mail.Move(w.Letter("Mail 11"), inbox, trash));
        w.Post("INBOX", "Trigger", minute: 2000, labels: "\\Inbox");
        await w.SyncAsync(); await w.SyncAsync();
        s.Check(w.Differences() == "" && w.Flickered.Count == 0, $"{name}: a move during the sync doesn't flicker either", w.Differences() + string.Join(',', w.Flickered));
        s.Equal(0, w.Server.Said("BODY[") + w.Server.Said("UID STORE") + w.Server.Said("EXPUNGE") + w.Server.Said("SELECT INBOX"), $"{name}: a sync only looks");
    }

    /// <summary>The app is closed after every single page in turn, and mail changes before it opens again.</summary>
    static async Task ResumeAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "resume", traits);
        w.Server.Mail.Create("Work");
        Fill(w, 460);
        await w.SyncAsync(1);
        int runs = 1, resets = 0;
        for (; w.Pages[^1].More; runs++)
        {
            // Every fourth time, or the pages with news would leave no turn for older mail.
            if (runs % 4 == 0) { w.Server.Mail.Remove(w.Letter($"Mail {runs}")); w.Server.Mail.Remove(w.Letter($"Mail {459 - runs}")); w.Server.Mail.Flag(w.Letter($"Mail {440 - runs}"), "\\Flagged", true);
            w.Post("INBOX", $"Meanwhile {runs}", minute: 1000 + runs, labels: "\\Inbox"); }
            await w.RestartAsync();
            int before = w.Pages.Count;
            await w.SyncAsync(1);
            resets += w.Pages.Skip(before).Count(p => p.Reset);
            if (runs > 60) break;
        }
        await w.SyncAsync();
        s.Check(w.Differences() == "" && runs < 60, $"{name}: closed after every page, and nothing is lost, doubled or left over", $"{runs} runs, {w.Differences()}");
        s.Equal(0, resets, $"{name}: an interrupted first sync is not started again");
        w.Cursor = "imap:nonsense";
        await w.SyncAsync();
        s.Check(w.Pages.Last(p => p.Reset) != w.Pages[0] && w.Differences() == "", $"{name}: a lost cursor leads to a complete pass", w.Differences());
        s.Equal("", string.Join(',', w.Flickered), $"{name}: a complete pass hides nothing in between");
    }

    static async Task RenumberAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "renumber", traits);
        w.Server.Mail.Create("Work");
        Fill(w, 120);
        await w.SyncAsync();
        w.Server.Mail.Remove(w.Letter("Mail 50"));
        w.Server.Mail.Renumber(traits.Gmail ? "[Gmail]/All Mail" : "INBOX");
        await w.SyncAsync();
        s.Check(w.Differences() == "" && w.Flickered.Count == 0, $"{name}: a folder with new numbers keeps its messages in sight", w.Differences() + string.Join(',', w.Flickered.Take(3)));
        s.Check(!w.Pages.Skip(1).Any(p => p.Reset), $"{name}: new numbers in one folder don't restart the mailbox");
    }

    static async Task TreeAsync(Suite s)
    {
        await using (var shared = new ImapWorld(s, "container", new Traits { ListStatus = false }))
        {
            shared.Server.Mail.Boxes.Add(new() { Name = "Shared", Holds = false }); shared.Server.Mail.Create("Shared/Team");
            shared.Post("Shared/Team", "Rota"); shared.Post("Archive", "Old");
            await shared.SyncAsync();
            s.Check(shared.Differences() == "" && shared.Folder("Team").ParentId == "Shared", "a folder that only holds others, on a server that counts one by one", shared.Differences());
            shared.Server.Break("STATUS Archive", Fault.Refuse, times: 100, answer: "NO [NOPERM] not yours"); shared.Server.Break("EXAMINE Archive", Fault.Refuse, times: 100, answer: "NO [NOPERM] not yours");
            shared.Post("INBOX", "New");
            await shared.SyncAsync();
            s.Check(shared.FolderOf("New") == "Inbox" && shared.FolderOf("Old") == "Archive", "one folder that is closed doesn't hold up the others, and keeps what was seen in it");
        }
        await using var w = new ImapWorld(s, "treechange", new Traits());
        var mail = w.Server.Mail;
        mail.Create("Work"); mail.Create("Work/Pier");
        w.Post("Work", "Plan"); w.Post("Work/Pier", "Beam"); w.Post("INBOX", "Stay");
        await w.SyncAsync();
        // Left out of one list, as a server under load does it. The folder is still there when asked for by name.
        mail.Unlisted.Add("Work/Pier");
        await w.SyncAsync();
        s.Check(w.Shown.Values.Any(h => h.Subject == "Beam") && w.Flickered.Count == 0, "a folder left out of the list keeps its messages");
        w.Server.Break("STATUS \"Work", Fault.Refuse, answer: "NO [UNAVAILABLE] busy"); w.Server.Break("STATUS Work", Fault.Refuse, answer: "NO [UNAVAILABLE] busy");
        s.Equal(MailError.Offline, (await ImapChecks.Trouble(() => w.SyncAsync()))?.Error, "a busy server doesn't prove that a folder is gone");
        w.Server.Mend(); mail.Unlisted.Clear();
        w.Server.Break("LIST", Fault.CutInAnswer);
        await w.SyncAsync();
        s.Equal("", w.Differences(), "a folder list cut in the middle removes nothing");
        lock (mail.Gate) mail.Boxes.Remove(mail.Box("Work/Pier"));
        await w.SyncAsync();
        s.Check(w.Differences() == "" && w.FolderOf("Beam") == "nowhere" && w.FolderOf("Plan") == "Work", "a folder deleted elsewhere takes its messages along", w.Differences());
        mail.Create("Harbour"); w.Post("Harbour", "Crane");
        await w.SyncAsync();
        s.Equal("Harbour", w.FolderOf("Crane"), "a folder made elsewhere");
    }

    /// <summary>Without CONDSTORE a flag set elsewhere changes no counter. The newest of the Inbox is compared each time, the rest window by window.</summary>
    static async Task FlagsWithoutNumbersAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "windows", new Traits { CondStore = false });
        for (int i = 0; i < 1300; i++) w.Post("INBOX", $"Mail {i}", minute: i, flags: "\\Seen");
        for (int i = 0; i < 20; i++) w.Post("Archive", $"Old {i}", minute: i, flags: "\\Seen");
        await w.SyncAsync();
        w.Server.Mail.Flag(w.Letter("Mail 1250"), "\\Flagged", true);
        await w.SyncAsync();
        s.Equal(FlagState.Flagged, w.Header("Mail 1250").Flag.State, "a flag on newer mail shows at once");
        w.Server.Mail.Flag(w.Letter("Mail 2"), "\\Flagged", true); w.Server.Mail.Flag(w.Letter("Old 3"), "\\Flagged", true);
        int runs = 0;
        while (w.Differences() != "" && runs++ < 8) await w.SyncAsync();
        s.Check(w.Differences() == "" && runs > 0, "a flag on old mail shows after a few passes", $"{runs} {w.Differences()}");
        w.Server.Mail.Flag(w.Letter("Mail 1"), "\\Seen", false);
        await w.SyncAsync();
        s.Check(w.Header("Mail 1").Unread, "old mail marked unread shows at once, because the counter tells");
        w.Server.ClearLog();
        await w.SyncAsync();
        s.Check(w.Server.Log.Count(l => l.Contains("FETCH", StringComparison.Ordinal)) <= 2, "each pass compares two windows at most");
    }

    static async Task BusyAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "busy", new Traits());
        for (int i = 0; i < 700; i++) w.Post("INBOX", $"Mail {i}", minute: i, flags: "\\Seen");
        int arrived = 0;
        w.Server.Break("BODYSTRUCTURE", Fault.Watch, times: 6, then: () => { int n = Interlocked.Increment(ref arrived); w.Post("INBOX", $"Now {n}", minute: 5000 + n); w.Server.Mail.Remove(w.Letter($"Mail {n * 3}")); });
        for (int i = 0; i < 3; i++) await w.SyncAsync();
        s.Check(arrived == 6 && w.Differences() == "", "mail that arrives and goes during a first sync", $"{arrived} {w.Differences()}");
    }

    static async Task UnreadableAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "broken", new Traits());
        for (int i = 0; i < 90; i++) w.Post("INBOX", $"Mail {i}", minute: i);
        w.Server.Mail.Spoiled.Add(w.Letter("Mail 30")); w.Server.Mail.Garbled.Add(w.Letter("Mail 60"));
        await w.SyncAsync();
        s.Equal(2, w.Shown.Values.Count(h => h.Subject == "This message couldn't be read"), "a message the server can't describe is shown as such");
        s.Equal(90, w.Shown.Count, "and holds up none of the others");
        int before = w.Pages.Count;
        await w.SyncAsync();
        s.Check(w.Pages.Skip(before).All(p => p.Upserts.Count == 0), "it isn't fetched again and again");
        await using var refusing = new ImapWorld(s, "refusing", new Traits());
        for (int i = 0; i < 90; i++) refusing.Post("INBOX", $"Mail {i}", minute: i);
        refusing.Server.Break("BODYSTRUCTURE", Fault.Refuse, times: 10_000, answer: "NO internal error");
        var trouble = await ImapChecks.Trouble(() => refusing.SyncAsync());
        s.Check(trouble?.Error == MailError.Offline && refusing.Shown.Count == 0, "a server that hands over nothing isn't taken for a mailbox of broken messages", trouble?.Message);
        refusing.Server.Mend();
        await refusing.SyncAsync();
        s.Equal("", refusing.Differences(), "and is read when it is well again");
    }

    /// <summary>If Gmail ever changes a label without saying so, the counter of the Inbox gives it away.</summary>
    static async Task LostLabelAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "silent", new Traits { Gmail = true });
        for (int i = 0; i < 20; i++) w.Post("", $"Mail {i}", minute: i, labels: "\\Inbox");
        await w.SyncAsync();
        w.Server.Mail.Silently(() => w.Server.Mail.Move(w.Letter("Mail 5"), w.Server.Mail.Box("INBOX"), w.Server.Mail.Used("\\All")));
        await w.SyncAsync();
        s.Equal("All Mail", w.FolderOf("Mail 5"), "a label changed without notice is found by the counter");
    }

    static async Task NamespaceAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "prefix", new Traits { Prefix = "INBOX/" });
        w.Post("INBOX", "In"); w.Post("INBOX/Sent", "Out", from: "Mira Chen <mira@cove.example>");
        await w.SyncAsync();
        s.Check(w.Folder(FolderKind.Sent) is { Name: "Sent", ParentId: null } && w.Folder(FolderKind.Inbox).Total == 1 && w.FolderOf("Out") == "Sent", "folders below INBOX stand beside it", string.Join(',', w.Folders.Select(f => f.Id)));
        var made = await w.Provider.CreateFolderAsync("mira", null, "Pier", default);
        s.Check(made is { Name: "Pier", ParentId: null, Id: "INBOX/Pier" }, "a new folder goes where the server wants it", made.Id);
    }
}
