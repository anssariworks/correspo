using Correspo.Formats;
using Correspo.Outgoing;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>The real index on top of the provider, as the app puts them together.</summary>
sealed class ImapIndexChecks : IChecks
{
    public string Area => "Imap with the index on top";
    public int Minimum => 34;

    sealed class Desk(ImapWorld world, string folder) : IAsyncDisposable
    {
        public Mailbox Box = null!;
        public DraftStore Drafts = null!;
        public readonly List<MessageKey> Gone = [];
        public async Task OpenAsync()
        {
            Drafts = new(Path.Combine(folder, "drafts"), TimeProvider.System);
            Box = new(world.Provider, new MessageFormats(), Drafts, Path.Combine(folder, "index"), TimeProvider.System);
            Box.Changed += c => { lock (Gone) Gone.AddRange(c.Removed); };
            await Box.StartAsync(default);
        }
        public async Task CloseAsync() { await Box.DisposeAsync(); Drafts.Dispose(); }
        public async ValueTask DisposeAsync() => await CloseAsync();
        public ListScope In(FolderKind kind) => ListScope.Folder("mira", Box.Folders.First(f => f.Kind == kind).Id);
        public ListScope In(string name) => ListScope.Folder("mira", Box.Folders.First(f => f.Name == name).Id);
        public async Task<MessageHeader[]> RowsAsync(ListScope scope) => [.. (await Box.ListAsync(scope, BoxFilter.All, default)).Rows.Select(r => r.Header)];
        public async Task<string> ListAsync(ListScope scope) => string.Join(',', (await RowsAsync(scope)).Select(h => h.Subject));
        public async Task<MessageKey> KeyAsync(ListScope scope, string subject) => (await RowsAsync(scope)).First(h => h.Subject == subject).Key;
        public Task ShowsAsync(Func<ListScope> scope, string subjects, string what) => ImapChecks.UntilAsync(async () => Box.Folders.Count > 0 && await ListAsync(scope()) == subjects, what);
        public Task DoneAsync(Suite s, string what) => s.Until(() => Box.Status is { IndexComplete: true, Busy: false }, what, 25);
    }

    public Task RunAsync(Suite s) => Task.WhenAll(TogetherAsync(s, "ordinary", new Traits()), TogetherAsync(s, "bare", new Traits { CondStore = false, Move = false, ESearch = false, ListStatus = false }), TogetherAsync(s, "Gmail", new Traits { Gmail = true }), HalfAsync(s));

    static async Task TogetherAsync(Suite s, string name, Traits traits)
    {
        await using var w = new ImapWorld(s, "index-" + name, traits);
        var mail = w.Server.Mail;
        mail.Create("Harbour");
        w.Post("INBOX", "Façade", minute: 1, body: "The travertine samples arrive on Tuesday", labels: "\\Inbox", id: "facade@cove.example");
        w.Post("INBOX", "Drawings", minute: 2, labels: "\\Inbox", extra: "MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"m\"\r\n", body: "--m\r\nContent-Type: text/plain\r\n\r\nAttached\r\n--m\r\nContent-Type: application/pdf; name=\"Section A.pdf\"\r\nContent-Disposition: attachment; filename=\"Section A.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\nAQID\r\n--m--");
        w.Post("Harbour", "Minutes", minute: 3, body: "Decisions about the breakwater", labels: "Harbour", flags: "\\Seen");
        for (int i = 0; i < 260; i++) w.Post("Archive", $"Old {i}", minute: i - 9000, body: "Number " + i, flags: "\\Seen");
        var desk = new Desk(w, s.Folder("imap-desk-" + name));
        await desk.OpenAsync();
        await desk.DoneAsync(s, $"{name}: the index is complete");
        s.Equal("Drawings,Façade", await desk.ListAsync(desk.In(FolderKind.Inbox)), $"{name}: the Inbox is listed, newest first");
        s.Equal("Façade", await desk.ListAsync(ListScope.Search("travertine")), $"{name}: words in the text are found");
        s.Check((await desk.ListAsync(ListScope.Search("Section"))).Contains("Drawings", StringComparison.Ordinal), $"{name}: attachments are found by name");
        s.Equal(260, (await desk.RowsAsync(desk.In(FolderKind.Archive))).Length, $"{name}: the archive is complete");
        s.Check(mail.Boxes.SelectMany(b => b.Slots).Where(x => x.Letter.Mime.Subject is "Façade" or "Drawings").All(x => !x.Letter.Flags.Contains("\\Seen")), $"{name}: reading every text for the index marks nothing as read");
        var drawing = await desk.KeyAsync(desk.In(FolderKind.Inbox), "Drawings");
        var content = await desk.Box.ContentAsync(drawing, default);
        s.Check(content.Attachments is [{ Name: "Section A.pdf" } file] && (await desk.Box.AttachmentAsync(drawing, file.Id, default)).AsSpan().SequenceEqual(new byte[] { 1, 2, 3 }), $"{name}: a message opens with its file");

        var facade = await desk.KeyAsync(desk.In(FolderKind.Inbox), "Façade");
        s.Check((await desk.Box.ApplyAsync(new MailChange.Move([facade], desk.In("Harbour").Id!), default)) is [{ Ok: true }], $"{name}: moved");
        s.Check(await desk.ListAsync(desk.In("Harbour")) == "Minutes,Façade" && await desk.ListAsync(desk.In(FolderKind.Inbox)) == "Drawings", $"{name}: a move is shown at once");
        await desk.Box.SyncAsync(default); await desk.Box.SyncAsync(default);
        s.Check(await desk.ListAsync(desk.In("Harbour")) == "Minutes,Façade" && desk.Gone.All(k => !traits.Gmail && k == facade) && await desk.ListAsync(ListScope.Search("travertine")) == "Façade", $"{name}: stays so after the next sync, and is still found by its text", $"{await desk.ListAsync(desk.In("Harbour"))} gone {desk.Gone.Count} found {await desk.ListAsync(ListScope.Search("travertine"))}");

        w.Post("INBOX", "News", minute: 4, labels: "\\Inbox");
        if (!traits.CondStore) await desk.Box.SyncAsync(default);
        await desk.ShowsAsync(() => desk.In(FolderKind.Inbox), "News,Drawings", $"{name}: new mail appears by itself");
        mail.Move(w.Letter("News"), mail.Box("INBOX"), traits.Gmail ? mail.Used("\\All") : mail.Box("Archive"));
        await desk.Box.SyncAsync(default);
        s.Check(await desk.ListAsync(desk.In(FolderKind.Inbox)) == "Drawings" && (await desk.RowsAsync(desk.In(FolderKind.Archive))).Length == 261, $"{name}: what another program files is filed here");
        mail.Remove(w.Letter("Minutes"));
        await desk.Box.SyncAsync(default);
        s.Check(await desk.ListAsync(desk.In("Harbour")) == "Façade", $"{name}: what another program deletes is gone here");

        // Over night: closed, some mail is new, some has moved, and a folder has new numbers.
        await desk.CloseAsync();
        lock (desk.Gone) desk.Gone.Clear();
        w.Post("INBOX", "Morning", minute: 5, labels: "\\Inbox");
        mail.Move(w.Letter("Drawings"), mail.Box("INBOX"), mail.Box("Harbour"));
        mail.Renumber(traits.Gmail ? "[Gmail]/All Mail" : "Archive");
        await w.RestartAsync();
        w.Server.ClearLog();
        await desk.OpenAsync();
        await desk.Box.SyncAsync(default);
        await desk.DoneAsync(s, $"{name}: complete again the next morning");
        s.Check(await desk.ListAsync(desk.In(FolderKind.Inbox)) == "Morning" && (await desk.ListAsync(desk.In("Harbour"))).Contains("Drawings", StringComparison.Ordinal) && (await desk.RowsAsync(desk.In(FolderKind.Archive))).Length == 261, $"{name}: and everything is right", $"{await desk.ListAsync(desk.In(FolderKind.Inbox))} / {await desk.ListAsync(desk.In("Harbour"))} / {(await desk.RowsAsync(desk.In(FolderKind.Archive))).Length}");
        if (traits.Gmail) s.Check(desk.Gone.Count == 0 && w.Server.Said("BODY.PEEK[]") <= 2, "Gmail: new numbers cost no message its name, and no text is fetched again", $"{desk.Gone.Count} {w.Server.Said("BODY.PEEK[]")}");

        w.Server.Down = true;
        await s.Until(() => desk.Box.Status.Connection == Connection.Offline, $"{name}: offline is shown", 15);
        var morning = await desk.KeyAsync(desk.In(FolderKind.Inbox), "Morning");
        var refused = await desk.Box.ApplyAsync(new MailChange.Move([morning], desk.In(FolderKind.Deleted).Id!), default);
        s.Check(refused is [{ Ok: false, Error: MailError.Offline }] && await desk.ListAsync(desk.In(FolderKind.Inbox)) == "Morning", $"{name}: a change that couldn't be made is taken back");
        w.Server.Down = false;
        w.Post("INBOX", "Back", minute: 6, labels: "\\Inbox");
        await desk.ShowsAsync(() => desk.In(FolderKind.Inbox), "Back,Morning", $"{name}: and the new mail comes when the connection is back");
        await desk.DisposeAsync();
    }

    /// <summary>The app is closed in the middle of the first pass over the mailbox.</summary>
    static async Task HalfAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "index-half", new Traits());
        for (int i = 0; i < 900; i++) w.Post(i % 2 == 0 ? "INBOX" : "Archive", $"Mail {i}", minute: i, flags: "\\Seen");
        w.Server.Pause = TimeSpan.FromMilliseconds(500);
        w.Server.Break("BODYSTRUCTURE", Fault.Slow, times: 1000, skip: 2);
        await using var desk = new Desk(w, s.Folder("imap-desk-half"));
        await desk.OpenAsync();
        await ImapChecks.UntilAsync(async () => desk.Box.Folders.Count > 0 && (await desk.RowsAsync(desk.In(FolderKind.Inbox))).Length is > 40 and < 440, "the first messages show while the rest is on its way");
        s.Check((await desk.RowsAsync(desk.In(FolderKind.Inbox)))[0].Subject == "Mail 898", "and they are the newest");
        await desk.CloseAsync(); await w.RestartAsync();
        w.Server.Mend();
        w.Server.Mail.Remove(w.Letter("Mail 898"));
        await desk.OpenAsync();
        await desk.Box.SyncAsync(default);
        await desk.DoneAsync(s, "the second start finishes the work");
        s.Check((await desk.RowsAsync(desk.In(FolderKind.Inbox))).Length == 449 && (await desk.RowsAsync(desk.In(FolderKind.Archive))).Length == 450, "with every message once", $"{(await desk.RowsAsync(desk.In(FolderKind.Inbox))).Length} {(await desk.RowsAsync(desk.In(FolderKind.Archive))).Length}");
    }
}
