using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>What is written is saved, and what is said about it is true: while somebody types without a pause, when the page under the words ends, when a file can't be read and when the disk refuses.</summary>
sealed class SavingChecks : IChecks
{
    public string Area => "Safely saved";
    public int Minimum => 24;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "saved", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); var drafts = w.Desk.Work.Drafts; string store = Directory.GetFiles(w.Profile, "drafts.db", SearchOption.AllDirectories).First(f => f.Contains(Workspace.Practice, StringComparison.OrdinalIgnoreCase) || true);
        async Task<string> Kept(Guid id) => (await drafts.GetAsync(id, default))?.Html ?? ""; static void Crash(ComposeView v) => _ = v.Editor.CoreWebView2!.CallDevToolsProtocolMethodAsync("Page.crash", "{}").ContinueWith(t => t.Exception);
        Border? Bar(DependencyObject at, string id) => World.All<Border>(at).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id && b.IsVisible); void File(string sql) { using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={store};Pooling=False"); db.Open(); using var c = db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

        // ---- Typing on and on ----
        var v = await main.WriteAsync("Without a pause"); var began = DateTime.UtcNow; string kept = ""; int words = 0;
        while (DateTime.UtcNow - began < TimeSpan.FromSeconds(7)) { await v.HurryAsync($" word{words++}"); await Task.Delay(200); if (kept.Length == 0 && await Kept(v.Id) is var now && now.Contains("word3", StringComparison.Ordinal)) kept = now; }
        s.Check(kept.Length > 0, "whoever types on without a pause is saved in between", $"{words} words in seven seconds"); await v.SaveAsync(); s.Check((await Kept(v.Id)).Contains($"word{words - 1}", StringComparison.Ordinal), "and the last word is there at the end");

        // ---- The page ends while I write ----
        await v.HurryAsync(" LASTWORDS"); Crash(v); await World.UntilAsync(() => !v.Editor.Ready, "the page to end", 15); await World.UntilAsync(() => v.Editor.Ready, "the page to come back", 30); await World.SettleAsync(400);
        s.Check((await v.Editor.HtmlAsync()).Contains($"word{words - 1}", StringComparison.Ordinal), "after the page ended, what was saved is there again"); s.Check(Bar(v, "Compose.Torn") != null, "and it says to look at the last sentence"); await World.ShotAsync(main, Path.Combine(s.Evidence, "saved-torn.png"));
        await v.Editor.TypeAsync(" AFTERWARDS", true); await v.SaveAsync(); s.Check((await Kept(v.Id)).Contains("AFTERWARDS", StringComparison.Ordinal), "what I write then is saved as before"); s.Check(!main.StatusText.Contains("could not be saved", StringComparison.Ordinal), "nothing else is claimed", main.StatusText);

        // ---- The page ends while the draft is still opening ----
        await main.CloseDraftAsync(main.Drafts.First(d => d.Id == v.Id)); var id = v.Id; _ = w.Desk.OpenDraftAsync(id); await World.UntilAsync(() => main.Compose is { } c && c != v && c.Editor.CoreWebView2 != null, "a new page", 20); var opening = main.Compose!; bool early = !opening.Ready; Crash(opening);
        await World.UntilAsync(() => opening.Ready && opening.Editor.Ready, "the draft in spite of it", 40); await World.SettleAsync(300); s.Check((await opening.Editor.HtmlAsync()).Contains("AFTERWARDS", StringComparison.Ordinal), "a page that ends while the draft is opening is opened again, with the draft in it", early ? "while opening" : "just after"); await opening.Editor.TypeAsync(" ONCEMORE", true); await opening.SaveAsync(); s.Check((await Kept(id)).Contains("ONCEMORE", StringComparison.Ordinal), "and it can be written on");

        // ---- Double-click on a draft that is still loading ----
        await main.CloseDraftAsync(main.Drafts.First(d => d.Id == id)); int wrong = World.Unhandled.Count; _ = w.Desk.OpenDraftAsync(id); await Task.Yield(); _ = w.Desk.OpenDraftAsync(id); var twice = await main.ComposerAsync(opening); await World.SettleAsync(500); s.Equal(wrong, World.Unhandled.Count, "a second click while it loads does no harm"); s.Equal(1, main.Drafts.Count(d => d.Id == id), "and opens it once"); v = twice;

        // ---- A copied picture that can't be read ----
        await v.Editor.CoreWebView2!.ExecuteScriptAsync("""
            (() => { const real = FileReader.prototype.readAsDataURL; FileReader.prototype.readAsDataURL = function () { FileReader.prototype.readAsDataURL = real; setTimeout(() => this.onerror(new Event('error')), 600); };
              const d = new DataTransfer(); d.items.add(new File([new Uint8Array([1, 2, 3])], 'Plan of the hall.png', { type: 'image/png' }));
              document.querySelector('[contenteditable]').dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()
            """);
        s.Check(await World.SoonAsync(() => v.Editor.Pasting), "while a pasted file is read, the draft knows that it is coming"); await World.UntilAsync(() => !v.Editor.Pasting, "the end of it", 8); await World.SettleAsync(300); s.Check(Writing.Words(v).Contains("Plan of the hall.png could not be read", StringComparison.Ordinal), "a pasted file that can't be read is named"); s.Check(!Writing.Words(v).Contains("Try again", StringComparison.Ordinal), "without a promise to try it again"); await World.ShotAsync(main, Path.Combine(s.Evidence, "saved-unreadable.png"));
        if (World.All<Button>(v).FirstOrDefault(b => b.IsVisible && Writing.Words(b) == "Leave it out") is { } leave) World.Click(leave); await World.SettleAsync(200); s.Check(!Writing.Words(v).Contains("Plan of the hall.png", StringComparison.Ordinal), "and can be left out");

        // ---- Pictures in what is copied from Word and Outlook ----
        string office = Path.Combine(Path.GetTempPath(), "msohtmlclip1", "correspo-check-" + Guid.NewGuid().ToString("N")), outside = Path.Combine(s.Folder("saved-outside"), "secret.png"); bool parent = Directory.Exists(Path.GetDirectoryName(office)); Directory.CreateDirectory(office);
        try
        {
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="); string picture = Path.Combine(office, "clip_image001.png"); System.IO.File.WriteAllBytes(picture, png); System.IO.File.WriteAllBytes(outside, png);
            await v.Editor.PasteAsync($"<p>FROMWORD <img src=\"{new Uri(picture).AbsoluteUri}\"> and <img src=\"{new Uri(outside).AbsoluteUri}\"></p>", "FROMWORD", "FROMWORD"); await World.SettleAsync(500); await v.SaveAsync(); var held = (await drafts.GetAsync(v.Id, default))!;
            s.Equal(1, held.Attachments.Count(a => a.Inline), "a picture copied with a text from Word comes along"); s.Check(held.Html.Contains("cid:", StringComparison.Ordinal) && !held.Html.Contains("file:///", StringComparison.OrdinalIgnoreCase), "and no other file of this PC does, whatever a copied text names");
        }
        finally { Directory.Delete(parent ? office : Path.GetDirectoryName(office)!, true); }

        // ---- The disk refuses ----
        File("CREATE TRIGGER refuse BEFORE UPDATE ON drafts BEGIN SELECT RAISE(ABORT, 'full'); END"); await v.Editor.TypeAsync(" UNSAVED", true); bool saved = await v.SaveAsync(); s.Check(!saved && main.StatusText.Contains("could not be saved", StringComparison.Ordinal), "when saving fails, it says so", main.StatusText);
        await w.Desk.StumbleAsync(); s.Check(main.StatusText.Contains("A draft is not saved yet", StringComparison.Ordinal) && !main.StatusText.Contains("Your drafts are saved", StringComparison.Ordinal), "after an unexpected error it doesn't claim that my drafts are saved", main.StatusText);
        File("DROP TRIGGER refuse"); s.Check(await SoonAsync(async () => (await Kept(v.Id)).Contains("UNSAVED", StringComparison.Ordinal), 9), "and it goes on trying until it is saved"); await v.HurryAsync(" JUSTTYPED"); await w.Desk.StumbleAsync(); s.Check(main.StatusText.EndsWith("Your drafts are saved.", StringComparison.Ordinal) && (await Kept(v.Id)).Contains("JUSTTYPED", StringComparison.Ordinal), "where it does say so, the last words are saved first", main.StatusText);

        // ---- In a window of its own ----
        await main.CloseDraftAsync(main.Drafts.First(d => d.Id == v.Id)); await w.Desk.StumbleAsync(); s.Equal("Something went wrong with that action.", main.StatusText, "with no draft open, nothing is said about drafts");
        Screens.Pretend = x => x == main ? new Rect(2000, 100, 900, 560) : null; DraftWindow own; try { own = w.Desk.ComposeWindow(v.Id); await World.UntilAsync(() => own.Compose.Ready, "the window", 20); await World.SettleAsync(300); s.Check(own.ActualWidth <= 901 && own.ActualHeight <= 561, "on a small second screen, a window is no larger than that screen", $"{own.ActualWidth:0} by {own.ActualHeight:0}"); } finally { Screens.Pretend = null; }
        File("CREATE TRIGGER refuse BEFORE UPDATE ON drafts BEGIN SELECT RAISE(ABORT, 'full'); END"); await own.Compose.Editor.TypeAsync(" OWNWINDOW", true); await own.Compose.SaveAsync(); s.Check(Bar(own, "Told") != null && Writing.Words(own).Contains("could not be saved", StringComparison.Ordinal), "a draft in a window of its own says there that it isn't saved"); await World.ShotAsync(own, Path.Combine(s.Evidence, "saved-own-window.png")); File("DROP TRIGGER refuse"); await own.Compose.SaveAsync(); s.Check((await Kept(v.Id)).Contains("OWNWINDOW", StringComparison.Ordinal), "and is saved when that is possible again"); own.Close(); await World.UntilAsync(() => !own.IsLoaded || !own.IsVisible, "it to close");

        // ---- A draft whose first version already holds words ----
        var first = (await drafts.GetAsync(v.Id, default))!; var second = await drafts.SaveAsync(first with { Id = Guid.NewGuid(), Revision = 0, Token = null, Subject = "The other version", Html = "<p>Both hold words</p>" }, default); s.Equal(1L, (long)second.Revision, "a version that was kept beside another is new here"); await w.Desk.OpenDraftAsync(second.Id); var other = await main.ComposerAsync(v); await main.CloseDraftAsync(main.Drafts.First(d => d.Id == second.Id)); await World.SettleAsync(300);
        s.Check(await drafts.GetAsync(second.Id, default) != null, "looking at it and closing it doesn't throw it away"); World.Click(main.CommandButton(MailCommand.New)); var blank = await main.ComposerAsync(other); var none = blank.Id; await main.CloseDraftAsync(main.Drafts.First(d => d.Id == none)); await World.SettleAsync(300); s.Check(await drafts.GetAsync(none, default) == null, "a new email that nobody wrote in leaves nothing behind");

        // ---- Right to left ----
        v = await main.WriteAsync("من اليمين"); await v.Editor.CoreWebView2!.ExecuteScriptAsync("document.querySelector('[contenteditable]').dir = 'rtl'"); await v.Editor.TypeAsync(" مرحبا", true); string arabic = await v.Editor.HtmlAsync(); s.Check(arabic.Contains("dir=\"rtl\"", StringComparison.OrdinalIgnoreCase), "in a right-to-left draft each paragraph says so itself, for readers that drop the frame round it", arabic[..Math.Min(200, arabic.Length)]); await main.CloseDraftAsync(main.Drafts.First(d => d.Id == v.Id));
        s.Equal(0, World.Unhandled.Count, "nothing went wrong unnoticed");
    }
    static async Task<bool> SoonAsync(Func<Task<bool>> so, double seconds) { var limit = DateTime.UtcNow.AddSeconds(seconds * Suite.Patience); while (DateTime.UtcNow < limit) { if (await so()) return true; await Task.Delay(150); } return false; }
}
