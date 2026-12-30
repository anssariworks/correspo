using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>The owner's list of 28 December: a deleted email comes back, a saved file opens, a copied picture goes along as a file, and attachments keep their distance from the text.</summary>
sealed class WishChecks : IChecks
{
    public string Area => "Bring back, open and paste";
    public int Minimum => 24;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "wishes", prefs: p => (p.Theme, p.MarkRead) = ("Light", MarkRead.Never)); await w.IndexedAsync();
        await BackAsync(s, w); await FilesAsync(s, w); await PictureAsync(s, w); s.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>"add a feature that allows "bringing back" a deleted mail in the context menu."</summary>
    static async Task BackAsync(Suite s, World w)
    {
        var main = w.Main; var work = w.Desk.Work; MailFolder In(string account, FolderKind kind) => work.Folder(account, kind)!;
        string? Lies(MessageRow m) => w.Service.Inspect(m.Key.Account).Where(i => MimeKit.MimeMessage.Load(new MemoryStream(i.Mime)).MessageId == m.Header.InternetMessageId.Trim('<', '>')).Select(i => i.Folder.Name).FirstOrDefault();
        async Task<List<MessageRow>> List(ListScope scope, BoxFilter box = BoxFilter.All) => [.. (await work.Mailbox.ListAsync(scope, box, default)).Rows.Where(r => !r.Header.Draft && r.Header.InternetMessageId.Length > 0 && (r.Copies?.Count ?? 0) == 0)];
        List<string> Offered(IReadOnlyList<MessageRow> rows) => [.. Commands.Menu(main, rows).OfType<MenuItem>().Select(i => i.Header as string ?? "")];
        var inbox = await List(ListScope.Latest, BoxFilter.Inbox); string me = inbox[0].Key.Account; var bin = In(me, FolderKind.Deleted); var own = work.Mailbox.Folders.First(f => f.Account == me && f.Kind == FolderKind.Other);
        inbox = [.. inbox.Where(r => r.Key.Account == me)]; var filed = inbox[0]; var plain = inbox[1]; var phone = inbox[2]; var sent = (await List(ListScope.Folder(me, In(me, FolderKind.Sent).Id))).First();
        s.Check(!Offered([plain]).Contains("Bring back"), "an email in the Inbox has nothing to be brought back from");

        // One is filed and then deleted, one is deleted from the Inbox, one is deleted on the phone, and one I had sent.
        await w.Desk.MoveAsync([filed], own); await World.UntilAsync(() => Lies(filed) == own.Name, "the filing"); await World.SettleAsync(300); var there = (await List(ListScope.Folder(me, own.Id))).First(r => r.Header.InternetMessageId == filed.Header.InternetMessageId);
        await w.Desk.DeleteAsync(main, [there], false); await w.Desk.DeleteAsync(main, [plain], false); await w.Desk.DeleteAsync(main, [sent], false);
        await using (var other = w.Service.Connect(me)) await other.ApplyAsync(new MailChange.Move([phone.Key], bin.Id), default);
        await work.Mailbox.SyncAsync(default); await World.UntilAsync(() => new[] { filed, plain, phone, sent }.All(m => Lies(m) == bin.Name), "four in Deleted Items"); await World.SettleAsync(300);
        await main.NavigateAsync(new Place(ListScope.Folder(me, bin.Id))); await World.UntilAsync(() => new[] { filed, plain, phone, sent }.All(m => main.Rows.Any(r => r.Header.InternetMessageId == m.Header.InternetMessageId)), "the list"); await World.SettleAsync(300);
        MessageItem Row(MessageRow m) => main.Rows.First(r => r.Header.InternetMessageId == m.Header.InternetMessageId);
        s.Check(Offered([Row(filed).Row]) is var menu && menu.Contains("Bring back") && menu.IndexOf("Bring back") < menu.IndexOf("Archive"), "in Deleted Items the menu offers to bring it back", string.Join(", ", menu));
        var open = UI.Pop(main.List, Commands.Menu(main, [Row(filed).Row]), System.Windows.Controls.Primitives.PlacementMode.Center); await World.SettleAsync(300); await World.ShotAsync(main, Path.Combine(s.Evidence, "bring-back.png")); open.IsOpen = false; await World.SettleAsync(200);

        async Task Bring(params MessageRow[] m) { World.Click(Commands.Menu(main, [.. m.Select(x => Row(x).Row)]).OfType<MenuItem>().First(i => (i.Header as string) == "Bring back")); await World.UntilAsync(() => m.All(x => Lies(x) != bin.Name), "the way back"); await World.SettleAsync(300); }
        await Bring(filed); s.Equal(own.Name, Lies(filed), "it returns to the folder it was deleted from"); s.Check(main.StatusText == "Brought back to " + own.Name && main.StatusAction.IsVisible, "which the line below says, with Undo", main.StatusText);
        s.Check(main.Rows.All(r => r.Header.InternetMessageId != filed.Header.InternetMessageId), "and leaves Deleted Items at once");
        await w.Desk.UndoAsync(); await World.UntilAsync(() => Lies(filed) == bin.Name, "Undo"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.InternetMessageId == filed.Header.InternetMessageId), "the list"); await World.SettleAsync(300); s.Check(true, "Undo puts it into Deleted Items again");
        await Bring(plain, phone, sent, filed); var sentTo = In(me, FolderKind.Sent).Name; var inboxName = In(me, FolderKind.Inbox).Name;
        s.Equal($"{inboxName}, {inboxName}, {sentTo}, {own.Name}", $"{Lies(plain)}, {Lies(phone)}, {Lies(sent)}, {Lies(filed)}", "several at once go each to their own place. One deleted on the phone goes to the Inbox, one I sent to Sent"); s.Check(main.StatusText.StartsWith("4 messages brought back to ", StringComparison.Ordinal), "and the line below says how many", main.StatusText);

        // Correspo was started anew since then, and the folder may be gone.
        var again = new OldPlaces(w.Profile, _ => { }); var look = await again.LookAsync(); s.Equal(own.Id, look(there.Header), "the old folder is still known after a restart"); await again.ForgetAsync(me); s.Check((await again.LookAsync())(there.Header) == null, "and is forgotten with the account");
        await again.NoteAsync([(plain.Header, "a-folder-that-is-gone")]); var back = (await List(ListScope.Latest, BoxFilter.Inbox)).First(r => r.Header.InternetMessageId == plain.Header.InternetMessageId); await w.Desk.DeleteAsync(main, [back], false); await World.UntilAsync(() => Lies(plain) == bin.Name, "the delete"); await again.NoteAsync([(plain.Header, "a-folder-that-is-gone")]);
        await main.NavigateAsync(new Place(ListScope.Folder(me, bin.Id))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.InternetMessageId == plain.Header.InternetMessageId), "it in the list"); await Bring(plain); s.Equal(inboxName, Lies(plain), "when its folder is gone, it goes to the Inbox");
    }

    /// <summary>"add an unobtrusive prompt to open a file you just saved as"</summary>
    static async Task FilesAsync(Suite s, World w)
    {
        var main = w.Main; string folder = s.Folder("wishes-saved"); var opened = new List<string>(); AttachmentStrip.Launched = opened.Add;
        try
        {
            await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Files to open", "<p>Two files</p>", [("Site plan.pdf", [37, 80, 68, 70]), ("setup.exe", [77, 90, 3, 4])]); await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Files to open"), "the mail", 20);
            await main.OpenAsync(main.Rows.First(r => r.Header.Subject == "Files to open")); await World.UntilAsync(() => main.Reader.Files.Items.Count == 2, "the files"); var files = main.Reader.Files;
            // The page scrolls away under the files, so the air between the two has to be outside of the page.
            var reader = main.Reader; var page = World.All<MailReaderView>(reader).Single(); await World.SettleAsync(200);
            double Under(UIElement e) => e.TranslatePoint(new(0, e.RenderSize.Height), reader).Y; double chip = World.All<Border>(files).Where(b => b.IsVisible && b.ActualHeight > 20).Max(Under), text = page.TranslatePoint(new(0, 0), reader).Y; s.Check(text - chip is >= 10 and <= 24, "while reading there is air between the attachments and the text too, also when the text is scrolled", $"{text - chip:0.#}");
            foreach (var row in main.Rows.Where(r => r.Header.AttachmentNames.Count == 0).Take(1)) { await main.OpenAsync(row); await World.SettleAsync(200); s.Check(!files.IsVisible || files.ActualHeight == 0, "an email without files has no gap for them"); }
            await main.OpenAsync(main.Rows.First(r => r.Header.Subject == "Files to open")); await World.UntilAsync(() => files.Items.Count == 2, "the files again");
            async Task Save(int i) { AttachmentStrip.SavePath = n => Path.Combine(folder, n); try { await files.SaveAsync(files.Items[i]); } finally { AttachmentStrip.SavePath = null; } await World.SettleAsync(150); }
            await Save(0); s.Check(main.Saved?.Cards is [{ Open: { } first }] && Writing.Words(first) == "Open" && opened.Count == 0, "a file that was saved offers to be opened, next to its folder, and nothing opens by itself"); await World.ShotAsync(main, Path.Combine(s.Evidence, "saved-open.png"));
            World.Click(main.Saved!.Cards[^1].Open!); await World.UntilAsync(() => opened.Count == 1, "the file"); s.Equal(Path.Combine(folder, "Site plan.pdf"), opened[0], "Open opens the file where it was saved, not a copy"); await Save(1); s.Check(main.Saved?.Cards[^1] is { Open: null, Show.IsVisible: true }, "a program is never offered to be started, only its folder is");
            await Save(0); File.Delete(Path.Combine(folder, "Site plan.pdf")); World.Click(main.Saved!.Cards[^1].Open!); await World.SettleAsync(400); s.Check(opened.Count == 1 && main.StatusText == "Site plan.pdf is no longer there.", "a file that is gone meanwhile is said to be gone", main.StatusText);
            await Save(0); w.Desk.Say("Something else"); s.Check(main.StatusText == "Something else" && main.Saved?.Cards[^1].Open != null, "and the next thing the bottom line says takes nothing away from the card");
        }
        finally { AttachmentStrip.Launched = null; AttachmentStrip.SavePath = null; }
    }

    /// <summary>"allow pasting an image and right clicking to paste as attachement", and "it looks like the attachement directly touches the text when scrolling".</summary>
    static async Task PictureAsync(Suite s, World w)
    {
        var main = w.Main; var v = await main.WriteAsync("With a picture"); var editor = v.Editor; List<string> Now() { var m = World.Menus().LastOrDefault(); return m == null ? [] : [.. m.Items.OfType<MenuItem>().Select(i => i.Header as string ?? "")]; }
        async Task<ContextMenu> Menu() { editor.DrawMenu!(new EditorMenu(new(60, 40), false, [], "", "", "", "", false, false, 0, false, false, false)); await World.UntilAsync(() => World.Menus().Count > 0, "the menu"); return World.Menus().Last(); }
        var red = new DrawingVisual(); using (var c = red.RenderOpen()) c.DrawRectangle(Brushes.Firebrick, null, new Rect(0, 0, 240, 160)); var bits = new RenderTargetBitmap(240, 160, 96, 96, PixelFormats.Pbgra32); bits.Render(red); var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bits) } }; using var file = new MemoryStream(); png.Save(file);
        try
        {
            WritingTools.Copied = file.ToArray(); var menu = await Menu(); s.Check(Now() is var names && names.Contains("Paste as attachment") && names.IndexOf("Paste as attachment") > names.IndexOf("Paste"), "with a picture copied, the right-click menu offers to paste it as an attachment", string.Join(", ", Now())); await World.ShotAsync(main, Path.Combine(s.Evidence, "paste-as-attachment.png"));
            World.Click(menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == "Paste as attachment")); menu.IsOpen = false; await World.UntilAsync(() => v.Files.Items.Count == 1, "the picture"); menu = await Menu(); World.Click(menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == "Paste as attachment")); menu.IsOpen = false; await World.UntilAsync(() => v.Files.Items.Count == 2, "the second one");
            s.Equal("Picture.png, Picture 2.png", string.Join(", ", v.Files.Items.Select(i => i.Name)), "each becomes a file with a name of its own"); s.Check(!(await editor.HtmlAsync()).Contains("<img", StringComparison.OrdinalIgnoreCase), "and none of it lands in the text"); await v.SaveAsync(); var kept = (await w.Desk.Work.Drafts.GetAsync(v.Id, default))!; s.Check(kept.Attachments.Count(a => !a.Inline && a.ContentType == "image/png") == 2, "the draft keeps them");
        }
        finally { WritingTools.Copied = null; }

        for (int i = 0; i < 60; i++) await editor.EvalAsync("document.execCommand('insertParagraph'); document.execCommand('insertText', false, 'A long letter needs many lines, and they run under the attachments.')"); await World.SettleAsync(400);
        double Under(UIElement e) => e.TranslatePoint(new(0, e.RenderSize.Height), v).Y; double chip = World.All<Border>(v.Files).Where(b => b.IsVisible && b.ActualHeight > 20).Max(Under), text = editor.TranslatePoint(new(0, 0), v).Y; s.Check(text - chip is >= 10 and <= 24, "between the attachments and the text there is air, also when the text is scrolled", $"{text - chip:0.#}");
        await World.ShotAsync(main, Path.Combine(s.Evidence, "attachments-air-light.png")); w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(400); await World.ShotAsync(main, Path.Combine(s.Evidence, "attachments-air-dark.png")); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await main.CloseDraftAsync(main.Drafts[0]);
    }
}
