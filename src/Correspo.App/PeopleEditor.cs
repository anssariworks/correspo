namespace Correspo.Shell;

/// <summary>A new or existing contact.</summary>
sealed class PersonEditor : FormDialog
{
    readonly Account account; readonly Person? original; readonly IReadOnlyList<Person> contacts;
    readonly Dictionary<string, TextBox> boxes = [];
    readonly Person start;
    /// <summary>One line of body text in a text box.</summary>
    const double NotesLine = 19;
    public Person? Saved { get; private set; }
    protected override bool Changed => Build() != start;

    /// <param name="from">Someone from the directory to begin with. Null for an empty contact.</param>
    public PersonEditor(FrameWindow owner, Account account, Person? original, IReadOnlyList<Person> contacts, Person? from = null) : base(owner, original == null ? "New contact" : "Edit contact", 480, 664)
    {
        this.account = account; this.original = original; this.contacts = contacts;
        var p = original ?? from ?? new Person(new("", ""));
        void Field(string label, string? value, string id, bool tall = false)
        {
            Put(Tools.FieldLabel(label), boxes.Count == 0 ? 0 : Space.X3);
            // Notes show three lines and grow to seven, then scroll. The whole form still fits a screen 720 high.
            var box = Put(new TextBox { Text = value ?? "", Padding = Tools.FieldPad, AcceptsReturn = tall, TextWrapping = tall ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = tall ? NotesLine * 7 + Space.X3 : double.PositiveInfinity, VerticalContentAlignment = tall ? VerticalAlignment.Top : VerticalAlignment.Center }.Named(label).Id("Person." + id), Space.X1 + 2);
            if (tall) box.MinHeight = NotesLine * 3 + Space.X3;
            if (tall) box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            void Side() => box.FlowDirection = Direction.IsRightToLeft(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            Side(); box.TextChanged += (_, _) => { Side(); Fail(""); };
            boxes[id] = box;
        }
        Field("Name", p.Address.Name, "Name"); Field("Email address", p.Address.Address, "Email"); Field("Job title", p.Title, "Title"); Field("Company", p.Company, "Company");
        Field("Department", p.Department, "Department"); Field("Phone", p.Phone, "Phone"); Field("Notes", p.Notes, "Notes", true);
        Error.Margin = new(Space.X6, Space.X2, Space.X6, 0); DockPanel.SetDock(Error, Dock.Bottom); Root.Children.Insert(Root.Children.Count - 1, Error);
        start = Build();
        Finish("Save contact", "The contact was not saved.");
        Loaded += (_, _) => { boxes["Name"].Focus(); boxes["Name"].SelectAll(); };
    }
    string? Text(string id) => boxes[id].Text.Trim() is { Length: > 0 } s ? s : null;
    Person Build() => (original ?? new Person(new("", ""))) with
    {
        Address = new(Text("Name") ?? "", Text("Email") ?? ""), Title = Text("Title"), Company = Text("Company"), Department = Text("Department"), Phone = Text("Phone"), Notes = Text("Notes")
    };
    protected override async Task<string?> StoreAsync()
    {
        var person = Build();
        if (person.Address.Name.Length == 0 && person.Address.Address.Length == 0) return "Enter a name or an email address.";
        if (person.Address.Address.Length > 0 && !Recipients.Valid(person.Address.Address)) return "Enter a complete email address, such as name@company.example.";
        if (person.Address.Address.Length > 0 && contacts.FirstOrDefault(c => c.Id != original?.Id && c.Address.Same(person.Address.Address)) is { } twin) return $"{Phrases.Isolate(twin.Address.Display)} already has this address. Edit that contact instead.";
        if (Desk.Obstacle(Capability.ChangeState) is { } why) return why;
        if (Desk.Work.Provider is not IDirectory directory) return "This mailbox doesn't keep contacts.";
        return await ClashDialog.StoreAsync(this, Phrases.Quote(original?.Address.Display ?? person.Address.Display) + " was", person, original, async (p, opened) => Saved = await directory.SaveContactAsync(account.Id, p, Desk.Work.Life, opened)) ? null : "";
    }
}
