using System.Windows.Automation;

namespace Correspo.Shell;

/// <summary>One part of a rule the person can add: how it reads, its control, its value and what is still wrong with it.</summary>
/// <param name="Group">The submenu it is found in. Empty for the few that are used most.</param>
/// <param name="Apart">A line stands above it in the menu.</param>
sealed record Clause(string Key, string Label, string MenuText, Func<object?, ClauseInput> Create, string Group = "", bool Apart = false);
/// <param name="Inner">The part of the control that takes the keyboard, where that isn't the control itself.</param>
sealed record ClauseInput(FrameworkElement? Control, Func<object?> Value, Func<string?> Problem, Func<Task>? Settle = null, FrameworkElement? Inner = null) { public FrameworkElement? Focus => Inner ?? Control; }

/// <summary>A heading, the chosen clauses as lines of a sentence, and a button that offers the ones not used yet.</summary>
sealed class ClauseList : StackPanel
{
    readonly IReadOnlyList<Clause> offers; readonly StackPanel lines = new(); readonly string id, joint;
    readonly List<(Clause Clause, ClauseInput Input, FrameworkElement Line, TextBlock Label)> used = [];
    readonly Button add; bool kept;
    /// <summary>Wide enough for the longest clause that has a control beside it.</summary>
    const double LabelColumn = 184;
    public event Action? Changed;
    internal Button AddButton => add;
    public int Count => used.Count + (kept ? 1 : 0);

    public ClauseList(string id, string heading, string addText, string joint, IReadOnlyList<Clause> offers)
    {
        this.id = id; this.offers = offers; this.joint = joint;
        Children.Add(LabelText(heading, "Ink", Type.Body, true)); lines.Margin = new(0, Space.X1, 0, 0); Children.Add(lines);
        // Pulled left by its own padding and edge, so the plus stands under the first letter of the heading.
        add = Tool(addText, Symbol(Icons.Add, "Accent"), () => Pop(add!, Menu()), addText).Id(id + ".Add"); add.HorizontalAlignment = HorizontalAlignment.Left; add.MinHeight = Metric.Command; add.Margin = new(-Metric.ButtonPad - 1, Space.X1, 0, 0);
        ((TextBlock)((StackPanel)add.Content).Children[1]).SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        Children.Add(add);
    }
    /// <summary>The ones used most, and the others in submenus by what they are about.</summary>
    internal IEnumerable<Control> Menu()
    {
        IEnumerable<Control> Items(IEnumerable<Clause> some)
        {
            bool any = false;
            foreach (var o in some) { if (o.Apart && any) yield return new Separator(); any = true; yield return Option(o.MenuText, () => { Add(o.Key, null, true); Changed?.Invoke(); }).Id($"{id}.{o.Key}.Add"); }
        }
        var open = offers.Where(o => used.All(u => u.Clause != o)).GroupBy(o => o.Group).ToList(); bool above = false;
        foreach (var item in Items(open.FirstOrDefault(g => g.Key.Length == 0) ?? Enumerable.Empty<Clause>())) { above = true; yield return item; }
        foreach (var group in open.Where(g => g.Key.Length > 0))
        {
            if (above) { above = false; yield return new Separator(); }
            var more = new MenuItem { Header = group.Key }; foreach (var item in Items(group)) more.Items.Add(item); yield return more;
        }
    }
    static double TextPad => Math.Max(0, (Metric.Field - Space.X5) / 2);

    public void Add(string key, object? value, bool focus = false)
    {
        var clause = offers.First(o => o.Key == key); var input = clause.Create(value);
        var line = Line(input.Control, out var label);
        if (input.Control is { } control) { control.VerticalAlignment = VerticalAlignment.Top; line.Children.Add(control.At(0, 1)); input.Focus!.Id($"{id}.{key}"); }
        var remove = IconButton("Remove", Icons.Close, () => { }, "Sub", Type.Caption).Named($"Remove “{clause.MenuText}”").Id($"{id}.{key}.Remove"); remove.Margin = new(Space.X1, 0, 0, 0); remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Click += (_, _) => { used.RemoveAll(u => u.Line == line); lines.Children.Remove(line); Relabel(); add.Focus(); Changed?.Invoke(); };
        line.Children.Add(remove.At(0, 2));
        used.Add((clause, input, line, label)); lines.Children.Add(line); Relabel();
        if (focus) Dispatcher.InvokeAsync(() => { line.BringIntoView(); (input.Focus ?? remove).Focus(); }, DispatcherPriority.Input);
    }
    /// <summary>A part of the rule that can't be shown. It is named, so nobody believes the rule is less than it is, and it stays.</summary>
    public void Keep(string text)
    {
        kept = true; var line = Line(null, out var label); label.Text = text; label.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); lines.Children.Insert(0, line.Id(id + ".Kept")); Relabel();
    }
    static Grid Line(FrameworkElement? control, out TextBlock label)
    {
        label = Wrapped("", "Ink", Type.Body); label.LineHeight = Space.X5; label.Margin = new(0, TextPad, Space.X3, TextPad); label.VerticalAlignment = VerticalAlignment.Top;
        var line = new Grid { MinHeight = Metric.Field, Margin = new(0, Space.X1, 0, Space.X1) };
        line.ColumnDefinitions.Add(new() { Width = control == null ? new(1, GridUnitType.Star) : new(LabelColumn) }); line.ColumnDefinitions.Add(new() { Width = control == null ? new(0) : new(1, GridUnitType.Star) }); line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        line.Children.Add(label); return line;
    }
    void Relabel()
    {
        for (int i = 0; i < used.Count; i++) { used[i].Label.Text = i == 0 && !kept ? used[i].Clause.Label : $"{joint} {used[i].Clause.Label}"; used[i].Input.Focus?.Named(used[i].Label.Text); }
        add.Show(used.Count < offers.Count);
    }
    public T? Get<T>(string key) => used.FirstOrDefault(u => u.Clause.Key == key).Input?.Value() is T value ? value : default;
    public T? One<T>(string key) where T : struct => used.FirstOrDefault(u => u.Clause.Key == key).Input?.Value() as T?;
    public bool Has(string key) => used.Any(u => u.Clause.Key == key);
    public string? Problem() => used.Select(u => u.Input.Problem()).FirstOrDefault(p => p != null);
    public Task SettleAsync() => Task.WhenAll(used.Select(u => u.Input.Settle?.Invoke() ?? Task.CompletedTask));
}

/// <summary>Builds a rule as a sentence: when this arrives, do that, except when. Stays open until the mailbox has accepted the rule.</summary>
sealed class RuleEditor : FormDialog
{
    readonly Account account; readonly MailRule? original; readonly int order; readonly (bool Flag, bool NoFiles) flags;
    readonly TextBox name = new() { Padding = Tools.FieldPad };
    readonly ClauseList when, then, except;
    readonly TextBlock summary = Wrapped("", "Ink", Type.Secondary), suggested = LabelText("", "Sub", Type.Body);
    readonly TextBlock every = Wrapped("With no condition, this rule applies to every message that arrives.", "Sub", Type.Secondary), any = Wrapped("Any one of these is enough to leave a message alone.", "Sub", Type.Secondary);
    readonly MailRule start;
    public MailRule? Saved { get; private set; }
    internal string SummaryText => summary.Text;
    protected override bool Changed => Build() != start;
    /// <summary>Whether the mailbox was asked to store it. Even when it then refused, a part may have been taken.</summary>
    public bool Tried { get; private set; }
    internal ClauseList When => when;
    internal ClauseList Then => then;
    internal ClauseList Except => except;

    public RuleEditor(FrameWindow owner, Account account, MailRule? rule, int order) : base(owner, rule == null ? "New rule" : "Edit rule", 640, 660)
    {
        this.account = account; original = rule; this.order = order;
        // What this mail service can't do isn't offered.
        flags = Desk.Work.Provider.ServiceOf(account.Id) is IMailRules service ? (service.Flags, service.SeesNoFiles) : (true, true);
        Put(Tools.FieldLabel("Name"));
        suggested.IsHitTestVisible = false; suggested.Margin = new(Space.X3, 0, Space.X3, 0);
        var naming = new Grid(); naming.Children.Add(name.Named("Name").Id("Rule.Name")); naming.Children.Add(suggested); Put(naming, Space.X1 + 2);
        name.Text = rule?.Name ?? "";
        name.FlowDirection = Direction.IsRightToLeft(name.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        when = new ClauseList("When", "When a message arrives and", "Add a condition", "and", Conditions());
        then = new ClauseList("Then", "Do this", "Add an action", "and", Actions());
        except = new ClauseList("Except", "Except when", "Add an exception", "or", Conditions());
        Put(when, Space.X6); Put(every, Space.X1); Put(then, Space.X5); Put(except, Space.X5); Put(any, Space.X1);
        if (rule != null) { Fill(when, rule.When); Fill(then, rule.Then); if (rule.Except is { } e) Fill(except, e); }

        var text = new StackPanel { Margin = new(Space.X6, Space.X3, Space.X6, 0) }; text.Children.Add(Tools.FieldLabel("What this rule does")); summary.Margin = new(0, Space.X1, 0, 0); text.Children.Add(summary);
        Error.Margin = new(0, Space.X2, 0, 0); text.Children.Add(Error);
        // The finished sentence stays in view above the buttons while the clauses scroll. Four lines of it at most.
        summary.LineHeight = Space.X5 - 2; summary.MaxHeight = summary.LineHeight * 4; summary.TextTrimming = TextTrimming.CharacterEllipsis;
        var foot = new DockPanel(); foot.DockIn(Rule(), Dock.Top); foot.DockIn(text); DockPanel.SetDock(foot, Dock.Bottom);
        Root.Children.Insert(Root.Children.Count - 1, foot);

        Finish("Save rule", "The rule was not saved.");
        foreach (var list in new[] { when, then, except }) list.Changed += Update;
        name.TextChanged += (_, _) => { name.FlowDirection = Direction.IsRightToLeft(name.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; Update(); };
        start = Build(); Update();
        Loaded += (_, _) => { if (rule == null) when.AddButton.Focus(); else name.Focus(); };
    }

    // ---- Clauses -----------------------------------------------------------------------------------------------------

    ClauseInput Words(RuleWords? value, string hint, string missing)
    {
        var box = new WordsBox(value?.AsEnumerable() ?? [], hint); box.Changed += Update;
        return new(box, () => RuleWords.Of(box.Words), () => box.Words.Count == 0 ? missing : null, Inner: box.Input);
    }
    ClauseInput Pick<T>(T value, params (string Text, T Value)[] options) where T : struct
    {
        var box = new ComboBox();
        foreach (var o in options) box.Items.Add(new ComboBoxItem { Content = o.Text, Tag = o.Value, IsSelected = o.Value.Equals(value) });
        box.SelectionChanged += (_, _) => Update();
        return new(box, () => (box.SelectedItem as ComboBoxItem)?.Tag, () => null);
    }
    static ClauseInput Plain() => new(null, () => true, () => null);

    Clause[] Conditions()
    {
        const string People = "People", Text = "Words", Me = "About me", Kind = "Kind of message", More = "More"; const string Part = "Name, address, or a part of it", Word = "Word or phrase";
        Clause Is(RuleTrait trait, string label, string group, bool apart = false) => new(trait.ToString(), label, char.ToUpper(label[0]) + label[1..], _ => Plain(), group, apart);
        return
        [
            new("FromPeople", "it's from", "It's from someone", v => Anybody("From", v as RulePeople, "Enter who the message is from.", "The sender contains")),
            new("Anywhere", "the subject or text has", "The subject or text contains", v => Words(v as RuleWords, Word, "Enter the words to look for in the subject or the text.")),
            new("Subject", "the subject contains", "The subject contains", v => Words(v as RuleWords, Word, "Enter the words to look for in the subject.")),
            new("SentToPeople", "it's sent to", "It's sent to someone", v => Anybody("Sent to", v as RulePeople, "Enter who the message is sent to.", "A recipient contains")),
            flags.NoFiles ? new("Attachment", "it has", "It has an attachment, or none", v => Pick(v as bool? ?? true, ("an attachment", true), ("no attachment", false))) : new("Attachment", "it has an attachment", "It has an attachment", _ => Plain()),
            new("From", "the sender contains", "The sender contains", v => Words(v as RuleWords, Part, "Enter who the message is from."), People),
            new("SentTo", "a recipient contains", "A recipient contains", v => Words(v as RuleWords, Part, "Enter who the message is sent to."), People),
            new("Body", "the text contains", "The text contains", v => Words(v as RuleWords, Word, "Enter the words to look for in the text."), Text),
            new("Header", "a header contains", "The internet headers contain", v => Words(v as RuleWords, Word, "Enter the words to look for in the internet headers."), Text),
            new("OnlyToMe", "it's sent only to me", "It's sent only to me", _ => Plain(), Me),
            Is(RuleTrait.ToMe, "I'm in To", Me), Is(RuleTrait.CcMe, "I'm in Cc", Me), Is(RuleTrait.ToOrCcMe, "I'm in To or Cc", Me), Is(RuleTrait.NotToMe, "it isn't addressed to me", Me),
            Is(RuleTrait.Invitation, "it's an invitation", Kind), Is(RuleTrait.Answer, "it's an answer to an invitation", Kind),
            Is(RuleTrait.AutomaticReply, "it's an automatic reply", Kind, true), Is(RuleTrait.Forwarded, "it was forwarded automatically", Kind), Is(RuleTrait.DeliveryReport, "it says that a message couldn't be delivered", Kind), Is(RuleTrait.ReadReceipt, "it's a read receipt", Kind),
            Is(RuleTrait.Encrypted, "it's encrypted", Kind, true), Is(RuleTrait.Signed, "it's digitally signed", Kind), Is(RuleTrait.Protected, "it has restricted permissions", Kind),
            Is(RuleTrait.Voicemail, "it's a voicemail", Kind, true), Is(RuleTrait.ApprovalRequest, "it's a request for approval", Kind),
            new("Importance", "its importance is", "Its importance is", v => Pick(v as Importance? ?? Importance.High, levels), More),
            new("Sensitivity", "it's marked", "It's marked private or confidential", v => Pick(v as Sensitivity? ?? Sensitivity.Private, ("Private", Sensitivity.Private), ("Personal", Sensitivity.Personal), ("Confidential", Sensitivity.Confidential), ("None of these", Sensitivity.Normal)), More),
            new("Category", "it's categorised as", "It's categorised as", v => CategoryButton(v as RuleWords, false), More),
            new("Size", "its size is", "Its size is", v => Sizes(v as RuleSize), More),
            new("Requested", "its sender asks for", "Its sender flagged it", v => Pick(v as RuleRequest? ?? RuleRequest.Any, [.. Enum.GetValues<RuleRequest>().Select(q => (RuleText.Asked(q), q))]), More)
        ];
    }
    static readonly (string, Importance)[] levels = [("High", Importance.High), ("Normal", Importance.Normal), ("Low", Importance.Low)];
    Clause[] Actions()
    {
        const string Send = "Send it on", More = "More"; const string Whom = "Enter the address to forward messages to.";
        Clause[] all =
        [
            new("Move", "move it to", "Move it to a folder", v => FolderButton(v as string, "Move to folder", "Choose the folder to move messages to.")),
            new("Copy", "copy it to", "Copy it to a folder", v => FolderButton(v as string, "Copy to folder", "Choose the folder to copy messages to.")),
            new("Category", "categorise it as", "Categorise it", v => CategoryButton(v as RuleWords, true)),
            new("Read", "mark it as read", "Mark it as read", _ => Plain()),
            new("Flag", "flag it", "Flag it", _ => Plain()),
            new("Delete", "delete it", "Delete it", _ => Plain()),
            new("Stop", "stop checking later rules", "Stop checking later rules", _ => Plain(), "", true),
            new("Forward", "forward it to", "Forward it", v => Anybody("Forward to", v as RulePeople, Whom), Send),
            new("Attach", "forward it as a file to", "Forward it as an attachment", v => Anybody("Forward as an attachment to", v as RulePeople, Whom), Send),
            new("Redirect", "redirect it to", "Redirect it, as if from its first sender", v => Anybody("Redirect to", v as RulePeople, "Enter the address to redirect messages to."), Send),
            new("Level", "set its importance to", "Set its importance", v => Pick(v as Importance? ?? Importance.High, levels), More),
            new("Purge", "delete it for good", "Delete it for good", _ => Plain(), More)
        ];
        return flags.Flag ? all : [.. all.Where(c => c.Key != "Flag")];
    }
    static Button Chooser() => new() { Style = (Style)Application.Current.FindResource("Action"), HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = Metric.Field };
    static DockPanel Chosen(UIElement icon, string text, bool set)
    {
        var chevron = Tools.Drop();
        var label = LabelText("", set ? "Ink" : "Sub"); label.Bidi(text);
        var row = new DockPanel(); row.DockIn(chevron, Dock.Right); row.DockIn(icon); row.DockIn(label); return row;
    }
    string? FolderName(string id) => Desk.Work.Mailbox.Folders.FirstOrDefault(f => f.Account == account.Id && f.Id == id)?.Name;
    ClauseInput FolderButton(string? id, string title, string missing)
    {
        var b = Chooser().Tint("Field");
        void Draw()
        {
            var folder = id == null ? null : Desk.Work.Mailbox.Folders.FirstOrDefault(f => f.Account == account.Id && f.Id == id);
            var icon = Symbol(Folders.Glyph(folder?.Kind ?? FolderKind.Other), "Accent"); icon.Margin = new(0, 0, Space.X2, 0);
            b.Content = Chosen(icon, folder?.Name ?? (id == null ? "Choose a folder" : "This folder no longer exists"), folder != null);
            AutomationProperties.SetHelpText(b, folder?.Name ?? "No folder chosen");
        }
        b.Click += (_, _) => { if (FolderPicker.Ask(this, title, account.Id) is { } f) { id = f.Id; Draw(); Update(); } };
        Draw();
        return new(b, () => id, () => id == null || FolderName(id) == null ? missing : null);
    }
    /// <param name="all">The rule gives all of them. Otherwise it looks for any one of them.</param>
    ClauseInput CategoryButton(RuleWords? value, bool all)
    {
        var b = Chooser().Tint("Field"); List<string> chosen = [.. value?.AsEnumerable() ?? []];
        static Border Dot(string name) => new() { Width = Space.X3, Height = Space.X3, CornerRadius = new(Space.X3 / 2), Background = Category.Brush(name), VerticalAlignment = VerticalAlignment.Center };
        void Draw()
        {
            var icons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(chosen.Count == 0 ? 0 : 2, 0, chosen.Count == 0 ? Space.X2 : Space.X2 + 2, 0) };
            if (chosen.Count == 0) icons.Children.Add(Symbol(Icons.Tag, "Accent")); else foreach (var c in chosen) { var dot = Dot(c); if (icons.Children.Count > 0) dot.Margin = new(-Space.X1, 0, 0, 0); icons.Children.Add(dot); }
            string names = chosen.Count == 0 ? "Choose a category" : all ? Phrases.And(chosen) : Phrases.Or(chosen);
            b.Content = Chosen(icons, names, chosen.Count > 0); b.ToolTip = names; AutomationProperties.SetHelpText(b, chosen.Count == 0 ? "No category chosen" : names);
        }
        bool Has(string name) => chosen.Contains(name, StringComparer.OrdinalIgnoreCase);
        void Turn(string name, bool on) { chosen.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)); if (on) chosen.Add(name); Draw(); Update(); }
        Control Choice(string name)
        {
            // The menu stays open, because a rule may have several.
            var item = new MenuItem { Header = name.Replace("_", "__"), IsCheckable = true, IsChecked = Has(name), StaysOpenOnClick = true, Icon = Dot(name) };
            item.Click += (_, _) => { bool on = !Has(name); Turn(name, on); item.IsChecked = on; }; return item;
        }
        b.Click += (_, _) => Pop(b, Category.Standard.Select(c => c.Name).Concat(chosen).Distinct(StringComparer.OrdinalIgnoreCase).Select(Choice).Append(new Separator()).Append(Option("New category…", () =>
        {
            if (Dialog.Prompt(this, "New category", "Category name", accept: "Add", problem: t => string.IsNullOrWhiteSpace(t) ? "Enter a name." : t.Contains(',') || t.Contains(';') ? "A name can't contain a comma or semicolon." : null) is { } name) Turn(name.Trim(), true);
        })));
        Draw();
        return new(b, () => RuleWords.Of(chosen), () => chosen.Count == 0 ? "Choose a category." : null);
    }
    /// <summary>People by their full addresses, found as in an email.</summary>
    /// <param name="part">The condition that takes a part of an address, where there is one.</param>
    ClauseInput Anybody(string name, RulePeople? value, string missing, string? part = null)
    {
        var box = new RecipientBox(Desk, name) { Account = account.Id, BorderThickness = new(0), Padding = new(0), MinHeight = 0 };
        if (value != null) box.Set([.. value], "");
        // The box also reports a change when it only loses the keyboard. That must not clear what the form is asking for.
        string Shown() => string.Join(";", box.People) + "|" + box.Unresolved;
        string seen = Shown(); box.Changed += () => { if (Shown() is var now && now == seen) return; seen = now; Update(); };
        return new(FieldFrame.Dress(new Border { Child = box }), () => RulePeople.Of(box.People),
            () => box.Unresolved.Length > 0 ? $"{Phrases.Quote(box.Unresolved)} isn't a complete address." + (part == null ? "" : $" For a part of a name or address, add “{part}” from People instead.") : box.People.Count == 0 ? missing : null, box.ResolveAsync, box.Input);
    }
    /// <summary>From, to, or both. Kilobytes are what a rule counts in, and whole megabytes are easier to read.</summary>
    ClauseInput Sizes(RuleSize? value)
    {
        const int Mega = 1024; bool big = value == null || new[] { value.AtLeast, value.AtMost }.All(n => n == null || n % Mega == 0);
        var unit = new ComboBox { Margin = new(Space.X2, 0, 0, 0) }.Named("Unit").Id("Size.Unit"); foreach (var u in new[] { "KB", "MB" }) unit.Items.Add(new ComboBoxItem { Content = u, IsSelected = u == "MB" == big });
        TextBox Field(int? n, string name) => new TextBox { Text = n is { } k ? (big ? k / Mega : k).ToString("0") : "", Padding = Tools.FieldPad, MinWidth = 64 }.Named(name);
        TextBox least = Field(value?.AtLeast, "At least"), most = Field(value?.AtMost, "At most").Id("Size.Most");
        // Null for an empty field, and a number below zero for what can't be one.
        int? Read(TextBox box) => box.Text.Trim().Length == 0 ? null : decimal.TryParse(box.Text, out var n) && n >= 0 && n * (unit.SelectedIndex == 1 ? Mega : 1) is <= int.MaxValue and var k ? (int)Math.Round(k) : -1;
        foreach (var box in new[] { least, most }) box.TextChanged += (_, _) => Update(); unit.SelectionChanged += (_, _) => Update();
        TextBlock Between(string text) { var l = LabelText(text, "Sub"); l.Margin = new(Space.X2, 0, Space.X2, 0); return l; }
        var row = new Grid(); foreach (var width in new[] { GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new() { Width = width });
        var from = Between("from"); from.Margin = new(0, 0, Space.X2, 0);
        foreach (var (part, i) in new FrameworkElement[] { from, least, Between("to"), most, unit }.Select((p, i) => (p, i))) row.Children.Add(part.At(0, i));
        return new(row, () => (Read(least), Read(most)) is (null or >= 0, null or >= 0) and not (null, null) and var (a, z) ? new RuleSize(a, z) : null,
            () => (Read(least), Read(most)) switch { (null, null) => "Enter the smallest size, the largest, or both.", (< 0, _) or (_, < 0) => "Enter the size as a number.", ({ } a, { } z) when a > z => "The first size has to be the smaller one.", _ => null }, Inner: least);
    }

    // ---- The rule ----------------------------------------------------------------------------------------------------

    static readonly RuleTrait[] traits = [.. Enum.GetValues<RuleTrait>().Where(t => t is not (RuleTrait.None or RuleTrait.Plain))];
    static void Fill(ClauseList list, RuleConditions c)
    {
        void Put(string key, object? value) { if (value != null) list.Add(key, value); }
        if (c.Unknown != null) list.Keep("it fits something Correspo doesn't know. That part stays as it is.");
        Put("From", c.From); Put("FromPeople", c.FromPeople); Put("Anywhere", c.Anywhere); Put("Subject", c.SubjectContains); Put("Body", c.BodyContains); Put("SentTo", c.SentTo); Put("SentToPeople", c.SentToPeople);
        if (c.OnlyToMe) list.Add("OnlyToMe", null); foreach (var t in traits) if (c.Is.HasFlag(t)) list.Add(t.ToString(), null);
        Put("Attachment", c.HasAttachment); Put("Importance", c.Importance); Put("Sensitivity", c.Sensitivity); Put("Category", c.Category); Put("Size", c.Size); Put("Requested", c.Requested); Put("Header", c.HeaderContains);
    }
    static void Fill(ClauseList list, RuleActions a)
    {
        void Put(string key, object? value) { if (value != null) list.Add(key, value); }
        void Tick(string key, bool on) { if (on) list.Add(key, null); }
        if (a.Unknown != null) list.Keep("do something Correspo doesn't know. That part stays as it is.");
        Put("Move", a.MoveTo); Put("Copy", a.CopyTo); Put("Category", a.Category); Tick("Read", a.MarkRead); Tick("Flag", a.Flag); Put("Level", a.SetImportance);
        Put("Forward", a.ForwardTo); Put("Attach", a.ForwardAsFileTo); Put("Redirect", a.RedirectTo); Tick("Delete", a.Delete); Tick("Purge", a.Purge); Tick("Stop", a.Stop);
    }
    static RuleConditions Read(ClauseList l, string? unknown) => new(l.Get<RuleWords>("From"), l.Get<RuleWords>("Subject"), l.Get<RuleWords>("Body"), l.Get<RuleWords>("SentTo"), l.One<bool>("Attachment"), l.One<Importance>("Importance"), l.Has("OnlyToMe"))
    {
        FromPeople = l.Get<RulePeople>("FromPeople"), SentToPeople = l.Get<RulePeople>("SentToPeople"), Anywhere = l.Get<RuleWords>("Anywhere"), HeaderContains = l.Get<RuleWords>("Header"), Category = l.Get<RuleWords>("Category"),
        Sensitivity = l.One<Sensitivity>("Sensitivity"), Size = l.Get<RuleSize>("Size"), Requested = l.One<RuleRequest>("Requested"), Is = traits.Where(t => l.Has(t.ToString())).Aggregate(RuleTrait.None, (all, t) => all | t), Unknown = unknown
    };
    static RuleActions Actions(ClauseList l, string? unknown) => new(l.Get<string>("Move"), l.Get<string>("Copy"), l.Has("Read"), l.Has("Flag"), l.Has("Delete"), l.Get<RuleWords>("Category"), l.Get<RulePeople>("Forward"), l.Has("Stop"))
    {
        ForwardAsFileTo = l.Get<RulePeople>("Attach"), RedirectTo = l.Get<RulePeople>("Redirect"), SetImportance = l.One<Importance>("Level"), Purge = l.Has("Purge"), Unknown = unknown
    };
    MailRule Build() => new(original?.Id ?? "", name.Text.Trim(), original?.Enabled ?? true, original?.Order ?? order, Read(when, original?.When.Unknown), except.Count == 0 ? null : Read(except, original?.Except?.Unknown), Actions(then, original?.Then.Unknown));

    /// <summary>A name that says what the rule is about, for people who don't want to think of one.</summary>
    string Suggest(MailRule rule)
    {
        string text = RuleText.Conditions(rule.When) is { Count: > 0 } c ? "Message " + c[0] : RuleText.Actions(rule.Then, FolderName) is { Count: > 0 } a ? "Every message: " + a[0] : "New rule";
        return text.Length > 60 ? text[..59].TrimEnd() + "…" : text;
    }
    void Update()
    {
        if (summary == null || except == null) return;
        var rule = Build();
        summary.Text = RuleText.Sentence(rule, FolderName); summary.ToolTip = summary.Text;
        suggested.Text = Suggest(rule); suggested.Show(name.Text.Length == 0);
        every.Show(when.Count == 0); any.Show(except.Count > 1); Fail("");
    }
    string? Problem() => when.Problem() ?? (then.Count == 0 ? "Choose at least one thing for the rule to do." : then.Problem()) ?? except.Problem() ??
        (then.Has("Move") && (then.Has("Delete") || then.Has("Purge")) ? "A rule can't both move and delete a message. Remove one of them." : then.Has("Delete") && then.Has("Purge") ? "A message that is deleted for good can't also go to Deleted Items. Remove one of the two." : null);

    protected override async Task<string?> StoreAsync()
    {
        await Task.WhenAll(when.SettleAsync(), then.SettleAsync(), except.SettleAsync());
        if (Problem() is { } wrong) return wrong;
        var rule = Build(); if (rule.Name.Length == 0) rule = rule with { Name = Suggest(rule) };
        if (Desk.Obstacle(Capability.Rules, account.Id) is { } why) return why;
        if (Desk.Work.Provider is not IMailRules service) return "This mailbox doesn't support rules.";
        if (!Agree(this, rule, account.Address, "Save rule")) return "";
        // A part nobody touched here may still read a little different once it went through the form.
        if (original is { } was) rule = rule with { When = rule.When == start.When ? was.When : rule.When, Except = rule.Except == start.Except ? was.Except : rule.Except, Then = rule.Then == start.Then ? was.Then : rule.Then };
        Tried = true;
        return await ClashDialog.StoreAsync(this, Phrases.Quote(rule.Name) + " was", rule, original, async (r, opened) => Saved = await service.SaveRuleAsync(account.Id, r, Desk.Work.Life, opened)) ? null : "";
    }
    /// <summary>Asks before a rule touches every message, deletes for good or sends mail out of the organisation by itself.</summary>
    internal static bool Agree(FrameWindow owner, MailRule rule, MailAddress account, string accept)
    {
        if (rule.When.Nothing && !rule.Unsure && Dialog.Ask(owner, "Apply to every message?", $"{Phrases.Quote(rule.Name)} has no condition, so it applies to every message that arrives.", accept, "Cancel") != 0) return false;
        if (rule.Then.Purge && Dialog.Warn(owner, "Delete messages for good?", $"Every message that fits {Phrases.Quote(rule.Name)} will be gone at once. It doesn't go to Deleted Items first, and nobody can bring it back.", accept, "Cancel") != 0) return false;
        var outside = RuleText.Outside(rule, account); if (outside.Count == 0) return true;
        return Dialog.Ask(owner, "Forward outside your organisation?", $"Messages that fit will be sent on to {Phrases.And([.. outside.Select(p => p.Address)])} automatically. {(outside.Count == 1 ? "That address is" : "Those addresses are")} outside {account.Domain}.", accept, "Cancel") == 0;
    }
}
