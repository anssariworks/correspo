using System.Text;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Scenario 10: files with similar names, foreign names, no content, much content, and files that change or vanish after being attached.</summary>
sealed class AttachmentChecks : IChecks
{
    public string Area => "Attachments";
    public int Minimum => 23;
    public int Order => 17;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "files"); var main = w.Main; await w.IndexedAsync();
        string folder = suite.Folder("attach"), second = suite.Folder("attach-second"), saved = suite.Folder("attach-saved");
        string Make(string dir, string name, int size, int seed) { var p = Path.Combine(dir, name); var b = new byte[size]; new Random(seed).NextBytes(b); File.WriteAllBytes(p, b); return p; }
        var sources = new List<string>
        {
            Make(folder, "Report v7 FINAL.docx", 30_001, 1), Make(folder, "Report v7 FINAL (1).docx", 30_002, 2), Make(second, "Report v7 FINAL.docx", 30_003, 3),
            Make(folder, "الفصل المالي_نسخة المراجعة_v3.docx", 12_345, 4), Make(folder, "Größe & Übersicht – naïve; “quoted”, 100%.xlsx", 9_999, 5),
            Make(folder, "empty.txt", 0, 6), Make(folder, "Print file.pdf", 9_000_000, 7), Make(folder, new string('L', 120) + " tail v12.pdf", 4_321, 8)
        };
        var expected = sources.Select(s => Mail.Hash(File.ReadAllBytes(s))).Order().ToArray();

        World.Click(main.CommandButton(MailCommand.New)); var view = await main.ComposerAsync();
        view.To.Add([new("Dana Whitfield", Mail.Dana)]); view.SubjectBox.Text = "All kinds of files"; await view.Editor.TypeAsync("Files");
        await view.AttachAsync(sources);
        suite.Equal(sources.Count, view.Files.Items.Count, "every file is listed, also two with the same name");
        suite.Equal("Report v7 FINAL.docx|Report v7 FINAL (1).docx|Report v7 FINAL.docx", string.Join("|", view.Files.Items.Take(3).Select(i => i.Name)), "under its own full name");
        suite.Check(AttachmentStrip.Shown(sources[^1].Split('\\')[^1]).EndsWith("tail v12.pdf", StringComparison.Ordinal), "a long name is cut in the middle, so its version stays visible");
        await view.AttachAsync([sources[0]]); suite.Equal(sources.Count, view.Files.Items.Count, "the same file isn't attached twice");
        string Lost() => string.Join(" | ", World.All<TextBlock>(World.ById<Border>(view, "Compose.Enclosed")).Where(t => t.IsVisible && t.Text.StartsWith("Could not attach", StringComparison.Ordinal)).Select(t => t.Text));
        Button Choice(string label) => World.All<Button>(World.ById<Border>(view, "Compose.Enclosed")).Last(b => b.IsVisible && World.All<TextBlock>(b).Any(t => t.Text == label) || b.Content as string == label);
        await view.AttachAsync([Path.Combine(folder, "not there.pdf")]); await World.SettleAsync(150);
        suite.Check(view.Files.Items.Count == sources.Count && Lost().StartsWith("Could not attach not there.pdf", StringComparison.Ordinal), "a missing file is reported beside the files, and nothing is attached", Lost());
        await Task.Delay(6500); suite.Check(Lost().Length > 0, "and it still says so later"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "file missing.png"));
        // It isn't sent without the file unless its writer says so.
        string question = ""; Dialog.Answer = (title, _) => { question = title; return 0; };
        try { World.Click(view.SendButton); suite.Check(await World.SoonAsync(() => question == "A file is missing"), "Send asks about it first", question); await World.SettleAsync(300); suite.Check(w.Received(Mail.Dana, "All kinds of files").Count == 0 && view.SendButton.IsEnabled, "and nothing leaves while its writer goes on writing"); }
        finally { Dialog.Answer = null; }
        World.Click(Choice("Leave it out")); await World.SettleAsync(150); suite.Equal("", Lost(), "left out on purpose, it is no longer mentioned");
        var busy = Make(folder, "open elsewhere.xlsx", 5_000, 9);
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) await view.AttachAsync([busy]);
        await World.SettleAsync(150); suite.Check(view.Files.Items.Count == sources.Count && Lost().Contains("open elsewhere.xlsx", StringComparison.Ordinal), "so is a file another program holds", Lost());
        World.Click(Choice("Try again")); suite.Check(await World.SoonAsync(() => view.Files.Items.Count == sources.Count + 1 && Lost() == ""), "tried again once it is free, it is attached and the note goes", $"{view.Files.Items.Count - sources.Count} more, {Lost()}");
        view.Files.Items.Last().Remove!(); suite.Equal(sources.Count, view.Files.Items.Count, "a file can be removed again");

        // What was chosen is what is sent, whatever happens to the originals.
        await view.SaveAsync(); foreach (var s in sources.Take(2)) File.Delete(s); File.WriteAllText(sources[3], "changed after attaching");
        World.Click(view.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "All kinds of files").Count > 0, "the delivery", 40);
        var got = w.Received(Mail.Dana, "All kinds of files").Single().Mime.Attachments.ToList();
        suite.Equal(string.Join("\n", expected), string.Join("\n", got.Select(a => Mail.Hash(a.Bytes())).Order()), "all files arrive byte for byte, though two originals were deleted and one was changed");
        suite.Equal(string.Join("\n", sources.Select(Path.GetFileName).Order()), string.Join("\n", got.Select(a => a.ContentDisposition?.FileName ?? a.ContentType.Name).Order()), "with their exact names");

        // Reading side: open and save from my own sent copy.
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Sent))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "All kinds of files"), "the sent copy", 20);
        await main.OpenAsync(main.Row(h => h.Subject == "All kinds of files", "the sent copy"));
        suite.Equal(sources.Count, main.Reader.Files.Items.Count, "the sent copy lists every file");
        AttachmentStrip.SavePath = _ => saved;
        try { await main.Reader.Files.SaveAllAsync(); await main.Reader.Files.SaveAllAsync(); } finally { AttachmentStrip.SavePath = null; }
        var onDisk = Directory.GetFiles(saved);
        suite.Equal(sources.Count * 2, onDisk.Length, "saving all twice overwrites nothing");
        suite.Equal(string.Join("\n", expected.Concat(expected).Order()), string.Join("\n", onDisk.Select(f => Mail.Hash(File.ReadAllBytes(f))).Order()), "and every saved file is exact");
        suite.Check(onDisk.All(f => { try { return File.ReadAllText(f + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal); } catch (IOException) { return false; } }), "saved files are marked as coming from the internet");
        var target = Path.Combine(saved, "chosen name.pdf"); AttachmentStrip.SavePath = _ => target;
        try { await main.Reader.Files.SaveAsync(main.Reader.Files.Items.First(i => i.Name == "Print file.pdf")); } finally { AttachmentStrip.SavePath = null; }
        suite.Equal(Mail.Hash(File.ReadAllBytes(sources[6])), Mail.Hash(File.ReadAllBytes(target)), "one file saves under a chosen name");
        string? opened = null; AttachmentStrip.Launched = p => opened = p;
        try { await main.Reader.Files.OpenAsync(main.Reader.Files.Items.First(i => i.Name.StartsWith("Größe", StringComparison.Ordinal))); } finally { AttachmentStrip.Launched = null; }
        suite.Check(opened != null && Mail.Hash(File.ReadAllBytes(opened)) == Mail.Hash(File.ReadAllBytes(sources[4])) && File.ReadAllText(opened + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal), "opening uses an exact copy that is marked as coming from the internet", opened);
        // "id like to edit when i open even if it doesnt save anywhere"
        suite.Check(!File.GetAttributes(opened!).HasFlag(FileAttributes.ReadOnly) && Path.GetDirectoryName(Path.GetDirectoryName(opened))!.StartsWith(w.Profile, StringComparison.OrdinalIgnoreCase), "that can be edited and saved, away from the mail", File.GetAttributes(opened!).ToString());
        {
            string copies = suite.Folder("copies"); async Task<string> CopyAsync(string name) { string made = await w.Desk.TemporaryAsync(name, [1, 2, 3]), to = Path.Combine(copies, Path.GetFileName(Path.GetDirectoryName(made))!); Directory.Move(Path.GetDirectoryName(made)!, to); return Path.Combine(to, name); }
            string seen = await CopyAsync("Only read.docx"), worked = await CopyAsync("Worked in.docx"), whole = await CopyAsync("Saved as Word does.docx"), old = await CopyAsync("Long ago.docx");
            File.AppendAllText(worked, "more"); string part = Path.Combine(Path.GetDirectoryName(whole)!, "~WRD0001.tmp"); File.WriteAllText(part, "new text"); File.Move(part, whole, true); File.AppendAllText(old, "x"); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));
            Desk.CleanCopies(copies, DateTime.UtcNow.AddDays(-30)); suite.Check(!Directory.Exists(Path.GetDirectoryName(seen)) && !Directory.Exists(Path.GetDirectoryName(old)) && File.Exists(worked) && File.ReadAllText(whole) == "new text", "when Correspo closes, a copy that was only read is thrown away, and one that somebody worked in stays for a month", string.Join(", ", Directory.GetFiles(copies, "*", SearchOption.AllDirectories).Select(Path.GetFileName)));
        }

        // A large file is on the service until somebody wants it, and then takes its time.
        var strip = new AttachmentStrip(w.Desk, main); int asked = 0; var hold = new TaskCompletionSource<byte[]>(); var slow = new AttachmentItem("Slow plan.pdf", "application/pdf", 9_000_000, AttachmentKind.File, _ => { asked++; return hold.Task; });
        var late = Path.Combine(saved, "late.pdf"); strip.Show([slow]); AttachmentStrip.SavePath = _ => late;
        try
        {
            var saving = strip.SaveAsync(slow); await World.UntilAsync(() => main.StatusText.StartsWith("Downloading Slow plan.pdf, ", StringComparison.Ordinal), "word of the download", 10); suite.Check(!File.Exists(late), "a large file says that it is on its way");
            var again = strip.SaveAsync(slow); strip.Show([]); hold.SetResult([4, 5, 6]); await saving; await again; suite.Check(File.ReadAllBytes(late).AsSpan().SequenceEqual(new byte[] { 4, 5, 6 }), "going on to another email doesn't stop it from being saved");
            suite.Equal(1, asked, "wanted twice, it is fetched once"); hold = new(); hold.SetException(new MailException(MailError.Offline, "No connection.")); strip.Show([slow]); await strip.SaveAsync(slow); hold = new(); hold.SetResult([7]); await strip.SaveAsync(slow);
            suite.Check(asked == 3 && File.ReadAllBytes(late) is [7], "after a failure it is asked for again");
        }
        finally { AttachmentStrip.SavePath = null; }

        // Files that can run code are shown, saved on request and never opened.
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "A program", "<p>Run this</p>", [("invoice.pdf.exe", [77, 90, 1, 2]), ("macro.js", [1]), ("harmless.txt", [65])]);
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "A program"), "the program", 20); await main.OpenAsync(main.Row(h => h.Subject == "A program", "the program"));
        opened = null; AttachmentStrip.Launched = p => opened = p; Dialog.Answer = (_, _) => 0; Dialog.Asked.Clear();
        try { await main.Reader.Files.OpenAsync(main.Reader.Files.Items[0]); await main.Reader.Files.OpenAsync(main.Reader.Files.Items[1]); } finally { AttachmentStrip.Launched = null; Dialog.Answer = null; }
        suite.Check(opened == null && Dialog.Asked.Count == 2 && Dialog.Asked[0].Contains("can run code", StringComparison.Ordinal), "a disguised program can't be opened from a message");

        // Whole messages as files.
        var picked = main.Rows.Where(r => !r.Header.Draft).Skip(3).Take(2).ToList(); await Commands.RunAsync(main, MailCommand.ForwardAsAttachment, picked.Select(p => p.Row).ToList()); view = await main.ComposerAsync(view);
        suite.Equal(2, view.Files.Items.Count, "two messages can be forwarded as files");
        var inner = Mail.Parse(await view.Files.Items[0].Bytes(default));
        suite.Equal(picked[0].Header.InternetMessageId.Trim('<', '>'), inner.MessageId, "each file holds the original message");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}

/// <summary>Scenario 12: actions on mail, judged by what another program connected to the same mailbox would see.</summary>
sealed class MailboxActionChecks : IChecks
{
    public string Area => "Mailbox changes";
    public int Minimum => 28;
    public int Order => 18;

    static async Task<Dictionary<string, MessageHeader>> TruthAsync(World w, string account)
    {
        await using var other = w.Service.Connect(account); var all = new Dictionary<string, MessageHeader>();
        await foreach (var page in other.SyncAsync(account, null, default)) { foreach (var h in page.Upserts) all[h.InternetMessageId + "|" + h.FolderId] = h; foreach (var id in page.Removed) foreach (var k in all.Where(a => a.Value.Key.Id == id).Select(a => a.Key).ToList()) all.Remove(k); }
        return all;
    }
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "changes", prefs: p => p.MarkRead = MarkRead.Never); var main = w.Main; await w.IndexedAsync(); var faults = w.Service.Faults;
        async Task<MessageHeader?> Now(MessageHeader h) => (await TruthAsync(w, h.Key.Account)).Values.FirstOrDefault(x => x.InternetMessageId == h.InternetMessageId);
        async Task Run(MailCommand c, params MessageItem[] rows) { await Commands.RunAsync(main, c, rows.Select(r => r.Row).ToList()); await World.SettleAsync(260); }
        FolderKind Kind(MessageHeader h) => w.Desk.Work.Mailbox.Folders.First(f => f.Account == h.Key.Account && f.Id == h.FolderId).Kind;

        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(150);
        var row = main.Rows.First(r => r.Header.Unread && !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0); await main.OpenAsync(row);
        await Run(MailCommand.MarkRead, row); suite.Equal(false, (await Now(row.Header))?.Unread, "Mark as read reaches the mailbox");
        suite.Check(!main.Rows.First(r => r.Key == row.Key).Header.Unread, "and the row");
        await w.Desk.UndoAsync(); await World.SettleAsync(260); suite.Equal(true, (await Now(row.Header))?.Unread, "Undo makes it unread again");
        await Run(MailCommand.ToggleFlag, row); var flag = (await Now(row.Header))!.Flag; suite.Check(flag.State == FlagState.Flagged && flag.Due != null, "a quick flag is due today");
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Flagged))); suite.Check(main.Rows.Any(r => r.Key == row.Key), "Flagged lists it");
        await main.TravelAsync(false); await World.SettleAsync(120); row = main.Row(h => h.Key == row.Key, "the row");
        await Run(MailCommand.ToggleFlag, row); suite.Equal(FlagState.Complete, (await Now(row.Header))!.Flag.State, "flagging again completes it"); await Run(MailCommand.ClearFlag, row);
        await w.Desk.SetCategoriesAsync([row.Row], "Finance", true); await World.SettleAsync(260); suite.Check((await Now(row.Header))!.Categories.Contains("Finance"), "a category is stored");
        await w.Desk.UndoAsync(); await World.SettleAsync(260); suite.Check(!(await Now(row.Header))!.Categories.Contains("Finance"), "and undone");

        // Moving, archiving and deleting pick a sensible next message and can be undone.
        string home = row.Header.FolderId; int at = main.Rows.IndexOf(main.Row(h => h.Key == row.Key, "the row")); var next = main.Rows[at + 1]; var folder = w.Desk.Work.Mailbox.Folders.First(f => f.Account == row.Key.Account && f.Name == "Admin");
        FolderPicker.Choose = list => { suite.Check(list.All(f => f.Account == row.Key.Account), "Move offers folders of the same account only"); return folder; };
        try { await Run(MailCommand.Move, row); } finally { FolderPicker.Choose = null; }
        suite.Equal(folder.Id, (await Now(row.Header))?.FolderId, "Move puts it into the chosen folder");
        await World.UntilAsync(() => main.Reader.Body.Shown != null, "a message"); await main.NavigateAsync(new Place(ListScope.Folder(folder.Account, folder.Id))); suite.Check(main.Rows.Any(r => r.Header.InternetMessageId == row.Header.InternetMessageId), "where it is listed");
        await w.Desk.UndoAsync(); await World.SettleAsync(300); suite.Equal(home, (await Now(row.Header))?.FolderId, "Undo moves it back");
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.InternetMessageId == row.Header.InternetMessageId), "the row again"); row = main.Row(h => h.InternetMessageId == row.Header.InternetMessageId, "the row"); await main.OpenAsync(row);
        at = main.Rows.IndexOf(row); next = main.Rows[at + 1]; await Run(MailCommand.Delete, row); await World.UntilAsync(() => main.Reader.Body.Shown == next.Key, "the next message");
        suite.Equal(FolderKind.Deleted, Kind((await Now(row.Header))!), "Delete moves to Deleted Items");
        suite.Equal(next.Key, main.Reader.Row!.Key, "and the message below opens, not the top of the list");
        await w.Desk.UndoAsync(); await World.SettleAsync(300); suite.Equal(FolderKind.Inbox, Kind((await Now(row.Header))!), "Undo restores it");
        suite.Equal(next.Key, main.Reader.Row!.Key, "without moving me");

        // Permanent deletion asks. Escape changes nothing.
        var doomed = main.Rows.Last(r => !r.Header.Outgoing && (r.Row.Copies?.Count ?? 0) == 0); int answer = -1; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try
        {
            await Run(MailCommand.DeletePermanently, doomed); suite.Check(await Now(doomed.Header) != null && Dialog.Asked.Count == 1, "deleting permanently asks, and Escape keeps the message");
            answer = 0; await Run(MailCommand.DeletePermanently, doomed); suite.Check(await Now(doomed.Header) == null && main.Rows.All(r => r.Key != doomed.Key), "confirming removes it from the mailbox and the list");
        }
        finally { Dialog.Answer = null; }

        // Several at once, one of them refused by the server.
        var three = main.Rows.Where(r => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0).Skip(4).Take(3).ToArray(); main.List.SelectMany(three); await World.SettleAsync(150);
        suite.Check(!main.Reader.IsVisible && World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text == "3 messages selected"), "several selected messages show a summary, not one of them");
        faults.FailChange(three[1].Key.Id, MailError.Conflict); await Run(MailCommand.Archive, three);
        suite.Equal("Archive,Inbox,Archive", string.Join(",", await Task.WhenAll(three.Select(async t => Kind((await Now(t.Header))!)))), "a partly refused archive moves the others");
        suite.Check(main.StatusText.StartsWith("Archived", StringComparison.Ordinal) && main.StatusText.Contains("1 of 3 messages", StringComparison.Ordinal), "and says how many stayed, and why", main.StatusText);
        suite.Check(main.Rows.Any(r => r.Key == three[1].Key) && main.Rows.All(r => r.Header.InternetMessageId != three[0].Header.InternetMessageId), "the list shows the one that stayed");
        faults.Clear(); await w.Desk.UndoAsync(); await World.SettleAsync(300); suite.Equal("Inbox,Inbox,Inbox", string.Join(",", await Task.WhenAll(three.Select(async t => Kind((await Now(t.Header))!)))), "Undo returns exactly those that moved");

        // Changes made elsewhere, offline and read-only.
        row = main.Rows.First(r => !r.Header.Outgoing && (r.Row.Copies?.Count ?? 0) == 0 && !r.Header.Draft); await main.OpenAsync(row); var stay = main.Rows.First(r => r.Key != row.Key && !r.Header.Draft); await main.OpenAsync(stay);
        await using (var other = w.Service.Connect(row.Key.Account)) await other.ApplyAsync(new MailChange.Purge([row.Key]), default);
        await World.UntilAsync(() => main.Rows.All(r => r.Key != row.Key), "the change made elsewhere", 25); suite.Equal(stay.Key, main.Reader.Row!.Key, "a message deleted on another device leaves the list, and mine stays open");
        faults.Offline = true; await Run(MailCommand.Delete, stay);
        suite.Check(main.Rows.Any(r => r.Key == stay.Key) && main.StatusText.Length > 0 && !main.StatusText.StartsWith("Moved", StringComparison.Ordinal), "offline, a delete is refused and the message stays", main.StatusText);
        suite.Check((await main.Reader.Body.VisibleTextAsync()).Length > 0, "and mail already read stays readable");
        faults.Clear(); faults.ReadOnly = true; await Run(MailCommand.ToggleFlag, stay); suite.Check(main.StatusText.Contains("read-only", StringComparison.OrdinalIgnoreCase), "a read-only mailbox says so", main.StatusText); faults.Clear();
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}

/// <summary>Scenario 15: hostile and broken mail in the real window.</summary>
sealed class SafetyChecks : IChecks
{
    public string Area => "Hostile mail";
    public int Minimum => 15;
    public int Order => 19;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "hostile", prefs: p => p.AutoPictures = false); var main = w.Main; await w.IndexedAsync();
        async Task<string> Ask(string code) => System.Text.Json.JsonSerializer.Deserialize<string>(await main.Reader.Body.CoreWebView2!.ExecuteScriptAsync($"String({code})")) ?? "";
        async Task Open(string subject) { await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == subject), subject, 20); await main.OpenAsync(main.Row(h => h.Subject == subject, subject)); }
        var requests = new List<string>(); void Count(object? s, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceRequestedEventArgs e) { lock (requests) requests.Add(e.Request.Uri); }

        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Everything at once", """
            <html><head><meta http-equiv="refresh" content="0;url=https://evil.example/"><base href="https://evil.example/"><link rel="stylesheet" href="https://evil.example/a.css"><style>@import url(https://evil.example/b.css); .x{background:url(https://evil.example/c.png)} body{display:none}</style></head>
            <body onload="document.title='owned'"><script>document.title='owned';window.chrome&&chrome.webview&&chrome.webview.postMessage('{"type":"link","href":"file:///c:/windows/system32/calc.exe"}')</script>
            <p class="x" onclick="alert(1)">Visible words</p><img src="https://evil.example/pixel.gif?who=sam" width="1" height="1"><img src="x" onerror="document.title='owned'"><svg onload="document.title='owned'"><script>1</script></svg>
            <iframe src="https://evil.example/"></iframe><object data="file:///c:/windows/win.ini"></object><form action="https://evil.example/"><input name="password"><button>Go</button></form>
            <a href="javascript:document.title='owned'">one</a><a href="file:///c:/windows/system32/calc.exe">two</a><a href="https://good.example/page">three</a><div style="position:fixed;top:0;left:0;width:9999px;height:9999px">cover</div></body></html>
            """);
        var core = main.Reader.Body.CoreWebView2!; core.WebResourceRequested += Count; core.AddWebResourceRequestedFilter("*", Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.All);
        await Open("Everything at once"); await World.SettleAsync(500);
        suite.Check((await main.Reader.Body.VisibleTextAsync()).Contains("Visible words", StringComparison.Ordinal), "the readable part is shown, though the message tried to hide itself");
        suite.Check(!(await core.ExecuteScriptAsync("document.title + document.body.innerHTML")).Contains("owned", StringComparison.Ordinal), "nothing in the message ran");
        suite.Equal("0", await Ask("document.querySelectorAll('iframe,object,embed,form,meta[http-equiv=refresh],base,link').length"), "frames, objects, forms and redirects are gone");
        suite.Check(!(await core.ExecuteScriptAsync("[...document.querySelectorAll('a')].map(a=>a.getAttribute('href')).join()")).Contains("javascript", StringComparison.OrdinalIgnoreCase) && !(await core.ExecuteScriptAsync("document.body.innerHTML")).Contains("file:", StringComparison.OrdinalIgnoreCase), "links to scripts and local files are gone");
        lock (requests) suite.Check(requests.All(u => !u.Contains("evil", StringComparison.Ordinal)), "nothing was requested from the sender's server", string.Join(" ", requests.Take(5)));
        suite.Check(World.All<TextBlock>(main.Reader.Bars).Any(t => t.Text.Contains("evil.example blocked", StringComparison.Ordinal)), "the blocked picture is named with its server");

        // A newsletter with a tracking pixel: blocked until asked for, and only for that message.
        var letter = main.Rows.First(r => r.Header.Subject.StartsWith("Type Notes", StringComparison.Ordinal) || r.Header.Subject.StartsWith("ReportCraft", StringComparison.Ordinal)); lock (requests) requests.Clear(); await main.OpenAsync(letter); await World.SettleAsync(300);
        lock (requests) suite.Check(requests.All(u => !u.StartsWith("http", StringComparison.Ordinal) || !u.Contains(letter.Header.From.Domain, StringComparison.OrdinalIgnoreCase)), "opening a newsletter tells its sender nothing", string.Join(" ", requests.Take(5)));
        suite.Check(w.Desk.Pref.TrustedImages.Count == 0 && World.All<Button>(main.Reader.Bars).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Show pictures"), "and pictures wait for a decision");

        // With pictures loaded by themselves only the picture comes, fetched by Correspo. The page still reaches nothing and nobody.
        w.Desk.Pref.AutoPictures = true; var fetched = new List<string>(); var draw = w.Desk.Work.Pictures; w.Desk.Work.Pictures = (uri, cancel) => { lock (fetched) fetched.Add(uri.ToString()); return draw(uri, cancel); }; lock (requests) requests.Clear();
        await Open("Everything at once"); await World.UntilAsync(() => fetched.Count > 0, "the picture"); await World.SettleAsync(500);
        lock (requests) suite.Check(fetched.All(u => new Uri(u) is { Scheme: "https", Host: "evil.example", AbsolutePath: "/pixel.gif" or "/c.png" or "/x" }) && requests.All(u => !u.Contains("evil", StringComparison.Ordinal)), "with pictures loaded automatically Correspo fetches the pictures alone, and the page asks the sender for nothing", string.Join(" ", fetched) + " | " + string.Join(" ", requests.Where(u => u.Contains("evil"))));
        suite.Check(!(await core.ExecuteScriptAsync("document.title + document.body.innerHTML")).Contains("owned", StringComparison.Ordinal) && await Ask("document.querySelectorAll('iframe,object,embed,form,meta[http-equiv=refresh],base,link').length") == "0", "and everything active is still gone");
        w.Desk.Pref.AutoPictures = false; w.Desk.Work.Pictures = draw;

        // Replying to hostile mail must not wake it up.
        await Open("Everything at once"); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var view = await main.ComposerAsync(); string html = await view.Editor.HtmlAsync();
        suite.Check(!html.Contains("<script", StringComparison.OrdinalIgnoreCase) && !html.Contains("onerror", StringComparison.OrdinalIgnoreCase) && !html.Contains("<iframe", StringComparison.OrdinalIgnoreCase) && !html.Contains("javascript:", StringComparison.OrdinalIgnoreCase), "quoting it in a reply leaves the active parts behind");
        World.Click(World.ById<Button>(main, "Tab.Mail"));

        // Extreme content.
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Deep", string.Concat(Enumerable.Repeat("<div>", 6000)) + "core of it" + string.Concat(Enumerable.Repeat("</div>", 6000)));
        await Open("Deep"); suite.Check((await main.Reader.Body.VisibleTextAsync()).Contains("core of it", StringComparison.Ordinal), "6,000 nested blocks don't break the window");
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Wide \u202Egnp.exe", "<p>" + new string('W', 200_000) + "</p>");
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject.StartsWith("Wide", StringComparison.Ordinal)), "the wide one", 20); await main.OpenAsync(main.Row(h => h.Subject.StartsWith("Wide", StringComparison.Ordinal), "the wide one"));
        suite.Check(!main.Reader.HeaderSubject.Contains('\u202E'), "a subject can't reverse its own text to disguise a name");
        suite.Check(main.Widths.Read > 300 && main.Widths.List > 200, "one endless word keeps the panes where they are", main.Widths.ToString());
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}