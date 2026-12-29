using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>What the user does with messages arrives on the server exactly once, whatever happens to the connection, and never takes another message along.</summary>
sealed class ImapChangeChecks : IChecks
{
    public string Area => "Imap changes";
    public int Minimum => 100;

    static readonly (string Name, Traits Traits)[] Servers = [("modern", new()), ("no MOVE", new() { Move = false, CondStore = false }), ("no UIDPLUS", new() { UidPlus = false }), ("Gmail", new() { Gmail = true })];

    public async Task RunAsync(Suite s)
    {
        foreach (var (name, traits) in Servers)
        {
            await StateAsync(s, name, traits);
            await MoveAsync(s, name, traits);
            await CutAsync(s, name, traits);
            await FoldersAsync(s, name, traits);
        }
        await BareAsync(s);
        await PurgeAsync(s);
        await TroubleAsync(s);
        await LabelsAsync(s);
        await WanderAsync(s);
    }

    static void Fill(ImapWorld w)
    {
        w.Server.Mail.Create("Work"); w.Server.Mail.Create("Home");
        for (int i = 0; i < 8; i++) w.Post("INBOX", $"Mail {i}", minute: i, flags: i % 2 == 0 ? "" : "\\Seen", labels: "\\Inbox");
        for (int i = 0; i < 3; i++) w.Post("Work", $"Work {i}", minute: i - 100, flags: "\\Seen", labels: "Work");
    }

    static async Task StateAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "state", traits);
        Fill(w);
        await w.SyncAsync();
        var two = new[] { w.Key("Mail 1"), w.Key("Mail 3") };
        s.Check((await w.DoAsync(new MailChange.SetUnread(two, true))).Ok && !w.Letter("Mail 1").Flags.Contains("\\Seen") && !w.Letter("Mail 3").Flags.Contains("\\Seen") && w.Letter("Mail 5").Flags.Contains("\\Seen"), $"{name}: marked unread, and only those");
        s.Check((await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 1"), w.Key("Mail 0")], false))).Ok && w.Letter("Mail 0").Flags.Contains("\\Seen"), $"{name}: marked read");

        var due = new FollowUp(FlagState.Flagged, new(2026, 3, 9, 0, 0, 0, TimeSpan.Zero), new(2026, 3, 9, 8, 30, 0, TimeSpan.Zero));
        await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 2")], due)); await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 4"), w.Key("Work 1")], new(FlagState.Flagged))); await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 6")], new(FlagState.Complete)));
        s.Check(w.Letter("Mail 2").Flags.Contains("\\Flagged") && w.Letter("Mail 4").Flags.Contains("\\Flagged") && !w.Letter("Mail 6").Flags.Contains("\\Flagged"), $"{name}: the server keeps the flag");
        await w.SyncAsync();
        s.Check(w.Header("Mail 2").Flag == due && w.Header("Mail 4").Flag == new FollowUp(FlagState.Flagged), $"{name}: due date and reminder come back with the sync", w.Header("Mail 2").Flag.ToString());
        await w.RestartAsync(); w.Cursor = null;
        await w.SyncAsync();
        s.Check(w.Header("Mail 2").Flag == due && w.Header("Mail 6").Flag.State == FlagState.Complete, $"{name}: they survive a restart and a complete pass", w.Header("Mail 6").Flag.ToString());
        await w.MoveAsync("Mail 2", w.Folder("Work")); await w.SyncAsync();
        s.Equal(due, w.Header("Mail 2").Flag, $"{name}: a moved message keeps its due date");
        var later = due with { Due = due.Due!.Value.AddDays(3) };
        await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 2")], later)); await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 7")], new(FlagState.Complete)));
        await w.RestartAsync(); await w.SyncAsync();
        s.Check(w.Header("Mail 2").Flag == later && w.Header("Mail 7").Flag.State == FlagState.Complete, $"{name}: a change the server can't see still reaches the list", $"{w.Header("Mail 2").Flag} {w.Header("Mail 7").Flag}");
        w.Server.Mail.Flag(w.Letter("Mail 2"), "\\Flagged", false); w.Server.Mail.Flag(w.Letter("Mail 6"), "\\Flagged", true);
        w.Cursor = null; await w.SyncAsync();
        s.Check(w.Header("Mail 2").Flag == FollowUp.None && w.Header("Mail 6").Flag == new FollowUp(FlagState.Flagged), $"{name}: what another program says about the flag wins", $"{w.Header("Mail 2").Flag} {w.Header("Mail 6").Flag}");

        s.Check((await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 5")], ["Red", "Blue sky"]))).Ok, $"{name}: categories are kept");
        await w.SyncAsync();
        s.Equal("Blue sky,Red", string.Join(',', w.Header("Mail 5").Categories), $"{name}: categories come back");
        w.Server.Mail.Flag(w.Letter("Mail 5"), "$label1", true);
        await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 5")], ["Green"])); await w.SyncAsync();
        s.Check(w.Header("Mail 5").Categories is ["Green"] && w.Letter("Mail 5").Flags.Contains("$label1") && w.Letter("Mail 5").Flags.Contains("\\Seen"), $"{name}: replacing categories leaves other marks alone", string.Join(' ', w.Letter("Mail 5").Flags));
        await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 5")], ["Red"], [])); await w.SyncAsync();
        s.Equal("Green,Red", string.Join(',', w.Header("Mail 5").Categories), $"{name}: a category given here leaves the one that was given elsewhere");
        await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 5")], [], ["Red"])); await w.SyncAsync(); s.Equal("Green", string.Join(',', w.Header("Mail 5").Categories), $"{name}: and taking one off takes off only that");
        s.Equal("", w.Differences(), $"{name}: everything agrees afterwards");
    }

    static async Task MoveAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "move", traits);
        Fill(w);
        // Another program has marked this one, and nothing done here may finish the job.
        if (!traits.Gmail) w.Server.Mail.Flag(w.Letter("Mail 7"), "\\Deleted", true);
        await w.SyncAsync();
        bool gmail = traits.Gmail;
        var old = w.Key("Mail 1");
        var moved = await w.MoveAsync("Mail 1", w.Folder("Work"));
        s.Check(moved.Ok && (gmail ? moved.NewKey == null : moved.NewKey is { } n && n != old && n.Id.StartsWith("Work|", StringComparison.Ordinal)), $"{name}: a moved message is told its new name", moved.ToString());
        var after = moved.NewKey ?? old;
        s.Check((await w.Provider.ContentAsync(after, default)).Mime!.AsSpan().SequenceEqual(w.Letter("Mail 1").Bytes), $"{name}: and is read under it at once");
        s.Check((await w.DoAsync(new MailChange.SetUnread([after], true))).Ok && !w.Letter("Mail 1").Flags.Contains("\\Seen"), $"{name}: and can be changed under it at once");
        await w.SyncAsync();
        s.Check(w.Header("Mail 1").Key == after && w.FolderOf("Mail 1") == "Work", $"{name}: the sync finds it under the same name", w.Header("Mail 1").Key.Id);

        foreach (var kind in new[] { FolderKind.Archive, FolderKind.Junk, FolderKind.Deleted })
        {
            s.Check((await w.MoveAsync("Mail 2", w.Folder(kind))).Ok, $"{name}: moved to {kind}");
            await w.SyncAsync();
            s.Equal(w.Folder(kind).Name, w.FolderOf("Mail 2"), $"{name}: stands in {kind}");
        }
        s.Check((await w.MoveAsync("Mail 2", w.Folder(FolderKind.Inbox))).Ok, $"{name}: taken back out of Deleted Items");
        await w.SyncAsync();
        s.Equal("Inbox", w.FolderOf("Mail 2"), $"{name}: and is in the Inbox again");
        s.Check((await w.MoveAsync("Mail 2", w.Folder(FolderKind.Inbox))).Ok, $"{name}: moving to where it is does nothing");

        var many = await w.Provider.ApplyAsync(new MailChange.Move([w.Key("Mail 3"), new("mira", gmail ? "g123" : "INBOX|1000|999"), w.Key("Mail 4"), new("mira", "nonsense"), new("else", "x")], w.Folder("Work").Id), default);
        s.Equal("True,False,True,False,False", string.Join(',', many.Select(r => r.Ok)), $"{name}: every item has its own result, in order");
        s.Check(many[1].Error == MailError.NotFound && many[1].Message == "This message is no longer where it was.", $"{name}: a missing one is explained", many[1].Message);
        await w.SyncAsync();
        s.Check(w.Differences() == "" && w.Flickered.Count == 0, $"{name}: everything agrees after moving", w.Differences());

        var copied = await w.DoAsync(new MailChange.Copy([w.Key("Mail 5")], w.Folder("Home").Id));
        await w.SyncAsync();
        if (gmail) s.Check(copied.Ok && w.FolderOf("Mail 5") == "Inbox" && w.Header("Mail 5").Categories is ["Home"] && w.Shown.Values.Count(h => h.Subject == "Mail 5") == 1, "Gmail: a copy is one more label on the same message", w.Letter("Mail 5").Labels.Count.ToString());
        else s.Check(copied.Ok && w.Shown.Values.Count(h => h.Subject == "Mail 5") == 2 && w.Server.Mail.Box("Home").Slots.Count == 1, $"{name}: a copy is a second message");
        s.Check(w.Server.Mail.Destroyed.All(l => w.Server.Mail.ByMessageId(l.MessageId) != null), $"{name}: nothing was lost on the way");
        if (!gmail) s.Check(w.Server.Mail.Place(w.Letter("Mail 7")) == "INBOX" && w.Letter("Mail 7").Flags.Contains("\\Deleted"), $"{name}: another program's marked message is still there");
        s.Check(w.Server.Log.All(l => !l.EndsWith(" EXPUNGE", StringComparison.OrdinalIgnoreCase)), $"{name}: a plain EXPUNGE is never sent");
        s.Equal(MailError.NotFound, (await w.DoAsync(new MailChange.Move([w.Key("Mail 0")], "Nowhere"))).Error, $"{name}: a folder that isn't there");
    }

    /// <summary>The connection breaks before, after or in the middle of the answer to each command a move consists of.</summary>
    static async Task CutAsync(Suite s, string name, Traits traits)
    {
        string[] commands = traits.Gmail ? ["UID FETCH", "UID SEARCH", "UID STORE", "UID MOVE", "SELECT"] : traits.Move ? ["UID MOVE", "UID FETCH", "SELECT", "STATUS"] : ["UID COPY", "UID STORE", "UID EXPUNGE", "UID FETCH", "SELECT", "STATUS"];
        int tried = 0; List<string> wrong = [];
        foreach (string command in commands)
            foreach (var fault in new[] { Fault.CutBefore, Fault.CutAfter, Fault.CutInAnswer })
                foreach (string target in new[] { "Work", "Trash" })
                {
                    await using var w = new ImapWorld(s, "cut", traits);
                    Fill(w);
                    await w.SyncAsync();
                    w.Server.Break(command, fault);
                    var keys = new[] { w.Key("Mail 1"), w.Key("Mail 2"), w.Key("Mail 3") };
                    var results = await w.Provider.ApplyAsync(new MailChange.Move(keys, w.Folder(target).Id), default);
                    tried++;
                    string what = $"{command} {fault} to {target}";
                    int copies; lock (w.Server.Mail.Gate) copies = w.Server.Mail.Boxes.Where(b => !traits.Gmail || b.Use is "\\All" or "\\Trash" or "\\Junk").SelectMany(b => b.Slots).Count(x => x.Letter.Mime.Subject is "Mail 1" or "Mail 2" or "Mail 3");
                    if (!results.All(r => r.Ok)) wrong.Add($"{what}: {results.First(r => !r.Ok).Message}");
                    if (copies != 3) wrong.Add($"{what}: {copies} copies");
                    if (!traits.Gmail) for (int i = 0; i < 3; i++)
                        if (results[i].NewKey is not { } k || !(await w.Provider.ContentAsync(k, default)).Mime!.AsSpan().SequenceEqual(w.Letter($"Mail {i + 1}").Bytes)) wrong.Add($"{what}: new name of {i} is {results[i].NewKey}");
                    await w.SyncAsync();
                    if (w.Differences() is { Length: > 0 } d) wrong.Add($"{what}: {d}");
                    if (new[] { 1, 2, 3 }.Any(i => w.FolderOf($"Mail {i}") != target)) wrong.Add($"{what}: stands in {w.FolderOf("Mail 1")}");
                    if (w.Server.Mail.Destroyed.Any(l => w.Server.Mail.ByMessageId(l.MessageId) == null)) wrong.Add($"{what}: destroyed");
                }
        s.Check(wrong.Count == 0, $"{name}: a move survives a cut at every step", $"{tried} tried, {wrong.Count} wrong: {string.Join("; ", wrong.Take(4))}");
    }

    static async Task FoldersAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "folders", traits);
        Fill(w);
        await w.SyncAsync();
        var made = await w.Provider.CreateFolderAsync("mira", null, "Übersicht & Pläne", default);
        s.Check(made is { Name: "Übersicht & Pläne", Kind: FolderKind.Other } && w.Server.Mail.Find("Übersicht & Pläne") != null, $"{name}: a folder with accents and an ampersand", made.Id);
        var below = await w.Provider.CreateFolderAsync("mira", w.Folder("Work").Id, "Pier", default);
        s.Check(below.ParentId == w.Folder("Work").Id && w.Server.Mail.Find("Work/Pier") != null, $"{name}: a folder in a folder");
        w.Post("Work/Pier", "Beam", labels: "Work/Pier", flags: "\\Seen");
        await w.SyncAsync();
        var key = w.Key("Beam");
        s.Equal(MailError.Conflict, (await ImapChecks.Trouble(() => w.Provider.CreateFolderAsync("mira", null, "work", default)))?.Error, $"{name}: a name that is taken");
        s.Equal(MailError.Invalid, (await ImapChecks.Trouble(() => w.Provider.CreateFolderAsync("mira", null, "a/b", default)))?.Error, $"{name}: a name the server would split");
        s.Equal(MailError.Invalid, (await ImapChecks.Trouble(() => w.Provider.RenameFolderAsync("mira", w.Folder(FolderKind.Inbox).Id, "Post", default)))?.Error, $"{name}: the Inbox keeps its name");
        s.Equal(MailError.Invalid, (await ImapChecks.Trouble(() => w.Provider.DeleteFolderAsync("mira", w.Folder(FolderKind.Sent).Id, default)))?.Error, $"{name}: Sent can't be deleted");

        string id = w.Folder("Work").Id;
        var renamed = await w.Provider.RenameFolderAsync("mira", id, "Office", default);
        s.Check(renamed.Id == id && renamed.Name == "Office" && w.Server.Mail.Find("Office/Pier") != null, $"{name}: a renamed folder keeps its id, and what is in it comes along", renamed.ToString());
        int before = w.Pages.Count;
        await w.SyncAsync();
        s.Check(w.Differences() == "" && w.Header("Beam").Key == key && w.Pages.Skip(before).All(p => p.Removed.Count == 0) && w.Flickered.Count == 0, $"{name}: renaming moves no message", w.Differences());
        await w.RestartAsync(); await w.SyncAsync();
        s.Check(w.Folder("Office").Id == id && w.FolderOf("Work 1") == "Office", $"{name}: the id survives a restart");
        var fresh = await w.Provider.CreateFolderAsync("mira", null, "Work", default);
        s.Check(fresh.Id != id, $"{name}: a new folder with the old name is another folder", fresh.Id);

        // One message carries the label but stands in the Inbox.
        if (traits.Gmail) { w.Post("", "Both", labels: "\\Inbox|Office/Pier", flags: "\\Seen"); await w.Provider.CreateFolderAsync("mira", null, "Quay", default); w.Post("", "Two labels", labels: "Office/Pier|Quay", flags: "\\Seen"); w.Post("", "Sent from here", from: "Mira Chen <mira@cove.example>", labels: "\\Sent|Office/Pier", flags: "\\Seen"); }
        w.Server.Break("DELETE", Fault.CutAfter);
        await w.Provider.DeleteFolderAsync("mira", id, default);
        await w.SyncAsync();
        s.Check(w.Differences() == "" && !w.Folders.Any(f => f.Name is "Office" or "Pier") && w.FolderOf("Beam") == "Trash" && w.FolderOf("Work 0") == "Trash", $"{name}: a deleted folder leaves its messages in Deleted Items", w.Differences() + w.FolderOf("Beam"));
        if (traits.Gmail) s.Equal("Inbox", w.FolderOf("Both"), "Gmail: a message that only carried the label stays where it is");
        if (traits.Gmail) s.Equal("Quay, Sent Mail", w.FolderOf("Two labels") + ", " + w.FolderOf("Sent from here"), "Gmail: one with a second label, and one that was sent, only lose this label");
        s.Check(w.Server.Mail.Destroyed.All(l => w.Server.Mail.ByMessageId(l.MessageId) != null), $"{name}: no message is lost with a folder");

        var last = await w.Provider.CreateFolderAsync("mira", null, "Late", default);
        w.Post("Late", "Early bird", labels: "Late", flags: "\\Seen");
        w.Server.Break("UID SEARCH", Fault.Watch, then: () => w.Post("Late", "Just now", labels: "Late", flags: "\\Seen"));
        await w.Provider.DeleteFolderAsync("mira", last.Id, default);
        s.Check(w.Server.Mail.ByMessageId(ImapWorld.Id("Just now")) != null && w.Server.Mail.ByMessageId(ImapWorld.Id("Early bird")) != null, $"{name}: mail that arrives while a folder is deleted isn't lost");
    }

    /// <summary>A server that can neither move nor remove single messages. Doing it anyway could destroy what another program has marked.</summary>
    static async Task BareAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "bare", new Traits { Move = false, UidPlus = false, Keywords = false });
        Fill(w);
        await w.SyncAsync();
        w.Server.ClearLog();
        var refused = await w.MoveAsync("Mail 1", w.Folder(FolderKind.Deleted));
        s.Check(refused is { Ok: false, Error: MailError.NotSupported } && w.Server.Said("COPY") + w.Server.Said("UID STORE") + w.Server.Said("EXPUNGE") == 0, "without MOVE and UIDPLUS nothing is moved", refused.Message);
        s.Equal(MailError.NotSupported, (await w.DoAsync(new MailChange.Purge([w.Key("Mail 1")]))).Error, "and nothing is removed for good");
        s.Check((await w.DoAsync(new MailChange.Copy([w.Key("Mail 1")], w.Folder("Work").Id))).Ok, "copying is safe everywhere");
        var categories = await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 1")], ["Red"]));
        s.Check(categories is { Ok: false, Error: MailError.NotSupported } && !w.Letter("Mail 1").Flags.Contains("Red"), "a server without keywords says so", categories.Message);
        s.Check((await w.DoAsync(new MailChange.SetCategories([w.Key("Mail 1")], []))).Ok, "no categories are always fine");
        await using var named = new ImapWorld(s, "renumbered", new Traits());
        Fill(named);
        await named.SyncAsync();
        named.Server.Mail.Remove(named.Letter("Mail 0")); named.Server.Mail.Renumber("INBOX");
        var late = await named.MoveAsync("Mail 2", named.Folder(FolderKind.Deleted));
        s.Check(!late.Ok && named.Server.Mail.Box("Trash").Slots.Count == 0, "after a new numbering an old name doesn't hit another message", late.Message);
    }

    static async Task PurgeAsync(Suite s)
    {
        foreach (var (name, traits) in new[] { ("modern", new Traits()), ("Gmail", new Traits { Gmail = true }) })
        {
            await using var w = new ImapWorld(s, "purge", traits);
            Fill(w);
            await w.SyncAsync();
            await w.MoveAsync("Mail 1", w.Folder(FolderKind.Deleted)); await w.MoveAsync("Mail 2", w.Folder(FolderKind.Deleted)); await w.MoveAsync("Mail 3", w.Folder(FolderKind.Junk));
            w.Server.Mail.Flag(w.Letter("Mail 2"), "\\Deleted", true);
            await w.SyncAsync();
            w.Server.ClearLog();
            s.Check((await w.DoAsync(new MailChange.Purge([w.Key("Mail 1"), w.Key("Mail 3")]))).Ok && w.Server.Mail.Destroyed.Select(l => l.Mime.Subject).Order().SequenceEqual(["Mail 1", "Mail 3"]), $"{name}: what is in Deleted Items or Junk is removed for good", string.Join(',', w.Server.Mail.Destroyed.Select(l => l.Mime.Subject)));
            s.Check(w.Server.Mail.ByMessageId(ImapWorld.Id("Mail 2")) != null, $"{name}: and not the one another program has marked");
            s.Check((await w.DoAsync(new MailChange.Purge([w.Key("Mail 4")]))).Ok && w.Server.Mail.ByMessageId(ImapWorld.Id("Mail 4")) == null, $"{name}: removing for good from the Inbox");
            if (traits.Gmail)
            {
                string inWhat = ""; bool wrong = false;
                foreach (var line in w.Server.Log) { if (line.Contains(" SELECT ", StringComparison.Ordinal) || line.Contains(" EXAMINE ", StringComparison.Ordinal)) inWhat = line; if ((line.Contains("EXPUNGE", StringComparison.Ordinal) || line.Contains("\\Deleted", StringComparison.Ordinal)) && !inWhat.Contains("Trash", StringComparison.Ordinal) && !inWhat.Contains("Spam", StringComparison.Ordinal)) wrong = true; }
                s.Check(!wrong, "Gmail: nothing outside Trash and Spam is ever marked as deleted or expunged");
            }
            await w.SyncAsync();
            s.Check(w.Differences() == "" && !w.Shown.Values.Any(h => h.Subject is "Mail 1" or "Mail 3" or "Mail 4"), $"{name}: and the list agrees", w.Differences());
            w.Server.Break("EXPUNGE", Fault.CutAfter);
            s.Check((await w.DoAsync(new MailChange.Purge([w.Key("Mail 5")]))).Ok && w.Server.Mail.ByMessageId(ImapWorld.Id("Mail 5")) == null && w.Server.Mail.Destroyed.Select(l => l.MessageId).Distinct().Count() == 4, $"{name}: a cut while removing removes nothing else");
        }
    }

    static async Task TroubleAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "trouble", new Traits());
        Fill(w);
        await w.SyncAsync();
        w.Server.Down = true;
        var results = await w.Provider.ApplyAsync(new MailChange.Move([w.Key("Mail 1"), w.Key("Work 1")], w.Folder(FolderKind.Deleted).Id), default);
        s.Check(results.All(r => r is { Ok: false, Error: MailError.Offline }) && results.Count == 2, "without a connection every item says so", results[0].Message);
        s.Equal(Connection.Offline, w.Provider.Connection, "and so does the connection");
        w.Server.Down = false;
        s.Check((await w.MoveAsync("Mail 1", w.Folder(FolderKind.Deleted))).Ok && w.Provider.Connection == Connection.Online, "it comes back by itself");
        await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 5")], true));
        w.Server.Mail.Flag(w.Letter("Mail 6"), "$label1", true);
        await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 5")], false));
        s.Check(w.Letter("Mail 5").Flags.Contains("\\Seen") && !w.Letter("Mail 6").Flags.Contains("\\Seen"), "a message the server happens to mention isn't changed along");
        w.Server.Break("UID STORE", Fault.Refuse, answer: "NO [OVERQUOTA] full");
        s.Equal(MailError.TooLarge, (await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 2")], false))).Error, "a full mailbox");
        w.Server.Break("UID STORE", Fault.Refuse, answer: "NO [OVERQUOTA] Account exceeded command or bandwidth limits. (Failure)");
        s.Equal(MailError.Offline, (await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 2")], false))).Error, "too much traffic isn't a full mailbox");
        w.Server.Break("UID STORE", Fault.Refuse, answer: "NO [NOPERM] not yours");
        s.Equal(MailError.AccessDenied, (await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 2")], false))).Error, "no permission");
        w.Server.Break("UID STORE", Fault.Refuse, answer: "NO refused for mira@cove.example");
        var plain = await w.DoAsync(new MailChange.SetFlag([w.Key("Mail 2")], new(FlagState.Flagged, ImapWorld.Day)));
        s.Check(plain.Error == MailError.Rejected && !plain.Message!.Contains("mira", StringComparison.Ordinal), "a refusal is told without the server's words", plain.Message);
        await w.SyncAsync();
        s.Equal(FollowUp.None, w.Header("Mail 2").Flag, "a refused follow-up leaves no note behind");
        using var impatient = new CancellationTokenSource(150);
        w.Server.Break("UID STORE", Fault.Slow);
        bool stopped = false;
        try { await w.Provider.ApplyAsync(new MailChange.SetUnread([w.Key("Mail 2")], false), impatient.Token); } catch (OperationCanceledException) { stopped = true; }
        s.Check(stopped && (await w.DoAsync(new MailChange.SetUnread([w.Key("Mail 4")], false))).Ok, "a cancelled change doesn't break the next one");
    }

    /// <summary>One message, many labels: where it stands, and what moving does to its other labels.</summary>
    static async Task LabelsAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "labels", new Traits { Gmail = true });
        foreach (var label in new[] { "Alpha", "Beta", "Gamma" }) w.Server.Mail.Create(label);
        w.Post("", "Three", labels: "\\Inbox|Beta|Alpha|\\Important"); w.Post("", "Two", labels: "Beta|Gamma"); w.Post("", "Loose", labels: ""); w.Post("", "Answer", labels: "\\Sent|Alpha", from: "Mira Chen <mira@cove.example>"); w.Post("", "Draft", labels: "\\Draft", flags: "\\Draft", from: "Mira Chen <mira@cove.example>");
        await w.SyncAsync();
        string Labels(string subject) => string.Join(',', w.Letter(subject).Labels.Order(StringComparer.Ordinal));
        s.Check(w.FolderOf("Three") == "Inbox" && w.Header("Three").Categories.SequenceEqual(["Alpha", "Beta"]), "in the Inbox, its labels are categories", string.Join(',', w.Header("Three").Categories));
        s.Check(w.FolderOf("Two") == "Beta" && w.Header("Two").Categories is ["Gamma"], "outside it stands in its first label");
        s.Check(w.FolderOf("Loose") == "All Mail" && w.FolderOf("Answer") == "Sent Mail" && w.FolderOf("Draft") == "Drafts", "archive, sent and draft", $"{w.FolderOf("Loose")} {w.FolderOf("Answer")} {w.FolderOf("Draft")}");
        s.Check(w.Header("Answer").Outgoing && w.Header("Answer").Categories is ["Alpha"], "a sent message with a label");

        await w.MoveAsync("Three", w.Folder("All Mail")); await w.SyncAsync();
        s.Check(w.FolderOf("Three") == "All Mail" && Labels("Three") == "Alpha,Beta,\\Important", "archiving removes the Inbox label and nothing else", $"{w.FolderOf("Three")} {Labels("Three")}");
        await w.MoveAsync("Three", w.Folder("Inbox")); await w.SyncAsync();
        s.Check(w.FolderOf("Three") == "Inbox" && Labels("Three") == "Alpha,Beta,\\Important,\\Inbox", "and back is exactly as before", Labels("Three"));
        await w.MoveAsync("Three", w.Folder("Beta")); await w.SyncAsync();
        s.Check(w.FolderOf("Three") == "Beta" && Labels("Three") == "Alpha,Beta,\\Important", "moved to a label it already had");
        await w.MoveAsync("Three", w.Folder("Gamma")); await w.SyncAsync();
        s.Check(w.FolderOf("Three") == "Gamma" && Labels("Three") == "Alpha,Beta,Gamma,\\Important", "moving on leaves the label it had before", Labels("Three"));
        await w.MoveAsync("Three", w.Folder("Inbox")); await w.SyncAsync();
        s.Check(Labels("Three") == "Alpha,Beta,\\Important,\\Inbox", "and takes off the one that came with the move", Labels("Three"));
        await w.MoveAsync("Three", w.Folder("Trash")); await w.SyncAsync(); await w.MoveAsync("Three", w.Folder("Gamma")); await w.SyncAsync();
        s.Check(w.FolderOf("Three") == "Gamma" && !w.Letter("Three").Labels.Contains("\\Inbox"), "from Trash to a label", Labels("Three"));

        s.Check((await w.DoAsync(new MailChange.SetCategories([w.Key("Two")], ["Alpha", "Own words"]))).Ok, "a category that is a label");
        await w.SyncAsync();
        s.Check(Labels("Two") == "Alpha,Beta" && w.FolderOf("Two") == "Beta" && w.Header("Two").Categories.SequenceEqual(["Alpha", "Own words"]), "sets that label, removes the other one, and the message stays in its place", $"{Labels("Two")} {w.FolderOf("Two")} {string.Join(',', w.Header("Two").Categories)}");
        s.Check((await w.DoAsync(new MailChange.SetCategories([w.Key("Loose")], ["Alpha"]))).Ok, "a label for an archived message"); await w.SyncAsync();
        s.Check(w.FolderOf("Loose") == "All Mail" && w.Header("Loose").Categories is ["Alpha"], "doesn't move it out of the archive", w.FolderOf("Loose"));
        await w.DoAsync(new MailChange.SetCategories([w.Key("Loose")], ["Gamma"], [])); await w.SyncAsync(); s.Equal("Alpha,Gamma", string.Join(',', w.Header("Loose").Categories), "a label given here leaves the one that was given elsewhere");
        await w.DoAsync(new MailChange.SetCategories([w.Key("Loose")], ["Alpha"], ["Alpha", "Gamma"])); await w.SyncAsync(); s.Equal("Alpha", string.Join(',', w.Header("Loose").Categories), "and taking it off takes off only that");

        s.Equal(MailError.Invalid, (await w.MoveAsync("Loose", w.Folder(FolderKind.Sent))).Error, "nothing becomes sent by moving it");
        s.Equal(MailError.Invalid, (await w.MoveAsync("Loose", w.Folder(FolderKind.Drafts))).Error, "nothing becomes a draft by moving it");
        var mixed = await w.Provider.ApplyAsync(new MailChange.Move([w.Key("Draft"), w.Key("Loose")], w.Folder("Inbox").Id), default);
        s.Check(!mixed[0].Ok && mixed[1].Ok, "a draft stays, the other one moves", mixed[0].Message);
        s.Check((await w.MoveAsync("Draft", w.Folder("Trash"))).Ok, "a draft can be thrown away");
        s.Equal(MailError.NotSupported, (await w.DoAsync(new MailChange.Copy([w.Key("Two")], w.Folder("Trash").Id))).Error, "a copy in Trash makes no sense on Gmail");
        s.Check((await w.MoveAsync("Answer", w.Folder("Inbox"))).Ok, "a sent message in the Inbox"); await w.SyncAsync();
        await w.MoveAsync("Answer", w.Folder(FolderKind.Sent)); await w.SyncAsync();
        s.Check(w.FolderOf("Answer") == "Sent Mail" && Labels("Answer") == "Alpha,\\Sent", "and back in Sent", $"{w.FolderOf("Answer")} {Labels("Answer")}");
        s.Equal("", w.Differences(), "Gmail and the list agree");

        w.Post("", "Elsewhere", labels: "Gamma"); w.Post("", "Both", labels: "\\Inbox|Gamma");
        await w.SyncAsync();
        w.Server.Mail.Relabel("Gamma", "Delta");
        await w.SyncAsync();
        s.Check(w.FolderOf("Elsewhere") == "Delta" && w.Header("Both").Categories is ["Delta"], "a label renamed on the web takes its messages along", $"{w.FolderOf("Elsewhere")} {string.Join(',', w.Header("Both").Categories)}");
        w.Server.Mail.Relabel("Delta", null);
        await w.SyncAsync();
        s.Check(w.FolderOf("Elsewhere") == "All Mail" && w.Header("Both").Categories.Count == 0, "one deleted on the web leaves them in the archive", w.FolderOf("Elsewhere"));
    }

    /// <summary>Hundreds of moves in every direction, with another program at work and the connection breaking. In the end every message exists once and stands where it was last put.</summary>
    static async Task WanderAsync(Suite s)
    {
        foreach (var (name, traits) in new[] { ("Gmail", new Traits { Gmail = true }), ("modern", new Traits()), ("no MOVE", new Traits { Move = false }) })
        {
            await using var w = new ImapWorld(s, "wander", traits);
            foreach (var label in new[] { "Work", "Home" }) w.Server.Mail.Create(label);
            for (int i = 0; i < 10; i++) w.Post("INBOX", $"Mail {i}", minute: i, labels: i % 3 == 0 ? "\\Inbox|Home" : "\\Inbox");
            await w.SyncAsync();
            var random = new Random(11);
            var expected = Enumerable.Range(0, 10).ToDictionary(i => $"Mail {i}", _ => "Inbox");
            string[] faults = ["UID MOVE", "UID STORE", "UID FETCH", "UID COPY", "SELECT", "UID SEARCH", "UID EXPUNGE"];
            List<string> wrong = [];
            for (int round = 0; round < 60; round++)
            {
                string subject = $"Mail {random.Next(10)}";
                var folders = w.Folders.Where(f => f.Kind is not (FolderKind.Sent or FolderKind.Drafts)).ToArray();
                var to = folders[random.Next(folders.Length)];
                if (random.Next(3) == 0) w.Server.Break(faults[random.Next(faults.Length)], (Fault)random.Next(3));
                var result = await w.MoveAsync(subject, to);
                w.Server.Mend();
                if (!result.Ok) wrong.Add($"{round} {subject} to {to.Name}: {result.Message}");
                expected[subject] = to.Name;
                if (random.Next(4) == 0) w.Server.Mail.Flag(w.Letter($"Mail {random.Next(10)}"), "\\Seen", random.Next(2) == 0);
                await w.SyncAsync();
                foreach (var (mail, folder) in expected) if (w.FolderOf(mail) != folder) { wrong.Add($"{round} {mail} is in {w.FolderOf(mail)}, not {folder}"); expected[mail] = w.FolderOf(mail); }
                if (w.Differences() is { Length: > 0 } d) wrong.Add($"{round} {d}");
            }
            s.Check(wrong.Count == 0 && w.Flickered.Count == 0, $"{name}: sixty moves with broken connections", $"{wrong.Count} wrong: {string.Join("; ", wrong.Take(4))} {string.Join(',', w.Flickered.Take(3))}");
            s.Check(w.Server.Mail.Destroyed.All(l => w.Server.Mail.ByMessageId(l.MessageId) != null), $"{name}: nothing was lost in sixty moves");
        }
    }
}
