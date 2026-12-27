using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>Rules built in the editor, then judged by where real delivered messages end up.</summary>
sealed class RuleFlow : IChecks
{
    public string Area => "Tools rules";
    public int Minimum => 62;
    public TimeSpan Limit => TimeSpan.FromMinutes(6);

    static void Add(ClauseList list, string id, string key) => Entry(list.Menu(), $"{id}.{key}.Add").Pick();
    static void Type(RuleEditor editor, string id, string text) { editor.UpdateLayout(); World.ById<TextBox>(editor, id).Text = text; }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rules", prefs: p => p.Theme = "Light");
        var main = w.Main; var rules = (IMailRules)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        async Task<IReadOnlyList<MailRule>> Stored() => await rules.RulesAsync(Sam, default);
        string Folder(string name) => w.Desk.Work.Mailbox.Folders.First(f => f.Account == Sam && f.Name == name).Id;
        string Where(string subject) => string.Join(",", w.Held(Sam, subject).Select(i => i.Folder.Name).Order());

        var frame = await OpenAsync<PreferencesWindow>(() => Entry(Tools.Menu(main), "Menu.Rules").Pick()); suite.Equal("Rules", frame.Page, "The menu entry opens the rules, which are a page of the preferences"); var window = frame.Rules!;
        await World.UntilAsync(() => window.Items.Count == 2, "the rules");
        suite.Equal("Newsletters|Arabic from Leen", string.Join("|", window.Items.Select(r => r.Rule.Name)), "The window lists the mailbox's rules in the order they run");
        suite.Equal("When a message is from “leen@qasim-translation.example”, categorise it as Arabic, except when it has “invoice” in the subject.", Normal(window.Items[1].Sentence), "A rule reads as one plain sentence");
        Tools.Rules(main); await World.SettleAsync();
        suite.Equal(1, System.Windows.Application.Current.Windows.OfType<PreferencesWindow>().Count(), "Opening rules again brings back the same window");
        var commands = new[] { "New", "Edit", "Duplicate", "Delete", "Up", "Down", "Run" }.Select(id => window.Named("Rules." + id)).ToList();
        suite.Check(commands.All(b => b.IsVisible) && commands.Where((_, i) => i is not (3 or 4 or 5)).All(b => World.All<TextBlock>(b).Count(t => t.IsVisible) == 2), "At its normal size the page shows its commands with their words, and moving and deleting as icons");
        await ShotsAsync(w, suite, frame, "rules");

        // A rule that files, categorises and stops, built one clause at a time.
        var editor = await OpenAsync<RuleEditor>(() => window.Press("Rules.New"));
        suite.Check(editor.Text().Contains("applies to every message that arrives"), "An empty rule warns that it applies to every message");
        editor.Press("Dialog.Save rule"); await World.SettleAsync(80);
        suite.Equal("Choose at least one thing for the rule to do.", editor.ErrorText, "A rule without an action is not saved");
        Add(editor.When, "When", "From"); Add(editor.When, "When", "Subject"); Add(editor.Then, "Then", "Move");
        editor.Press("Dialog.Save rule"); await World.SettleAsync(80);
        suite.Equal("Enter who the message is from.", editor.ErrorText, "An empty condition is pointed out");
        Type(editor, "When.From", "cove.example"); Type(editor, "When.Subject", "design");
        editor.Press("Dialog.Save rule"); await World.SettleAsync(80);
        suite.Equal("Choose the folder to move messages to.", editor.ErrorText, "A missing folder is pointed out");
        FolderPicker.Choose = f => f.First(x => x.Name == "Cove Energy"); editor.Press("Then.Move"); FolderPicker.Choose = null;
        Add(editor.Then, "Then", "Category"); await World.SettleAsync(60);
        var category = editor.Named("Then.Category"); World.Click(category); await World.SettleAsync(120);
        var menu = OpenMenu(category); menu.Items.OfType<MenuItem>().First(m => (string)m.Header == "Green category").Pick(); menu.IsOpen = false;
        Add(editor.Then, "Then", "Read"); Add(editor.Except, "Except", "Importance"); Add(editor.Then, "Then", "Stop"); await World.SettleAsync(80);
        suite.Equal("When a message is from “cove.example” and has “design” in the subject, move it to Cove Energy, categorise it as Green category, mark it as read and stop checking later rules, except when it is marked high importance.", Normal(editor.SummaryText), "The summary follows the clauses as they are added");
        var removes = World.All<Button>(editor).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b).EndsWith(".Remove")).ToList();
        suite.Check(removes.Count == 7 && removes.All(b => b.ActualWidth >= Metric.IconButton - .5 && b.ActualHeight >= Metric.IconButton - .5), "Every clause's Remove button is a full-size icon button", string.Join(", ", removes.Select(b => $"{b.ActualWidth:0.#}x{b.ActualHeight:0.#}")));
        await ShotsAsync(w, suite, editor, "rule-editor");
        Type(editor, "Rule.Name", "Cove design"); editor.Press("Dialog.Save rule"); await ClosedAsync(editor);
        var made = (await Stored()).FirstOrDefault(r => r.Name == "Cove design");
        suite.Check(made is { Enabled: true, Order: 3 } && made.When == new RuleConditions(From: "cove.example", SubjectContains: "design") && made.Except == new RuleConditions(Importance: Importance.High) && made.Then == new RuleActions(MoveTo: Folder("Cove Energy"), MarkRead: true, Category: "Green category", Stop: true), "The mailbox holds exactly the rule that was built", made?.ToString());
        await World.UntilAsync(() => window.Items.Count == 3, "the new rule in the list");

        await w.SendAsync(Dana, Sam, "New design proof"); await w.SendAsync(Dana, Sam, "Lunch on Friday"); await w.SendAsync(Tom, Sam, "Office design");
        await w.SendAsync(Dana, Sam, "Urgent design change", shape: m => m.Importance = MimeKit.MessageImportance.High);
        suite.Equal("Cove Energy", Where("New design proof"), "A matching message is filed on arrival");
        var filed = await w.HeaderAsync(w.Held(Sam, "New design proof").Single().Key);
        suite.Check(!filed.Unread && filed.Categories.Contains("Green category"), "It is also categorised and marked read", string.Join(",", filed.Categories));
        suite.Equal("Inbox/Inbox", Where("Lunch on Friday") + "/" + Where("Office design"), "Messages that match only one condition stay in the Inbox");
        suite.Equal("Inbox", Where("Urgent design change"), "The exception keeps an important message in the Inbox");

        // Order: a rule that stops keeps later rules away, so the order decides the result.
        window.List.SelectedItem = window.Items[2]; editor = await OpenAsync<RuleEditor>(() => window.Press("Rules.New"));
        Add(editor.When, "When", "From"); Type(editor, "When.From", "dana"); Add(editor.Then, "Then", "Flag"); await World.SettleAsync(60);
        editor.Press("Dialog.Save rule"); await ClosedAsync(editor);
        await World.UntilAsync(() => window.Items.Count == 4, "the fourth rule");
        suite.Equal("Message is from “dana”", (await Stored())[3].Name, "A rule left without a name gets one that says what it is about");
        await w.SendAsync(Dana, Sam, "Second design proof");
        suite.Equal(FlagState.None, (await w.HeaderAsync(w.Held(Sam, "Second design proof").Single().Key)).Flag.State, "A rule that stops keeps later rules from running");
        suite.Check(!window.Named("Rules.Down").IsEnabled && Help(window.Named("Rules.Down")) == "This rule already runs last.", "Move down explains why it is off on the last rule", Help(window.Named("Rules.Down")));
        window.Press("Rules.Up"); await World.UntilAsync(() => window.Items[2].Rule.Name.Contains("dana") && window.Named("Rules.Up").IsEnabled, "the new order");
        suite.Equal("Newsletters|Arabic from Leen|Message is from “dana”|Cove design", string.Join("|", (await Stored()).Select(r => r.Name)), "Moving a rule up changes the stored order");
        suite.Check((await Stored()).Select(r => r.Order).SequenceEqual([1, 2, 3, 4]), "Every rule keeps a place of its own");
        await w.SendAsync(Dana, Sam, "Third design proof");
        suite.Check((await w.HeaderAsync(w.Held(Sam, "Third design proof").Single().Key)).Flag.State == FlagState.Flagged && Where("Third design proof") == "Cove Energy", "In the new order both rules act on the message");
        window.List.SelectedItem = window.Items[2]; World.Key(window.List, Key.Space);
        await World.UntilAsync(() => !window.Items[2].Rule.Enabled, "the rule to turn off");
        suite.Check(!(await Stored())[2].Enabled, "Space turns the selected rule off in the mailbox");
        await w.SendAsync(Dana, Sam, "Fourth design proof");
        suite.Equal(FlagState.None, (await w.HeaderAsync(w.Held(Sam, "Fourth design proof").Single().Key)).Flag.State, "A rule that is off does nothing");
        Toggle(World.All<CheckBox>(window.List).First(c => c.DataContext == window.Items[2])); await World.UntilAsync(() => window.Items[2].Rule.Enabled, "the switch");
        suite.Check((await Stored())[2].Enabled, "The switch turns it on again");

        // Forwarding outside asks first, also when an existing rule is switched on.
        window.List.SelectedItem = window.Items[3]; editor = await OpenAsync<RuleEditor>(() => window.Press("Rules.New"));
        Add(editor.When, "When", "Body"); Type(editor, "When.Body", "printer"); Add(editor.Then, "Then", "Forward"); await World.SettleAsync(60);
        var to = World.All<RecipientBox>(editor).Single(); to.Input.Text = "not an address"; editor.Press("Dialog.Save rule"); await World.UntilAsync(() => editor.Named("Dialog.Save rule").IsEnabled && editor.ErrorText.Length > 0, "the explanation");
        suite.Check(editor.ErrorText.Contains("isn't a complete address"), "An incomplete forwarding address is refused", editor.ErrorText);
        // The box does this whenever it loses the keyboard, for example when someone looks the address up in another window.
        to.Take(false); await World.SettleAsync(60);
        suite.Check(editor.ErrorText.Contains("isn't a complete address"), "The explanation stays when the box only loses the keyboard", editor.ErrorText);
        to.Input.Text = Jonas; Type(editor, "Rule.Name", "Printer notes"); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => -1;
        editor.Press("Dialog.Save rule"); await World.SettleAsync(250);
        suite.Check(Dialog.Asked is [var q] && q.StartsWith("Forward outside your organisation?") && q.Contains(Jonas), "Forwarding outside the organisation asks first", string.Join(" / ", Dialog.Asked));
        suite.Check((await Stored()).Count == 4 && editor.IsVisible, "Declining saves nothing and keeps the editor open");
        Dialog.Answer = (_, _) => 0; editor.Press("Dialog.Save rule"); await ClosedAsync(editor); await World.UntilAsync(() => window.Items.Count == 5, "the forwarding rule");
        await w.SendAsync(Marcus, Sam, "Print specification", "The printer needs the file by noon.");
        var copy = w.Held(Jonas, "FW: Print specification");
        suite.Check(copy.Count == 1 && w.Held(Sam, "Print specification").Count == 1, "The forward arrives in the other mailbox and the original stays", copy.Count.ToString());

        // Every message, declined.
        editor = await OpenAsync<RuleEditor>(() => window.Press("Rules.New")); Add(editor.Then, "Then", "Delete"); Add(editor.Then, "Then", "Move"); await World.SettleAsync(60);
        FolderPicker.Choose = f => f.First(x => x.Name == "Admin"); editor.Press("Then.Move"); FolderPicker.Choose = null;
        editor.Press("Dialog.Save rule"); await World.SettleAsync(80);
        suite.Equal("A rule can't both move and delete a message. Remove one of them.", editor.ErrorText, "Move and delete together are refused");
        editor.Press("Then.Move.Remove"); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => -1; editor.Press("Dialog.Save rule"); await World.SettleAsync(120);
        suite.Check(Dialog.Asked is [var every] && every.StartsWith("Apply to every message?") && (await Stored()).Count == 5, "A rule for every message asks first", string.Join(" / ", Dialog.Asked));
        Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 1; editor.Press("Dialog.Cancel"); await World.SettleAsync(120);
        suite.Check(editor.IsVisible && Dialog.Asked is [var lost] && lost.StartsWith("Discard your changes?"), "Closing the editor with changes asks first");
        Dialog.Answer = (_, _) => 0; editor.Press("Dialog.Cancel"); await ClosedAsync(editor);
        suite.Equal(5, (await Stored()).Count, "Discarding leaves the rules as they were");

        // Edit keeps the identity, a refusal keeps the dialog.
        window.List.SelectedItem = window.Items[4]; string id = window.Items[4].Rule.Id; Dialog.Answer = (_, _) => 0;
        editor = await OpenAsync<RuleEditor>(() => World.Key(window.List, Key.Enter)); World.Click(World.ById<Button>(editor, "Word.Remove")); Type(editor, "When.Body", "print shop");
        w.Service.Faults.Offline = true; editor.Press("Dialog.Save rule"); await World.UntilAsync(() => editor.ErrorText.Length > 0, "the refusal");
        suite.Check(editor.IsVisible && editor.ErrorText == "The rule was not saved. The practice mailbox is offline.", "When the mailbox refuses, the editor stays open and says why", editor.ErrorText);
        w.Service.Faults.Offline = false; await World.SettleAsync(100); editor.Press("Dialog.Save rule"); await ClosedAsync(editor);
        suite.Check((await Stored()).Single(r => r.Id == id).When.BodyContains == "print shop" && (await Stored()).Count == 5, "Editing changes the same rule");

        // Duplicate, delete, run now.
        window.List.SelectedItem = window.Items[0]; window.Press("Rules.Duplicate"); await World.UntilAsync(() => window.Items.Count == 6 && window.Named("Rules.Run").IsEnabled, "the duplicate");
        var all = await Stored();
        suite.Check(all[1] is { Name: "Newsletters copy", Enabled: false } && all[1].Then == all[0].Then && all.Select(r => r.Order).Distinct().Count() == 6, "A duplicate follows its original and starts off", string.Join("|", all.Select(r => $"{r.Order} {r.Name}")));
        window.List.SelectedItem = window.Items[1]; Dialog.Answer = (_, _) => -1; window.Press("Rules.Delete"); await World.SettleAsync(100);
        suite.Equal(6, (await Stored()).Count, "Cancelling a deletion keeps the rule");
        Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 0; window.Press("Rules.Delete"); await World.UntilAsync(() => window.Items.Count == 5 && window.Named("Rules.Run").IsEnabled, "the deletion");
        suite.Check((await Stored()).All(r => r.Name != "Newsletters copy") && Dialog.Asked.Single().Contains("Newsletters copy"), "Deleting names the rule and removes it from the mailbox"); Dialog.Answer = null;

        window.List.SelectedItem = window.Items.First(r => r.Rule.Name == "Cove design"); await World.SettleAsync(60);
        int before = w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Cove Energy"); var rule = window.Items.First(r => r.Rule.Name == "Cove design").Rule;
        int expected = w.Service.Inspect(Sam).Count(i => i.Folder.Kind == FolderKind.Inbox && Parse(i) is var m && m.From.Mailboxes.Any(f => f.Address.Contains("cove.example")) && (m.Subject ?? "").Contains("design", StringComparison.OrdinalIgnoreCase) && m.Importance != MimeKit.MessageImportance.High && !(m.Headers["X-Priority"] ?? "").StartsWith('1'));
        var run = await OpenAsync<RuleRunDialog>(() => window.Press("Rules.Run"));
        suite.Equal("Inbox", run.Folder?.Name, "Run now starts with the Inbox");
        await World.UntilAsync(() => run.Plan != null, "the count");
        suite.Check(run.Plan!.Count == expected && Normal(run.CountText) == $"{expected} of the {w.Service.Inspect(Sam).Count(i => i.Folder.Kind == FolderKind.Inbox)} messages in Inbox {(expected == 1 ? "fits this rule. It will be applied to that one." : "fit this rule. It will be applied to all of them.")}", "It counts before anything is changed", run.CountText);
        suite.Equal(before, w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Cove Energy"), "Counting changes nothing");
        await ShotsAsync(w, suite, run, "rule-run");
        said.Clear(); run.Press("Dialog.Run now"); await ClosedAsync(run); await World.UntilAsync(() => said.Any(s => s.Contains("changed")), "the run");
        int moved = w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Cove Energy") - before;
        suite.Check(moved > 0 && moved == expected && said.Any(s => Normal(s) == $"“Cove design” changed {moved} {(moved == 1 ? "message" : "messages")} in Inbox."), "Running a rule moves the matching mail and reports the real number", $"{moved} moved, {expected} expected, said {string.Join("/", said)}");
        suite.Check(Normal(window.StatusText).StartsWith("“Cove design” changed"), "The outcome is also shown on the rules page", window.StatusText);
        run = await OpenAsync<RuleRunDialog>(() => window.Press("Rules.Run")); await World.UntilAsync(() => run.Plan != null, "the second count");
        suite.Check(!run.Named("Dialog.Run now").IsEnabled && run.CountText.StartsWith("None of the ") && Help(run.Named("Dialog.Run now")) == run.CountText, "A run without matches says so and can't be started", run.CountText); run.Press("Dialog.Cancel"); await ClosedAsync(run);
        await w.Desk.UndoAsync(); await World.UntilAsync(() => w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Cove Energy") == before, "the undo");
        suite.Check(w.Service.Inspect(Sam).Count(i => i.Folder.Name == "Cove Energy") == before, "Undo brings the messages back");

        // Access while the mailbox is read-only.
        w.Service.Faults.ReadOnly = true; const string locked = "This practice mailbox is read-only at the moment.";
        window.List.SelectedIndex = 0; window.List.SelectedIndex = 1; await World.SettleAsync(60);
        suite.Check(new[] { "New", "Edit", "Duplicate", "Delete", "Up", "Down", "Run" }.All(b => window.Named("Rules." + b) is { IsEnabled: false } x && Help(x) == locked), "In a read-only mailbox every command is off with the mailbox's own sentence");
        bool was = window.Items[1].Rule.Enabled; World.Key(window.List, Key.Space); await World.SettleAsync(200);
        w.Service.Faults.ReadOnly = false; suite.Equal(was, (await Stored())[1].Enabled, "Space changes nothing in a read-only mailbox"); w.Service.Faults.ReadOnly = true;
        frame.Close(); await ClosedAsync(frame);
        var entry = Entry(Tools.Menu(main), "Menu.Rules"); suite.Check(!entry.IsEnabled && Help(entry) == locked, "The menu entry is off with the same sentence", Help(entry));
        said.Clear(); Tools.Rules(main); suite.Check(said.SequenceEqual([locked]) && !System.Windows.Application.Current.Windows.OfType<PreferencesWindow>().Any(), "Rules don't open and the reason is given");
        Preferences.Open(main, Preferences.Rules); frame = Preferences.Current(w.Desk)!; await frame.Rules!.Ready; await World.SettleAsync(100); suite.Check(frame.Rules.Items.Count > 0 && frame.Rules.StatusText == locked, "Found in the preferences instead, the rules can be read and the reason stands beneath them", frame.Rules.StatusText + frame.Rules.WhyText); frame.Close(); await ClosedAsync(frame);
        w.Service.Faults.ReadOnly = false;

        // A mailbox without rules.
        frame = await OpenAsync<PreferencesWindow>(() => Tools.Rules(main)); window = frame.Rules!; window.AccountBox.SelectedIndex = 1; await World.UntilAsync(() => window.Text().Contains("No rules yet"), "the empty state");
        suite.Check(window.Named("Rules.New").IsEnabled && !window.Named("Rules.Edit").IsEnabled, "An account without rules offers only a new one");
        await World.ShotAsync(frame, Path.Combine(suite.Evidence, "rules-empty-light.png")); frame.Close();
        suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static string Normal(string text) => text.Replace("\u2068", "").Replace("\u2069", "");
    static ContextMenu OpenMenu(Button owner) => System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<System.Windows.DependencyObject>()
        .SelectMany(World.All<ContextMenu>).FirstOrDefault(m => m.PlacementTarget == owner && m.IsOpen) ?? throw new InvalidOperationException("The menu is not open");
}
