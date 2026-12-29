using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Correspo.Controlled;
using Correspo.Shell;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Drafts that were begun on another device, in the window itself.</summary>
sealed class OnlineDraftWindow : IChecks
{
    public string Area => "Drafts from elsewhere";
    public int Minimum => 20;

    public async Task RunAsync(Suite s)
    {
        string profile;
        await using (var w = await World.OpenAsync(s, "drafts-elsewhere", prefs: p => (p.Theme, p.DraftsInMailbox) = ("Light", true)))
        {
            await w.IndexedAsync(); profile = w.Profile; var main = w.Main; var work = w.Desk.Work; (work.Online.Quiet, work.Online.Soon) = (TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(100));
            string me = work.Primary!.Id; var phone = w.Service.Connect(me); var folder = (IDraftFolder)phone;
            StoredItem[] There() => [.. w.Service.Inspect(me).Where(i => i.Folder.Kind == FolderKind.Drafts)];
            string Text(StoredItem i) => MimeMessage.Load(new MemoryStream(i.Mime)) is var m && m.HtmlBody is { } html ? System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", "").Trim() : m.TextBody ?? "";
            Submission Pack(string subject, string html, string bcc = "")
            {
                var m = new MimeMessage { Subject = subject, MessageId = Guid.NewGuid().ToString("N") + "@phone.example", Date = w.Clock.GetUtcNow(), Body = new TextPart("html") { Text = html } }; m.From.Add(new MailboxAddress("Me", me)); m.To.Add(new MailboxAddress("Dana", Mail.Dana));
                return new(me, Guid.NewGuid().ToString("N"), new("Me", me), [], [], bcc.Length > 0 ? [new("", bcc)] : [], GraphMail.World.Bytes(m), "");
            }
            int Count() => World.All<TextBlock>(World.ById<ButtonBase>(main, "Go.Drafts")).Select(t => int.TryParse(t.Text, out int n) ? n : 0).Max();
            await World.SettleAsync(400); int before = Count(), begun = There().Length;
            await folder.PutDraftAsync(Pack("Begun on the phone", "<p>Words from the phone</p>", "quiet@north.example"), null, default); await work.Mailbox.SyncAsync(default);
            await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Begun on the phone"), "the draft from the phone");
            s.Check(await World.SoonAsync(() => Count() == before + 1), "a draft from another device counts among the drafts", $"{before}, then {Count()}");

            MessageItem Row() => main.Row(h => h.Subject == "Begun on the phone", "the draft");
            var menu = main.Row(h => h.Subject == "Begun on the phone", "the draft"); s.Check(w.Desk.Writable(menu.Row), "it can be written on");
            await World.SettleAsync(400); s.Check(main.Drafts.Count == 0 && (await work.Drafts.AllAsync(default)).All(d => d.Subject != "Begun on the phone"), "standing first in the list, it is only shown and not taken over"); await World.ShotAsync(main, Path.Combine(s.Evidence, "shown.png"));
            main.List.UnselectAll(); main.List.SelectedItem = Row(); var v = await main.ComposerAsync(); await World.SettleAsync(300);
            s.Check(v.SubjectBox.Text == "Begun on the phone" && (await v.Editor.HtmlAsync()).Contains("Words from the phone") && v.To.People is [{ Address: Mail.Dana }] && v.Bcc.People is [{ Address: "quiet@north.example" }], "choosing it opens it for writing, with everybody it goes to", $"{v.SubjectBox.Text}, {v.To.People.Count} to, {v.Bcc.People.Count} bcc");
            s.Check(v.Bcc.IsVisible, "its hidden recipient is shown"); await World.ShotAsync(main, Path.Combine(s.Evidence, "adopted.png"));
            s.Check(await World.SoonAsync(() => main.Rows.Count(r => r.Header.Subject == "Begun on the phone") == 1 && Row().Key.IsLocalDraft && Count() == before + 1), "it is still one draft in the list and in the count", $"{main.Rows.Count(r => r.Header.Subject == "Begun on the phone")} rows, count {Count()}");

            s.Check(main.List.SelectedItem is MessageItem { Key.IsLocalDraft: true } chosen && chosen == Row(), "and stays highlighted there");
            // Only looked at. This is where a draft could be lost.
            await main.CloseDraftAsync(main.Drafts.Single()); await World.SettleAsync(900); await work.Mailbox.SyncAsync(default); await World.SettleAsync(400);
            s.Check(There().Length == begun + 1 && w.Service.Inspect(me).Count(i => i.Folder.Kind == FolderKind.Deleted && MimeMessage.Load(new MemoryStream(i.Mime)).Subject == "Begun on the phone") == 0 && main.Rows.Count(r => r.Header.Subject == "Begun on the phone") == 1, "closed without a word written, it is still there in both places", $"{There().Length - begun} there, {main.Rows.Count(r => r.Header.Subject == "Begun on the phone")} rows");
            string untouched = Text(There().Single(i => Text(i).Contains("from the phone"))); s.Equal("Words from the phone", untouched, "and its words are as they were");

            main.List.UnselectAll(); await World.SettleAsync(200); main.List.SelectedItem = Row(); v = await main.ComposerAsync(); await v.Editor.TypeAsync("And from the desk. ");
            await World.UntilAsync(() => There().Any(i => Text(i).Contains("And from the desk.")), "the words from the desk", 20); s.Equal(begun + 1, There().Length, "what is written here reaches the mailbox by itself, into the same draft");
            var saved = World.ById<TextBlock>(v, "Compose.Saved"); s.Check(saved.Text.StartsWith("Saved", StringComparison.Ordinal) && saved.ToolTip as string is null or { Length: < 20 }, "saved as ever, without a word about it", saved.ToolTip as string);

            // Changed on the phone while it is open here.
            var key = There().Single(i => Text(i).Contains("And from the desk.")).Key; var next = Pack("Begun on the phone", "<p>The phone again</p>"); await folder.PutDraftAsync(next, key.Id, default); await work.Mailbox.SyncAsync(default); await World.SettleAsync(900);
            s.Check((await v.Editor.HtmlAsync()).Contains("And from the desk."), "it doesn't change under the hands of its writer"); await main.CloseDraftAsync(main.Drafts.Single());
            await World.UntilAsync(() => work.Drafts.AllAsync(default).GetAwaiter().GetResult().Any(d => d.Html.Contains("The phone again")), "the other words after closing", 20); s.Equal(begun + 1, There().Length, "closed, it takes the newer words, and is still one draft");
            main.List.UnselectAll(); await World.SettleAsync(300); main.List.SelectedItem = Row(); v = await main.ComposerAsync(); await World.SettleAsync(300); s.Check((await v.Editor.HtmlAsync()).Contains("The phone again"), "and shows them");

            // Discarded here.
            World.Click(World.ById<Button>(v, "Compose.Discard")); await World.UntilAsync(() => There().Length == begun, "the draft to go there too", 20); s.Check(await World.SoonAsync(() => main.Rows.All(r => r.Header.Subject != "Begun on the phone") && Count() == before), "discarded here, it leaves the mailbox and the count", $"{Count()} of {before}; here {string.Join(" / ", (await work.Drafts.AllAsync(default)).Select(d => d.Subject + " " + d.State))}; listed {string.Join(" / ", (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Drafts, me), BoxFilter.All, default)).Rows.Select(r => r.Key + " " + r.Header.Subject))}");

            // Written here from the start, and closed with the window a moment later.
            v = await main.WriteAsync("Begun at the desk"); World.Click(World.ById<Button>(main, "Tab.Close")); await World.UntilAsync(() => There().Any(i => MimeMessage.Load(new MemoryStream(i.Mime)).Subject == "Begun at the desk"), "the new draft", 20);
            s.Check(true, "closing a draft takes it there at once"); work.Online.Quiet = TimeSpan.FromMinutes(5); v = await main.WriteAsync("Written in the last second"); phone = null!;

            // The switch.
            var p = await w.OpenPreferencesAsync("Writing"); var toggle = World.ById<ToggleButton>(p, "Writing.DraftsOnline"); s.Check(toggle.IsChecked == true, "Settings has a switch, and it shows that it was turned on"); World.ById<ToggleButton>(p, "Writing.DraftsOnline").Focus(); toggle.BringIntoView(new Rect(0, 0, 10, 200)); await World.SettleAsync(200); await World.ShotAsync(p, Path.Combine(s.Evidence, "setting.png")); await p.CloseAsync("Cancel");
        }
        await using (var w = await World.OpenAsync(s, "drafts-elsewhere", profile))
        {
            await w.IndexedAsync(); string me = w.Desk.Work.Primary!.Id; var subjects = w.Service.Inspect(me).Where(i => i.Folder.Kind == FolderKind.Drafts).Select(i => MimeMessage.Load(new MemoryStream(i.Mime)).Subject).ToArray();
            s.Check(subjects.Count(x => x == "Written in the last second") == 1, "closing Correspo takes the last words along", string.Join(", ", subjects));
            await w.Main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => w.Main.Rows.Any(r => r.Header.Subject == "Written in the last second"), "the drafts after a new start"); await World.SettleAsync(400);
            s.Check(w.Main.Rows.Count(r => r.Header.Subject == "Written in the last second") == 1 && w.Main.Rows.Count(r => r.Header.Subject == "Begun at the desk") == 1, "after a new start each is there once");
        }
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with drafts from elsewhere");
    }
}
