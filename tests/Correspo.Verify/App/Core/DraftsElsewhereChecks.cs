using System.IO;
using System.Windows.Controls;
using Correspo.Controlled;
using Correspo.Shell;
using MimeKit;

namespace Correspo.Verify;

/// <summary>What another device did with a draft stays with the draft until its writer has read it, every way of sending asks about it first, and a file that never arrived isn't forgotten by closing the draft.</summary>
sealed class DraftsElsewhereChecks : IChecks
{
    public string Area => "Drafts that went elsewhere";
    public int Minimum => 23;
    public int Order => 19;

    public async Task RunAsync(Suite s)
    {
        string profile; Guid board;
        await using (var w = await World.OpenAsync(s, "went-elsewhere", prefs: p => (p.Theme, p.DraftsInMailbox) = ("Light", true)))
        {
            await w.IndexedAsync(); profile = w.Profile; var main = w.Main; var work = w.Desk.Work; TimeSpan quick = TimeSpan.FromMilliseconds(400), never = TimeSpan.FromMinutes(20); (work.Online.Quiet, work.Online.Soon) = (quick, TimeSpan.FromMilliseconds(100));
            string me = work.Primary!.Id; await using var phone = w.Service.Connect(me); var folder = (IDraftFolder)phone;
            StoredItem[] There(string subject, FolderKind kind = FolderKind.Drafts) => [.. w.Service.Inspect(me).Where(i => i.Folder.Kind == kind && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == subject)];
            async Task PhoneSendsAsync(string subject)
            {
                var one = There(subject).Single(); var m = MimeMessage.Load(new MemoryStream(one.Mime)); MailAddress[] to = [.. m.To.Mailboxes.Select(p => new MailAddress(p.Name ?? "", p.Address))];
                await phone.SubmitAsync(new(me, Guid.NewGuid().ToString("N"), new("", me), to, [], [], GraphMail.World.Bytes(m), m.MessageId ?? ""), default); await phone.ApplyAsync(new MailChange.Purge([one.Key]), default);
            }
            // Written, in the mailbox, and then with words that are only here.
            async Task<ComposeView> AheadAsync(string subject)
            {
                work.Online.Quiet = quick; var v = await main.WriteAsync(subject); await World.UntilAsync(() => There(subject).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(600);
                work.Online.Quiet = never; await v.Editor.TypeAsync("Only on this PC. "); await v.SaveAsync(); return v;
            }
            async Task<ComposeView> AgainAsync(Guid id) { foreach (var d in main.Drafts.ToList()) await main.CloseDraftAsync(d); await World.SettleAsync(500); await w.Desk.OpenDraftAsync(id); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == id, "the draft", 20); await World.SettleAsync(300); return main.Compose!; }
            // The store is asked. What is only being written is never in the outbox, so nothing can be read from its absence there.
            async Task<Draft?> SoonGoneAsync(Guid id) { for (int i = 0; i < 100; i++) { if (await work.Drafts.GetAsync(id, default) == null) return null; await World.SettleAsync(100); } return await work.Drafts.GetAsync(id, default); }
            async Task HearAsync(ComposeView v, string words) { await work.Mailbox.SyncAsync(default); await World.SoonAsync(() => Writing.Words(v.Bars).Contains(words, StringComparison.Ordinal), 15); }
            async Task CloseBarAsync(ComposeView v) { World.Click(World.All<Button>(v.Bars).First(b => b.IsVisible && Writing.Words(b) == "Close")); await World.SettleAsync(300); }
            async Task<List<(string Title, string[] Options)>> PressAsync(Action press, int answer)
            {
                List<(string, string[])> asked = []; Dialog.Answer = (title, options) => { asked.Add((title, options)); return asked.Count == 1 ? answer : 0; };
                try { press(); await World.SoonAsync(() => asked.Count > 0, 8); await World.SettleAsync(1200); return asked; } finally { Dialog.Answer = null; }
            }
            int Got(string subject) => w.Received(Mail.Dana, subject).Count;

            // ---- Sent from the phone while words here are unsent ----
            const string sent = "Agenda for the board"; var v = await AheadAsync(sent); board = v.Id; await PhoneSendsAsync(sent); await HearAsync(v, "was sent from another device");
            s.Check(Writing.Words(v.Bars).Contains("This email was sent from another device. What you see here is still a draft.", StringComparison.Ordinal), "sent from the phone, the open draft says so itself", Writing.Words(v.Bars)); await Writing.BothAsync(s, w, main, "sent-elsewhere");
            await Task.Delay(9500); s.Check(Writing.Words(v.Bars).Contains("was sent from another device", StringComparison.Ordinal), "and goes on saying so, longer than a line at the bottom does");
            v = await AgainAsync(board); s.Check(Writing.Words(v.Bars).Contains("was sent from another device", StringComparison.Ordinal) && (await v.Editor.HtmlAsync()).Contains("Only on this PC."), "closed and opened again, it still says so, and has the words that were only here", Writing.Words(v.Bars));
            await CloseBarAsync(v); v = await AgainAsync(board); s.Check(!Writing.Words(v.Bars).Contains("another device", StringComparison.Ordinal), "clicked away, it isn't said again", Writing.Words(v.Bars));
            var asked = await PressAsync(() => World.Click(v.SendButton), 0);
            s.Check(asked is [("Already sent from another device", ["Don't send", "Send it again"])] && Got(sent) == 1, "Send still asks first, and Enter means that it isn't sent", $"{string.Join("; ", asked.Select(a => $"{a.Title} [{string.Join(" / ", a.Options)}]"))}, Dana has it {Got(sent)} times");

            // ---- Changed in two places ----
            const string both = "Minutes of the hall"; v = await AheadAsync(both); var id = v.Id; var key = There(both).Single().Key;
            var other = new MimeMessage { Subject = both, MessageId = Guid.NewGuid().ToString("N") + "@phone.example", Date = w.Clock.GetUtcNow(), Body = new TextPart("html") { Text = "<p>Words from the phone</p>" } }; other.From.Add(new MailboxAddress("Me", me)); other.To.Add(new MailboxAddress("Dana", Mail.Dana));
            await folder.PutDraftAsync(new(me, Guid.NewGuid().ToString("N"), new("Me", me), [], [], [], GraphMail.World.Bytes(other), ""), key.Id, default); await work.Mailbox.SyncAsync(default); work.Online.Quiet = quick; await v.Editor.TypeAsync("And more. "); await v.SaveAsync(); await HearAsync(v, "also changed on another device");
            s.Check(Writing.Words(v.Bars).Contains("The other one is in Deleted Items.", StringComparison.Ordinal) && There(both, FolderKind.Deleted).Length == 1, "changed in two places, the draft says where the other version is, and it is there", $"{Writing.Words(v.Bars)}; {There(both, FolderKind.Deleted).Length} in Deleted Items"); await Writing.BothAsync(s, w, main, "both-changed");
            v = await AgainAsync(id); s.Check(Writing.Words(v.Bars).Contains("also changed on another device", StringComparison.Ordinal), "opened later, it still says so", Writing.Words(v.Bars)); await CloseBarAsync(v);
            asked = await PressAsync(() => World.Click(v.SendButton), 0); s.Check(asked.Count == 0 && await World.SoonAsync(() => Got(both) == 1, 20), "and it is sent without a question, because it went nowhere else", $"{asked.Count} questions, {Got(both)} delivered");

            // ---- Nowhere any more ----
            const string gone = "Seats for the choir"; v = await AheadAsync(gone); id = v.Id; await phone.ApplyAsync(new MailChange.Purge([There(gone).Single().Key]), default); await HearAsync(v, "no longer in your mailbox");
            s.Check(Writing.Words(v.Bars).Contains("It may have been sent from another device.", StringComparison.Ordinal), "a draft that is nowhere in the mailbox any more says that it may have been sent", Writing.Words(v.Bars));
            asked = await PressAsync(() => World.Click(v.SendButton), 0); s.Check(asked is [("No longer in your mailbox", ["Don't send", "Send it all the same"])] && Got(gone) == 0, "and sending it asks first", string.Join("; ", asked.Select(a => a.Title)));
            asked = await PressAsync(() => World.Click(v.SendButton), 1); s.Check(asked.Count == 1 && await World.SoonAsync(() => Got(gone) == 1, 20) && main.Drafts.All(d => d.Id != id), "sent all the same, it arrives once and closes", $"{asked.Count} questions, {Got(gone)} delivered");

            // ---- Try again ----
            const string again = "Keys for Monday"; work.Online.Quiet = quick; v = await main.WriteAsync(again); id = v.Id; await World.UntilAsync(() => There(again).Length == 1, "its copy in the mailbox", 20); w.Service.Faults.RejectNext("The mail service refused this message."); World.Click(v.SendButton);
            await World.UntilAsync(() => w.State(id) == DraftState.Failed && main.Drafts.All(d => d.Id != id), "the refusal", 20); await World.UntilAsync(() => There(again).Length == 1, "its copy in the mailbox again", 20); await PhoneSendsAsync(again);
            Button Retry() => World.All<Button>(main).First(b => b.IsVisible && Writing.Words(b) == "Try again"); asked = await PressAsync(() => World.Click(Retry()), 0);
            s.Check(asked is [("Already sent from another device", _)] && Got(again) == 1, "Try again asks as well, when the phone has sent it in the meantime", $"{string.Join("; ", asked.Select(a => a.Title))}, Dana has it {Got(again)} times"); await w.Desk.DiscardAsync(id); await World.SettleAsync(300);

            // Heard of only while it waits its few seconds after Send.
            const string late = "Lamps for the stage"; v = await main.WriteAsync(late); id = v.Id; await World.UntilAsync(() => There(late).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(500); work.Online.Quiet = never; var stored = (await work.Drafts.GetAsync(id, default))!;
            await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == id)); await PhoneSendsAsync(late); await work.Outbox.QueueAsync(id, TimeSpan.Zero, default); await World.UntilAsync(() => w.State(id) == DraftState.Failed, "the end of it", 20);
            work.Online.Quiet = quick; await work.Mailbox.SyncAsync(default); await World.SettleAsync(1500); string bar = Writing.Words(main);
            s.Check(Got(late) == 1 && w.State(id) == DraftState.Failed && bar.Contains("was not sent from here as well", StringComparison.Ordinal) && There(late).Length == 0, "sent from the phone in the seconds before it leaves here, it is held back, says why, and stays until its writer decides", $"Dana has it {Got(late)} times, {w.State(id)}, {There(late).Length} in Drafts there"); await w.Desk.DiscardAsync(id); await World.SettleAsync(300);

            // ---- Nothing new here ----
            const string open = "Bread for Sunday"; List<string> told = []; void Hears(Notice n) { lock (told) told.Add(n.Text); } w.Desk.Noticed += Hears;
            v = await main.WriteAsync(open); id = v.Id; await World.UntilAsync(() => There(open).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(800); await PhoneSendsAsync(open); await HearAsync(v, "was sent from another device");
            s.Check(Writing.Words(v.Bars).Contains("Unless you write something new here, it goes from this PC too when you close it.", StringComparison.Ordinal), "a draft with nothing new in it says that it goes when it is closed", Writing.Words(v.Bars)); await World.ShotAsync(main, Path.Combine(s.Evidence, "goes-when-closed.png"));
            await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == id)); Draft? now = await SoonGoneAsync(id); await World.SettleAsync(500); lock (told) s.Check(now == null && told.All(t => !t.Contains("kept in Drafts", StringComparison.Ordinal)) && There(open).Length == 0, "closed, it goes, and nobody says that it was kept", $"{now?.State}; {string.Join(" / ", told)}");
            const string more = "Bread for Monday"; lock (told) told.Clear();
            v = await main.WriteAsync(more); id = v.Id; await World.UntilAsync(() => There(more).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(800); await PhoneSendsAsync(more); await HearAsync(v, "was sent from another device");
            await v.Editor.TypeAsync("And butter. "); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == id)); await World.SettleAsync(2500); now = await work.Drafts.GetAsync(id, default); lock (told) s.Check(now is { State: DraftState.Editing } && now.Html.Contains("And butter.", StringComparison.Ordinal) && told.Any(t => t.Contains("kept in Drafts", StringComparison.Ordinal)), "with something new in it, it stays with the new words, and that is said", $"{now?.State}; {now?.Html}; {string.Join(" / ", told)}");
            v = await AgainAsync(id); asked = await PressAsync(() => World.Click(v.SendButton), 0); s.Check(asked is [("Already sent from another device", _)] && Got(more) == 1, "and sending that one asks first as well", string.Join("; ", asked.Select(a => a.Title))); w.Desk.Noticed -= Hears; await w.Desk.DiscardAsync(id); await World.SettleAsync(300);

            // ---- A file that never arrived ----
            work.Online.Quiet = quick; v = await main.WriteAsync("With the plan"); id = v.Id; await v.AttachAsync([Path.Combine(s.Folder("missing"), "Plan of the hall.pdf")]); await World.SettleAsync(300); string Files(ComposeView c) => Writing.Words(World.ById<Border>(c, "Compose.Enclosed"));
            s.Check(Files(v).Contains("Could not attach Plan of the hall.pdf", StringComparison.Ordinal), "a file that can't be read is said beside the files", Files(v));
            v = await AgainAsync(id); s.Check(Files(v).Contains("Plan of the hall.pdf was chosen for this email and is not in it.", StringComparison.Ordinal), "closed and opened again, the draft still knows that it is missing", Files(v)); await World.ShotAsync(main, Path.Combine(s.Evidence, "file still missing.png"));
            asked = await PressAsync(() => World.Click(v.SendButton), 0); s.Check(asked is [("A file is missing", _)] && Got("With the plan") == 0, "and Send asks about it", string.Join("; ", asked.Select(a => a.Title)));
            World.Click(World.All<Button>(World.ById<Border>(v, "Compose.Enclosed")).First(b => b.IsVisible && Writing.Words(b) == "Leave it out")); await World.SettleAsync(300); v = await AgainAsync(id); s.Equal("", Files(v), "left out on purpose, it isn't mentioned again"); await w.Desk.DiscardAsync(id); await World.SettleAsync(300);

            foreach (var d in main.Drafts.ToList()) await main.CloseDraftAsync(d);
        }
        await using (var w = await World.OpenAsync(s, "went-elsewhere", profile))
        {
            await w.IndexedAsync(); await w.Desk.OpenDraftAsync(board); await World.UntilAsync(() => w.Main.Compose is { Ready: true } c && c.Id == board, "the draft after a new start", 20); await World.SettleAsync(300); var v = w.Main.Compose!; List<string> asked = [];
            Dialog.Answer = (title, _) => { asked.Add(title); return 0; }; try { World.Click(v.SendButton); await World.SoonAsync(() => asked.Count > 0, 8); await World.SettleAsync(500); } finally { Dialog.Answer = null; }
            s.Check(asked is ["Already sent from another device"], "after Correspo was closed and started again, Send still knows that the phone has sent it", string.Join("; ", asked));
        }
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with drafts that went elsewhere");
    }
}
