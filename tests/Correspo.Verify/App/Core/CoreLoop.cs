using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>What the checks need to drive mail the way a person does, and to read what recipients really hold.</summary>
static class Mail
{
    public const string Sam = "sam.haddad@northline.example", Reports = "reports@northline.example", Freelance = "sam@haddad.example";
    public const string Dana = "dana.whitfield@cove.example", Marcus = "marcus.oyelaran@cove.example", Tom = "tom.ellery@northline.example", Priya = "priya.raman@northline.example", Jonas = "jonas@weberstudio.example", Leen = "leen@qasim-translation.example";
    public const string Route = "Cove Energy | AR26 | Design route 03";

    public static MessageItem Row(this MainWindow main, Func<MessageHeader, bool> which, string what) => main.Rows.FirstOrDefault(r => which(r.Header)) ?? throw new InvalidOperationException("No row for " + what);
    /// <summary>Selects a row and waits until its own body is on screen.</summary>
    public static async Task OpenAsync(this MainWindow main, MessageItem item)
    {
        main.List.SelectedItem = item;
        await World.UntilAsync(() => main.Reader.Row?.Key == item.Key && main.Reader.Body.Shown == item.Key && main.Reader.IsVisible, "the body of " + item.Header.Subject);
    }
    public static async Task SubjectAsync(this MainWindow main, string search, string name)
    {
        main.SubjectQuery.Text = search;
        SubjectItem? Find(bool holds = false) => main.SubjectList.Items.Cast<SubjectItem>().FirstOrDefault(s => s.Folder.Name == name && s.Holds == holds);
        await World.UntilAsync(() => Find() != null || Find(true) != null, "a subject called " + name); if (Find() == null) main.Divide(Find(true)!); var folder = Find()!;
        main.SubjectList.SelectedItem = folder;
        // The title changes together with the rows. Until then the previous list is still on screen, and it can hold just as many.
        await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject && main.Place.Scope.Id == folder.Folder.Id && main.ListTitle == name && main.Rows.Count >= folder.Folder.Count && main.Reader.Row?.SubjectId == folder.Folder.Id, "the subject " + name);
    }
    /// <summary>The composer in the right pane, once its draft is loaded.</summary>
    public static async Task<ComposeView> ComposerAsync(this MainWindow main, ComposeView? not = null)
    {
        try { await World.UntilAsync(() => main.Compose is { Ready: true } c && c != not && c.Editor.CoreWebView2 != null, "the composer", 30); }
        catch (TimeoutException ex)
        {
            var now = main.Compose; throw new TimeoutException($"{ex.Message}: {(now == null ? "no draft is open" : now == not ? "still the one before" : $"draft ready {now.Ready}, page ready {now.Editor.Ready}, browser {now.Editor.CoreWebView2 != null}")}, {main.Drafts.Count} drafts, says “{main.StatusText}”, asked “{string.Join(" / ", Dialog.Asked)}”, {string.Join(" / ", World.Unhandled)}");
        }
        await World.SettleAsync(60);
        return main.Compose!;
    }
    public static async Task<string> ScriptAsync(this MailEditorView editor, string code) => JsonSerializer.Deserialize<string>(await editor.CoreWebView2!.ExecuteScriptAsync($"String({code})")) ?? "";
    /// <summary>Raises the browser's own paste event with this content. The system clipboard stays untouched.</summary>
    public static async Task PasteAsync(this MailEditorView editor, string html, string text, string expect)
    {
        await editor.CoreWebView2!.ExecuteScriptAsync($$"""
            (() => { const d = new DataTransfer(); d.setData('text/html', {{JsonSerializer.Serialize(html)}}); d.setData('text/plain', {{JsonSerializer.Serialize(text)}});
              const at = document.activeElement?.isContentEditable ? document.activeElement : document.querySelector('[contenteditable]');
              at.dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()
            """);
        var limit = DateTime.UtcNow.AddSeconds(8 * Suite.Patience);
        while (!(await editor.HtmlAsync()).Contains(expect, StringComparison.Ordinal)) { if (DateTime.UtcNow > limit) throw new TimeoutException("Paste did not arrive: " + expect); await Task.Delay(30); }
    }
    public static async Task TypeAsync(this MailEditorView editor, string text, bool goOn = false)
    {
        await editor.FocusAsync(!goOn);
        await editor.CoreWebView2!.ExecuteScriptAsync($"document.execCommand('insertText', false, {JsonSerializer.Serialize(text)})");
        await World.SettleAsync(60);
    }

    /// <summary>What one mailbox received since a moment, as parsed MIME. Sent copies don't count.</summary>
    public static List<(MimeMessage Mime, StoredView Item)> Received(this World w, string account, string subject) =>
        w.Service.Inspect(account).Where(i => i.Folder.Kind is not (FolderKind.Sent or FolderKind.Outbox or FolderKind.Drafts)).Select(i => (Parse(i.Mime), new StoredView(i.Key, i.Folder.Kind, i.Unread, i.Received)))
            .Where(m => m.Item1.Subject == subject).OrderBy(m => m.Item2.Received).ToList();
    public sealed record StoredView(MessageKey Key, FolderKind Folder, bool Unread, DateTimeOffset Received);
    public static MimeMessage Parse(byte[] mime) => MimeMessage.Load(new MemoryStream(mime));
    public static string[] Addresses(InternetAddressList list) => list.Mailboxes.Select(m => m.Address).Order().ToArray();
    public static byte[] Bytes(this MimeEntity part) { using var s = new MemoryStream(); ((MimePart)part).Content!.DecodeTo(s); return s.ToArray(); }
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

/// <summary>
/// The first demonstrable result in the brief, in one run: find a subject, open the right earlier email, reply to all with the purple control,
/// change the recipients, paste a formatted list, attach one of two similar files, leave, close, recover the draft, send it, and read what arrived.
/// </summary>
sealed class CoreLoop : IChecks
{
    public string Area => "Core loop";
    public int Minimum => 43;
    public int Order => 10;

    public async Task RunAsync(Suite suite)
    {
        var files = suite.Folder("files");
        string right = Path.Combine(files, "Cove_AR26_Route03_v4.pdf"), wrong = Path.Combine(files, "Cove_AR26_Route03_v4 (1).pdf");
        await File.WriteAllBytesAsync(right, Encoding.UTF8.GetBytes("%PDF-1.7 approved version 4\n" + new string('a', 40_000)));
        await File.WriteAllBytesAsync(wrong, Encoding.UTF8.GetBytes("%PDF-1.7 a later working copy\n" + new string('b', 40_000)));
        string profile; Guid id; string saved;
        // The very first start on a slow line: the window is there, and the mail service hasn't named the account yet.
        await using (var early = await World.OpenAsync(suite, "early", prepare: s => s.Faults.Latency = TimeSpan.FromSeconds(5)))
        {
            suite.Check(early.Desk.Work.Primary == null, "a mail service that is slow at the very first start doesn't keep the window waiting"); World.Click(early.Main.CommandButton(MailCommand.New));
            suite.Check(await World.SoonAsync(() => early.Main.Compose is { Ready: true }, 20), "New mail pressed then opens as soon as it is", early.Main.StatusText); early.Service.Faults.Latency = TimeSpan.Zero;
        }

        var w = await World.OpenAsync(suite, "core", prefs: p => { p.Theme = "Light"; });
        await using (w)
        {
            profile = w.Profile; var main = w.Main;
            await w.IndexedAsync();
            suite.Equal($"{Mail.Sam},{Mail.Reports},{Mail.Freelance}", string.Join(",", w.Desk.Work.Mailbox.Accounts.Select(a => a.Id)), "only my own three mailboxes are connected");
            suite.Check(await World.SoonAsync(() => main.Reader.Row != null && main.Reader.Body.Shown == main.Reader.Row.Key, 10), "a message is open at first start", $"row {main.Reader.Row != null}, shown {main.Reader.Body.Shown != null}");
            suite.Equal(main.Rows.First(r => !r.Header.Draft).Key, main.Reader.Row!.Key, "the newest message is the one that opens");

            // Find the subject and the approval, which is neither the newest nor the only reply to the proof.
            var before = main.Reader.Row.Key;
            main.SubjectQuery.Text = "design route"; await World.SettleAsync(80);
            suite.Equal(before, main.Reader.Row.Key, "typing in subject search leaves the open email alone");
            suite.Equal(ScopeKind.Latest, main.Place.Scope.Kind, "typing in subject search leaves the list alone");
            await main.SubjectAsync("route 03", Mail.Route);
            suite.Check(main.Rows.All(r => r.Row.SubjectName == Mail.Route), "the list holds only that correspondence");
            suite.Check(main.Rows.Select(r => r.Header.Date).SequenceEqual(main.Rows.Select(r => r.Header.Date).OrderDescending()), "newest first");
            var approval = main.Row(h => h.From.Address == Mail.Dana && h.Preview.Contains("approved", StringComparison.Ordinal), "Dana's approval");
            suite.Equal(Mail.Sam, approval.Key.Account, "a message held in two mailboxes opens as the copy addressed to me");
            await main.OpenAsync(approval);
            suite.Check((await main.Reader.Body.VisibleTextAsync()).Contains("approved", StringComparison.Ordinal), "the approval's own body is on screen");
            suite.Equal("Dana Whitfield", main.Reader.HeaderFrom, "the header names its sender");

            // Reply All from the reader's purple control.
            World.Click(World.ById<Button>(main.Reader, "Reader.ReplyAll"));
            var compose = await main.ComposerAsync();
            suite.Equal(Mail.Dana, string.Join(",", compose.To.People.Select(p => p.Address)), "Reply All goes to the sender of the approval");
            suite.Equal($"{Mail.Marcus},{Mail.Tom}", string.Join(",", compose.Cc.People.Select(p => p.Address).Order()), "and copies everyone else on it, but not me");
            suite.Equal(approval.Key, compose.Draft!.Source, "the draft remembers the exact email it answers");
            suite.Equal(Mail.Sam, compose.Draft.From.Address, "and replies from the address that received it");

            // Recipients: Tom leaves, Leen joins by typing her name.
            compose.Cc.Remove(compose.Cc.People.First(p => p.Address == Mail.Tom));
            compose.Cc.Input.Text = Mail.Leen; compose.Cc.Take(false); await compose.Cc.ResolveAsync();
            suite.Equal($"{Mail.Leen},{Mail.Marcus}", string.Join(",", compose.Cc.People.Select(p => p.Address).Order()), "recipients can be removed and added");

            await compose.Editor.TypeAsync("Thank you, Dana. Three things happen next:");
            await compose.Editor.PasteAsync("""
                <html><body><!--StartFragment--><ol style="margin-top:0"><li><b>Page 14</b> note corrected to 2026<ul><li>text only</li></ul></li><li>النسخة العربية</li><li style="color:#C00000">Print file to Halden</li></ol><script>alert(1)</script><!--EndFragment--></body></html>
                """, "Page 14 note corrected", "Print file to Halden");
            string html = await compose.Editor.HtmlAsync();
            suite.Check(html.Contains("<ol", StringComparison.OrdinalIgnoreCase) && html.Contains("<ul", StringComparison.OrdinalIgnoreCase), "the pasted list keeps its nesting");
            suite.Check(!html.Contains("alert(1)", StringComparison.Ordinal), "a script in pasted content is dropped");

            ComposeView.Picked = () => [right];
            try { World.Click(World.ById<Button>(compose, "Compose.Attach")); await World.UntilAsync(() => World.All<AttachmentStrip>(compose).Single().IsVisible, "the attachment"); }
            finally { ComposeView.Picked = null; }
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "core-compose-light.png"));

            // Leave for another email. The draft must be safe without any question.
            id = compose.Id;
            await main.OpenAsync(main.Row(h => h.From.Address == Mail.Jonas && !h.Draft, "Jonas"));
            await World.UntilAsync(() => !compose.Dirty, "the draft to be saved");
            suite.Check(main.Drafts.Any(d => d.Id == id), "the draft keeps its tab while another email is open");
            saved = (await w.Desk.Work.Drafts.GetAsync(id, default))!.Html;
            suite.Check(saved.Contains("Three things happen next", StringComparison.Ordinal) && saved.Contains("Print file to Halden", StringComparison.Ordinal), "leaving saves the text");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while writing");
        }

        // The same mailbox after a restart.
        w = await World.OpenAsync(suite, "core", profile, p => { p.Theme = "Dark"; p.StartWith = StartWith.LastPlace; });
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync();
            suite.Check(main.Drafts.Any(d => d.Id == id), "the draft is back after a restart");
            suite.Equal(ScopeKind.Subject, main.Place.Scope.Kind, "and so is the subject I was in");
            World.Click(main.Drafts.First(d => d.Id == id).Tab);
            var compose = await main.ComposerAsync();
            string html = await compose.Editor.HtmlAsync();
            suite.Check(html.Contains("Three things happen next", StringComparison.Ordinal) && html.Contains("Print file to Halden", StringComparison.Ordinal), "with its text and list");
            suite.Equal("Cove_AR26_Route03_v4.pdf", string.Join(",", compose.Draft!.Attachments.Where(a => !a.Inline).Select(a => a.Name)), "and the file I picked");
            suite.Equal($"{Mail.Leen},{Mail.Marcus}", string.Join(",", compose.Cc.People.Select(p => p.Address).Order()), "and the recipients I chose");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "core-compose-dark.png"));

            World.Click(compose.SendButton);
            await World.UntilAsync(() => w.Received(Mail.Dana, "RE: " + Mail.Route).Count > 0, "delivery to Dana", 20);
            await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the draft tab to close");

            var dana = w.Received(Mail.Dana, "RE: " + Mail.Route).Last().Mime;
            suite.Equal(Mail.Dana, string.Join(",", Mail.Addresses(dana.To)), "Dana sees herself as the recipient");
            suite.Equal($"{Mail.Leen},{Mail.Marcus}", string.Join(",", Mail.Addresses(dana.Cc)), "and exactly the copies I chose");
            suite.Equal(1, w.Received(Mail.Marcus, "RE: " + Mail.Route).Count, "Marcus holds one copy");
            suite.Equal(1, w.Received(Mail.Leen, "RE: " + Mail.Route).Count, "Leen holds one copy");
            suite.Equal(0, w.Received(Mail.Tom, "RE: " + Mail.Route).Count, "Tom, who was removed, holds none");
            suite.Equal(0, w.Received(Mail.Priya, "RE: " + Mail.Route).Count, "Priya, who was never on it, holds none");
            string body = dana.HtmlBody ?? "";
            suite.Check(body.Contains("Three things happen next", StringComparison.Ordinal) && body.Contains("<ol", StringComparison.OrdinalIgnoreCase) && body.Contains("النسخة العربية", StringComparison.Ordinal), "the received text has the list and the Arabic");
            suite.Check(body.Contains("happy with route 03 as shown in version 4", StringComparison.Ordinal), "the history quotes the approval");
            suite.Check(!body.Contains("between us", StringComparison.Ordinal) && !body.Contains("fourth route", StringComparison.Ordinal) && !(dana.TextBody ?? "").Contains("fourth route", StringComparison.Ordinal), "and nothing of the confidential comment");
            suite.Check(!body.Contains("One correction before you go ahead", StringComparison.Ordinal), "nor of the other reply to the same proof");
            suite.Equal(IdOfApproval(w), dana.InReplyTo, "it answers the approval by its message id");
            var attached = dana.Attachments.ToList();
            suite.Equal("Cove_AR26_Route03_v4.pdf", string.Join(",", attached.Select(a => a.ContentDisposition?.FileName ?? a.ContentType.Name)), "one file arrived");
            suite.Equal(Mail.Hash(await File.ReadAllBytesAsync(right)), Mail.Hash(attached[0].Bytes()), "byte for byte the file I picked");

            await World.UntilAsync(() => main.Rows.Any(r => r.Header.Outgoing && r.Header.Subject == "RE: " + Mail.Route), "my sent reply in the list");
            suite.Check(main.Rows.First().Header.Subject == "RE: " + Mail.Route, "my sent reply joins the same subject at the top");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while sending");
            // The sent copy can arrive a moment before the draft's own row goes. What counts is what stays.
            var limit = DateTime.UtcNow.AddSeconds(3 * Suite.Patience); int Listed() => main.Rows.Count(r => r.Header.Subject == "RE: " + Mail.Route); while (Listed() != 1 && DateTime.UtcNow < limit) await Task.Delay(40);
            suite.Equal("1 False", $"{Listed()} {main.Rows.Any(r => r.Key.IsLocalDraft && r.Header.Subject == "RE: " + Mail.Route)}", "and is listed once, as sent mail");
        }
        static string? IdOfApproval(World w) => w.Received(Mail.Sam, "Re: " + Mail.Route).First(m => m.Mime.From.Mailboxes.Single().Address == Mail.Dana && (m.Mime.TextBody ?? "").Contains("approved", StringComparison.OrdinalIgnoreCase) && (m.Mime.HtmlBody ?? "").Contains("happy with route 03 as shown", StringComparison.Ordinal)).Mime.MessageId;
    }
}
