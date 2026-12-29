using System.Windows.Input;
using Correspo.Shell;
using Correspo.Surface;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>
/// The page tells of typing a tenth of a second after it happens. Whoever saves within that tenth must take the words along.
/// Each story types and saves in the same breath, without waiting in between.
/// </summary>
sealed class LastWordTyped : IChecks
{
    public string Area => "The last word typed";
    public int Minimum => 13;
    public int Order => 606;

    static async Task TypeAsync(MailEditorView editor, string words) =>
        await editor.CoreWebView2!.ExecuteScriptAsync($"document.querySelector('[contenteditable]').focus();getSelection().selectAllChildren(document.querySelector('[contenteditable]'));getSelection().collapseToEnd();document.execCommand('insertText',false,{System.Text.Json.JsonSerializer.Serialize(words)})");

    /// <summary>The page ends, as it does when it runs out of memory. It comes back by itself.</summary>
    static async Task EndAsync(MailEditorView editor)
    {
        _ = editor.CoreWebView2!.CallDevToolsProtocolMethodAsync("Page.crash", "{}").ContinueWith(t => t.Exception); await World.UntilAsync(() => !editor.Ready, "the page to end", 20); await World.UntilAsync(() => editor.Ready, "the page to be back", 30); await World.SettleAsync(200);
    }

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; int asked = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => { asked++; return -1; };
        try
        {
            await using var w = await World.OpenAsync(suite, "lastword", prefs: p => p.Theme = "Light");

            // Automatic replies. Nothing else is changed on the page, so the words alone have to count as a change.
            var replies = (IAutomaticReplies)w.Desk.Work.Provider; Tools.AutomaticReplies(w.Main); await World.UntilAsync(() => Preferences.Current(w.Desk)?.Replies != null, "the page of automatic replies");
            var window = Preferences.Current(w.Desk)!; var page = window.Replies!; await page.Ready; await World.UntilAsync(() => page.EditorOf(0) is { Ready: true }, "the text of the reply", 20);
            await TypeAsync(page.EditorOf(0)!, "Back on the ninth."); bool before = page.Dirty; World.Click(window.SaveButton); await World.UntilAsync(() => Preferences.Current(w.Desk) == null, "the preferences to close", 20);
            suite.Check(!before, "the page has not heard of the words yet when Save is pressed, so this proves something");
            suite.Check((await replies.AutomaticRepliesAsync(Sam, default)).InternalHtml.Contains("Back on the ninth."), "a reply typed right before Save changes is stored", (await replies.AutomaticRepliesAsync(Sam, default)).InternalHtml);

            // The page of a reply ends in the middle of the work. What was written until a second ago is back, and the person is told to look at the last words.
            Tools.AutomaticReplies(w.Main); await World.UntilAsync(() => Preferences.Current(w.Desk)?.Replies != null, "the page of automatic replies again"); window = Preferences.Current(w.Desk)!; page = window.Replies!; await page.Ready; await World.UntilAsync(() => page.EditorOf(0) is { Ready: true }, "the text of the reply", 20);
            await TypeAsync(page.EditorOf(0)!, " Or on the tenth."); await World.UntilAsync(() => page.Dirty, "the change"); await World.SettleAsync(1600); await EndAsync(page.EditorOf(0)!);
            suite.Check((await page.EditorOf(0)!.HtmlAsync()).Contains("Or on the tenth.") && page.ProblemText.Contains("last sentence"), "when the page of a reply ends, the text comes back and Correspo says what may be missing", page.ProblemText);
            World.Click(window.SaveButton); await World.UntilAsync(() => Preferences.Current(w.Desk) == null, "the preferences to close", 20); suite.Check((await replies.AutomaticRepliesAsync(Sam, default)).InternalHtml.Contains("Or on the tenth."), "and it can be saved", (await replies.AutomaticRepliesAsync(Sam, default)).InternalHtml);

            // A signature.
            Preferences.Open(w.Main, "Signatures"); window = Preferences.Current(w.Desk)!; var signatures = window.Signatures!; await signatures.Ready;
            World.Click(World.ById<System.Windows.Controls.Button>(window, "Signatures.Create")); await World.UntilAsync(() => signatures.Current != null && signatures.Editor.Ready && !signatures.Dirty, "the new signature", 20); string id = signatures.Current!.Id;
            await TypeAsync(signatures.Editor, "Ground floor, left."); before = signatures.Dirty; suite.Check(await signatures.FlushAsync() && !before, "a signature is saved in the same breath");
            suite.Check((await w.Desk.Work.Drafts.SignaturesAsync(default)).Single(s => s.Id == id).Html.Contains("Ground floor, left."), "with the last words in it"); window.Close(); await World.UntilAsync(() => Preferences.Current(w.Desk) == null, "the preferences to close", 20);

            // An invitation in the calendar.
            var view = await CalendarAsync(w); var day = NextMonday(view.Book.Today).AddDays(7); await GoAsync(view, day); const string title = "Lens catalogue"; var book = view.Book;
            var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9), day.AddHours(10))); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.UntilAsync(() => m.Editor is { Ready: true }, "the description", 20);
            await TypeAsync(m.Editor!, "Bring the brass one."); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
            suite.Check(Block(view, title).Item.Event is var made && (await book.Provider!.EventByUidAsync(Sam, made.Uid, null, default))!.BodyHtml.Contains("Bring the brass one."), "words typed right before Send go out with the invitation");
            m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); await World.UntilAsync(() => m.Editor is { Ready: true }, "the description again", 20);
            await TypeAsync(m.Editor!, " And its case."); before = m.Dirty; m.Press(Key.S, ModifierKeys.Control); bool kept = await World.SoonAsync(() => m.StateText.StartsWith("Kept on this PC", StringComparison.Ordinal), 10);
            suite.Check(!before && kept && UnsavedEvent.All(book.Work, true).Any(d => d.Event.Now.Title == title && d.Event.Now.BodyHtml.Contains("And its case.")), "Ctrl+S keeps the last words, though nothing else was changed",
                $"heard before {before}, dirty {m.Dirty}, state “{m.StateText}”, button {m.SendButton.Content}, says {string.Join(" ", World.All<System.Windows.Controls.TextBlock>(m.Bars).Select(t => t.Text))}, text {await m.Editor!.HtmlAsync()}, asked {string.Join("; ", Dialog.Asked)}"); m.Close(); await World.SettleAsync(200);
            suite.Equal(0, asked, "and nothing was asked"); m.Close(); await ClosedAsync(w.Desk, m);

            // The same for the description of a meeting.
            const string second = "Lamp catalogue"; m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(13), day.AddHours(14))); m.TitleBox.Text = second; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.UntilAsync(() => m.Editor is { Ready: true }, "the description", 20);
            await TypeAsync(m.Editor!, "With the green shade."); await World.UntilAsync(() => m.Dirty, "the change"); await World.SettleAsync(1800); await EndAsync(m.Editor!); string told = string.Join(" ", World.All<System.Windows.Controls.TextBlock>(m.Bars).Select(t => t.Text));
            suite.Check((await m.Editor!.HtmlAsync()).Contains("With the green shade.") && told.Contains("last sentence"), "when the page of a description ends, the text comes back and Correspo says what may be missing", told);
            World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); suite.Check((await book.Provider!.EventByUidAsync(Sam, Block(view, second).Item.Event.Uid, null, default))!.BodyHtml.Contains("With the green shade."), "and the invitation goes out with it");

            // Closed in the same breath, before the page has told of the words.
            m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); await World.UntilAsync(() => m.Editor is { Ready: true }, "the description a third time", 20);
            asked = 0; await TypeAsync(m.Editor!, " By noon."); before = m.Dirty; m.Close(); await World.SettleAsync(300);
            suite.Check(!before && asked == 1 && m.IsVisible, "a meeting closed right after the last word asks about it", $"heard before {before}, asked {asked}, open {m.IsVisible}");
            m.Abandon(); await ClosedAsync(w.Desk, m); suite.Check(!m.IsVisible, "and can be let go");
        }
        finally { Dialog.Answer = null; MeetingForms.Quiet = false; }
    }
}
