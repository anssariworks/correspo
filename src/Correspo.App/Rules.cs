using System.ComponentModel;
using System.Windows.Automation;

namespace Correspo.Shell;

sealed class RuleItem(MailRule rule, string sentence, bool broken) : RowItem
{
    public MailRule Rule { get; private set; } = rule;
    public string Sentence { get; private set; } = sentence;
    public bool Broken { get; private set; } = broken;
    public string Warning => (Rule.Faulty ? "The mail service reports a problem with this rule. " : "") + (Broken ? "Its folder no longer exists." + (Rule.Obstacle == null ? " Edit the rule to choose another." : "") : "");
    public override string Spoken => $"{Rule.Name}, {(Rule.Enabled ? "on" : "off")}{(Warning.Length > 0 ? ", needs attention" : "")}. {Sentence}{(Rule.Obstacle is { } why ? " " + why : "")}";
    public void Update(MailRule next, string sentence, bool broken) { Rule = next; Sentence = sentence; Broken = broken; Refresh(); }
}

sealed class RuleRow : DockPanel
{
    readonly CheckBox on; readonly TextBlock name = LabelText(""), text = Wrapped("", "Sub", Type.Secondary), warn = LabelText("", "Problem", Type.Secondary), shut = Wrapped("", "Sub", Type.Secondary);
    RuleItem? item; bool filling;
    public RuleRow()
    {
        on = Tools.Switch("On", false, v => { if (item != null && !filling) Ancestor<RulesPage>(this)?.Turn(item, v); }).Id("Rule.On");
        // The row itself is the tab stop. Space turns the rule on or off.
        on.Focusable = false; on.VerticalAlignment = VerticalAlignment.Top;
        text.LineHeight = Space.X5; text.MaxHeight = Space.X5 * 6; text.TextTrimming = TextTrimming.CharacterEllipsis; text.Margin = new(0, Space.X1, 0, 0);
        warn.TextWrapping = TextWrapping.Wrap; warn.Margin = shut.Margin = new(0, Space.X1, 0, 0);
        var body = new StackPanel(); body.Children.Add(name); body.Children.Add(text); body.Children.Add(warn); body.Children.Add(shut);
        this.DockIn(on); this.DockIn(body);
        // The switch is as tall as the first line beside it, so the two share a centre in either density.
        void Dress() { on.Margin = new(Space.X2, Metric.RowPad - Space.X1 - 2, Space.X2, 0); body.Margin = new(Space.X1, Metric.RowPad, Space.X4, Metric.RowPad); }
        Dress(); Loaded += (_, _) => Dress();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is RuleItem old) PropertyChangedEventManager.RemoveHandler(old, Changed, "");
            item = e.NewValue as RuleItem;
            if (item != null) PropertyChangedEventManager.AddHandler(item, Changed, "");
            Fill();
        };
    }
    void Changed(object? sender, PropertyChangedEventArgs e) => Fill();
    void Fill()
    {
        if (item == null) return;
        filling = true; on.IsChecked = item.Rule.Enabled; filling = false; on.Named($"{item.Rule.Name} is {(item.Rule.Enabled ? "on" : "off")}"); on.ToolTip = item.Rule.Enabled ? "Turn off" : "Turn on";
        name.Bidi(item.Rule.Name); name.SetResourceReference(TextBlock.ForegroundProperty, item.Rule.Enabled ? "Ink" : "Sub");
        text.Text = item.Sentence; text.ToolTip = item.Sentence; warn.Text = item.Warning.TrimEnd(); warn.Show(warn.Text.Length > 0); shut.Text = item.Rule.Obstacle ?? ""; shut.Show(shut.Text.Length > 0);
    }
}

/// <summary>
/// The rules of one mailbox in the order they run, as a page of the preferences. They live in the mailbox and not among Correspo's own settings, so a change here counts at once,
/// also in Outlook, and doesn't wait for Save changes.
/// </summary>
sealed class RulesPage : DockPanel, IPreferencePage, IDisposable
{
    internal const string Glyph = "\uE9D5";
    /// <summary>What the search finds here before the page exists.</summary>
    internal static readonly Find[] Finds =
    [
        new("", "New rule", "filter sort file move automatically folder create add", Id: "Rules.New"),
        new("", "Run a rule now", "apply existing messages folder", Id: "Rules.Run")
    ];
    readonly PreferencesWindow window; readonly Desk desk;
    readonly Rows<RuleItem> rows = []; internal readonly VirtualList List;
    readonly StackPanel empty = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 520, Margin = new(0, Space.X4, 0, 0) };
    readonly DockPanel open = new(), accountLine = new(), closed = new(); readonly WrapPanel strip = new();
    readonly ComboBox accounts = new() { MinWidth = 180 };
    readonly TextBlock status = LabelText("", "Sub", Type.Caption), reason = Wrapped("", "Ink", Type.Body);
    readonly List<TextBlock> captions = [];
    readonly Button add, edit, copy, delete, up, down, run;
    Workspace? work; Account? account; bool busy, loaded, filling, disposed;
    Workspace Work => work!; Account Account => account!;
    IMailRules Service => (IMailRules)Work.Provider;
    internal IReadOnlyList<RuleItem> Items => rows;
    internal ComboBox AccountBox => accounts;
    internal string StatusText => status.Text;
    internal string WhyText => closed.IsVisible ? reason.Text : "";
    /// <summary>The loading in progress. Completes when the page shows what the mailbox has.</summary>
    internal Task Ready { get; private set; }
    RuleItem? Picked => List.SelectedItem as RuleItem;

    public RulesPage(PreferencesWindow window)
    {
        this.window = window; desk = window.Desk;
        Button Act(string name, string keys, string glyph, string id, Action does, bool words = true, string color = "Ink")
        {
            object face = Symbol(glyph, color); if (words) { var caption = LabelText(name); caption.SetResourceReference(MarginProperty, "IconLabelGap"); captions.Add(caption); face = Line((UIElement)face, caption); }
            var b = Btn(keys.Length > 0 ? $"{name}  {keys}" : name, face, does).Id(id); b.Margin = new(0, 0, Space.X1, 0); if (!words) { b.Width = Metric.IconButton; b.Padding = new(0); } strip.Children.Add(b); return b;
        }
        add = Act("New rule", "Ctrl+N", Icons.Add, "Rules.New", () => _ = EditAsync(null), color: "Accent");
        edit = Act("Edit", "Enter", Icons.Edit, "Rules.Edit", () => _ = EditAsync(Picked));
        copy = Act("Duplicate", "Ctrl+D", Icons.Copy, "Rules.Duplicate", () => _ = DuplicateAsync());
        run = Act("Run now", "", Icons.Play, "Rules.Run", () => _ = RunAsync());
        up = Act("Move up", "Ctrl+Up", Icons.SortUp, "Rules.Up", () => _ = MoveAsync(-1), false);
        down = Act("Move down", "Ctrl+Down", Icons.SortDown, "Rules.Down", () => _ = MoveAsync(1), false);
        delete = Act("Delete", "Delete", Icons.Delete, "Rules.Delete", () => _ = DeleteAsync(), false).Red();

        List = Tools.ListOf<RuleRow>("Rules").Id("Rules.List"); List.ItemsSource = rows; List.Margin = new(-Space.X3, 0, -Space.X3, 0);
        List.SelectionChanged += (_, _) => Refresh();
        List.MouseDoubleClick += (_, e) => { if (Ancestor<CheckBox>(e.OriginalSource as DependencyObject) == null && Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null) _ = EditAsync(Picked); };
        List.PreviewKeyDown += (_, e) => { if (Press(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true; };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && add!.IsEnabled) { e.Handled = true; _ = EditAsync(null); } };

        empty.Children.Add(LabelText("No rules yet", "Ink", Type.Title, true));
        var hint = Wrapped("A rule files, marks or forwards messages as they arrive, so you don't have to. It can put them into any folder, also one you make while you write the rule.", "Sub", Type.Body); hint.Margin = new(0, Space.X2, 0, 0);
        empty.Children.Add(hint); empty.Visibility = Visibility.Collapsed;

        accounts.Named("Account these rules are for").Id("Rules.Account"); accounts.Margin = new(Space.X3, 0, 0, 0); accounts.HorizontalAlignment = HorizontalAlignment.Left;
        accounts.SelectionChanged += (_, _) =>
        {
            if (filling || accounts.SelectedItem is not ComboBoxItem { Tag: Account next } || next.Id == account?.Id) return;
            if (busy) { Choose(account); Report("Wait until the last change has finished."); return; }
            account = next; Ready = LoadAsync(null);
        };
        accountLine.DockIn(LabelText("Account", "Sub", Type.Secondary)); accountLine.DockIn(accounts); accountLine.Margin = new(2, 0, 0, Space.X3);
        var note = Wrapped("Rules sort your mail as it arrives, one after another from the top. They belong to this mailbox, not to Correspo: a change counts right away, and anyone else sees their own.", "Sub", Type.Secondary); note.Margin = new(0, 0, 0, Space.X3);
        // The first glyph stands in the middle of its button, so the row moves left until it lines up with the text above.
        strip.Margin = new(-Metric.ButtonPad + 2, 0, 0, Space.X2); status.Id("Rules.Status"); status.Margin = new(0, Space.X2, 0, 0); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var inside = new Grid(); inside.Children.Add(List); inside.Children.Add(empty);
        open.DockIn(accountLine, Dock.Top); open.DockIn(note, Dock.Top); open.DockIn(strip, Dock.Top); open.DockIn(status, Dock.Bottom); open.DockIn(inside);

        var icon = Symbol("\uE946", "Accent", Metric.Glyph); icon.Margin = new(0, 2, Space.X3, 0); icon.VerticalAlignment = VerticalAlignment.Top; reason.Id("Rules.Why"); AutomationProperties.SetLiveSetting(reason, AutomationLiveSetting.Polite);
        closed.DockIn(icon); closed.DockIn(reason); closed.MaxWidth = 640; closed.HorizontalAlignment = HorizontalAlignment.Left; closed.VerticalAlignment = VerticalAlignment.Top; closed.Show(false);
        var both = new Grid(); both.Children.Add(open); both.Children.Add(closed); this.DockIn(both);
        Refresh(); Ready = ReloadAsync();
    }
    public void Fit(double side, double width, double windowHeight)
    {
        double room = Math.Max(0, width - side * 2); foreach (var c in captions) c.Show(room >= 560 || c == captions[0] && room >= 300);
        Margin = new(side, 0, side, windowHeight < 560 ? Space.X2 : Space.X4);
    }
    /// <summary>Another mailbox may have come, or this one may have become unable to keep rules.</summary>
    internal Task ReloadAsync()
    {
        if (disposed) return Task.CompletedTask;
        var now = desk.Work; if (now != work) { work = now; account = null; loaded = false; rows.Clear(); }
        filling = true; accounts.Items.Clear(); var able = Work.Mailbox.Accounts.Where(a => !a.Part && Work.Can(Capability.Rules, a.Id)).ToList(); if (able.Count == 0) able = [.. Work.Mailbox.Accounts]; foreach (var a in able) accounts.Items.Add(new ComboBoxItem { Content = a.Name, Tag = a, ToolTip = a.Address.Address }.Named(a.Name)); filling = false;
        account = able.FirstOrDefault(a => a.Id == account?.Id) ?? able.FirstOrDefault(a => a.Id == (window.Owner as MainWindow)?.Viewed) ?? able.FirstOrDefault(a => a.Own) ?? able.FirstOrDefault(); Choose(account); accountLine.Show(accounts.Items.Count > 1);
        return account == null || Keeper == null ? Shut() : LoadAsync(null);
    }
    IMailRules? Keeper => account == null ? null : work?.Provider.ServiceOf(account.Id) as IMailRules;
    string? Obstacle => desk.Obstacle(Capability.Rules, account?.Id);
    Task Shut() { Check(); return Task.CompletedTask; }
    void Choose(Account? which) { filling = true; accounts.SelectedItem = accounts.Items.Cast<ComboBoxItem>().FirstOrDefault(i => ((Account)i.Tag).Id == which?.Id); filling = false; }
    /// <summary>A mailbox that never keeps rules says so instead of a page of buttons that do nothing. One that only can't right now keeps its list.</summary>
    internal void Check()
    {
        if (disposed || work == null) return;
        var why = Obstacle; bool none = account == null || Keeper == null || why != null && !loaded;
        reason.Text = why ?? "No account is available yet."; closed.Show(none); open.Show(!none); Refresh();
        // The list can still be read. Why nothing in it can be changed stands beneath it.
        if (why != null && !none) { status.Text = why; status.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); }
    }
    public void Dispose() => disposed = true;
    string Summary { set { status.Text = value; } }
    void Report(string text) { status.Text = text; desk.Say(text); }
    /// <summary>What happened here is said on this page as well as in the main window.</summary>
    async Task<bool> DoAsync(Func<Task> action, string failed)
    {
        void Hear(Notice n) { told = true; status.Text = n.Text; status.SetResourceReference(TextBlock.ForegroundProperty, n.Problem ? "Problem" : "Sub"); }
        desk.Noticed += Hear;
        try { return await desk.Guard(action, failed); }
        finally { desk.Noticed -= Hear; Refresh(); }
    }
    bool told;

    string? FolderName(string id) => Work.Mailbox.Folders.FirstOrDefault(f => f.Account == Account.Id && f.Id == id)?.Name;
    async Task LoadAsync(string? select)
    {
        string account = Account.Id;
        await DoAsync(async () =>
        {
            var rules = await Service.RulesAsync(account, Work.Life);
            if (disposed || this.account?.Id != account) return;
            select ??= Picked?.Rule.Id;
            var old = rows.ToDictionary(r => r.Rule.Id);
            var next = rules.Select(r =>
            {
                string text = RuleText.Sentence(r, FolderName); bool broken = RuleText.Broken(r, FolderName);
                if (!old.TryGetValue(r.Id, out var item)) return new RuleItem(r, text, broken);
                item.Update(r, text, broken); return item;
            }).ToList();
            rows.Merge(next); loaded = true;
            List.SelectedItem = next.FirstOrDefault(r => r.Rule.Id == select) ?? List.SelectedItem ?? next.FirstOrDefault();
            if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
            empty.Show(next.Count == 0); List.Show(next.Count > 0);
            int active = next.Count(r => r.Rule.Enabled);
            if (!told) { Summary = next.Count == 0 ? "" : $"{Plural(next.Count, "rule")}, {active} on"; status.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); }
        }, "Could not read the rules.");
        told = false; Check();
    }
    void Refresh()
    {
        if (delete == null) return;
        var why = Obstacle ?? (busy ? "Wait until the last change has finished." : null);
        string? Need(bool ok, string otherwise) => why ?? (Picked == null ? "Select a rule first." : ok ? null : otherwise);
        add.Gate(why); int at = List.SelectedIndex;
        var rule = Picked?.Rule; string shut = rule?.Obstacle ?? ""; run.Gate(Need(true, ""));
        delete.Gate(Need(rule?.Fixed != true, shut)); foreach (var b in new[] { edit, copy }) b.Gate(Need(rule?.Obstacle == null, shut));
        string? Pass(int next) => rule?.Fixed == true ? shut : next >= 0 && next < rows.Count && rows[next].Rule.Fixed ? $"{Phrases.Quote(rows[next].Rule.Name)} can only be moved in Outlook, so nothing can change places with it here." : null;
        up.Gate(Need(at > 0, "This rule already runs first.") ?? Pass(at - 1)); down.Gate(Need(at < rows.Count - 1, "This rule already runs last.") ?? Pass(at + 1));
    }
    bool Press(Key key, ModifierKeys mods)
    {
        if (Picked is not { } item) return false;
        switch (key, mods)
        {
            case (Key.Enter, 0): if (edit.IsEnabled) _ = EditAsync(item); return true;
            case (Key.Delete, 0): if (delete.IsEnabled) _ = DeleteAsync(); return true;
            case (Key.Space, 0): Turn(item, !item.Rule.Enabled); return true;
            case (Key.D, ModifierKeys.Control): if (copy.IsEnabled) _ = DuplicateAsync(); return true;
            case (Key.Up, ModifierKeys.Control): if (up.IsEnabled) _ = MoveAsync(-1); return true;
            case (Key.Down, ModifierKeys.Control): if (down.IsEnabled) _ = MoveAsync(1); return true;
        }
        return false;
    }

    /// <summary>One change at a time. The list always ends up showing what the mailbox really holds, also after a failure.</summary>
    async Task ChangeAsync(Func<Task<string?>> change, string failed)
    {
        if (busy) return;
        busy = true; Refresh(); string? select = null;
        bool keys = List.IsKeyboardFocusWithin;
        try { await DoAsync(async () => select = await change(), failed); }
        finally { busy = false; }
        await LoadAsync(select);
        if (keys && Picked is { } item) List.FocusRow(item);
    }
    internal void Turn(RuleItem item, bool on)
    {
        List.SelectedItem = item;
        if (busy || Obstacle is not null || item.Rule.Fixed) { if ((Obstacle ?? (item.Rule.Fixed ? item.Rule.Obstacle : null)) is { } why) desk.Say(why); item.Update(item.Rule, item.Sentence, item.Broken); return; }
        var rule = item.Rule with { Enabled = on };
        if (on && !RuleEditor.Agree(window, rule, Account.Address, "Turn on")) { item.Update(item.Rule, item.Sentence, item.Broken); return; }
        _ = ChangeAsync(async () =>
        {
            var now = In(await NowAsync(), item); rule = now with { Enabled = on };
            // What it does now is what gets switched on.
            if (on && (now.When, now.Except, now.Then) != (item.Rule.When, item.Rule.Except, item.Rule.Then) && !RuleEditor.Agree(window, rule, Account.Address, "Turn on")) return now.Id;
            await Service.SaveRuleAsync(Account.Id, rule, Work.Life, now); desk.Say($"{Phrases.Quote(rule.Name)} is {(on ? "on" : "off")}"); return rule.Id;
        }, $"The rule was not turned {(on ? "on" : "off")}.");
    }
    /// <summary>The rules as they are now. What is on screen may be older, and nothing of it is written back.</summary>
    async Task<List<MailRule>> NowAsync() => [.. (await Service.RulesAsync(Account.Id, Work.Life)).OrderBy(r => r.Order)];
    static MailRule In(List<MailRule> now, RuleItem item) => now.Find(r => r.Id == item.Rule.Id) ?? throw new MailException(MailError.NotFound, "That rule no longer exists.");
    async Task EditAsync(RuleItem? item)
    {
        if (busy || (item == null ? !add.IsEnabled : !edit.IsEnabled)) return;
        var editor = new RuleEditor(window, Account, item?.Rule, rows.Count == 0 ? 1 : rows.Max(r => r.Rule.Order) + 1);
        if (editor.ShowDialog() != true || editor.Saved is not { } saved) { if (editor.Tried) await LoadAsync(item?.Rule.Id); return; }
        await LoadAsync(saved.Id);
        if (Picked is { } now) List.FocusRow(now);
        Report("Rule saved: " + Phrases.Isolate(saved.Name));
    }
    Task DuplicateAsync() => Picked is not { } item ? Task.CompletedTask : ChangeAsync(async () =>
    {
        // The copy sits right below the original. The rules after it make room from the bottom, so no two ever share a place. Where one of them can't, the copy goes to the end.
        var order = await NowAsync(); var rule = In(order, item); int at = order.IndexOf(rule); bool last = order.Skip(at + 1).Any(r => r.Fixed);
        if (!last && order.Skip(at + 1).FirstOrDefault(Broken) is { } bad) throw new MailException(MailError.Invalid, Fix(bad));
        var taken = order.Select(r => r.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        string name = rule.Name + " copy"; for (int i = 2; taken.Contains(name); i++) name = $"{rule.Name} copy {i}";
        var twin = rule with { Id = "", Name = name, Enabled = false }; string? made = null;
        if (last) made = (await Service.SaveRuleAsync(Account.Id, twin with { Order = order.Max(r => r.Order) + 1 }, Work.Life)).Id; else order.Insert(at + 1, twin);
        for (int i = order.Count - 1; i > at && !last; i--)
            if (order[i].Id.Length == 0) made = (await Service.SaveRuleAsync(Account.Id, order[i] with { Order = rule.Order + 1 }, Work.Life)).Id;
            else if (order[i].Order < rule.Order + i - at) await Service.SaveRuleAsync(Account.Id, order[i] with { Order = rule.Order + i - at }, Work.Life, order[i]);
        desk.Say($"Duplicated as {Phrases.Quote(name)}. The copy is off until you turn it on.");
        return made;
    }, "The rule was not duplicated.");
    bool Broken(MailRule r) => RuleText.Broken(r, FolderName);
    static string Fix(MailRule bad) => $"Edit {Phrases.Quote(bad.Name)} first. Its folder no longer exists.";
    Task MoveAsync(int step)
    {
        if (Picked is not { } item || rows.IndexOf(item) + step is var next && (next < 0 || next >= rows.Count)) return Task.CompletedTask;
        return ChangeAsync(async () =>
        {
            // Counted from where the rules stand now. They may have been moved elsewhere since they were read.
            var now = await NowAsync(); var rule = In(now, item); int at = now.IndexOf(rule), to = at + step; if (to < 0 || to >= now.Count) return rule.Id;
            var order = now.ToList(); order.RemoveAt(at); order.Insert(to, rule);
            // The two change places, and all the others keep theirs. Only where two rules share a place are all of them counted anew.
            var other = now[to]; var changed = now.Select(r => r.Order).Distinct().Count() == now.Count ? [(Rule: rule, other.Order), (Rule: other, rule.Order)]
                : order.Select((r, i) => (Rule: r, Order: i + 1)).Where(x => x.Rule.Order != x.Order).ToList();
            if (changed.FirstOrDefault(x => x.Rule.Fixed).Rule is { } held) throw new MailException(MailError.ReadOnly, held.Obstacle!);
            if (changed.FirstOrDefault(x => Broken(x.Rule)).Rule is { } bad) throw new MailException(MailError.Invalid, Fix(bad));
            foreach (var (r, place) in changed) await Service.SaveRuleAsync(Account.Id, r with { Order = place }, Work.Life, r);
            desk.Say($"{Phrases.Quote(rule.Name)} now runs {(to == 0 ? "first" : to == now.Count - 1 ? "last" : "after " + Phrases.Quote(order[to - 1].Name))}");
            return rule.Id;
        }, "The rule was not moved.");
    }
    Task DeleteAsync()
    {
        if (Picked is not { } item || Dialog.Warn(window, "Delete this rule?", $"{Phrases.Quote(item.Rule.Name)} will be deleted. Messages it has already handled stay as they are.", "Delete", "Cancel") != 0) return Task.CompletedTask;
        return ChangeAsync(async () =>
        {
            int at = rows.IndexOf(item); var next = at + 1 < rows.Count ? rows[at + 1] : at > 0 ? rows[at - 1] : null;
            await Service.DeleteRuleAsync(Account.Id, item.Rule.Id, Work.Life);
            desk.Say($"Rule deleted: {Phrases.Isolate(item.Rule.Name)}");
            return next?.Rule.Id;
        }, "The rule was not deleted.");
    }
    Task RunAsync()
    {
        if (Picked is not { } item) return Task.CompletedTask;
        if (RulePlan.Obstacle(item.Rule, FolderName) is { } why) { Dialog.Tell(window, "This rule can't be run by hand", why); return Task.CompletedTask; }
        var dialog = new RuleRunDialog(window, Account, item);
        if (dialog.ShowDialog() != true || dialog.Plan is not { } plan) return Task.CompletedTask;
        return ChangeAsync(async () =>
        {
            Summary = $"Running {Phrases.Quote(item.Rule.Name)} on {Phrases.Isolate(plan.Folder.Name)}…";
            await desk.RunRuleAsync(item.Rule, plan); return item.Rule.Id;
        }, "The rule did not finish.");
    }
}
