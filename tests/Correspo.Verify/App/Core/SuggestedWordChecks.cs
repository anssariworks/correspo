using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>Suggested words as the owner meets them: learned from the practice mailbox, shown while a message is written, and switched off or forgotten in the preferences.</summary>
public sealed class SuggestedWordChecks : IChecks
{
    public string Area => "Suggested words";
    public int Minimum => 27;
    public int Order => 22;

    public async Task RunAsync(Suite suite)
    {
        MailAddress leen = new("Leen Qasim", "leen@qasim-translation.example"); string profile;
        await using (var w = await World.OpenAsync(suite, "suggested-words", prefs: p => p.Theme = "Light"))
        {
            await w.IndexedAsync(); var (desk, main) = (w.Desk, w.Main); var book = (PhraseBook)desk.Work.Phrases; profile = w.Profile; await LearnedAsync(w, book);
            foreach (var (line, rest) in ((string, string)[])[("Dea", "r Leen,"), ("Hello", " Leen,"), ("Tha", "nk you"), ("Ple", "ase"), ("by the end", " of next week")]) suite.Equal(rest, await book.SuggestAsync(line, [leen], default), $"the practice mailbox already goes on after “{line}”");
            suite.Equal(null, await book.SuggestAsync("Marking", [leen], default), "and keeps quiet where it knows nothing");

            World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(); v.To.Add([leen]); v.SubjectBox.Text = "Suggested words"; await v.Editor.FocusAsync(true);
            // The page drops a key that arrives in the moment it is given the focus.
            await v.Editor.CoreWebView2!.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}"); await World.SettleAsync(300);
            await KeysAsync(v.Editor, "Dea"); suite.Equal("r Leen,", await GhostAsync(v.Editor), "while writing, the greeting is completed with the name of the recipient");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "writing-light.png")); suite.Equal(true, await v.SaveAsync(), "the draft is saved with the grey words on screen");
            suite.Check((await desk.Work.Drafts.GetAsync(v.Id, default))!.Html is var kept && kept.Contains("Dea") && !kept.Contains("r Leen"), "and doesn't hold them"); suite.Equal("r Leen,", await GhostAsync(v.Editor), "saving leaves them where they are");
            desk.Pref.Theme = "Dark"; desk.Restyle(); await World.SettleAsync(300); await KeyAsync(v.Editor, 8, "Backspace"); await KeysAsync(v.Editor, "a"); suite.Equal("r Leen,", await GhostAsync(v.Editor), "they come back in the dark theme");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "writing-dark.png")); desk.Pref.Theme = "Light"; desk.Restyle(); await World.SettleAsync(300);
            await KeyAsync(v.Editor, 8, "Backspace"); await KeysAsync(v.Editor, "a"); await GhostAsync(v.Editor); await KeyAsync(v.Editor, 9, "Tab"); suite.Equal("Dear Leen,", await TextAsync(v.Editor), "Tab takes them");
            await KeyAsync(v.Editor, 13, "Enter"); await KeysAsync(v.Editor, "Tha"); suite.Equal("nk you", await GhostAsync(v.Editor), "the next line brings the next words"); await KeyAsync(v.Editor, 27, "Escape"); await World.SettleAsync(200);
            suite.Check(ReferenceEquals(main.Compose, v) && await GhostAsync(v.Editor) == "", "Escape puts them away and the draft stays open");
            await KeysAsync(v.Editor, "nks for the walrus calendar."); World.Click(v.SendButton); await World.UntilAsync(() => main.Drafts.All(d => d.Id != v.Id), "the draft to leave", 20);
            await World.UntilAsync(() => w.Received(leen.Address, "Suggested words").Count == 1, "the message to arrive", 20); var got = w.Received(leen.Address, "Suggested words")[0].Mime;
            suite.Check(got.HtmlBody is { } html && html.Contains("Dear Leen,") && !html.Contains("ghost") && !html.Contains("nk you"), "what arrives holds what was taken and nothing that wasn't", got.TextBody);

            // Switched off in the preferences, which reaches the open mailbox at once.
            var p = await w.OpenPreferencesAsync("Writing"); suite.Check(World.ById<CheckBox>(p, "Writing.Suggest").IsChecked == true, "suggestions are on at first"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "preferences-light.png")); suite.Equal("", string.Join(" | ", PreferencesDriver.Clipped(p)), "nothing on the page is cut short");
            World.ById<Button>(p, "Writing.Forget").BringIntoView(); await World.ShotAsync(p, Path.Combine(suite.Evidence, "preferences-lower-light.png")); PreferencesDriver.Pick(p, "Writing.Suggest"); await p.CloseAsync("Save");
            await World.UntilAsync(() => book.Store == null, "learning to stop"); suite.Equal(null, await book.SuggestAsync("Dea", [leen], default), "off: nothing is suggested"); suite.Check(File.ReadAllText(w.Settings()).Contains("\"SuggestWords\": false"), "and the choice is kept");
            await World.UntilAsync(() => Gaps(profile, "practice") == 1, "the note that it is off"); suite.Check(true, "from then on mail isn't learned either");
            p = await w.OpenPreferencesAsync("Writing"); PreferencesDriver.Pick(p, "Writing.Suggest"); await p.CloseAsync("Save"); await World.UntilAsync(() => book.Store != null, "learning to start"); suite.Equal("r Leen,", await book.SuggestAsync("Dea", [leen], default), "on again: it still knows the words");

            // Forgetting asks once, and reaches the mailboxes that aren't open as well.
            var other = Path.Combine(profile, "outlook", "typing"); await PhraseBook.RestAsync(other, desk.Clock.GetUtcNow()); File.WriteAllText(Path.Combine(other, "left.txt"), "x");
            p = await w.OpenPreferencesAsync("Writing"); Dialog.Asked.Clear(); int answer = 1; Dialog.Answer = (_, _) => answer;
            try
            {
                var forget = World.ById<Button>(p, "Writing.Forget"); World.Click(forget); await World.SettleAsync(100); suite.Check(Dialog.Asked.Count == 1 && forget.IsEnabled && await book.SuggestAsync("Dea", [leen], default) != null, "forgetting asks first, and Cancel keeps everything");
                answer = 0; World.Click(forget); await World.UntilAsync(() => Equals(forget.Content, "Forgotten"), "forgetting", 20); suite.Check(!forget.IsEnabled, "then it says that it is done");
            }
            finally { Dialog.Answer = null; }
            suite.Equal(null, await book.SuggestAsync("Dea", [leen], default), "nothing is suggested any more"); suite.Check(!File.Exists(Path.Combine(other, "left.txt")), "the other mailbox forgot too");
            desk.Pref.Theme = "Dark"; desk.Restyle(); await World.SettleAsync(200); await p.CloseAsync("Cancel"); p = await w.OpenPreferencesAsync("Writing"); World.ById<Button>(p, "Writing.Forget").BringIntoView(); await World.ShotAsync(p, Path.Combine(suite.Evidence, "preferences-lower-dark.png")); await p.CloseAsync("Cancel");
        }
        await using (var again = await World.OpenAsync(suite, "suggested-words", profile, prefs: p => p.Theme = "Light"))
        {
            await again.IndexedAsync(); var book = (PhraseBook)again.Desk.Work.Phrases; await World.UntilAsync(() => book.Rounds > 0, "a round after the restart", 40);
            suite.Equal(null, await book.SuggestAsync("Dea", [leen], default), "after a restart the old mail stays forgotten");
        }
        suite.Equal(0, World.Unhandled.Count, "no unhandled error");
    }

    /// <summary>Waits until every sent email is learned. The rounds don't tell: when the mailbox was complete before learning began, the first one learns everything and nothing asks for a second.</summary>
    static async Task LearnedAsync(World w, PhraseBook book)
    {
        var box = (Mailbox)w.Desk.Work.Mailbox; var limit = DateTime.UtcNow.AddSeconds(40 * Suite.Patience);
        while (true)
        {
            int sent = (await box.OwnAsync(DateTimeOffset.MinValue, default)).Count; long known = book.Store is { } store ? await store.ReadAsync((db, _) => db.All("SELECT count(*) FROM learned", r => r.GetInt64(0))[0], default) : 0;
            if (sent > 0 && known >= sent && book.Rounds > 0) return;
            if (DateTime.UtcNow > limit) throw new TimeoutException($"Timed out waiting for the sent mail to be learned: {known} of {sent} after {book.Rounds} rounds");
            await Task.Delay(50);
        }
    }

    static long Gaps(string profile, string kind)
    {
        using var file = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(profile, kind, "typing", "words.db")};Mode=ReadOnly;Pooling=False"); file.Open();
        using var command = file.CreateCommand(); command.CommandText = "SELECT count(*) FROM gap WHERE until IS NULL"; return (long)command.ExecuteScalar()!;
    }
    static Task<string> TextAsync(MailEditorView editor) => editor.ScriptAsync("document.querySelector('#editor').firstElementChild.textContent.replace(/\\u00a0/g,' ')");
    /// <summary>The grey words once the pause and the answer are over.</summary>
    /// <summary>What stands there in grey. A busy PC may take a moment to find it, so one that isn't there yet is looked for again.</summary>
    static async Task<string> GhostAsync(MailEditorView editor) { string said = ""; for (int i = 0; i < 3 && said.Length == 0; i++) { await World.SettleAsync(300); said = await editor.ScriptAsync("document.getElementById('ghost').textContent"); } return said; }
    static async Task KeysAsync(MailEditorView editor, string text) { foreach (char c in text) await SendAsync(editor, new { type = "keyDown", key = c.ToString(), text = c.ToString(), unmodifiedText = c.ToString() }, new { type = "keyUp", key = c.ToString() }); }
    static Task KeyAsync(MailEditorView editor, int code, string key) => SendAsync(editor, new { type = key == "Enter" ? "keyDown" : "rawKeyDown", key, code = key, windowsVirtualKeyCode = code, text = key == "Enter" ? "\r" : "" }, new { type = "keyUp", key, code = key, windowsVirtualKeyCode = code });
    static async Task SendAsync(MailEditorView editor, params object[] events)
    {
        foreach (var e in events) await editor.CoreWebView2!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(e));
    }
}
