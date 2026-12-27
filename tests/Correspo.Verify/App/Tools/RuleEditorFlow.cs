using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>The rule editor with everything a rule can hold, and running such rules by hand.</summary>
sealed class RuleEditorFlow : IChecks
{
    public string Area => "Tools rules in full";
    public int Minimum => 41;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    static readonly MailAddress Dana1 = new("Dana Whitfield", Dana), Leen1 = new("Leen Qasim", Leen), Tom1 = new("Tom Ellery", Tom), Bob = new("", "bob@haddad.example");
    static RuleWords Words(params string[] words) => new(words);
    static string Plain(string text) => text.Replace("\u2068", "").Replace("\u2069", "");
    static string[] Chips(RuleEditor editor, string id) => [.. World.All<Button>(Box(editor, id)).Where(b => AutomationProperties.GetAutomationId(b) == "Word").Select(AutomationProperties.GetName)];
    static WordsBox Box(RuleEditor editor, string id) => World.All<WordsBox>(editor).Single(b => b.Input == World.ById<TextBox>(editor, id));

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rules-full", prefs: p => p.Theme = "Light");
        var main = w.Main; var rules = (IMailRules)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text); await w.IndexedAsync();
        string Folder(string name) => w.Desk.Work.Mailbox.Folders.First(f => f.Account == Sam && f.Name == name).Id;
        async Task<IReadOnlyList<MailRule>> Stored() => await rules.RulesAsync(Sam, default);
        foreach (var old in await Stored()) await rules.DeleteRuleAsync(Sam, old.Id, default);

        // One rule as Outlook users make them, one with every condition there is, and one that says something nobody here knows.
        var several = await rules.SaveRuleAsync(Sam, new("", "Annual report", true, 1, new() { Anywhere = Words("annual report", "AR26", "التقرير السنوي") }, null, new(CopyTo: Folder("Cove Energy"), Stop: true)), default);
        var traits = Enum.GetValues<RuleTrait>().Where(t => t != RuleTrait.Plain).Aggregate((a, b) => a | b);
        var when = new RuleConditions(Words("cove", "weber"), Words("proof", "print"), Words("deadline"), Words("press@"), true, Importance.High, true)
        {
            FromPeople = new([Dana1, Leen1]), SentToPeople = new([Tom1]), Anywhere = Words("offer", "a, b", "عرض"), HeaderContains = Words("List-Id"), Category = Words("Red category", "Later"), Sensitivity = Sensitivity.Confidential, Size = new(500, 2048), Is = traits, Requested = RuleRequest.FollowUp
        };
        var full = await rules.SaveRuleAsync(Sam, new("", "Everything", false, 2, when, when with { Size = new(null, 1500), Requested = RuleRequest.Any },
            new(Folder("Cove Energy"), Folder("Admin"), true, true, false, Words("Green category", "Press"), new([Dana1, Bob]), true) { ForwardAsFileTo = new([Tom1]), RedirectTo = new([Leen1]), SetImportance = Importance.Low }), default);
        var strange = await rules.SaveRuleAsync(Sam, new("", "Newer", false, 3, new("bob") { Unknown = "{\"isSomethingNew\":true}" }, new() { Unknown = "{\"moonPhase\":[\"full\"]}" }, new(MarkRead: true) { Unknown = "{\"playSound\":\"bell\"}" }), default);

        var frame = await OpenAsync<PreferencesWindow>(() => Entry(Tools.Menu(main), "Menu.Rules").Pick()); var window = frame.Rules!; await World.UntilAsync(() => window.Items.Count == 3, "the rules");
        suite.Equal("When a message has “annual report”, “AR26” or “التقرير السنوي” in the subject or the text, copy it to Cove Energy and stop checking later rules.", Plain(window.Items[0].Sentence), "A rule with several words says what it does");
        suite.Check(new[] { "Edit", "Duplicate", "Run", "Delete" }.All(b => window.Named("Rules." + b).IsEnabled), "It can be edited, copied, run and deleted");
        await ShotsAsync(w, suite, frame, "rules-rich");

        // Opened and closed, nothing asks. Renamed, nothing else changes.
        async Task<RuleEditor> Edit(int at) { window.List.SelectedItem = window.Items[at]; return await OpenAsync<RuleEditor>(() => window.Press("Rules.Edit")); }
        foreach (var (rule, at) in new[] { (several, 0), (full, 1), (strange, 2) })
        {
            var editor = await Edit(at); Dialog.Asked.Clear();
            suite.Equal(Plain(window.Items[at].Sentence), Plain(editor.SummaryText), "The editor shows the whole rule: " + rule.Name);
            if (at != 2) await ShotsAsync(w, suite, editor, at == 0 ? "rule-words" : "rule-everything", at == 1);
            if (at == 2) { suite.Equal(3, World.All<Grid>(editor).Count(g => AutomationProperties.GetAutomationId(g).EndsWith(".Kept")), "What isn't known is named where it belongs"); await World.ShotAsync(editor, Path.Combine(suite.Evidence, "rule-unknown-light.png")); }
            editor.Press("Dialog.Cancel"); await ClosedAsync(editor); suite.Equal(0, Dialog.Asked.Count, "Nothing was changed by looking: " + rule.Name);
            editor = await Edit(at); World.ById<TextBox>(editor, "Rule.Name").Text = rule.Name + " 2"; Dialog.Answer = (_, _) => 0; editor.Press("Dialog.Save rule"); await ClosedAsync(editor); Dialog.Answer = null;
            suite.Equal(rule with { Name = rule.Name + " 2" }, (await Stored())[at], "A new name changes nothing else: " + rule.Name);
            await World.UntilAsync(() => window.Items[at].Rule.Name.EndsWith(" 2") && window.Named("Rules.Edit").IsEnabled, "the new name");
        }

        // Words.
        var words = await Edit(0); var box = World.ById<TextBox>(words, "When.Anywhere");
        suite.Equal("annual report|AR26|التقرير السنوي", string.Join('|', Chips(words, "When.Anywhere")), "Every word is a chip of its own");
        string Now() => string.Join('|', Box(words, "When.Anywhere").Words);
        box.Text = "budget,"; suite.Check(box.Text.Length == 0 && Chips(words, "When.Anywhere").Length == 4, "A comma ends a word"); box.Text = "forecast"; suite.Check(Now().EndsWith("|budget|forecast") && Plain(words.SummaryText).Contains("“budget” or “forecast”"), "A word still being typed counts", words.SummaryText);
        World.Key(box, Key.Enter); suite.Check(words.IsVisible && Chips(words, "When.Anywhere").Length == 5, "Enter ends a word and doesn't save the rule");
        box.Text = "\"Haddad, Sam\"؛"; suite.Equal("Haddad, Sam", Chips(words, "When.Anywhere")[^1], "Quotation marks keep a comma, and an Arabic semicolon ends a word too");
        box.Text = "ar26,"; suite.Equal(6, Chips(words, "When.Anywhere").Length, "The same word isn't taken twice");
        box.Text = ""; box.Focus(); World.Key(box, Key.Back); suite.Equal("Haddad, Sam", AutomationProperties.GetName((System.Windows.DependencyObject)Keyboard.FocusedElement), "Backspace goes to the last word");
        World.Key((System.Windows.UIElement)Keyboard.FocusedElement, Key.Delete); World.Key(box, Key.Back); World.Key((System.Windows.UIElement)Keyboard.FocusedElement, Key.Enter);
        suite.Check(box.Text == "forecast" && Chips(words, "When.Anywhere").Length == 4, "Delete takes a word out, and Enter takes one back into the text", box.Text + "/" + Now()); box.Text = "";
        suite.Equal("annual report|AR26|التقرير السنوي|budget", Now(), "What is left is what the rule looks for");

        // The menus.
        static string Shape(IEnumerable<Control> menu) => string.Join('|', menu.Select(m => m is MenuItem i ? i.Header + (i.Items.Count > 0 ? $" ({i.Items.OfType<MenuItem>().Count()})" : "") : "-"));
        suite.Equal("It's from someone|The subject contains|It's sent to someone|It has an attachment, or none|-|People (2)|Words (2)|About me (5)|Kind of message (11)|More (5)", Shape(words.When.Menu()), "The conditions used most come first, the others by what they are about");
        suite.Equal("Move it to a folder|Categorise it|Mark it as read|Flag it|Delete it|-|Send it on (3)|More (2)", Shape(words.Then.Menu()), "So do the actions");
        words.When.AddButton.Focus(); World.Click(words.When.AddButton); await World.SettleAsync(250);
        var menu = System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(h => h.RootVisual).OfType<System.Windows.DependencyObject>().SelectMany(World.All<ContextMenu>).First(m => m.IsOpen); MenuShot(menu, Path.Combine(suite.Evidence, "rule-menu-light.png")); menu.IsOpen = false;

        // Exact people, with the way to a part of a name.
        Entry(words.Except.Menu(), "Except.FromPeople.Add").Pick(); await World.SettleAsync(80); var people = World.All<RecipientBox>(words).Single(); people.Input.Text = "cove.example";
        words.Press("Dialog.Save rule"); await World.UntilAsync(() => words.ErrorText.Length > 0 && words.Named("Dialog.Save rule").IsEnabled, "the explanation");
        suite.Equal("“cove.example” isn't a complete address. For a part of a name or address, add “The sender contains” from People instead.", words.ErrorText, "A part of an address isn't taken for a person, and the other condition is named");
        people.Input.Text = Dana + ";"; Entry(words.Except.Menu(), "Except.ToMe.Add").Pick(); await World.SettleAsync(80);
        suite.Check(Plain(words.SummaryText).EndsWith($"except when it is from {Dana} or has you in To.") && words.Text().Contains("Any one of these is enough"), "Exceptions are told as each enough on its own", words.SummaryText);

        // Deleting for good, and sending on.
        Entry(words.Then.Menu(), "Then.Purge.Add").Pick(); Entry(words.Then.Menu(), "Then.Delete.Add").Pick(); words.Press("Dialog.Save rule"); await World.UntilAsync(() => words.ErrorText.Length > 0 && words.Named("Dialog.Save rule").IsEnabled, "the refusal");
        suite.Equal("A message that is deleted for good can't also go to Deleted Items. Remove one of the two.", words.ErrorText, "The two ways to delete exclude each other"); words.Press("Then.Delete.Remove");
        Entry(words.Then.Menu(), "Then.Redirect.Add").Pick(); await World.SettleAsync(80); World.ById<TextBox>(words, "Then.Redirect").Text = Jonas + ";" + Tom + ";" + Leen + ";";
        Dialog.Asked.Clear(); Dialog.Answer = (title, _) => title.StartsWith("Delete messages") ? 0 : -1; words.Press("Dialog.Save rule"); await World.SettleAsync(400); suite.Equal("", words.ErrorText, "Nothing is wrong with it");
        suite.Check(Dialog.Asked[0].StartsWith("Delete messages for good?") && Dialog.Asked[1].StartsWith("Forward outside your organisation?") && Dialog.Asked[1].Contains(Jonas) && Dialog.Asked[1].Contains(Leen) && !Dialog.Asked[1].Contains(Tom), "Both are asked about, with everybody outside by address", string.Join(" / ", Dialog.Asked));
        Dialog.Answer = (_, _) => 0; words.Press("Dialog.Save rule"); await ClosedAsync(words); Dialog.Answer = null; var saved = (await Stored())[0];
        suite.Check(saved.Then is { Purge: true, Delete: false, RedirectTo.Count: 3 } && saved.Except == new RuleConditions() { FromPeople = Dana, Is = RuleTrait.ToMe } && saved.When.Anywhere!.Count == 4, "The mailbox holds what was built", saved.ToString());

        // A copy of a rule with everything.
        await World.UntilAsync(() => window.Named("Rules.Duplicate").IsEnabled && window.Items[0].Rule.Then.Purge, "the list"); window.List.SelectedItem = window.Items[1]; window.Press("Rules.Duplicate"); await World.UntilAsync(() => window.Items.Count == 4 && window.Named("Rules.Run").IsEnabled, "the copy"); var all = await Stored();
        suite.Equal((all[1].When, all[1].Except, all[1].Then), (all[2].When, all[2].Except, all[2].Then), "A copy holds every part");

        // Not every rule can be run by hand.
        async Task<string> Told(int at) { window.List.SelectedItem = window.Items[at]; await World.SettleAsync(60); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; window.Press("Rules.Run"); await World.SettleAsync(150); Dialog.Answer = null; return string.Join(" / ", Dialog.Asked); }
        suite.Check(await Told(1) is var why && why.StartsWith("This rule can't be run by hand") && why.Contains("in its internet headers") && why.Contains("It goes on working for mail that arrives."), "A rule that asks for what isn't on this PC says so instead of guessing", why);
        suite.Check((await Told(3)).Contains("something Correspo doesn't know"), "So does one with a part nobody here knows", Dialog.Asked.FirstOrDefault());
        frame.Close(); suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static void MenuShot(ContextMenu menu, string file)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(menu.ActualWidth * 1.5), (int)(menu.ActualHeight * 1.5), 144, 144, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(menu);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap)); using var stream = File.Create(file); encoder.Save(stream);
    }
}

/// <summary>A rule run by hand on mail that is already there: counted first, done exactly as counted, and taken back.</summary>
sealed class RuleHandFlow : IChecks
{
    public string Area => "Tools rules by hand";
    public int Minimum => 7;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rules-hand", prefs: p => p.Theme = "Light");
        var main = w.Main; var rules = (IMailRules)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        string Folder(string name) => w.Desk.Work.Mailbox.Folders.First(f => f.Account == Sam && f.Name == name).Id;
        foreach (var old in await rules.RulesAsync(Sam, default)) await rules.DeleteRuleAsync(Sam, old.Id, default);
        await w.SendAsync(Dana, Sam, "Kiln one", "The glaze is ready"); await w.SendAsync(Dana, Sam, "Second", "Nothing about it"); await w.SendAsync(Marcus, Sam, "Third", "The kiln is hot"); await w.Desk.Work.Mailbox.SyncAsync(default); await w.IndexedAsync();
        await rules.SaveRuleAsync(Sam, new("", "Kiln", false, 1, new() { Anywhere = new RuleWords(["glaze", "kiln"]) }, null, new(CopyTo: Folder("Admin"), MarkRead: true, Category: new RuleWords(["Red category", "Press"]), ForwardTo: Tom)), default);
        await rules.SaveRuleAsync(Sam, new("", "Only sends", false, 2, new() { Anywhere = "kiln" }, null, new(ForwardTo: Tom) { Purge = true }), default);
        var frame = await OpenAsync<PreferencesWindow>(() => Tools.Rules(main)); var window = frame.Rules!; await World.UntilAsync(() => window.Items.Count == 2, "the two rules");
        window.List.SelectedItem = window.Items[1]; await World.SettleAsync(60); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; window.Press("Rules.Run"); await World.SettleAsync(150); Dialog.Answer = null;
        suite.Check(Dialog.Asked.Single().Contains("All this rule does is forward it to " + Tom + " and delete it for good. By hand Correspo never"), "A rule that only sends on or deletes for good isn't run by hand", Dialog.Asked.FirstOrDefault());
        async Task<RuleRunDialog> Run() { window.List.SelectedItem = window.Items[0]; await World.UntilAsync(() => window.Named("Rules.Run").IsEnabled, "the page"); var d = await OpenAsync<RuleRunDialog>(() => window.Press("Rules.Run")); await World.UntilAsync(() => d.Plan != null, "the count"); return d; }
        int tom = w.Service.Inspect(Tom).Count, admin = w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Admin"); var run = await Run();
        suite.Check(run.Plan!.Count == 2 && run.NoteText.Contains("Left out by hand: forward it to " + Tom) && run.NoteText.Contains("Undo takes this back, except for the copies.") && run.NoteText.Contains("stays off for new messages"), "Before it runs, what is left out and what can be undone is told", run.CountText + " " + run.NoteText);
        await World.ShotAsync(run, Path.Combine(suite.Evidence, "rule-run-rich-light.png")); said.Clear(); run.Press("Dialog.Run now"); await ClosedAsync(run); await World.UntilAsync(() => said.Any(s => s.Contains("changed")), "the run");
        async Task<MessageHeader> Head(string subject) => await w.HeaderAsync(w.Held(Sam, subject).First(i => i.Folder.Kind == FolderKind.Inbox).Key);
        var (one, two, three) = (await Head("Kiln one"), await Head("Second"), await Head("Third"));
        suite.Check(!one.Unread && !three.Unread && two.Unread && one.Categories.SequenceEqual(["Red category", "Press"]) && two.Categories.Count == 0 && w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Admin") == admin + 2, "Exactly the messages that were counted are changed", $"{one.Unread} {two.Unread} {three.Unread} {string.Join(',', one.Categories)}");
        suite.Equal(tom, w.Service.Inspect(Tom).Count, "Nothing was sent");
        await w.Desk.Work.Mailbox.SyncAsync(default); run = await Run(); suite.Check(run.Plan!.Count == 0 && run.CountText.EndsWith("Everything it does there is already done."), "A second run copies nothing twice", run.CountText); run.Press("Dialog.Cancel"); await ClosedAsync(run);
        await w.Desk.UndoAsync(); await World.UntilAsync(() => said.Any(s => s.StartsWith("Undone")), "the undo"); one = await Head("Kiln one"); suite.Check(one.Unread && one.Categories.Count == 0, "Undo gives back what was there", string.Join(',', one.Categories));
        frame.Close(); suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
