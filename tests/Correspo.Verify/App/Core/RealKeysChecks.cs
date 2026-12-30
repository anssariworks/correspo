using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>
/// The owner, on 29 December 2026: "ctrl+z undo while replying or composing undoes in the middle pane, and elsewhere, but not where i actually want it to be. how did the tests miss this", and
/// "going back and from the two states of Control Z and testing other extreme cases and trying to break this". So every key here goes through Windows, as from a hand.
/// </summary>
sealed class RealKeysChecks : IChecks
{
    public string Area => "Keys pressed for real";
    public TimeSpan Limit => TimeSpan.FromMinutes(6);
    /// <summary>Real keys and clicks go to the window in front, and other areas beside it take the front away.</summary>
    public bool Alone => true;
    public int Minimum => 50;
    const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "realkeys", prefs: p => (p.Theme, p.MarkRead, p.SuggestWords) = ("Light", MarkRead.Never, false)); await w.IndexedAsync(); var main = w.Main; main.Activate();
        try { await TextAsync(s, w); await StatesAsync(s, w); await DraftsAsync(s, w); await NamesAsync(s, w); await TyposAsync(s, w); await ElsewhereAsync(s, w); await ReadingAsync(s, w); }
        finally { MailEditorView.Copied = null; }
        s.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task<string> WordsAsync(ComposeView v) => await v.Editor.EvalAsync("document.body.innerText");
    static async Task<ComposeView> NewAsync(World w, string subject) { var v = await w.Main.WriteAsync(subject); await v.SaveAsync(); await World.SettleAsync(200); return v; }
    /// <summary>The hand goes to the text, puts the caret at its end and writes.</summary>
    static async Task WriteAsync(ComposeView v, string words) { await Hand.ClickAsync(v.Editor, 60, 30); await Hand.PressAsync(Key.End, Ctrl); await Hand.TypeAsync(words); }
    static MessageItem Other(World w, int at = 0) => w.Main.Rows.Where(r => !r.Header.Draft && r.Header.Kind == ItemKind.Mail).ElementAt(at);
    static async Task MarkAsync(World w, MessageItem m) { await w.Desk.SetUnreadAsync([m.Row], !m.Header.Unread); await World.SettleAsync(300); }
    static int Windows() => Application.Current.Windows.OfType<Window>().Count(x => x.IsVisible);

    /// <summary>Whatever is pressed in a text belongs to the text.</summary>
    static async Task TextAsync(Suite s, World w)
    {
        var main = w.Main; var v = await NewAsync(w, "Keys in a text"); await WriteAsync(v, " One more thing"); s.Check(v.Editor.HasKeyboard && (await WordsAsync(v)).Contains("One more thing"), "a click into the text and typing arrive there", await WordsAsync(v));
        var other = Other(w); await MarkAsync(w, other); string did = w.Desk.UndoTitle!; bool unread = other.Header.Unread; string said = main.StatusText;
        await Hand.PressAsync(Key.Z, Ctrl, 3); var now = await WordsAsync(v); s.Check(!now.Contains("One more thing") && w.Desk.UndoTitle == did, "Ctrl+Z in the text takes back what was written, and nothing in the list", $"“{now}”, {w.Desk.UndoTitle}, “{main.StatusText}”");
        await Hand.PressAsync(Key.Y, Ctrl, 3); s.Check((await WordsAsync(v)).Contains("One more thing"), "Ctrl+Y brings it back", await WordsAsync(v));

        MailEditorView.Copied = new("<b style=\"color:red\">Loud words</b>", "Loud words"); await Hand.PressAsync(Key.V, Ctrl | Shift); await World.SoonAsync(() => WordsAsync(v).IsCompleted); await World.SettleAsync(400);
        string html = await v.Editor.HtmlAsync(); s.Check(html.Contains("Loud words") && !html.Contains("red") && Windows() == 1, "Ctrl+Shift+V pastes the words alone, and no question about a folder appears", $"{Windows()} windows");
        await Hand.PressAsync(Key.A, Ctrl); foreach (var (key, name) in new[] { (Key.B, "bold"), (Key.I, "italic"), (Key.U, "underline") })
        {
            await Hand.PressAsync(key, Ctrl); s.Equal("true", (await v.Editor.EvalAsync($"document.queryCommandState('{name}')")).ToLowerInvariant(), $"Ctrl+{key} makes the chosen words {name}"); await Hand.PressAsync(key, Ctrl);
        }
        foreach (var (key, name) in new[] { (Key.E, "center"), (Key.R, "right"), (Key.L, "left") }) { await Hand.PressAsync(key, Ctrl); s.Check((await v.Editor.EvalAsync("getComputedStyle(getSelection().anchorNode.nodeType === 3 ? getSelection().anchorNode.parentElement : getSelection().anchorNode).textAlign")).Contains(name) || name == "left", $"Ctrl+{key} sets the text {name}", await v.Editor.EvalAsync("getComputedStyle(getSelection().anchorNode.nodeType === 3 ? getSelection().anchorNode.parentElement : getSelection().anchorNode).textAlign")); }

        // The same keys mean something for an email in the list. None of that may happen from a text.
        int drafts = main.Drafts.Count, rows = main.Rows.Count, windows = Windows(); var key0 = other.Header.Key; string before = w.Desk.UndoTitle!; var failed = new List<string>();
        foreach (var (key, mods) in new[] { (Key.U, Ctrl), (Key.Q, Ctrl), (Key.R, Ctrl), (Key.D, Ctrl), (Key.V, Ctrl | Shift), (Key.Y, Ctrl | Shift), (Key.Delete, (ModifierKeys)0), (Key.Delete, Shift), (Key.Back, (ModifierKeys)0), (Key.Insert, (ModifierKeys)0), (Key.O, Ctrl), (Key.Space, Ctrl), (Key.M, Ctrl), (Key.J, Ctrl), (Key.H, Ctrl), (Key.E, Ctrl) })
        {
            await Hand.PressAsync(key, mods);
            if (w.Desk.UndoTitle != before || main.Drafts.Count != drafts || Windows() != windows || main.Compose != v || main.Rows.FirstOrDefault(r => r.Header.Key == key0)?.Header.Unread != unread) failed.Add($"{mods} {key}: {w.Desk.UndoTitle}, {main.Drafts.Count} drafts, {Windows()} windows, “{main.StatusText}”");
            foreach (var x in Application.Current.Windows.OfType<Window>().Where(x => x != main && x.IsVisible).ToList()) x.Close();
        }
        s.Check(failed.Count == 0, "sixteen keys that act on an email in the list leave every email alone while they are pressed in a text", string.Join("; ", failed));
        for (int i = 0; i < 40; i++) await Hand.PressAsync(Key.Z, Ctrl); s.Check(w.Desk.UndoTitle == before && !v.Editor.State.CanUndo, "with nothing left to take back in the text, more of it still touches no email", $"{w.Desk.UndoTitle}, can undo {v.Editor.State.CanUndo}");
        await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300);
    }

    /// <summary>To and fro between a draft on screen and none.</summary>
    static async Task StatesAsync(Suite s, World w)
    {
        var main = w.Main; bool Lists(MessageItem m) => main.Rows.Any(r => r.Header.Key == m.Header.Key || r.Header.InternetMessageId == m.Header.InternetMessageId);
        for (int round = 1; round <= 3; round++)
        {
            string turn = round == 1 ? "" : $", round {round}"; var gone = Other(w, round); var v = await NewAsync(w, "To and fro " + round); await WriteAsync(v, " half a sent");
            // Deleted in the middle of a sentence, with the button and not from the keyboard.
            await w.Desk.DeleteAsync(main, [gone.Row], false); await World.UntilAsync(() => !Lists(gone), "the delete"); await World.SettleAsync(300); await WriteAsync(v, "ence");
            await Hand.PressAsync(Key.Z, Ctrl, 2); s.Check(!(await WordsAsync(v)).Contains("half a sentence") && !Lists(gone), "an email deleted in the middle of a sentence stays deleted when Ctrl+Z takes back words" + turn, await WordsAsync(v));
            // The keyboard is beside the draft now.
            await WriteAsync(v, " again"); main.CommandButton(MailCommand.New).Focus(); await World.SettleAsync(150); bool beside = !v.Editor.HasKeyboard; await Hand.PressAsync(Key.Z, Ctrl); await World.SettleAsync(250);
            s.Check(beside && !(await WordsAsync(v)).EndsWith("again", StringComparison.Ordinal) && !Lists(gone) && v.Editor.HasKeyboard, "clicked beside the draft, Ctrl+Z still takes back what was written, and the text has the keyboard again" + turn, $"{beside}, “{await WordsAsync(v)}”, {Lists(gone)}, {v.Editor.HasKeyboard}");
            s.Check(!$"{main.CommandButton(MailCommand.Undo).ToolTip}".Contains("Ctrl+Z"), "the Undo button doesn't promise the key meanwhile" + turn, $"{main.CommandButton(MailCommand.Undo).ToolTip}");
            await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(400); s.Check($"{main.CommandButton(MailCommand.Undo).ToolTip}".Contains("Ctrl+Z"), "and does again without a draft" + turn, $"{main.CommandButton(MailCommand.Undo).ToolTip}");
            await Hand.PressAsync(Key.Z, Ctrl); s.Check(await World.SoonAsync(() => Lists(gone)), "with the draft closed, the same key brings the email back" + turn, main.StatusText); await World.SettleAsync(300);
        }
        // Looking at another email puts the draft aside. That is not writing any more.
        var w1 = await NewAsync(w, "Put aside"); await WriteAsync(w1, " Unfinished"); var marked = Other(w, 1); await MarkAsync(w, marked); bool was = marked.Header.Unread; await main.OpenAsync(Other(w, 2)); await World.UntilAsync(() => main.Compose == null, "the email in place of the draft"); main.List.FocusRow(main.List.SelectedItem ?? main.Rows[0]); await World.SettleAsync(300);
        await Hand.PressAsync(Key.Z, Ctrl); s.Check(await World.SoonAsync(() => main.Rows.First(r => r.Header.Key == marked.Header.Key).Header.Unread != was), "with an email in front of the draft, Ctrl+Z means the mail", main.StatusText); await w.Desk.OpenDraftAsync(w1.Id); await World.UntilAsync(() => main.Compose is { Ready: true }, "the draft again"); await World.SettleAsync(300);
        s.Check((await WordsAsync(main.Compose!)).Contains("Unfinished"), "and the draft behind it keeps every word", await WordsAsync(main.Compose!));
        // The calendar in front of a draft: the key means neither.
        await MarkAsync(w, marked); string did = w.Desk.UndoTitle!; main.Press(Key.D2, Ctrl, MainWindow.PressFrom.List); await World.UntilAsync(() => main.CalendarShown, "the calendar"); await World.SettleAsync(500); main.Activate(); main.Focus(); await World.SettleAsync(200);
        await Hand.PressAsync(Key.Z, Ctrl); main.Press(Key.D1, Ctrl, MainWindow.PressFrom.List); await World.SettleAsync(500); s.Check(w.Desk.UndoTitle == did && (await WordsAsync(main.Compose!)).Contains("Unfinished"), "in the calendar Ctrl+Z changes neither the mail nor the draft behind it", $"{w.Desk.UndoTitle}, “{await WordsAsync(main.Compose!)}”");
        await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300);
    }

    /// <summary>Several drafts, the fields above the text, and a draft in a window of its own.</summary>
    static async Task DraftsAsync(Suite s, World w)
    {
        var main = w.Main; var one = await NewAsync(w, "First of two"); await WriteAsync(one, " in the first"); var two = await NewAsync(w, "Second of two"); await WriteAsync(two, " in the second"); await MarkAsync(w, Other(w, 1)); string did = w.Desk.UndoTitle!;
        await Hand.PressAsync(Key.Z, Ctrl, 2); s.Check(!(await WordsAsync(two)).Contains("in the second"), "of two drafts the one on screen takes back its words", await WordsAsync(two)); await w.Desk.OpenDraftAsync(one.Id); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == one.Id, "the first draft"); await World.SettleAsync(300); one = main.Compose!;
        s.Check((await WordsAsync(one)).Contains("in the first"), "and the other one keeps its own", await WordsAsync(one)); await Hand.ClickAsync(one.Editor, 60, 30); await Hand.PressAsync(Key.Z, Ctrl, 2); s.Check(!(await WordsAsync(one)).Contains("in the first") && w.Desk.UndoTitle == did, "until it is on screen itself", await WordsAsync(one));

        await Hand.ClickAsync(one.SubjectBox); await Hand.PressAsync(Key.End); await Hand.TypeAsync(" longer"); bool typed = one.SubjectBox.Text.EndsWith("longer", StringComparison.Ordinal); string text = await WordsAsync(one); await Hand.PressAsync(Key.Z, Ctrl, 2); s.Check(typed && !one.SubjectBox.Text.EndsWith("longer", StringComparison.Ordinal) && await WordsAsync(one) == text && w.Desk.UndoTitle == did, "in the subject it takes back the subject alone", $"{typed}, “{one.SubjectBox.Text}”");
        await Hand.ClickAsync(one.SubjectBox); await Hand.PressAsync(Key.End); await Hand.TypeAsync(" once more"); main.CommandButton(MailCommand.New).Focus(); await World.SettleAsync(150); await Hand.PressAsync(Key.Z, Ctrl, 2); s.Check(!one.SubjectBox.Text.EndsWith("more", StringComparison.Ordinal) && await WordsAsync(one) == text, "clicked beside the draft, it means the subject if that was written in last", $"“{one.SubjectBox.Text}”");
        one.To.Input.Focus(); await World.SettleAsync(100); one.To.Add([new("Tom Ellery", Mail.Tom)]); int had = one.To.People.Count; await Hand.PressAsync(Key.Z, Ctrl); s.Check(one.To.People.Count == had - 1 && w.Desk.UndoTitle == did, "in To it takes back a name", $"{had} to {one.To.People.Count}");
        await Hand.ClickAsync(World.ById<TextBox>(main, "Search")); await Hand.TypeAsync("goat"); string asked = World.ById<TextBox>(main, "Search").Text; await Hand.PressAsync(Key.Z, Ctrl, 4); s.Check(asked == "goat" && World.ById<TextBox>(main, "Search").Text.Length < 4 && await WordsAsync(one) == text && w.Desk.UndoTitle == did, "in the search field it only means what was typed there", $"“{asked}” to “{World.ById<TextBox>(main, "Search").Text}”");
        World.ById<TextBox>(main, "Search").Text = ""; await World.SettleAsync(400); foreach (var d in main.Drafts.ToList()) await main.CloseDraftAsync(d); await World.SettleAsync(300);

        var kept = await NewAsync(w, "In its own window"); var id = kept.Id; await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300); var own = w.Desk.ComposeWindow(id);
        try
        {
            await World.UntilAsync(() => own.Compose.Ready, "the draft in its own window"); own.Activate(); await World.SettleAsync(400); var v = own.Compose; await WriteAsync(v, " apart"); await Hand.PressAsync(Key.Z, Ctrl, 2);
            s.Check(!(await WordsAsync(v)).Contains("apart") && w.Desk.UndoTitle == did, "in a window of its own Ctrl+Z takes back what is written there", await WordsAsync(v)); await Hand.PressAsync(Key.A, Ctrl); await Hand.PressAsync(Key.U, Ctrl); s.Equal("true", (await v.Editor.EvalAsync("document.queryCommandState('underline')")).ToLowerInvariant(), "and Ctrl+U underlines");
        }
        finally { own.Close(); await World.SettleAsync(400); }
    }

    /// <summary>"i cant double click to open recipient bubbles in the cc line..." So every line, wherever the keyboard was before, and with one row of names and with several.</summary>
    static async Task NamesAsync(Suite s, World w)
    {
        var main = w.Main; main.Activate(); var v = await NewAsync(w, "Names to open"); v.To.Add([new("Leen Qasim", Mail.Leen), new("Tom Ellery", Mail.Tom)]); World.Click(World.ById<Button>(v, "Compose.ShowBcc")); await World.SettleAsync(200);
        MailAddress[] many = [.. Enumerable.Range(1, 9).Select(i => new MailAddress($"Person Number {i}", $"person{i}@northline.example"))]; v.Cc.Add(many); v.Bcc.Add([new("Priya Nair", "priya@northline.example"), new("Omar Haddad", "omar@haddad.example")]); await v.SaveAsync(); await World.SettleAsync(400); var failed = new List<string>(); int tried = 0;
        foreach (var (line, box) in new[] { ("To", v.To), ("Cc", v.Cc), ("Bcc", v.Bcc) })
            foreach (string from in new[] { "the text", "the subject", "the same line", "another line", "the list" })
                foreach (int at in new[] { 0, box.People.Count - 1 })
                {
                    tried++; if (from == "the text") await Hand.ClickAsync(v.Editor, 60, 30); else if (from == "the subject") await Hand.ClickAsync(v.SubjectBox); else if (from == "the same line") { box.Input.Focus(); await World.SettleAsync(80); } else if (from == "another line") { (box == v.To ? v.Cc : v.To).Input.Focus(); await World.SettleAsync(80); } else { main.List.Focus(); await World.SettleAsync(80); }
                    var who = box.People[at]; int had = box.People.Count; var chip = World.All<Button>(box).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Recipient").ElementAt(at); chip.BringIntoView(); await World.SettleAsync(80);
                    await Hand.ClickAsync(chip, 2, new(Math.Min(40, chip.ActualWidth / 3), chip.ActualHeight / 2)); bool open = box.Input.Text.Contains(who.Address) && box.People.Count == had - 1 && box.Input.IsKeyboardFocused; if (!open) failed.Add($"{line} {at + 1} from {from}: “{box.Input.Text}”, {had} to {box.People.Count}");
                    await Hand.PressAsync(Key.Enter); await World.SettleAsync(120); if (box.People.Count != had || !box.People[at].Same(who.Address)) failed.Add($"{line} {at + 1} from {from} didn't come back: {string.Join(", ", box.People.Select(p => p.Display))}, “{box.Input.Text}”");
                    while (box.People.Count < had && v.To.History.CanUndo) v.To.History.Undo();
                }
        s.Check(failed.Count == 0, "a double click on a name opens it in To, Cc and Bcc, wherever the keyboard was", $"{failed.Count} of {tried}: {string.Join("; ", failed.Take(12))}"); await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300);
    }

    /// <summary>"left clicking a red typo should bring up the corrections, not just right click, similar to office"</summary>
    static async Task TyposAsync(Suite s, World w)
    {
        var main = w.Main; main.Activate(); var v = await NewAsync(w, "Typos"); await Hand.ClickAsync(v.Editor, 60, 12); await Hand.PressAsync(Key.A, Ctrl); await Hand.TypeAsync("This sentense has one brochhure in it."); await World.SettleAsync(400);
        async Task<string> OpenAsync() => (await v.Editor.EvalAsync("document.getElementById('words').hidden ? '' : [...document.getElementById('words').children].map(c => c.textContent).join('|')")).Trim('"');
        async Task<Point> AtAsync(string word) { var at = (await v.Editor.EvalAsync($"(() => {{ const w = document.createTreeWalker(document.getElementById('editor'), NodeFilter.SHOW_TEXT); let n; while (n = w.nextNode()) if (n.data.includes('{word}')) {{ const r = document.createRange(); r.setStart(n, n.data.indexOf('{word}') + 2); r.setEnd(n, n.data.indexOf('{word}') + 3); const b = r.getBoundingClientRect(); return (b.left + b.width / 2) + ' ' + (b.top + b.height / 2); }} return '0 0'; }})()")).Trim('"').Split(' '); return new(double.Parse(at[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(at[1], System.Globalization.CultureInfo.InvariantCulture)); }
        async Task PointAsync(string word) { await Task.Delay(600); var p = await AtAsync(word); await Hand.ClickAsync(v.Editor, p.X, p.Y); for (int i = 0; i < 12 && await OpenAsync() == ""; i++) await Task.Delay(100); }

        await PointAsync("brochhure"); string rows = await OpenAsync(); s.Check(rows.Contains("brochure", StringComparison.Ordinal) && rows.EndsWith("Add to dictionary", StringComparison.Ordinal), "a left click on a wrong word shows what it could be", rows);
        await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "typo-click-light.png")); s.Check(v.Editor.HasKeyboard, "and the text keeps the keyboard");
        var row = (await v.Editor.EvalAsync("(() => { const r = [...document.getElementById('words').children].find(c => c.textContent === 'brochure')?.getBoundingClientRect(); return r ? (r.left + 20) + ' ' + (r.top + r.height / 2) : '0 0'; })()")).Trim('"').Split(' ');
        await Hand.ClickAsync(v.Editor, double.Parse(row[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(row[1], System.Globalization.CultureInfo.InvariantCulture)); await World.SettleAsync(300); string now = await WordsAsync(v); s.Check(now.Contains("one brochure in", StringComparison.Ordinal) && await OpenAsync() == "", "a click on a word puts it there and closes the list", now);
        await Hand.PressAsync(Key.Z, Ctrl); now = await WordsAsync(v); s.Check(now.Contains("one brochhure in", StringComparison.Ordinal), "Ctrl+Z takes it back", now);
        await PointAsync("sentense"); rows = await OpenAsync(); await Hand.TypeAsync("x"); now = await WordsAsync(v); s.Check(rows.Contains("sentence", StringComparison.Ordinal) && await OpenAsync() == "" && now.Contains('x'), "whoever goes on typing types into the word, and the list goes", $"{rows}, {now}"); await Hand.PressAsync(Key.Back);
        await PointAsync("sentense"); await Hand.PressAsync(Key.Escape); await World.SettleAsync(300); s.Check(await OpenAsync() == "" && main.Compose == v, "Escape closes the list and not the draft", $"{await OpenAsync()}, {main.Compose == v}");
        await PointAsync("has"); s.Equal("", await OpenAsync(), "a click on a word that is right shows nothing");
        await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300);
    }

    /// <summary>The other texts in Correspo hear their keys after a window, too.</summary>
    static async Task ElsewhereAsync(Suite s, World w)
    {
        var main = w.Main; Preferences.Open(main, "Signatures"); await World.UntilAsync(() => Application.Current.Windows.OfType<PreferencesWindow>().Any(), "the preferences"); var prefs = Application.Current.Windows.OfType<PreferencesWindow>().First(); await World.SettleAsync(400); await World.UntilAsync(() => World.All<SignaturePage>(prefs).Any(), "the signatures"); var page = World.All<SignaturePage>(prefs).First(); await page.Ready; World.Click(World.ById<Button>(page, "Signatures.Create")); await World.UntilAsync(() => page.Editor.Ready, "a new signature"); await World.SettleAsync(500);
        prefs.Activate(); await Hand.ClickAsync(page.Editor, 40, 12); await Hand.TypeAsync("Kind regards"); await Hand.PressAsync(Key.E, Ctrl); await World.SettleAsync(200); string set = await page.Editor.EvalAsync("getComputedStyle(getSelection().anchorNode.nodeType === 3 ? getSelection().anchorNode.parentElement : getSelection().anchorNode).textAlign");
        s.Check(page.Editor.HasKeyboard && set.Contains("center"), "Ctrl+E in a signature sets the line in the middle instead of leaving for the search", $"{page.Editor.HasKeyboard}, {set}"); await Hand.PressAsync(Key.Z, Ctrl, 2); await World.SettleAsync(200); s.Check(!(await page.Editor.EvalAsync("document.body.innerText")).Contains("Kind regards"), "and Ctrl+Z takes back what was written there", await page.Editor.EvalAsync("document.body.innerText"));
        prefs.Close(); await World.SettleAsync(400);
    }

    /// <summary>An email that is read: a click into it, and the keys mean this email.</summary>
    static async Task ReadingAsync(Suite s, World w)
    {
        var main = w.Main; main.Activate(); var m = Other(w, 3); string id = m.Header.InternetMessageId; await main.OpenAsync(m); await World.UntilAsync(() => main.Reader.Row?.Header.InternetMessageId == id, "the email"); await World.SettleAsync(600); await Hand.ClickAsync(main.Reader.Body, 40, 40);
        bool There() => main.Rows.Any(r => r.Header.InternetMessageId == id); await Hand.PressAsync(Key.Delete); s.Check(await World.SoonAsync(() => !There()), "Delete after a click into the email deletes it", main.StatusText); await World.SettleAsync(500);
        await Hand.PressAsync(Key.Z, Ctrl); s.Check(await World.SoonAsync(There), "and Ctrl+Z from the reading pane brings it back", main.StatusText);
    }
}
