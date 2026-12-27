using System.Diagnostics;
using Correspo.Outgoing;
using Correspo.Verify.OutgoingFakes;
using Microsoft.Data.Sqlite;
using static Correspo.Verify.OutgoingFakes.People;

namespace Correspo.Verify;

public sealed class DraftStoreChecks : IChecks
{
    public string Area => "Drafts";
    public int Minimum => 52;

    static Draft NewDraft(string subject = "Cove Energy | AR26 | Design route 03") => new()
    {
        Id = Guid.NewGuid(), Account = "studio", From = Mira, To = [Layla], Subject = subject, Html = "<p>Hello</p>"
    };
    static string[] Files(string folder) => Directory.Exists(Path.Combine(folder, "files")) ? Directory.GetFiles(Path.Combine(folder, "files")).Select(f => Path.GetFileName(f)!).Order().ToArray() : [];

    public async Task RunAsync(Suite suite)
    {
        await SavingAsync(suite);
        await AttachingAsync(suite);
        await BinAndSweepAsync(suite);
        await SignaturesAsync(suite);
        await CrashesAsync(suite);
    }

    static async Task SavingAsync(Suite suite)
    {
        var folder = suite.Folder("drafts");
        var clock = new ManualClock(Start);
        var store = new DraftStore(folder, clock);
        var heard = new List<Guid>();
        store.Changed += heard.Add;
        store.Changed += _ => throw new InvalidOperationException("A listener that fails");

        var full = NewDraft("مراجعة النسخة العربية | AR26 | الفصل المالي") with
        {
            SharedMailbox = "reports-desk", Mode = ComposeMode.ReplyAll, Source = new("studio", "m-1"), InReplyTo = "<a@cove.example>", References = ["<r@cove.example>", "<a@cove.example>"],
            Cc = [Yusuf], Bcc = [Tariq], UnresolvedTo = "lay", UnresolvedCc = "قسم التصميم", UnresolvedBcc = "x", Html = "<p dir=\"rtl\">تقرير \"2026\" &amp; <b>نهائي</b></p>😀", Format = BodyFormat.RichText,
            Attachments = [new("c1", "Board pack", "", 0, "", Kind: AttachmentKind.CloudLink, Url: "https://files.studio.example/x")], Importance = Importance.High,
            Sensitivity = Sensitivity.Confidential, ReadReceipt = true, DeliveryReceipt = true, DeferUntil = new(2026, 3, 5, 9, 30, 0, TimeSpan.FromHours(4)), SignatureId = "s1", Token = "t"
        };
        var saved = await store.SaveAsync(full, default);
        suite.Equal(1, saved.Revision, "First save is revision 1");
        suite.Check(heard is [var id] && id == full.Id, "Changed is raised once, and a failing listener doesn't fail the save");
        store.Dispose();
        store = new DraftStore(folder, clock);
        var back = (await store.GetAsync(full.Id, default))!;
        suite.Equal(System.Text.Json.JsonSerializer.Serialize(saved), System.Text.Json.JsonSerializer.Serialize(back), "Every field survives closing and reopening");
        suite.Equal(TimeSpan.FromHours(4), back.DeferUntil!.Value.Offset, "A deferred time keeps its own offset");
        suite.Equal(Start, back.Created, "Created comes from the clock");

        clock.Advance(TimeSpan.FromMinutes(1));
        var second = await store.SaveAsync(back with { Html = "<p>two</p>" }, default);
        suite.Check(second.Revision == 2 && second.Created == Start && second.Updated == Start.AddMinutes(1), "A later save moves Updated and keeps Created");
        suite.Equal(MailError.Conflict, (await Fails(() => store.SaveAsync(back with { Html = "<p>stale</p>" }, default)))?.Error, "A stale revision is a conflict");
        suite.Equal("<p>two</p>", (await store.GetAsync(full.Id, default))!.Html, "A conflict leaves the stored draft alone");
        suite.Equal(MailError.Conflict, (await Fails(() => store.SaveAsync(NewDraft() with { Revision = 3 }, default)))?.Error, "A revision that was never stored is a conflict");

        var contested = await store.SaveAsync(NewDraft(), default);
        var race = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => Fails(() => store.SaveAsync(contested with { Html = "<p>" + i + "</p>" }, default)))));
        suite.Check(race.Count(r => r == null) == 1 && race.Count(r => r?.Error == MailError.Conflict) == 11, "Of 12 simultaneous saves exactly one wins");

        var odd = NewDraft("half \ud83d emoji") with { Html = "a\0b" + new string('س', 3_000_000) };
        await store.SaveAsync(odd, default);
        var read = (await store.GetAsync(odd.Id, default))!;
        suite.Check(read.Subject.StartsWith("half ") && read.Subject.EndsWith(" emoji") && read.Html == odd.Html, "Very long Arabic text, a null character and a broken emoji can be saved");
        await store.SaveAsync(read with { Html = "" }, default);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var never = NewDraft();
        bool stopped = false;
        try { await store.SaveAsync(never, cancelled.Token); } catch (OperationCanceledException) { stopped = true; }
        suite.Check(stopped && await store.GetAsync(never.Id, default) == null, "A cancelled save stores nothing");

        clock.Advance(TimeSpan.FromMinutes(1));
        await store.SaveAsync(second with { Subject = "Newest" }, default);
        var all = await store.AllAsync(default);
        suite.Check(all.Count == 3 && all[0].Subject == "Newest", "All drafts are listed, most recently saved first");

        var times = new List<double>();
        var timed = await store.SaveAsync(NewDraft() with { Html = OutgoingCrashChild.Html(1) }, default);
        for (int i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            timed = await store.SaveAsync(timed, default);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        suite.Metric("durable save of a 90 KB draft", $"median {times[20]:N1} ms, worst {times[^1]:N1} ms");
        store.Dispose();
        bool closed = false;
        try { await store.AllAsync(default); } catch (ObjectDisposedException) { closed = true; }
        suite.Check(closed, "A disposed store refuses work");

        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "drafts.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT sqlite_version()";
            var version = Version.Parse((string)command.ExecuteScalar()!);
            suite.Check(version >= new Version(3, 55, 0), "SQLite is 3.55.0 or later", version.ToString());
            command.CommandText = "PRAGMA journal_mode";
            suite.Equal("wal", (string)command.ExecuteScalar()!, "The store uses a write-ahead log");
            command.CommandText = "INSERT INTO drafts VALUES('broken', 1, 0, 'Editing', '{\"Id\":')";
            command.ExecuteNonQuery();
        }
        using var again = new DraftStore(folder, clock);
        suite.Equal(4, (await again.AllAsync(default)).Count, "One unreadable row doesn't hide the other drafts");
    }

    static async Task AttachingAsync(Suite suite)
    {
        var folder = suite.Folder("attach");
        var source = suite.Folder("source");
        using var store = new DraftStore(folder, new ManualClock(Start));

        Directory.CreateDirectory(Path.Combine(source, "a"));
        Directory.CreateDirectory(Path.Combine(source, "b"));
        string first = Path.Combine(source, "a", "تقرير AR26 v3.pdf"), second = Path.Combine(source, "b", "تقرير AR26 v3.pdf");
        await File.WriteAllBytesAsync(first, [1, 2, 3]);
        await File.WriteAllBytesAsync(second, [4, 5, 6, 7]);
        var a = await store.AttachFileAsync(first, default);
        var b = await store.AttachFileAsync(second, default);
        await File.WriteAllBytesAsync(first, [9, 9, 9]);
        File.Delete(second);
        suite.Check(a.Name == b.Name && a.Id != b.Id && a.Sha256 == Sha([1, 2, 3]) && a.Size == 3, "Two files with one name stay two attachments");
        suite.Check((await store.ReadAsync(a, default)).SequenceEqual(new byte[] { 1, 2, 3 }), "Changing the source file doesn't change the attachment");
        suite.Check((await store.ReadAsync(b, default)).SequenceEqual(new byte[] { 4, 5, 6, 7 }), "Deleting the source file doesn't lose the attachment");
        suite.Check(a.ContentType == "application/pdf" && a.SourcePath == first && !a.Inline, "Type, source path and role are recorded");

        suite.Equal(MailError.NotFound, (await Fails(() => store.AttachFileAsync(second, default)))?.Error, "A missing file is reported as missing");
        suite.Equal(MailError.Invalid, (await Fails(() => store.AttachFileAsync(source, default)))?.Error, "A folder can't be attached");
        suite.Equal(MailError.Invalid, (await Fails(() => store.AttachFileAsync("", default)))?.Error, "An empty path is refused");
        var locked = Path.Combine(source, "locked.docx");
        await using (var hold = new FileStream(locked, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var error = await Fails(() => store.AttachFileAsync(locked, default));
            suite.Check(error?.Error == MailError.AccessDenied && !error.ToString().Contains("locked.docx"), "A locked file is reported without naming it", error?.ToString());
        }
        await using (var word = new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
        {
            word.Write("open in Word"u8);
            word.Flush();
            suite.Equal(12L, (await store.AttachFileAsync(locked, default)).Size, "A document that is open in another program can be attached");
        }
        var huge = Path.Combine(source, "huge.bin");
        await using (var f = File.Create(huge)) f.SetLength(BlobFolder.Limit + 1);
        suite.Equal(MailError.TooLarge, (await Fails(() => store.AttachFileAsync(huge, default)))?.Error, "One byte over the limit is refused");

        var large = Path.Combine(source, "large.bin");
        var content = new byte[64 << 20];
        new Random(7).NextBytes(content);
        await File.WriteAllBytesAsync(large, content);
        long before = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        var big = await store.AttachFileAsync(large, default);
        var time = watch.Elapsed.TotalMilliseconds;
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        suite.Check(big.Sha256 == Sha(content) && allocated < 4 << 20, "A 64 MB file is streamed, not loaded", $"{allocated / 1024} KB allocated");
        suite.Metric("attach a 64 MB file", $"{time:N0} ms, {allocated / 1024} KB allocated");

        int count = Files(folder).Length;
        var same = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.AttachBytesAsync("copy.bin", "", [1, 2, 3], false, null, default)));
        suite.Check(Files(folder).Length == count && same.All(s => s.Sha256 == a.Sha256) && same.Select(s => s.Id).Distinct().Count() == 8, "Equal contents attached at once share one stored file");

        using var stop = new CancellationTokenSource();
        var slow = store.AttachFileAsync(large, stop.Token);
        stop.Cancel();
        try { await slow; } catch (OperationCanceledException) { }
        suite.Check(!Files(folder).Any(f => f.EndsWith(".tmp")), "A cancelled copy leaves nothing behind");

        var named = await store.AttachBytesAsync("..\\..\\evil/\r\nname.txt", "text/plain", [1], true, "logo@x", default);
        suite.Check(named is { Name: ".._.._evil_name.txt", Inline: true, ContentId: "logo@x" }, "A hostile name can't carry a path or a line break", named.Name);
        suite.Equal(255, (await store.AttachBytesAsync(new string('ت', 400) + ".docx", "", [1], false, null, default)).Name.Length, "A very long name is shortened and keeps its extension");
        suite.Equal(MailError.Invalid, (await Fails(() => store.ReadAsync(a with { Sha256 = "..\\drafts.db" }, default)))?.Error, "A forged hash can't read another file");
        await File.WriteAllBytesAsync(Path.Combine(folder, "files", b.Sha256), [4, 5, 6, 8]);
        suite.Equal(MailError.Invalid, (await Fails(() => store.ReadAsync(b, default)))?.Error, "Damaged bytes are reported, never returned");
    }

    static async Task BinAndSweepAsync(Suite suite)
    {
        var folder = suite.Folder("bin");
        var clock = new ManualClock(Start);
        var store = new DraftStore(folder, clock);
        var proof = await store.AttachBytesAsync("proof.pdf", "", [1], false, null, default);
        var logo = await store.AttachBytesAsync("logo.png", "", [2], true, "logo", default);
        var draft = await store.SaveAsync(NewDraft() with { Attachments = [proof] }, default);
        await store.SaveSignatureAsync(new("s1", "Work", "<img src=\"cid:logo\">", [logo]), default);
        await store.DiscardAsync(draft.Id, default);
        suite.Check(await store.GetAsync(draft.Id, default) == null && (await store.AllAsync(default)).Count == 0, "A discarded draft leaves the list");
        suite.Equal(MailError.Conflict, (await Fails(() => store.SaveAsync(draft, default)))?.Error, "A late autosave can't revive a discarded draft");
        clock.Advance(TimeSpan.FromDays(29));
        await store.SweepAsync(default);
        store.Dispose();
        store = new DraftStore(folder, clock);
        var restored = await store.RestoreAsync(draft.Id, default);
        suite.Check(restored is { State: DraftState.Editing } && restored.Html == draft.Html && (await store.ReadAsync(restored.Attachments[0], default)).SequenceEqual(new byte[] { 1 }),
            "After 29 days and a restart a discarded draft comes back with its file");

        await store.DiscardAsync(draft.Id, default);
        clock.Advance(TimeSpan.FromDays(30));
        suite.Check(await store.RestoreAsync(draft.Id, default) == null, "After 30 days it is gone");
        await store.SweepAsync(default);
        suite.Check(Files(folder).Contains(proof.Sha256), "Its file stays for a grace period");
        clock.Advance(TimeSpan.FromDays(8));
        await store.SweepAsync(default);
        suite.Check(!Files(folder).Contains(proof.Sha256) && Files(folder).Contains(logo.Sha256), "The sweep removes unused files and keeps the signature's");

        var composing = await store.AttachBytesAsync("open.pdf", "", [3], false, null, default);
        clock.Advance(TimeSpan.FromDays(60));
        await store.SweepAsync(default);
        suite.Check((await store.ReadAsync(composing, default)).Length == 1, "A file in a message that was never saved outlives any sweep while the app runs");
        await File.WriteAllBytesAsync(Path.Combine(folder, "files", "0123.tmp"), [1]);
        await store.SweepAsync(default);
        suite.Check(!Files(folder).Contains("0123.tmp"), "The sweep removes the remains of an interrupted copy");

        var sent = await store.SaveAsync(NewDraft() with { State = DraftState.Sent }, default);
        await store.DiscardAsync(sent.Id, default);
        suite.Check(await store.RestoreAsync(sent.Id, default) == null && (await Fails(() => store.SaveAsync(sent with { Revision = 0 }, default)))?.Error == MailError.Conflict, "A sent draft can be neither restored nor saved again");
        var queued = await store.SaveAsync(NewDraft() with { State = DraftState.Queued }, default);
        suite.Check((await Fails(() => store.DiscardAsync(queued.Id, default)))?.Error == MailError.Conflict && await store.GetAsync(queued.Id, default) != null, "A draft in the Outbox can't be discarded");
        store.Dispose();
    }

    static async Task SignaturesAsync(Suite suite)
    {
        var folder = suite.Folder("signatures");
        using var store = new DraftStore(folder, new ManualClock(Start));
        var logo = await store.AttachBytesAsync("logo.png", "image/png", [8, 8], true, "logo", default);
        await store.SaveSignatureAsync(new("2", "work", "<p>Work</p><img src=\"cid:logo\">", [logo]), default);
        await store.SaveSignatureAsync(new("1", "Short", "<p>M</p>", []), default);
        await store.SaveSignatureAsync(new("3", "Arabic", "<p dir=\"rtl\">ميرا صالح</p>", []), default);
        suite.Equal("Arabic,Short,work", string.Join(",", (await store.SignaturesAsync(default)).Select(s => s.Name)), "Signatures are ordered by name, whatever the case");
        suite.Check((await store.ReadAsync((await store.SignaturesAsync(default))[2].Images[0], default)).SequenceEqual(new byte[] { 8, 8 }), "A signature keeps its image bytes");
        await store.SaveSignatureAsync(new("1", "Zed", "<p>Edited</p>", []), default);
        var edited = await store.SignaturesAsync(default);
        suite.Check(edited.Count == 3 && edited[2] is { Id: "1", Html: "<p>Edited</p>" }, "Editing replaces and reorders");
        await store.DeleteSignatureAsync("3", default);
        suite.Equal("2,1", string.Join(",", (await store.SignaturesAsync(default)).Select(s => s.Id)), "Deleting removes exactly one");
        suite.Equal(MailError.Invalid, (await Fails(() => store.SaveSignatureAsync(new("4", " ", "", []), default)))?.Error, "A signature needs a name");
    }

    static async Task CrashesAsync(Suite suite)
    {
        var folder = suite.Folder("killed");
        var random = new Random(26);
        int reported = 0, rounds = 6;
        bool kept = true, whole = true;
        for (int round = 0; round < rounds; round++)
        {
            int goal = reported + 3 + random.Next(6);
            var lines = await OutgoingCrashChild.RunAndKillAsync("save", folder, suite.Folder("scratch"), l => l == "SAVED " + goal, TimeSpan.FromMilliseconds(random.Next(12)));
            reported = lines.Where(l => l.StartsWith("SAVED ")).Select(l => int.Parse(l[6..])).DefaultIfEmpty(-1).Max();
            using var store = new DraftStore(folder, TimeProvider.System);
            var draft = (await store.AllAsync(default)).Single();
            kept &= reported >= goal && draft.Revision >= reported && draft.Revision <= reported + 1;
            whole &= draft.Html == OutgoingCrashChild.Html(draft.Revision) && (await store.ReadAsync(draft.Attachments.Single(), default)).SequenceEqual(OutgoingCrashChild.File(draft.Revision));
            reported = draft.Revision;
        }
        suite.Check(kept, $"Killing the process {rounds} times mid-save never loses a reported save");
        suite.Check(whole, "What is found afterwards is always one complete revision with its file");
        suite.Metric("revisions written by killed processes", reported.ToString());

        // A torn write at every kind of place in the log: the last commit may go, never the one before it.
        var live = suite.Folder("torn");
        using var writer = new DraftStore(live, TimeProvider.System);
        var one = await writer.SaveAsync(NewDraft() with { Html = OutgoingCrashChild.Html(1) }, default);
        long complete = new FileInfo(Path.Combine(live, "drafts.db-wal")).Length;
        await writer.SaveAsync(one with { Html = OutgoingCrashChild.Html(2) }, default);
        var image = Snapshot(live, suite.Folder("image"));
        long end = new FileInfo(Path.Combine(image, "drafts.db-wal")).Length;
        var found = new List<int>();
        bool sound = end > complete;
        foreach (var cut in new[] { end, end - 1, end - 5000, complete + 100, complete })
        {
            var torn = Snapshot(image, suite.Folder("cut"));
            using (var wal = File.OpenWrite(Path.Combine(torn, "drafts.db-wal"))) wal.SetLength(cut);
            using var store = new DraftStore(torn, TimeProvider.System);
            var draft = (await store.GetAsync(one.Id, default))!;
            sound &= draft.Html == OutgoingCrashChild.Html(draft.Revision);
            found.Add(draft.Revision);
        }
        suite.Check(sound && found is [2, 1, 1, 1, 1], "A log torn at any point opens at the last complete save", string.Join(",", found));
    }
}
