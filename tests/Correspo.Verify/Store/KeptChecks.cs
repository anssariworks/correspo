using System.Text;
using Microsoft.Data.Sqlite;
using MimeKit;

namespace Correspo.Verify;

/// <summary>The readable form of mail on this PC: opened without the service, each picture there and fetched once, and gone with its message.</summary>
public sealed class KeptChecks : IChecks
{
    public string Area => "Store kept mail";
    public int Minimum => 60;

    static readonly MailAddress Nora = StoreWorld.Nora;
    static CancellationToken None => StoreWorld.None;
    static byte[] Picture(int n, int size = 3000) { var bytes = new byte[size]; new Random(n).NextBytes(bytes); return bytes; }
    static string Tag(int n) => $"image{n:000}.png@01DC0000.{n:X8}";

    /// <summary>One message as the service hands it over: the text with named files, and beside it the complete one.</summary>
    static (RawMessage Text, RawMessage Whole, Dictionary<string, byte[]> Files) Divided(string prefix, string text, int[] pictures, int heavy = 0)
    {
        string html = $"<p>{text}</p>" + string.Concat(pictures.Select(p => $"<img src=\"cid:{Tag(p)}\">"));
        var files = pictures.ToDictionary(p => $"~{prefix}-{p}", p => Picture(p)); List<AttachmentInfo> infos = [.. pictures.Select(p => new AttachmentInfo($"~{prefix}-{p}", $"image{p:000}.png", "image/png", 3000, ContentId: Tag(p)))];
        var body = new BodyBuilder { HtmlBody = html };
        foreach (int p in pictures) { var part = body.LinkedResources.Add($"image{p:000}.png", Picture(p), new ContentType("image", "png")); part.ContentId = Tag(p); }
        if (heavy > 0) { files[$"~{prefix}-plan"] = Picture(99, heavy); infos.Add(new($"~{prefix}-plan", "plan.pdf", "application/pdf", heavy)); body.Attachments.Add("plan.pdf", Picture(99, heavy)); }
        var message = new MimeMessage { Subject = text, Body = body.ToMessageBody() }; message.From.Add(new MailboxAddress("Nora", Nora.Address)); using var mime = new MemoryStream(); message.WriteTo(mime);
        return (new() { Native = BodyFormat.Html, Html = html, Attachments = infos }, new() { Mime = mime.ToArray() }, files);
    }

    static MessageHeader Post(StoreWorld w, string text, int[] pictures, int heavy = 0, DateTimeOffset? date = null, bool divided = true, Func<MessageHeader, MessageHeader>? with = null)
    {
        var h = w.Mail(text, Nora, body: text, date: date, with: with); var (short_, whole, files) = Divided(h.Key.Id, text, pictures, heavy);
        if (divided) w.Provider.Texts[h.Key] = short_;
        w.Provider.Wholes[h.Key] = whole; foreach (var (id, bytes) in files) w.Provider.Files[(h.Key, id)] = bytes;
        return h;
    }
    static int Asked(StoreWorld w) => w.Provider.Fetched.Count + w.Provider.TextsAsked.Count + w.Provider.FilesAsked.Count;
    static async Task<bool> Right(StoreWorld w, MessageHeader h, params int[] pictures)
    {
        var content = await w.Box.ContentAsync(h.Key, None); var shown = content.Attachments.Where(a => a.Inline).ToArray();
        var bytes = await Task.WhenAll(shown.Select(a => w.Box.AttachmentAsync(h.Key, a.Id, None)));
        return shown.Length == pictures.Length && pictures.All(p => Array.FindIndex(shown, a => a.ContentId == Tag(p)) is >= 0 and var at && bytes[at].AsSpan().SequenceEqual(Picture(p)));
    }
    static async Task<StoreWorld> Open(Suite suite, StoreWorld w) { w.Formats = new Formats.MessageFormats(); await w.OpenAsync(suite); return w; }
    static async Task Close(StoreWorld w) { await w.Box.DisposeAsync(); w.Provider.Forget(); }
    static void Alter(StoreWorld w, string sql)
    {
        using var c = new SqliteConnection($"Data Source={Path.Combine(w.Directory, "index.db")};Pooling=False"); c.Open(); using var command = c.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }

    public async Task RunAsync(Suite suite)
    {
        await ClearingAsync(suite); await OpeningAsync(suite); await PicturesAsync(suite); await LeavingAsync(suite); await OlderAsync(suite); await UpgradeAsync(suite); await EnclosedAsync(suite); await TrimAsync(suite); await SharedAsync(suite); await HeavyAsync(suite); await FilesAsync(suite); Leftovers(suite);
    }

    static async Task ClearingAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-clear"); var now = w.Clock.GetUtcNow(); var mail = Enumerable.Range(1, 12).Select(n => Post(w, "Parcel " + n, [n], heavy: 40_000, date: now.AddDays(-n * 10))).ToArray();
        await Open(suite, w); foreach (var h in mail) { await Right(w, h, int.Parse(h.Subject[7..])); await w.Box.AttachmentAsync(h.Key, $"~{h.Key.Id}-plan", None); }
        await suite.Until(() => w.Stored("SELECT count(*) FROM shown") == 12, "the pictures to be kept"); var box = w.Box;
        var full = await box.CopiesAsync(None); int listed = (int)w.Stored("SELECT count(*) FROM message"), sought = (int)w.Stored("SELECT count(*) FROM body");
        suite.Check(full.Mail > 12 * 3000 && full.Files == 12 * 40_000 && full.Index > 0, "the room of emails, files and the list is known", full.ToString());
        await box.ClearCopiesAsync(None); var empty = await box.CopiesAsync(None);
        suite.Check(empty is { Mail: 0, Files: 0 } && w.Stored("SELECT count(*) FROM picture") + w.Stored("SELECT count(*) FROM shown") == 0, "clearing leaves none of the copies", empty.ToString());
        suite.Check(w.Stored("SELECT count(*) FROM message") == listed && w.Stored("SELECT count(*) FROM body") == sought && await w.Find("parcel 7") == mail[6].Key.Id, "and all of the list and the search");
        await Close(w); await Open(suite, w); w.Clock.Advance(TimeSpan.FromMinutes(1)); await Task.Delay(400);
        suite.Equal(0, (int)w.Stored("SELECT count(*) FROM kept"), "what was cleared doesn't come back by itself, not even after a restart");
        suite.Check(await Right(w, mail[2], 3) && (await w.Box.AttachmentAsync(mail[2].Key, $"~{mail[2].Key.Id}-plan", None)).Length == 40_000, "an email that is opened comes from the service again, whole");
        var late = Post(w, "Parcel 99", [50], date: w.Clock.GetUtcNow().AddMinutes(1)); w.Provider.Announcement(late.Key.Account); await suite.Until(() => w.Stored("SELECT count(*) FROM kept k JOIN message m ON m.id=k.id WHERE m.item='" + late.Key.Id + "'") == 1, "new mail to be kept");
        suite.Check(true, "new mail is kept as before");

        await using var old = new StoreWorld(suite, "kept-age"); var there = Enumerable.Range(1, 12).Select(n => Post(old, "Crate " + n, [n], heavy: 40_000, date: old.Clock.GetUtcNow().AddDays(-n * 10))).ToArray(); await Open(suite, old);
        foreach (var h in there) await old.Box.AttachmentAsync(h.Key, $"~{h.Key.Id}-plan", None); await suite.Until(() => old.Stored("SELECT count(*) FROM kept") == 12, "all of it to be kept");
        var place = Path.Combine(old.Directory, "files"); foreach (var file in Directory.GetFiles(place, "*", SearchOption.AllDirectories).Take(5)) File.SetLastWriteTimeUtc(file, old.Clock.GetUtcNow().UtcDateTime.AddDays(-40));
        old.Box.LimitCopies(Kept.Budget, KeptFiles.Usual, TimeSpan.FromDays(30)); old.Clock.Advance(TimeSpan.FromMinutes(1));
        await suite.Until(() => old.Stored("SELECT count(*) FROM kept") == 2 || old.Stored("SELECT count(*) FROM kept") == 3, "older copies to go"); await suite.Until(() => Directory.GetFiles(place, "*", SearchOption.AllDirectories).Length == 7, "files nobody opened to go");
        suite.Check(old.Stored("SELECT count(*) FROM message") == 12 && await old.Find("crate 9") == there[8].Key.Id, "with an age set, older copies go by themselves, and their emails stay in the list and the search");
        old.Box.LimitCopies(Kept.Budget, 100_000, null); old.Clock.Advance(TimeSpan.FromMinutes(1));
        await suite.Until(() => Directory.GetFiles(place, "*", SearchOption.AllDirectories).Length <= 2, "files beyond the room to go"); suite.Check(true, "less room is made use of at once");
    }

    static async Task OpeningAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-open");
        var plain = w.Mail("Tides", Nora, body: "The tide turns at six"); var divided = Post(w, "Lamps", [1, 2], heavy: 9_000_000); var whole = Post(w, "Moulds", [3], divided: false);
        var invited = Post(w, "Harbour walk", [], with: h => h with { Kind = ItemKind.MeetingRequest });
        await Open(suite, w);
        suite.Check(w.Provider.FilesAsked.IsEmpty && !w.Provider.Fetched.Contains(divided.Key), "the search reads the text of a message without its files");
        suite.Check(w.Provider.Fetched.Contains(invited.Key) && !w.Provider.TextsAsked.Contains(invited.Key), "an invitation is asked for once, and whole");
        suite.Equal("divided", await w.Find("lamps") == divided.Key.Id ? "divided" : "", "and finds it");
        await Close(w); w.Provider.BeforeContent = (_, _) => Task.FromException(new MailException(MailError.Offline, "No connection."));
        await Open(suite, w);
        var opened = await w.Box.ContentAsync(divided.Key, None);
        suite.Check(opened.Html.Contains("Lamps") && opened.Key == divided.Key && opened.Origin == ContentOrigin.Kept && opened.Parted, "after a restart it opens without the service");
        suite.Check(opened.Attachments is [{ Inline: true }, { Inline: true }, { Name: "plan.pdf", Size: 9_000_000, Inline: false }], "with the names and sizes of its files", string.Join(", ", opened.Attachments.Select(a => a.Name + " " + a.Inline)));
        suite.Equal("The tide turns at six Moulds", (await w.Box.ContentAsync(plain.Key, None)).Text + " " + (await w.Box.ContentAsync(whole.Key, None)).Text.Trim(), "and so do plain text and what came whole");
        suite.Check(await Right(w, whole, 3) && Asked(w) == 0, "a message that came whole has its pictures there too", Asked(w).ToString());
        suite.Equal(ContentOrigin.Memory, (await w.Box.ContentAsync(divided.Key, None)).Origin, "the second time it comes from memory");
        MailError? error = null; try { await w.Box.AttachmentAsync(divided.Key, opened.Attachments[2].Id, None); } catch (MailException ex) { error = ex.Error; }
        suite.Equal(MailError.Offline, error, "a file that isn't here says so");
        w.Provider.BeforeContent = null;
        suite.Check((await w.Box.AttachmentAsync(divided.Key, opened.Attachments[2].Id, None)).Length == 9_000_000 && w.Provider.Fetched.IsEmpty, "a file is fetched when it is opened, and nothing else with it");
        // Opened before anything was read of it.
        await Close(w); w.Provider.BeforeContent = (_, cancel) => Task.CompletedTask; var late = Post(w, "Ropes", [1, 2], heavy: 5_000_000); await Open(suite, w);
        suite.Check(await Right(w, late, 1, 2) && !w.Provider.Fetched.Contains(late.Key), "pictures beside a heavy file come without it");
    }

    static async Task PicturesAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-pictures"); int[] banners = [.. Enumerable.Range(1, 20)];
        var first = Post(w, "Quote", banners); await Open(suite, w);
        w.Provider.BeforeContent = (_, cancel) => Task.Delay(40, cancel);
        suite.Check(await Right(w, first, banners), "twenty pictures arrive, each in its place");
        suite.Check(w.Provider.Fetched.Count == 1 && w.Provider.FilesAsked.IsEmpty, "in one request instead of twenty", $"{w.Provider.Fetched.Count} and {w.Provider.FilesAsked.Count}");
        await suite.Until(() => w.Stored("SELECT count(*) FROM shown") == 20, "the pictures to be kept");
        // The next reply repeats all of them and brings one of its own.
        var second = Post(w, "Quote again", [.. banners, 21]); await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete && w.Stored("SELECT count(*) FROM kept") == 2, "the reply to be read"); w.Provider.Forget();
        suite.Check(await Right(w, second, [.. banners, 21]), "a reply shows the banners it repeats and its own picture");
        suite.Check(w.Provider.Fetched.IsEmpty && w.Provider.FilesAsked.Count == 1, "only its own one was fetched", $"{w.Provider.Fetched.Count} and {w.Provider.FilesAsked.Count}");
        await suite.Until(() => w.Stored("SELECT count(*) FROM shown") == 41, "that one to be kept");
        suite.Equal(21L, w.Stored("SELECT count(*) FROM picture"), "each picture is on this PC once");
        // The same name with another size is another picture, and a name of a few letters says nothing.
        var other = w.Mail("Other", Nora, body: "Other"); w.Provider.Texts[other.Key] = new() { Html = $"<img src=\"cid:{Tag(1)}\"><img src=\"cid:logo\">", Attachments = [new("~a", "image001.png", "image/png", 3001, ContentId: Tag(1)), new("~b", "logo.png", "image/png", 3000, ContentId: "logo")] };
        // Every ticket has its code under the same name, and two codes can be equally large.
        MessageHeader Ticket(int n) { var t = w.Mail("Ticket " + n, Nora, body: "Ticket"); w.Provider.Texts[t.Key] = new() { Html = "<img src=\"cid:qrcode@tickets.example\">", Attachments = [new("~q", "code.png", "image/png", 500, ContentId: "qrcode@tickets.example")] }; w.Provider.Files[(t.Key, "~q")] = Picture(100 + n, 500); return t; }
        var tickets = new[] { Ticket(1), Ticket(2) };
        w.Provider.Files[(other.Key, "~a")] = [1]; w.Provider.Files[(other.Key, "~b")] = [2]; await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete && w.Stored("SELECT count(*) FROM kept") == 5, "it to be read"); w.Provider.Forget();
        suite.Check((await w.Box.AttachmentAsync(other.Key, "~a", None)) is [1] && (await w.Box.AttachmentAsync(other.Key, "~b", None)) is [2], "a picture is never taken for another one");
        for (int n = 1; n <= 2; n++) suite.Check((await w.Box.AttachmentAsync(tickets[n - 1].Key, "~q", None)).AsSpan().SequenceEqual(Picture(100 + n, 500)), $"ticket {n} shows its own code, though both codes have one name and one size");
        await suite.Until(() => w.Stored("SELECT count(*) FROM shown") == 45, "those to be kept");
        await Close(w); w.Provider.BeforeContent = (_, _) => Task.FromException(new MailException(MailError.Offline, "No connection.")); await Open(suite, w);
        suite.Check(await Right(w, first, banners) && await Right(w, second, [.. banners, 21]) && Asked(w) == 0, "after a restart all of them are there without the service");
        w.Provider.BeforeContent = null; w.Provider.Remove(first.Key); await w.Box.SyncAsync(None);
        await suite.Until(() => w.Stored($"SELECT count(*) FROM kept") == 4, "the first to go");
        suite.Check(await Right(w, second, [.. banners, 21]) && w.Stored("SELECT count(*) FROM picture") == 25, "deleting the first message leaves what the reply shows", w.Stored("SELECT count(*) FROM picture").ToString());
    }

    static async Task LeavingAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-leaving");
        var gone = Post(w, "Gone", [1], divided: false); var edited = Post(w, "Edited", [2], divided: false); var draft = w.Mail("Draft", StoreWorld.Me, body: "not yet", folder: "drafts", with: h => h with { Draft = true });
        await Open(suite, w);
        suite.Equal(0L, w.Stored("SELECT count(*) FROM kept k JOIN message m ON m.id = k.id WHERE m.draft=1"), "a draft isn't kept, for it can change at any time");
        suite.Equal("2 2", $"{w.Stored("SELECT count(*) FROM kept")} {w.Stored("SELECT count(*) FROM picture")}", "the others are");
        w.Provider.Remove(gone.Key); await w.Box.SyncAsync(None); await suite.Until(() => w.Stored("SELECT count(*) FROM kept") == 1, "the kept text to go");
        suite.Equal("1 1", $"{w.Stored("SELECT count(*) FROM shown")} {w.Stored("SELECT count(*) FROM picture")}", "a deleted message takes its text and its pictures with it");
        w.Provider.Wholes[edited.Key] = Divided("x", "Rewritten", []).Whole; w.Provider.Put(w.Provider[edited.Key]! with { Preview = "Rewritten", Size = 5 }); await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete && w.Stored("SELECT count(*) FROM kept") == 1, "the new text");
        suite.Check((await w.Box.ContentAsync(edited.Key, None)).Html.Contains("Rewritten") && w.Stored("SELECT count(*) FROM picture") == 0, "a changed message is read again, and its old picture goes");
        // What was incomplete is asked for again the next time.
        var bad = w.Mail("Bad", Nora, body: ""); w.Provider.Wholes[bad.Key] = new() { Mime = [] }; await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete, "it to be read");
        suite.Check((await w.Box.ContentAsync(bad.Key, None)).Problem != null && w.Stored("SELECT count(*) FROM kept") == 1, "a message that arrived damaged isn't kept");
    }

    /// <summary>An index that knew the words of its mail before their readable form was kept.</summary>
    static async Task OlderAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-older"); var now = w.Clock.GetUtcNow();
        var old = Post(w, "Old", [1, 2], heavy: 4_000_000, date: now.AddDays(-60)); var recent = Post(w, "Recent", [3], heavy: 4_000_000, date: now.AddDays(-2)); var many = Post(w, "Many", [4, 5, 6, 7, 8, 9], date: now.AddDays(-1)); await Open(suite, w); await Close(w);
        Alter(w, "DELETE FROM kept; DELETE FROM shown; DELETE FROM picture"); await Open(suite, w);
        await Task.Delay(100); suite.Equal(0, Asked(w), "the first half minute after a start belongs to the user");
        async Task Pass(Func<bool> done, string what) => await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(1)); return done(); }, what);
        await Pass(() => w.Stored("SELECT count(*) FROM kept") == 3, "older mail to be kept");
        suite.Equal("Many, Recent, Old", string.Join(", ", w.Provider.TextsAsked.Select(k => w.Provider[k]!.Subject)), "then older mail is read again, the newest first");
        await Pass(() => w.Stored("SELECT count(*) FROM shown") == 7, "the pictures of the last days");
        suite.Check(w.Provider.Fetched.SequenceEqual([many.Key]) && w.Provider.FilesAsked.Select(f => f.Id).SequenceEqual([$"~{recent.Key.Id}-3"]), "and the pictures of the last two weeks, but no file", $"{w.Provider.Fetched.Count}, {string.Join(' ', w.Provider.FilesAsked)}");
        int asked = Asked(w); for (int i = 0; i < 60; i++) { w.Clock.Advance(TimeSpan.FromSeconds(30)); await Task.Delay(1); }
        suite.Equal(asked, Asked(w), "then it rests");
        suite.Check(await Right(w, many, 4, 5, 6, 7, 8, 9) && Asked(w) == asked, "what is there opens complete, without a question");
        Alter(w, "UPDATE kept SET form = 0"); await Close(w); await Open(suite, w); await w.Box.ContentAsync(old.Key, None);
        suite.Equal(1, Asked(w), "what an earlier version kept in another form is fetched again");
    }

    static async Task UpgradeAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-upgrade"); var fine = w.Mail("Fine", Nora, body: "marble"); var broken = w.Mail("Broken", Nora, body: "granite"); await Open(suite, w); await Close(w);
        // As 0.7 left it: no kept mail, and one long chain that was stored as the letters of its pictures.
        Alter(w, StoreWorld.Undivided + "DROP TABLE kept; DROP TABLE picture; DROP TABLE shown; PRAGMA user_version=3; UPDATE body SET text = replace(hex(zeroblob(3000000)), '0', 'QUJD') WHERE id = (SELECT id FROM message WHERE subject_text IS NOT NULL ORDER BY id DESC LIMIT 1)".Replace("subject_text IS NOT NULL", "1", StringComparison.Ordinal));
        long before = new FileInfo(Path.Combine(w.Directory, "index.db")).Length; await Open(suite, w);
        suite.Check(w.Provider.Fetched.Count + w.Provider.TextsAsked.Count > 0 && w.Provider.TextsAsked.All(k => k == broken.Key), "only the chain that was stored as raw letters is read again", string.Join(", ", w.Provider.TextsAsked));
        suite.Equal($"{fine.Key.Id} {broken.Key.Id}", await w.Find("marble") + " " + await w.Find("granite"), "both are found by their words");
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(5)); return new FileInfo(Path.Combine(w.Directory, "index.db")).Length < before / 4; }, "the file to shrink", 40);
        suite.Check(before > 16_000_000, "and the room it took is given back", $"{before >> 20} MB before, {new FileInfo(Path.Combine(w.Directory, "index.db")).Length >> 10} KB after");
        suite.Equal($"{fine.Key.Id} {broken.Key.Id} ok", await w.Find("marble") + " " + await w.Find("granite") + (w.Stored("SELECT count(*) FROM pragma_integrity_check WHERE integrity_check='ok'") == 1 ? " ok" : " damaged"), "with everything still in it");
    }

    /// <summary>A PDF that calls itself a part of the text, as every one from an iPhone does. The service names none in what it says about the email.</summary>
    static async Task EnclosedAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-enclosed"); var now = w.Clock.GetUtcNow(); var scan = Post(w, "Scan", [], heavy: 4000, date: now.AddDays(-1)); var drawn = Post(w, "Drawn", [1], date: now.AddDays(-2)); var old = Post(w, "Old scan", [2], heavy: 4000, date: now.AddDays(-3)); await Open(suite, w);
        string Names(StoreWorld at, MessageHeader h) => string.Join(",", at.Box.HeaderAsync(h.Key, None).GetAwaiter().GetResult()?.AttachmentNames ?? ["gone"]); await suite.Until(() => w.Box.Status.IndexComplete, "the texts");
        suite.Equal("plan.pdf||plan.pdf", $"{Names(w, scan)}|{Names(w, drawn)}|{Names(w, old)}", "an email whose file the service doesn't mention has it in the list, and a picture in a text is still none");
        suite.Equal("m1 m3", string.Join(' ', (await w.Find("has:attachment")).Split(' ').Order()), "a search for attachments finds both"); suite.Equal("m1 m3", string.Join(' ', (await w.Find("plan.pdf")).Split(' ').Order()), "and so does one for the name of the file");
        w.Provider.Put(w.Provider[scan.Key]! with { Unread = true, Flag = new(FlagState.Flagged) }); await w.Box.SyncAsync(None); suite.Check(Names(w, scan) == "plan.pdf" && (await w.Box.HeaderAsync(scan.Key, None))!.Flag.State == FlagState.Flagged, "what the service says later about its flag doesn't take the file away again", Names(w, scan));
        // As a version before this one left it: the texts are here, and the list knows nothing of the files.
        await Close(w); Alter(w, "DROP TABLE enclosed; PRAGMA user_version=6; UPDATE message SET files=0; UPDATE header SET json=replace(json, '[\"plan.pdf\"]', '[]')"); await Open(suite, w); suite.Equal("", Names(w, scan), "an older index begins without them");
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(5)); return Names(w, scan) == "plan.pdf" && Names(w, old) == "plan.pdf"; }, "the files of older mail", 30); suite.Check(Asked(w) == 0 && Names(w, drawn) == "", "and learns them from what is on this PC, without asking the service", $"{Asked(w)}");
        suite.Equal(3L, w.Stored("SELECT count(*) FROM enclosed"), "each email is looked at once");
    }

    static async Task TrimAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-room"); for (int i = 1; i <= 6; i++) Post(w, "Mail " + i, [i], divided: false); await Open(suite, w); await Close(w);
        await using var store = await Database.OpenAsync(w.Directory); long full = await store.ReadAsync((db, _) => Kept.Size(db), None);
        await store.WriteAsync(db => { Kept.Trim(db, full); return true; }, None); suite.Equal(6L, w.Stored("SELECT count(*) FROM kept"), "nothing goes while there is room");
        await store.WriteAsync(db => { Kept.Trim(db, full * 2 / 3); return true; }, None);
        suite.Equal("m4 m5 m6", string.Join(' ', await store.ReadAsync((db, _) => db.All("SELECT m.item FROM kept k JOIN message m ON m.id = k.id ORDER BY m.date", r => r.GetString(0)), None)), "the oldest mail makes room, and the newest stays");
        suite.Equal("3 3", $"{w.Stored("SELECT count(*) FROM picture")} {w.Stored("SELECT count(*) FROM shown")}", "with its pictures");
        // A first sync of a large mailbox: the newest mail fills the room, and older mail isn't written only to be thrown away.
        await using var large = new StoreWorld(suite, "kept-large") { Formats = new Formats.MessageFormats(), KeptBudget = 200_000 }; for (int i = 1; i <= 100; i++) Post(large, "Mail " + i, [i], divided: false); await large.OpenAsync(suite);
        long there = large.Stored("SELECT count(*) FROM kept"); suite.Check(there is > 50 and < 100 && large.Stored($"SELECT count(*) FROM kept k JOIN message m ON m.id=k.id WHERE m.date <= (SELECT max(date) FROM message WHERE id NOT IN (SELECT id FROM kept))") == 0, "a mailbox larger than the room keeps its newest mail", $"{there} of 100");
        var fresh = Post(large, "Fresh", [1], divided: false); await large.Box.SyncAsync(None); await suite.Until(() => large.Box.Status.IndexComplete, "the new one"); suite.Equal(1L, large.Stored($"SELECT count(*) FROM kept k JOIN message m ON m.id=k.id WHERE m.item='{fresh.Key.Id}'"), "and new mail still finds room");
    }

    /// <summary>What one long chain with photos did to the memory and the line in 0.8: twenty megabytes for every reply, before anybody opened it.</summary>
    static async Task HeavyAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-heavy"); var now = w.Clock.GetUtcNow(); const int Photo = 900_000, Poster = 2_000_000;
        MessageHeader Chain(string name, int from, int days, string id)
        {
            var h = w.Mail(name, Nora, body: name, date: now.AddDays(-days)); var infos = new List<AttachmentInfo>(); string html = "";
            for (int i = from; i < from + 7; i++) { int size = i == from ? Poster : Photo; string cid = string.Format(id, i); infos.Add(new($"~{h.Key.Id}-{i}", $"photo{i}.jpg", "image/jpeg", size, ContentId: cid)); html += $"<img src=\"cid:{cid}\">"; w.Provider.Files[(h.Key, $"~{h.Key.Id}-{i}")] = Picture(i, size); }
            infos.Add(new($"~{h.Key.Id}-film", "film.mp4", "video/mp4", 12_000_000)); w.Provider.Texts[h.Key] = new() { Html = html, Attachments = infos }; w.Provider.Wholes[h.Key] = new() { Mime = new byte[20_000_000] }; return h;
        }
        var first = Chain("Photos", 1, 1, "5f1d2c3b-0a00-4b00-8c00-{0:x12}"); var reply = Chain("Photos again", 1, 0, "5f1d2c3b-0a00-4b00-8c00-{0:x12}"); await Open(suite, w); await Close(w); await Open(suite, w);
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(1)); return w.Stored("SELECT count(*) FROM shown") >= 5; }, "the photos of the newest"); int calm = 0, before = 0;
        while (calm < 40) { w.Clock.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(3); calm = Asked(w) == before ? calm + 1 : 0; before = Asked(w); }
        suite.Check(w.Provider.Fetched.IsEmpty, "the complete message is never fetched ahead for its photos", w.Provider.Fetched.Count.ToString());
        suite.Check(!w.Provider.FilesAsked.Any(f => f.Id.EndsWith("-film") || f.Id.EndsWith("-1")), "nor is a film, or a picture that is a poster"); long came = w.Provider.FilesAsked.Sum(f => (long)w.Provider.Files[(f.Key, f.Id)].Length);
        suite.Check(came <= 6L << 20, "and one email stays under six megabytes", $"{came >> 10} KB in {w.Provider.FilesAsked.Count}"); suite.Equal(w.Provider.FilesAsked.Count, w.Provider.FilesAsked.Select(f => f.Id[(f.Id.LastIndexOf('-') + 1)..]).Distinct().Count(), "a photo that the reply repeats is fetched once");
        w.Provider.Forget(); var opened = await w.Box.ContentAsync(first.Key, None); await Task.WhenAll(opened.Attachments.Where(a => a.Inline).Select(a => w.Box.AttachmentAsync(first.Key, a.Id, None)));
        suite.Check(w.Provider.Fetched.IsEmpty, "opening it fetches the pictures by themselves, so each appears when it is there", $"{w.Provider.Fetched.Count} and {w.Provider.FilesAsked.Count}");
    }

    static async Task FilesAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "kept-files"); var plan = Post(w, "Plan", [1], heavy: 4_600_000); var huge = Post(w, "Huge", [], heavy: 17_000_000); var other = Post(w, "Other", [], heavy: 3_000_000); await Open(suite, w); w.Provider.Forget();
        string Id(MessageHeader h) => $"~{h.Key.Id}-plan"; int Of(MessageHeader h) => w.Provider.FilesAsked.Count(f => f.Id == Id(h));
        await w.Box.PrepareFilesAsync(plan.Key, None); suite.Equal(1, Of(plan), "the file of an open email is fetched before anybody asks for it");
        w.Provider.BeforeContent = (_, _) => Task.FromException(new MailException(MailError.Offline, "No connection."));
        suite.Check((await w.Box.AttachmentAsync(plan.Key, Id(plan), None)).AsSpan().SequenceEqual(Picture(99, 4_600_000)) && Of(plan) == 1, "opening it asks for nothing, not even with the line gone");
        await Close(w); await Open(suite, w); suite.Check((await w.Box.AttachmentAsync(plan.Key, Id(plan), None)).Length == 4_600_000 && Of(plan) == 0, "nor after a restart"); w.Provider.BeforeContent = null;
        await w.Box.PrepareFilesAsync(huge.Key, None); suite.Equal(0, Of(huge), "a very large file waits until it is wanted");
        // Opened while it is on its way.
        var hold = new TaskCompletionSource(); w.Provider.BeforeContent = (_, cancel) => hold.Task.WaitAsync(cancel); using var left = new CancellationTokenSource();
        var ahead = w.Box.PrepareFilesAsync(other.Key, left.Token); await suite.Until(() => Of(other) == 1, "the file to be on its way"); var wanted = w.Box.AttachmentAsync(other.Key, Id(other), None); await Task.Delay(60); left.Cancel(); try { await ahead; } catch (OperationCanceledException) { }
        hold.SetResult(); suite.Check((await wanted).Length == 3_000_000 && Of(other) == 1, "who opens it meanwhile gets the one that is coming", Of(other).ToString());
        string files = Path.Combine(w.Directory, "files"); suite.Check(System.IO.Directory.GetFiles(files, "*", SearchOption.AllDirectories) is { Length: 2 } there && there.All(f => Path.GetExtension(f).Length == 0), "the names on this PC say nothing about them");
        var small = new KeptFiles(Path.Combine(w.Directory, "small"), 10_000); for (int i = 0; i < 6; i++) { await small.SaveAsync(plan.Key, "f" + i, new byte[3000]); await Task.Delay(15); }
        suite.Check(small.Has(plan.Key, "f5") && !small.Has(plan.Key, "f0") && await small.ReadAsync(plan.Key, "f0") == null, "the ones used longest ago make room");
        KeptFiles.KeepOnly(files, ["somebody else"]); suite.Equal(0, System.IO.Directory.GetFiles(files, "*", SearchOption.AllDirectories).Length, "the files of an account that was removed go with it");
    }

    static void Leftovers(Suite suite)
    {
        static AttachmentInfo Of(string name, string? id, bool inline = false) => new("1", name, "image/png", 9, inline, id);
        suite.Check(Of("image010.png", "image010.png@01DC6E1A.5B0C2D30").Leftover && !Of("image010.png", "image010.png@01DC6E1A.5B0C2D30").Listed, "a picture that its text no longer shows isn't listed as a file");
        suite.Check(new[] { Of("image010.png", null), Of("image010.png", "f_abc123"), Of("Site plan.png", "Site plan.png@01DC6E1A.5B0C2D30"), Of("IMG_2041.jpg", "A266C753CDE1D447@mail.example"), Of("image001.pdf", "image001.pdf@01DC6E1A.5B0C2D30") }.All(a => a.Listed), "a picture that somebody attached always is");
        const string code = "3f2b8c1e-07a4-4d19-9c55-6be0d1a2f348"; suite.Check(Of(code, code).Leftover && Of(code, null).Listed && Of(code, "a" + code[1..]).Listed && Of(code + ".png", code + ".png").Listed && Of("Floor plan.jpg", "Floor plan.jpg").Listed, "nor is an icon whose name is only the code it is asked for by, as Teams sends them");
        suite.Check(!Of("image010.png", "image010.png@01DC6E1A.5B0C2D30", true).Leftover, "nor is one that the text shows called a leftover");
        var read = new Formats.MessageFormats().Read(new("a", "b"), new() { Html = "<p>See the text</p><img src=\"cid:image001.png@01DC0000.00000001\">", Attachments = [Of("image001.png", "image001.png@01DC0000.00000001"), Of("image002.png", "image002.png@01DC0000.00000002"), new("3", "Text.docx", "application/msword", 9)] });
        suite.Equal("Text.docx", string.Join(", ", read.Attachments.Where(a => a.Listed).Select(a => a.Name)), "an email lists the file that was sent, and nothing else");
    }

    static async Task SharedAsync(Suite suite)
    {
        var shared = new Shared<int, int>(); int runs = 0, stopped = 0; var hold = new TaskCompletionSource();
        async Task<int> Work(CancellationToken stop) { Interlocked.Increment(ref runs); try { await hold.Task.WaitAsync(stop); } catch (OperationCanceledException) { Interlocked.Increment(ref stopped); throw; } return 7; }
        using var gone = new CancellationTokenSource(); var left = shared.AskAsync(1, Work, gone.Token); var stays = shared.AskAsync(1, Work, None); await suite.Until(() => Volatile.Read(ref runs) == 1, "the work to begin"); gone.Cancel();
        try { await left; } catch (OperationCanceledException) { }
        await Task.Delay(30); suite.Check(stopped == 0, "work that somebody still waits for goes on"); hold.SetResult(); suite.Check(await stays == 7 && runs == 1, "and is done once for all of them");
        hold = new(); using var all = new CancellationTokenSource(); var alone = shared.AskAsync(1, Work, all.Token); await suite.Until(() => Volatile.Read(ref runs) == 2, "the next to begin"); all.Cancel(); try { await alone; } catch (OperationCanceledException) { }
        await suite.Until(() => Volatile.Read(ref stopped) == 1, "the work to stop"); suite.Check(true, "it stops when nobody waits any more"); hold = new(); hold.SetResult(); suite.Equal(7, await shared.AskAsync(1, Work, None), "and can be asked for again");
    }
}
