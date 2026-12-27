using System.ComponentModel;
using System.Globalization;

namespace Correspo.Shell;

sealed class PersonItem(Person person) : RowItem
{
    public Person Person { get; private set; } = person;
    public static string KeyOf(Person p) => p.Id ?? "@" + p.Address.Address.ToLowerInvariant();
    public string Name => Person.Address.Display is { Length: > 0 } n ? n : "(No name)";
    public string Detail => Person.Group ? $"Group of {Person.Members?.Count ?? 0}" : string.Join(", ", new[] { Person.Title, Person.Company }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } s ? s : Person.Address.Name.Length > 0 ? Person.Address.Address : "";
    public override string Spoken => Detail.Length > 0 ? $"{Name}, {Detail}" : Name;
    public void Update(Person next) { if (next == Person) return; Person = next; Refresh(); }
}

sealed class PersonRow : DockPanel
{
    readonly TextBlock initials, name = LabelText(""), detail = LabelText("", "Sub", Type.Secondary); PersonItem? item;
    public PersonRow()
    {
        var face = PeopleWindow.Face(PeopleWindow.RowFace, Type.Secondary, out initials);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, Space.X3, 0) }; text.Children.Add(name); text.Children.Add(detail);
        this.DockIn(face); this.DockIn(text);
        // A row with one line of text is as tall as one with two, so the list keeps an even rhythm.
        void Dress() { face.Margin = new(Space.X2, Metric.RowPad - Space.X1, Space.X3, Metric.RowPad - Space.X1); MinHeight = PeopleWindow.RowFace + (Metric.RowPad - Space.X1) * 2; }
        Dress(); Loaded += (_, _) => Dress();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is PersonItem old) PropertyChangedEventManager.RemoveHandler(old, Changed, "");
            item = e.NewValue as PersonItem;
            if (item != null) PropertyChangedEventManager.AddHandler(item, Changed, "");
            Fill();
        };
    }
    void Changed(object? sender, PropertyChangedEventArgs e) => Fill();
    void Fill()
    {
        if (item == null) return;
        PeopleWindow.Mark(initials, item.Person, Metric.Glyph); name.Bidi(item.Name); detail.Bidi(item.Detail); detail.Show(item.Detail.Length > 0);
    }
}

/// <summary>Contacts and the organisation's directory in one searchable list.</summary>
sealed class PeopleWindow : ToolWindow
{
    internal const string Glyph = Icons.Person;
    /// <summary>The circle with a person's initials: in a row of the list, at the top of the detail, and beside a member of a group.</summary>
    internal const double RowFace = 36, BigFace = 64, SmallFace = 28;
    readonly Rows<PersonItem> rows = []; internal readonly VirtualList List; internal readonly TextBox Query = new();
    internal readonly SlidingSelector Scope = new(("All", "Contacts and everyone in your organisation's directory"), ("Contacts", "Only the people you have saved"));
    readonly TextBlock nobody = Wrapped("", "Sub", Type.Body);
    readonly StackPanel detail = new() { Margin = new(Space.X8, Space.X6, Space.X8, Space.X6) };
    readonly Button add, edit, delete, mail, meet, find;
    readonly DispatcherTimer wait = new() { Interval = TimeSpan.FromMilliseconds(130) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(250) };
    IReadOnlyList<Person> contacts = []; int version; Person? drawn; string? prefer;
    IDirectory Service => (IDirectory)Work.Provider;
    internal PersonItem? Picked => List.SelectedItem as PersonItem;
    internal IReadOnlyList<PersonItem> Items => rows;
    internal StackPanel Detail => detail;
    internal static Border Face(double size, double text, out TextBlock initials)
    {
        initials = LabelText("", "Ink", text, true); initials.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Width = size, Height = size, CornerRadius = new(size / 2), Child = initials, VerticalAlignment = VerticalAlignment.Center }.Tint("Field");
    }
    static readonly FontFamily letters = Type.Text, icons = Type.Icons;
    internal static void Mark(TextBlock initials, Person p, double icon)
    {
        double normal = initials.Tag as double? ?? initials.FontSize; initials.Tag = normal;
        initials.Text = p.Group ? Icons.Person : ReaderView.Initials(p.Address.Display); initials.FontFamily = p.Group ? icons : letters; initials.FontSize = p.Group ? icon : normal; initials.FontWeight = p.Group ? FontWeights.Normal : FontWeights.SemiBold;
        // A person wears the same tint here as in the list of mail and in the reader. A group is not one person, and stays plain.
        if (initials.Parent is not Border face) return;
        if (p.Group || p.Address.Address.Length == 0) face.Tint("Field"); else face.Background = Faces.Tint(p.Address.Address);
    }

    public PeopleWindow(FrameWindow opener) : base(opener, "People", Glyph, 940, 660, 560, 400)
    {
        add = Act("New contact", "Ctrl+N", Icons.AddPerson, "People.New", () => _ = EditAsync(null, null), "Accent"); Divide();
        mail = Act("New mail", "Ctrl+Shift+M", Icons.Mail, "People.Mail", () => _ = MailAsync());
        meet = Act("New meeting", "Ctrl+Shift+Q", Icons.Calendar, "People.Meeting", Meet);
        find = Act("Find mail", "", Icons.Search, "People.Find", FindMail); Divide();
        edit = Act("Edit", "Enter", Icons.Edit, "People.Edit", () => _ = EditPickedAsync());
        delete = Act("Delete", "Delete", Icons.Delete, "People.Delete", () => _ = DeleteAsync()).Red();

        var search = Tools.SearchField(Query.Id("People.Search"), "Search people", () => { Query.Clear(); Query.Focus(); }); search.Margin = new(Space.X3, Space.X3, Space.X3, Space.X2);
        Scope.Margin = new(Space.X3, 0, Space.X3, Space.X2); Scope.Motion = () => Motion; Scope.Named("Show");
        List = Tools.ListOf<PersonRow>("People").Id("People.List"); List.ItemsSource = rows; List.Margin = new(Space.X1, 0, Space.X1, Space.X2);
        nobody.TextAlignment = TextAlignment.Center; nobody.Margin = new(Space.X6, Space.X8, Space.X6, 0); nobody.VerticalAlignment = VerticalAlignment.Top; nobody.HorizontalAlignment = HorizontalAlignment.Center;
        var lists = new Grid(); lists.Children.Add(List); lists.Children.Add(nobody);
        var left = new DockPanel(); left.DockIn(search, Dock.Top); left.DockIn(Scope, Dock.Top); left.DockIn(lists);
        var right = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var grid = new Grid(); grid.ColumnDefinitions.Add(new() { Width = new(5, GridUnitType.Star), MaxWidth = 340 }); grid.ColumnDefinitions.Add(new() { Width = new(7, GridUnitType.Star) });
        grid.Children.Add(Panel(left, new(Space.X2, Space.X2, Space.X1, Space.X2))); grid.Children.Add(Panel(right, new(Space.X1, Space.X2, Space.X2, Space.X2)).At(0, 1));
        Root.DockIn(grid);

        List.SelectionChanged += (_, _) => { Draw(); Refresh(); };
        List.MouseDoubleClick += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null) _ = MailAsync(); };
        List.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != 0) return;
            if (e.Key == Key.Enter) { e.Handled = true; _ = EditPickedAsync(); } else if (e.Key == Key.Delete) { e.Handled = true; if (delete.IsEnabled) _ = DeleteAsync(); }
        };
        Ghost.On(Query, _ => rows.Select(r => r.Person.Address.Display));
        Query.TextChanged += (_, _) => { wait.Stop(); wait.Start(); };
        Query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Query.Text.Length > 0) { e.Handled = true; Query.Clear(); }
            else if (e.Key is Key.Down or Key.Enter && rows.Count > 0) { e.Handled = true; List.SelectedIndex = Math.Max(0, List.SelectedIndex); List.FocusRow(List.SelectedItem); }
        };
        wait.Tick += (_, _) => { wait.Stop(); _ = LoadAsync(); };
        settle.Tick += (_, _) => { settle.Stop(); _ = LoadAsync(); };
        Scope.Chosen += part => _ = LoadAsync();
        PreviewKeyDown += (_, e) =>
        {
            Action? run = (e.Key, Keyboard.Modifiers) switch
            {
                (Key.N, ModifierKeys.Control) when add.IsEnabled => () => _ = EditAsync(null, null),
                (Key.M, ModifierKeys.Control | ModifierKeys.Shift) when mail.IsEnabled => () => _ = MailAsync(),
                (Key.Q, ModifierKeys.Control | ModifierKeys.Shift) when meet.IsEnabled => Meet,
                (Key.F or Key.E, ModifierKeys.Control) => () => { Query.Focus(); Query.SelectAll(); },
                _ => null
            };
            if (run != null) { e.Handled = true; Dispatcher.InvokeAsync(run); }
        };
        Work.Provider.Changed += OnChanged;
        Loaded += (_, _) => Query.Focus();
        Closed += (_, _) => { wait.Stop(); settle.Stop(); version++; Work.Provider.Changed -= OnChanged; };
        Refresh();
    }
    // Every arriving message raises this too, so a burst leads to one reading.
    void OnChanged(string account) => Dispatcher.InvokeAsync(() => { if (account == Account.Id && IsVisible) { settle.Stop(); settle.Start(); } }, DispatcherPriority.Background);

    static bool Matches(Person p, string[] words)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo; const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return words.All(w => new[] { p.Address.Name, p.Address.Address, p.Title, p.Company, p.Department, p.Phone, p.Notes }.Any(f => f != null && compare.IndexOf(f, w, loose) >= 0));
    }
    protected override async Task LoadAsync()
    {
        int mine = ++version; string account = Account.Id, text = Query.Text.Trim(); bool all = Scope.Selected == 0;
        await DoAsync(async () =>
        {
            var saved = await Service.ContactsAsync(account, Work.Life);
            var found = all ? await Service.FindPeopleAsync(account, text, 500, Work.Life) : [];
            if (mine != version) return;
            contacts = saved; var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // A saved contact stands for the same person in the directory, because it carries the notes.
            var addresses = saved.Where(c => c.Address.Address.Length > 0).Select(c => c.Address.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var people = saved.Where(c => Matches(c, words)).Concat(found.Where(p => p.Id == null && !addresses.Contains(p.Address.Address)))
                .DistinctBy(PersonItem.KeyOf).OrderBy(p => p.Address.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
            var old = rows.ToDictionary(r => PersonItem.KeyOf(r.Person)); string? keep = prefer ?? (Picked is { } now ? PersonItem.KeyOf(now.Person) : null);
            var next = people.Select(p => { if (!old.TryGetValue(PersonItem.KeyOf(p), out var item)) return new PersonItem(p); item.Update(p); return item; }).ToList();
            rows.Merge(next);
            List.SelectedItem = next.FirstOrDefault(r => PersonItem.KeyOf(r.Person) == keep) ?? next.FirstOrDefault();
            if (prefer != null && List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
            prefer = null;
            nobody.Text = next.Count > 0 ? "" : text.Length > 0 ? $"No one matches {Phrases.Quote(text)}." : all ? "No people to show." : "No contacts yet. New contact adds the first one.";
            nobody.Show(next.Count == 0); Summary = Plural(next.Count, all ? "person or group" : "contact", all ? "people and groups" : "contacts");
            Draw(); Refresh();
        }, "Could not read the people.");
    }
    protected override void Refresh()
    {
        if (delete == null || Work == null) return;
        var p = Picked?.Person; string? none = p == null ? "Select a person first." : null, write = Desk.Obstacle(Capability.ChangeState), blank = p?.Address.Address.Length == 0 ? "This contact has no email address." : null;
        add.Gate(write); mail.Gate(none ?? blank); find.Gate(none ?? blank); meet.Gate(Desk.Obstacle(Capability.Calendar) ?? none ?? blank);
        string? own = p is { Id: null } ? "This person comes from the directory, which only your organisation can change. Add them to your contacts to keep your own details." : null;
        edit.Gate(write ?? none ?? own); delete.Gate(write ?? none ?? own);
    }

    // ---- Detail ------------------------------------------------------------------------------------------------------

    void Draw()
    {
        var p = Picked?.Person; if (p != null && p == drawn && detail.Children.Count > 0) return;
        drawn = p; detail.Children.Clear();
        if (p == null) return;
        var face = Face(BigFace, Type.Subject, out var initials); Mark(initials, p, Space.X6); face.Margin = new(0, 0, Space.X4, 0);
        var name = Wrapped("", "Ink", Type.Subject).Id("Person.Shown"); name.FontWeight = FontWeights.SemiBold; name.Bidi(Picked!.Name);
        var line = Wrapped("", "Sub", Type.Body); line.Margin = new(0, 2, 0, 0); line.Bidi(p.Group ? $"Group of {p.Members?.Count ?? 0}" : string.Join(", ", new[] { p.Title, p.Company }.Where(s => !string.IsNullOrWhiteSpace(s)))); line.Show(line.Text.Length > 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; words.Children.Add(name); words.Children.Add(line);
        var top = new DockPanel { Margin = new(0, 0, 0, Space.X5) }; top.DockIn(face); top.DockIn(words); detail.Children.Add(top); detail.Children.Add(Rule());

        void Field(string label, string? value, Action? run = null, string hint = "")
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var l = Tools.FieldLabel(label); l.Margin = new(0, Space.X5, 0, Space.X1); detail.Children.Add(l);
            if (run != null)
            {
                var text = Wrapped(value, "Accent", Type.Body); text.TextWrapping = TextWrapping.Wrap;
                // The button reaches past its text on every side, and gives the same back, so the text stands where plain text would.
                var b = Btn(hint, text, run).Id("Person.Field." + label); b.HorizontalAlignment = HorizontalAlignment.Left; b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Padding = new(Space.X2, Space.X1, Space.X2, Space.X1); b.Margin = new(-Space.X2 - 1, -Space.X1 - 1, 0, -Space.X1 - 1); b.Named($"{label}: {value}"); detail.Children.Add(b); return;
            }
            // A read-only box instead of a label, so a phone number or a note can be selected and copied.
            var box = new TextBox { Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), FontSize = Type.Body, AcceptsReturn = true, FlowDirection = Direction.IsRightToLeft(value) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight }.Bare().Named(label).Id("Person.Field." + label); box.MinHeight = 0; box.Margin = new(-2, 0, 0, 0); // The text view keeps two units of its own at the side.
            box.SetResourceReference(Control.ForegroundProperty, "Ink"); box.HorizontalAlignment = HorizontalAlignment.Left; detail.Children.Add(box);
        }
        Field("Email", p.Address.Address, () => _ = MailAsync(), "New mail to " + p.Address.Address);
        Field("Phone", p.Phone); Field("Job title", p.Title); Field("Department", p.Department); Field("Company", p.Company); Field("Notes", p.Notes);
        if (p.Members is { Count: > 0 } members)
        {
            var l = Tools.FieldLabel($"Members ({members.Count})"); l.Margin = new(0, Space.X5, 0, Space.X1); detail.Children.Add(l);
            foreach (var m in members)
            {
                var small = Face(SmallFace, Type.Caption, out var letter); Mark(letter, new(m), Type.Body); small.Margin = new(0, 0, Space.X3, 0);
                var who = LabelText(""); who.Bidi(m.Display); var where = LabelText(m.Name.Length > 0 ? m.Address : "", "Sub", Type.Secondary); where.Margin = new(Space.X3, 0, 0, 0);
                var row = new DockPanel(); row.DockIn(small); row.DockIn(who); row.DockIn(where);
                var b = Btn("Show " + m.Display, row, () => Go(m)).Id("Person.Member"); b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Margin = new(-Space.X2 - 1, 0, 0, 0); b.Padding = new(Space.X2, Space.X1, Space.X2, Space.X1); b.ToolTip = m.ToString(); detail.Children.Add(b);
            }
        }
        var source = Wrapped(p.Id != null ? "From your contacts." : "From your organisation's directory.", "Sub", Type.Secondary); source.Margin = new(0, Space.X6, 0, 0); detail.Children.Add(source);
        if (p is { Id: null, Group: false })
        {
            var keep = Tool("Add to contacts", Icons.AddPerson, () => _ = EditAsync(null, p), "Add to contacts", "Accent").Id("People.Keep"); keep.HorizontalAlignment = HorizontalAlignment.Left; keep.MinHeight = Metric.Command; keep.Margin = new(-Metric.ButtonPad - 1, Space.X2, 0, 0); keep.Gate(Desk.Obstacle(Capability.ChangeState)); detail.Children.Add(keep);
        }
    }
    void Go(MailAddress member)
    {
        // The member may be a contact, whose key is not the address.
        prefer = contacts.FirstOrDefault(c => c.Address.Same(member.Address)) is { } c ? PersonItem.KeyOf(c) : "@" + member.Address.ToLowerInvariant();
        if (rows.FirstOrDefault(r => PersonItem.KeyOf(r.Person) == prefer) is { } here) { prefer = null; List.SelectedItem = here; List.ScrollIntoView(here); return; }
        Scope.Set(0); wait.Stop(); Query.Text = member.Address; wait.Stop(); _ = LoadAsync();
    }

    // ---- Actions -----------------------------------------------------------------------------------------------------

    Task EditPickedAsync() => edit.IsEnabled && Picked is { } item ? EditAsync(item.Person, null) : Task.CompletedTask;
    async Task EditAsync(Person? person, Person? from)
    {
        if (!add.IsEnabled) return;
        var editor = new PersonEditor(this, Account, person, contacts, from);
        if (editor.ShowDialog() != true || editor.Saved is not { } saved) return;
        // A search that hides the new contact would look as if it hadn't been saved.
        if (!Matches(saved, Query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))) { Query.Clear(); wait.Stop(); }
        prefer = PersonItem.KeyOf(saved); await LoadAsync();
        Report("Contact saved: " + Phrases.Isolate(saved.Address.Display));
    }
    async Task DeleteAsync()
    {
        if (Picked is not { Person: { Id: { } id } person } item) return;
        if (Dialog.Warn(this, "Delete this contact?", $"{Phrases.Isolate(item.Name)} will be removed from your contacts, with any notes. Your mail stays as it is. This can't be undone.", "Delete", "Cancel") != 0) return;
        int at = rows.IndexOf(item); var next = at + 1 < rows.Count ? rows[at + 1] : at > 0 ? rows[at - 1] : null;
        if (!await DoAsync(async () => { await Service.DeleteContactAsync(Account.Id, id, Work.Life); Desk.Say("Contact deleted: " + Phrases.Isolate(person.Address.Display)); }, "The contact was not deleted.")) return;
        prefer = next == null ? null : PersonItem.KeyOf(next.Person); bool keys = List.IsKeyboardFocusWithin; await LoadAsync();
        if (keys && Picked is { } now) List.FocusRow(now);
    }
    Task MailAsync() => mail.IsEnabled && Picked is { } item ? Desk.ComposeAsync(this, ComposeMode.New, null, Account.Id, adjust: d => Task.FromResult(d with { To = [item.Person.Address] })) : Task.CompletedTask;
    void Meet()
    {
        if (!meet.IsEnabled || Picked is not { } item) return;
        var book = CalendarBook.For(Desk); var (start, end) = book.Suggested();
        MeetingWindow.Open(this, new CalendarEvent
        {
            Account = Account.Id, Id = "", Uid = "", Start = CalendarTime.At(start, book.Zone), End = CalendarTime.At(end, book.Zone), TimeZone = CalendarTime.Iana(book.Zone), ShowAs = BusyStatus.Busy, ReminderMinutes = 15,
            Attendees = [new Attendee(item.Person.Address, false, ResponseStatus.NotResponded)]
        }, SeriesScope.WholeSeries);
    }
    void FindMail()
    {
        if (Picked?.Person.Address.Address is not { Length: > 0 } address || Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.Desk == Desk) is not { } main) return;
        main.Find("from:" + address);
        if (main.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(main);
        main.Activate();
    }
}
