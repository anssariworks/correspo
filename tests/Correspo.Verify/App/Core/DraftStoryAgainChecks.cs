using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Shell;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Two stories about drafts that other checks leave out: what the phone did while Correspo was closed, and Ctrl+Z after a draft was thrown away, in the fields above the text.</summary>
sealed class DraftStoryAgainChecks : IChecks
{
    public string Area => "Drafts after a new start";
    public int Minimum => 11;
    public int Order => 20;

    public async Task RunAsync(Suite s)
    {
        int errors = World.Unhandled.Count; string profile; Guid ahead, same; const string first = "Tickets for the ferry", second = "Tickets for the train";
        StoredItem[] There(World w, string me, string subject, FolderKind kind = FolderKind.Drafts) => [.. w.Service.Inspect(me).Where(i => i.Folder.Kind == kind && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == subject)];
        await using (var w = await World.OpenAsync(s, "new-start", prefs: p => (p.Theme, p.DraftsInMailbox) = ("Light", true)))
        {
            await w.IndexedAsync(); profile = w.Profile; var main = w.Main; var work = w.Desk.Work; string me = work.Primary!.Id; (work.Online.Quiet, work.Online.Soon) = (TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(100));
            var v = await main.WriteAsync(second); same = v.Id; await World.UntilAsync(() => There(w, me, second).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(600); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == same));
            v = await main.WriteAsync(first); ahead = v.Id; await World.UntilAsync(() => There(w, me, first).Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(600); work.Online.Quiet = TimeSpan.FromMinutes(20); await v.Editor.TypeAsync("Only on this PC. "); await v.SaveAsync(); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == ahead)); await World.SettleAsync(300);
        }
        // Correspo is closed. The phone sends both, and takes them out of Drafts.
        static async Task PhoneAsync(ControlledService service, string me, StoredItem one)
        {
            await using var phone = service.Connect(me); var m = MimeMessage.Load(new MemoryStream(one.Mime));
            await phone.SubmitAsync(new(me, Guid.NewGuid().ToString("N"), new("", me), [.. m.To.Mailboxes.Select(p => new MailAddress(p.Name ?? "", p.Address))], [], [], GraphMail.World.Bytes(m), m.MessageId ?? ""), default); await phone.ApplyAsync(new MailChange.Purge([one.Key]), default);
        }
        int before = 0;
        await using (var w = await World.OpenAsync(s, "new-start", profile, prepare: service => Task.Run(async () =>
        {
            string me = Mail.Sam; foreach (string subject in new[] { first, second }) foreach (var one in service.Inspect(me).Where(i => i.Folder.Kind == FolderKind.Drafts && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == subject).ToList()) { await PhoneAsync(service, me, one); before++; }
        }).GetAwaiter().GetResult(),
            // A second after the start Correspo finds out by itself, and puts away what the phone sent. A slow PC is no quicker than that, so here it waits until the draft was opened.
            opened: work => work.Online.Soon = TimeSpan.FromMinutes(20)))
        {
            s.Equal(2, before, "The phone has sent both drafts while Correspo was closed"); var main = w.Main; string me = w.Desk.Work.Primary!.Id; int Got(string subject) => w.Received(Mail.Dana, subject).Count;
            // At once after the start, before anything else is looked at.
            await w.Desk.OpenDraftAsync(ahead); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == ahead, "the draft", 20); List<string> asked = []; Dialog.Answer = (title, _) => { asked.Add(title); return 0; };
            try { World.Click(main.Compose!.SendButton); await World.SoonAsync(() => asked.Count > 0 || Got(first) > 1, 10); await World.SettleAsync(1200); } finally { Dialog.Answer = null; }
            s.Check(asked is ["Already sent from another device"] && Got(first) == 1, "Send right after the start asks first, although nobody told Correspo", $"asked «{string.Join("; ", asked)}», Dana has it {Got(first)} times, {w.State(ahead)}");
            s.Check(main.Drafts.Any(d => d.Id == ahead) && (await main.Compose!.Editor.HtmlAsync()).Contains("Only on this PC.", StringComparison.Ordinal), "and my words are still in the draft"); s.Equal(1, There(w, me, first, FolderKind.Sent).Length, "The email the phone sent stays in Sent Items");
            w.Desk.Work.Online.Soon = TimeSpan.FromSeconds(1); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == ahead)); await w.IndexedAsync(); await w.Desk.Work.Mailbox.SyncAsync(default); bool gone = await World.SoonAsync(() => w.Desk.Work.Drafts.GetAsync(same, default).GetAwaiter().GetResult() == null, 30);
            s.Check(gone && Got(second) == 1 && There(w, me, second).Length == 0, "The one with nothing new in it leaves this PC by itself, and no copy comes back", $"{(gone ? "gone" : "still here")}, Dana has it {Got(second)} times, {There(w, me, second).Length} in Drafts there");
            await w.Desk.DiscardAsync(ahead); await World.SettleAsync(400); await MomentAsync(s, w); await UndoAsync(s, w);
        }
        s.Equal(errors, World.Unhandled.Count, "no unhandled errors after a new start");
    }

    /// <summary>Send is pressed in the very moment in which Correspo hears that the copy in the mailbox is gone. Both ask the mailbox, and a slow line makes that moment long.</summary>
    static async Task MomentAsync(Suite s, World w)
    {
        var main = w.Main; var work = w.Desk.Work; string me = work.Primary!.Id; await using var phone = w.Service.Connect(me); var said = new List<string>();
        foreach (int wait in new[] { 0, 250, 500, 750, 1000, 1300 })
        {
            string subject = $"Ferry at {wait}"; (work.Online.Quiet, work.Online.Soon) = (TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(50)); StoredItem[] Lying() => [.. w.Service.Inspect(me).Where(i => i.Folder.Kind == FolderKind.Drafts && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == subject)];
            var v = await main.WriteAsync(subject); var id = v.Id; await World.UntilAsync(() => Lying().Length == 1, "its copy in the mailbox", 20); await World.SettleAsync(500); work.Online.Quiet = TimeSpan.FromMinutes(20); await v.Editor.TypeAsync("Only on this PC. "); await v.SaveAsync();
            await phone.ApplyAsync(new MailChange.Purge([Lying().Single().Key]), default); w.Service.Faults.Latency = TimeSpan.FromMilliseconds(400);
            try { var sync = work.Mailbox.SyncAsync(default); await Task.Delay(wait); var fate = await work.Online.FateAsync(id, TimeSpan.FromSeconds(8)); await sync; if (fate == DraftFate.Here) said.Add($"asked {wait} ms after"); } finally { w.Service.Faults.Latency = TimeSpan.Zero; }
            await World.SettleAsync(700); await w.Desk.DiscardAsync(id); await World.SettleAsync(300);
        }
        s.Check(said.Count == 0, "Asked while Correspo itself is just finding out that the copy is gone, the answer is never “it is still a draft there”", string.Join("; ", said));
    }

    /// <summary>"does ctrl+z undo a draft delete?" It does from the list. With the keyboard in the next draft it only means what is written there, which the owner decided on 29 December 2026.</summary>
    static async Task UndoAsync(Suite s, World w)
    {
        var main = w.Main; w.Desk.Work.Online.Quiet = TimeSpan.FromMinutes(20); const string thrown = "Thrown away";
        async Task WriteAsync(string subject) { var v = await main.WriteAsync(subject); await v.SaveAsync(); await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == v.Id)); }
        await WriteAsync("The next draft"); await Task.Delay(30); await WriteAsync(thrown); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); bool There() => main.Rows.Any(r => r.Header.Subject == thrown); await World.UntilAsync(There, "the drafts"); main.Activate();
        async Task<ComposeView> ThrowAsync() { main.List.UnselectAll(); main.List.SelectedItem = main.Rows.First(r => r.Header.Subject == thrown); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.SubjectBox.Text == thrown, "the draft"); World.Click(World.ById<Button>(main.Compose!, "Compose.Discard")); await World.UntilAsync(() => !There() && main.Compose is { Ready: true } n && n.SubjectBox.Text != thrown, "the next draft to open"); await World.SettleAsync(300); return main.Compose!; }
        async Task<(bool Took, bool Back)> PressAsync() { bool took = main.Press(Key.Z, ModifierKeys.Control, MainWindow.PressFrom.Editor); return (took, await World.SoonAsync(There, took ? 4 : 0.6)); }

        var next = await ThrowAsync(); string subject = next.SubjectBox.Text; next.SubjectBox.Focus(); await World.SettleAsync(150); bool at = ReferenceEquals(Keyboard.FocusedElement, next.SubjectBox); s.Check(at, "the keyboard is in the subject of the next draft", $"{Keyboard.FocusedElement}"); var did = await PressAsync();
        s.Check(did == (false, false) && next.SubjectBox.Text == subject, "Ctrl+Z in the subject of the next draft brings nothing back from elsewhere and leaves that subject alone", $"{did}, “{next.SubjectBox.Text}”, can undo {next.SubjectBox.CanUndo}"); await BackAsync();
        next = await ThrowAsync(); next.To.Input.Focus(); await World.SettleAsync(150); did = await PressAsync(); s.Check(did == (false, false) && next.To.People.Count == 1, "in the addresses as well, and nobody drops out of them", $"{did}, {next.To.People.Count} people"); await BackAsync();
        next = await ThrowAsync(); next.SubjectBox.Focus(); await World.SettleAsync(100); await CalendarKit.TypeAsync(next.SubjectBox, "New words"); did = await PressAsync(); s.Check(did == (false, false) && next.SubjectBox.CanUndo, "once something is written in the subject, the key belongs to that field", $"{did}, “{next.SubjectBox.Text}”"); next.SubjectBox.Undo(); await World.SettleAsync(200); await BackAsync();
        foreach (var d in main.Drafts.ToList()) await main.CloseDraftAsync(d);
        async Task BackAsync() { if (!There()) { World.Click(main.CommandButton(MailCommand.Undo)); await World.SoonAsync(There); } await World.SettleAsync(400); }
    }
}
