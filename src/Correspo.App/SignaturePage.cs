using Correspo.Outgoing;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// Signatures and the editor for the chosen one. Text, name and pictures save as they change. Which signature is the default belongs to
/// the window's draft like every other preference.
/// </summary>
sealed class SignaturePage : DockPanel, IPreferencePage, IDisposable
{
#if CHECKS
    /// <summary>Stands in for the file dialogs during automated checks.</summary>
    internal static Func<string?>? Picked;
#endif
    /// <summary>What the search finds here before the page exists.</summary>
    internal static readonly Find[] Finds =
    [
        new("", "Signature for new messages", "default automatic", Id: "Signatures.New"), new("", "Signature for replies and forwards", "default automatic", Id: "Signatures.Reply"),
        new("", "Line above the company signature", "best wishes kind regards closing greeting goodbye", Id: "Signatures.Above"),
        new("", "New signature", "create add write", Id: "Signatures.Create"), new("", "Import a signature", "outlook htm file bring company organisation IT", Id: "Signatures.Import")
    ];
    readonly PreferencesWindow window; readonly Desk desk;
    readonly MailEditorView editor;
    /// <summary>The width of the list of signatures where it stands beside the text.</summary>
    const double ListWidth = 188;
    readonly ComboBox forNew, forReply, account = Tall(new ComboBox()), chooser = Tall(new ComboBox());
    readonly ListBox list = new();
    readonly TextBox name = new() { VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 80 };
    readonly StackPanel head = new(); readonly DockPanel accounts = new() { Margin = new(0, 0, 0, Space.X3) }; readonly DockPanel side = new() { LastChildFill = false };
    readonly ScrollViewer upper = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, PanningMode = PanningMode.VerticalOnly };
    readonly DockPanel body = new(), card = new();
    readonly Border column = new(), sheet = new();
    readonly Grid stage = new();
    readonly TextBlock empty = Wrapped(None, "Sub", Type.Body), saved = LabelText("", "Sub", Type.Caption);
    readonly WrapPanel tools = new();
    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>Every picture seen since the signature opened, so undo can bring one back.</summary>
    readonly ConcurrentDictionary<string, DraftAttachment> pictures = new(StringComparer.OrdinalIgnoreCase);
    List<Signature> all = [];
    Signature? current;
    bool filling, disposed; int turn;
    readonly StackPanel make;
    /// <summary>The company signature that is shown, and the address whose details are in it. Null while an example is shown, which nobody can change.</summary>
    CompanySignature? shown; string? whose;
    /// <summary>What there is to know about a company signature: where its details come from, or that it was changed by hand, and the way back.</summary>
    readonly StackPanel about = new(); readonly TextBlock aboutText = Wrapped("", "Sub", Type.Secondary);
    /// <summary>The line above every company signature, which is a choice like the two beside it.</summary>
    readonly TextBox above = new() { VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 120 }; readonly StackPanel aboveRow;
    Button duplicate = null!;
    internal string AboutText => about.IsVisible ? aboutText.Text : "";
    internal TextBox AboveBox => above;
    (double Side, double Width, double Height)? fitted;

    internal bool Dirty { get; private set; }
    /// <summary>A save is under way and still needs the editor, so the window has to wait for it.</summary>
    internal bool Saving => gate.CurrentCount == 0;
    internal MailEditorView Editor => editor;
    internal Signature? Current => current;
    internal IReadOnlyList<Signature> All => all;
    internal TextBox NameBox => name;
    internal ComboBox ForNew => forNew;
    internal ComboBox ForReply => forReply;
    internal ListBox List => list;
    internal string SavedText => saved.Text;
    /// <summary>The loading in progress. Completes when the page can be used.</summary>
    internal Task Ready { get; private set; }

    public SignaturePage(PreferencesWindow window)
    {
        this.window = window; desk = window.Desk;
        ComboBox Default(string label, string id, Action<string?> set)
        {
            var box = Tall(new ComboBox()).Named(label).Id(id);
            box.SelectionChanged += (_, _) => { if (!filling && box.SelectedItem is ComboBoxItem { Tag: string v }) set(v.Length == 0 ? null : v); };
            return box;
        }
        forNew = Default("Signature for new messages", "Signatures.New", v => Set(Defaults with { New = v }));
        forReply = Default("Signature for replies and forwards", "Signatures.Reply", v => Set(Defaults with { Reply = v }));
        var defaults = new Grid(); foreach (var w in new[] { 1.0, 0, 1 }) defaults.ColumnDefinitions.Add(new() { Width = w > 0 ? new(1, GridUnitType.Star) : new(Space.X4) });
        StackPanel Labelled(string text, FrameworkElement field) { var p = new StackPanel(); var l = LabelText(text, "Sub", Type.Secondary); l.Margin = new(0, 0, 0, Space.X1); p.Children.Add(l); p.Children.Add(field); return p; }
        defaults.Children.Add(Labelled("New messages", forNew)); defaults.Children.Add(Labelled("Replies and forwards", forReply).At(0, 2));
        above.Named("Line above the company signature").Id("Signatures.Above"); Tall(above); above.TextChanged += (_, _) => { if (!filling) window.Draft.Closing = above.Text; };
        aboveRow = Labelled("Line above the company signature", above); aboveRow.Margin = new(0, Space.X3, 0, 0); defaults.RowDefinitions.Add(new() { Height = GridLength.Auto }); defaults.RowDefinitions.Add(new() { Height = GridLength.Auto }); defaults.Children.Add(aboveRow.At(1, 0));
        account.Named("Account these signatures are for").Id("Signatures.Account"); account.SelectionChanged += (_, _) => { if (!filling) { ShowDefaults(); ShowService(); } };
        accounts.DockIn(LabelText("Account", "Sub", Type.Secondary)); account.Margin = new(Space.X3, 0, 0, 0); accounts.DockIn(account);
        // Focus rings at the left edge need a little room inside the scrolling part.
        head.Children.Add(accounts); head.Children.Add(defaults); head.Margin = new(2, 0, 2, 2); upper.Margin = new(-2, 0, -2, 0); upper.Content = head; this.DockIn(upper, Dock.Top);

        var create = Tool("New signature", Icons.Add, () => _ = CreateAsync("Signature", "<div><br></div>", [], true), "New").Id("Signatures.Create");
        var import = Tool("Import a signature: an .htm file from Outlook, or the file your company gives out", Import, () => _ = ImportAsync(), "Import…").Id("Signatures.Import");
        make = Line(create, import);
        list.Background = Brushes.Transparent; list.BorderThickness = new(0); list.Padding = new(0); list.Margin = new(-Space.X2, Space.X2, 0, 0); list.Named("Signatures").Id("Signatures.List"); list.FocusVisualStyle = null;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SelectionChanged += (_, _) => Choose((list.SelectedItem as ListBoxItem)?.Tag as string);
        list.PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; _ = DeleteAsync(); } else if (e.Key == Key.F2) { e.Handled = true; name.Focus(); name.SelectAll(); } };
        chooser.Named("Signature").Id("Signatures.Chooser"); chooser.SelectionChanged += (_, _) => Choose((chooser.SelectedItem as ComboBoxItem)?.Tag as string);
        side.DockIn(make); side.DockIn(chooser);
        var left = new DockPanel(); left.DockIn(side, Dock.Top); left.DockIn(list); column.Child = left;
        body.DockIn(column);

        name.Named("Signature name").Id("Signatures.Name");
        name.TextChanged += (_, _) => { if (!filling) Rename(); };
        name.LostKeyboardFocus += (_, _) => { if (!filling && current != null && Problem(name.Text) != null) { filling = true; name.Text = current.Name; filling = false; window.Say(""); } };
        name.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && editor!.Ready) { e.Handled = true; _ = editor.FocusAsync(true); } };
        var top = new DockPanel();
        Button Small(string hint, string glyph, Action run, string id) { var b = IconButton(hint, glyph, run).Id(id); b.Margin = new(Space.X1, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Center; top.DockIn(b, Dock.Right); return b; }
        Small("Delete signature", Icons.Delete, () => _ = DeleteAsync(), "Signatures.Delete").Red(); duplicate = Small("Duplicate signature", Icons.Copy, () => _ = DuplicateAsync(), "Signatures.Duplicate");
        saved.Margin = new(Space.X3, 0, Space.X1, 0); saved.Id("Signatures.Saved"); top.DockIn(saved, Dock.Right); top.DockIn(name);
        card.DockIn(top, Dock.Top);

        editor = new MailEditorView(desk.Surface).Named("Signature text").Id("Signatures.Body"); editor.WebPicture = MessagePictures.Written(desk.Work, () => Task.FromResult(desk.Pref.AutoPictures));
        BuildTools();
        about.Margin = new(0, Space.X3, 0, Space.X1); aboutText.Id("Signatures.About"); card.DockIn(about, Dock.Top); card.DockIn(tools, Dock.Top);
        sheet.Child = editor; sheet.SetResourceReference(Border.BorderBrushProperty, "Line"); sheet.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); sheet.Background = ColorOf(Paper);
        card.DockIn(sheet);
        empty.VerticalAlignment = VerticalAlignment.Top; empty.Margin = new(0, Space.X2, 0, 0); empty.Id("Signatures.Empty");
        stage.Children.Add(card); stage.Children.Add(empty); body.DockIn(stage);
        this.DockIn(body);
        SizeChanged += (_, _) => Share(); sheet.SizeChanged += (_, _) => Share(); head.SizeChanged += (_, _) => Share();

        editor.CleanPaste = html => SignatureImport.Clean(desk.Work.Formats, desk.Work.Formats.CleanPaste(html, desk.Pref.Paste));
        editor.ImagePasted = async image => (await KeepAsync(image.Name, image.ContentType, image.Bytes)).ContentId!;
        editor.FilesDropped += paths => _ = PicturesAsync(paths);
        editor.Changed += Touch; editor.StateChanged += Reflect;
        editor.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(window, uri));
        editor.SurfaceKey += OnKey; WritingTools.Equip(editor, desk, window, help: false);
        autosave.Tick += (_, _) => { autosave.Stop(); _ = FlushAsync(); };
        card.Visibility = empty.Visibility = Visibility.Collapsed;
        Ready = ReloadAsync();
    }
    /// <summary>Signatures are written on white, because that is how nearly every recipient sees them.</summary>
    const string Paper = "#FFFFFF";
    const string Import = "\uE8B5";
    static T Tall<T>(T field) where T : FrameworkElement { field.SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight"); return field; }

    // ---- Shape -------------------------------------------------------------------------------------------------------

    public void Fit(double side, double width, double windowHeight)
    {
        fitted = (side, width, windowHeight); bool narrow = width < 600, low = windowHeight < 560; double gap = low ? Space.X2 : Space.X4, tight = low ? Space.X1 : Space.X2;
        Margin = new(side, 0, side, gap);
        // In a low window the rows above the text move closer together, so the text keeps most of what height there is.
        body.Margin = new(0, gap, 0, 0); tools.Margin = new(-Space.X2, tight, 0, tight);
        SetDock(column, narrow ? Dock.Top : Dock.Left); column.Width = narrow ? double.NaN : ListWidth; column.Margin = narrow ? new(0, 0, 0, tight) : new(0, 0, Space.X5, 0);
        // Beside the editor there is room for a list. Above it, a drop-down leaves the height to the text.
        list.Show(!narrow); chooser.Show(narrow && all.Count > 0);
        bool beside = narrow && all.Count > 0; SetDock(make, beside ? Dock.Right : Dock.Left); this.side.LastChildFill = beside; make.Margin = beside ? new(Space.X2, 0, -Space.X2, 0) : new(-Space.X2, 0, 0, 0);
        saved.Show(width >= 440);
    }
    /// <summary>The text is a browser, which can't lie inside a scrolling area. So in a low window the choices above it scroll and the text keeps a height worth typing in.</summary>
    void Share() => upper.MaxHeight = card.IsVisible ? Math.Max(Metric.Field + Space.X1, upper.ActualHeight + sheet.ActualHeight - AutoReplyPage.LeastText) : double.PositiveInfinity;
    public void Restyle()
    {
        if (disposed) return;
        editor.Surround = ColorOf(Paper).Color; editor.Zoom = window.TextScale;
        sheet.BorderThickness = new(window.Hairline); sheet.Padding = new(window.Draft.Rounded ? 5 : 1);
    }

    // ---- Loading -----------------------------------------------------------------------------------------------------

    public Task ReloadAsync() => Ready = ReloadAsync(shown?.Id ?? current?.Id);
    async Task ReloadAsync(string? select)
    {
        if (!desk.Connected) { empty.Text = "The mailbox is still opening."; empty.Show(true); return; }
        await desk.Guard(async () =>
        {
            all = (await desk.Work.Drafts.SignaturesAsync(desk.Work.Life)).Where(s => !CompanySignatures.Owns(s.Id)).ToList();
            if (disposed) return;
            ShowAccounts(); ShowService(); ShowNames(select ?? (Kept(Defaults.New) ? Defaults.New : null) ?? all.FirstOrDefault()?.Id ?? desk.Company.All.FirstOrDefault()?.Id);
            await OpenAsync(Chosen);
        }, "Could not load your signatures.");
    }
    bool Kept(string? id) => id != null && (desk.Company.Find(id) != null || all.Any(s => s.Id == id));
    /// <summary>What a message can start with: the company's first, then one's own.</summary>
    List<(string Id, string Name)> Choices => [.. desk.Company.All.Select(s => (s.Id, s.Name)), .. all.Select(s => (s.Id, s.Name))];
    string? Chosen => (list.SelectedItem as ListBoxItem)?.Tag as string;
    /// <summary>The account whose defaults are shown. With a single one there is nothing to choose.</summary>
    string Account => (account.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    SignatureDefaults Defaults => desk.Company.Defaults(window.Draft, desk.Work.Kind, desk.Work.AccountOf(Account));
    void Set(SignatureDefaults choice) => window.Draft.Signatures[desk.Work.Kind + "|" + Account] = choice;
    void ShowAccounts()
    {
        filling = true; string now = Account; account.Items.Clear();
        foreach (var a in desk.Work.Mailbox.Accounts.Where(a => !a.Part)) account.Items.Add(new ComboBoxItem { Content = a.Address.Address, Tag = a.Id, IsSelected = a.Id == now });
        if (account.SelectedItem == null && account.Items.Count > 0) account.SelectedIndex = 0;
        filling = false; accounts.Show(account.Items.Count > 1);
    }
    void ShowDefaults()
    {
        bool was = filling; filling = true; aboveRow.Show(desk.Company.All.Count > 0); if (above.Text != window.Draft.Closing) above.Text = window.Draft.Closing;
        foreach (var (box, now) in new[] { (forNew, Defaults.New), (forReply, Defaults.Reply) })
        {
            box.Items.Clear(); box.Items.Add(new ComboBoxItem { Content = "No signature", Tag = "" });
            var choices = Choices; foreach (var (id, label) in choices) box.Items.Add(new ComboBoxItem { Content = label, Tag = id });
            box.SelectedIndex = now == null ? 0 : choices.FindIndex(s => s.Id == now) + 1;
            box.IsEnabled = desk.Work.AccountOf(Account)?.ServiceSignature != true;
        }
        filling = was;
    }
    void ShowService()
    {
        while (head.Children.Count > 2) head.Children.RemoveAt(2);
        var own = desk.Work.Mailbox.Accounts.Where(a => a.ServiceSignature).Select(a => a.Address.Address).ToList();
        if (own.Count == 0) return;
        var bar = ReaderView.Bar("\uE946", $"The mail service adds its own signature to messages from {string.Join(" and ", own)}, so Correspo doesn't add one there.", false).Id("Signatures.Service"); bar.Margin = new(0, Space.X3, 0, 0);
        head.Children.Add(bar);
    }
    /// <summary>Fills the list and the three drop-downs. Selecting here doesn't count as a choice by the user.</summary>
    void ShowNames(string? select)
    {
        filling = true;
        try
        {
            all = all.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
            list.Items.Clear(); chooser.Items.Clear();
            foreach (var (id, label) in Choices)
            {
                bool company = CompanySignatures.Owns(id); var text = LabelText(""); text.Bidi(label); text.Margin = new(Space.X3, Space.X2, Space.X3, Space.X2);
                list.Items.Add(new ListBoxItem { Style = (Style)Application.Current.FindResource("Item"), Content = text, Tag = id, IsSelected = id == select }.Named(company ? label + ", from your company" : label));
                chooser.Items.Add(new ComboBoxItem { Content = label, Tag = id, IsSelected = id == select });
            }
            ShowDefaults();
            if (fitted is var (s1, w1, h1)) Fit(s1, w1, h1);
        }
        finally { filling = false; }
    }
    void Choose(string? id) { if (!filling && id != null) Ready = OpenAsync(id); }
    void Select(string? id)
    {
        filling = true;
        foreach (var i in list.Items.OfType<ListBoxItem>()) if (i.Tag as string == id) { list.SelectedItem = i; list.ScrollIntoView(i); }
        foreach (var i in chooser.Items.OfType<ComboBoxItem>()) if (i.Tag as string == id) chooser.SelectedItem = i;
        filling = false;
    }
    async Task OpenAsync(string? id)
    {
        int mine = ++turn;
        Select(id);
        if (!await FlushAsync()) { if (mine == turn) Select(current?.Id); return; }
        if (mine != turn || disposed) return;
        shown = desk.Company.Find(id); whose = null; Shape(); if (shown is { } made) { await ShowCompanyAsync(made, mine); return; }
        var next = all.FirstOrDefault(s => s.Id == id);
        card.Show(next != null); empty.Text = None; empty.Show(next == null);
        current = null; pictures.Clear(); saved.Text = "";
        if (next == null) return;
        foreach (var p in next.Images) pictures[p.ContentId ?? ""] = p;
        filling = true; name.Text = next.Name; name.FlowDirection = Direction.IsRightToLeft(next.Name) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; filling = false;
        window.Say("");
        await desk.Guard(async () =>
        {
            var drafts = desk.Work.Drafts;
            await editor.LoadAsync(new EditorDocument(next.Html, Direction.IsRightToLeft(desk.Work.Formats.PlainText(next.Html)), WritingFonts.With(window.Draft.Font), window.Draft.FontSize, Paper, "#1B1B1B"),
                async (cid, cancel) => pictures.TryGetValue(cid, out var p) ? (await drafts.ReadAsync(p, cancel), p.ContentType) : null);
            if (mine == turn) current = next;
        }, "Could not open the signature.");
    }

    const string None = "No signatures yet. Create one, or import the one you use in Outlook or the file your company gives out.";
    /// <summary>Every signature has the tools above it. The company's also says where its details come from, and its name comes from its file.</summary>
    void Shape()
    {
        bool own = shown == null; tools.Show(own || whose != null); duplicate.Show(own || whose != null); about.Show(!own); name.IsReadOnly = !own; saved.Text = "";
    }
    /// <param name="changed">This one was changed by hand.</param>
    void ShowAbout(CompanySignature made, bool changed, string words)
    {
        about.Children.Clear(); aboutText.Text = words; if (!changed) { aboutText.Margin = new(0, 0, 0, Space.X1); about.Children.Add(aboutText); return; }
        // The same bar as above an email, because it is the same kind of news: something is different here, and one press puts it back.
        var bar = ReaderView.Bar("\uE946", words, false, ("Use the original", () => _ = OriginalAsync(made))).Id("Signatures.Changed"); bar.Margin = new(0, 0, 0, Space.X1); about.Children.Add(bar);
    }
    const string ByHand = "You changed this signature, so your name, title and numbers no longer follow the company directory.";
    /// <summary>Takes back what was changed by hand. From then on the details come from the directory again.</summary>
    internal async Task OriginalAsync(CompanySignature made)
    {
        if (whose is not { } address || Dialog.Warn(window, "Use the company's original again?", $"What you changed in “{made.Name}” goes. Messages and drafts that already contain it keep it. This can't be undone.", "Use the original", "Keep my changes") != 0) return;
        await desk.Guard(async () =>
        {
            autosave.Stop(); await gate.WaitAsync();
            try { await desk.Work.Drafts.DeleteSignatureAsync(CompanySignature.ChangedFor(made.Id, address), CancellationToken.None); Dirty = false; current = null; }
            finally { gate.Release(); }
            await (Ready = OpenAsync(made.Id));
        }, "Could not go back to the original.");
    }
    async Task ShowCompanyAsync(CompanySignature made, int mine)
    {
        current = null; pictures.Clear(); card.Show(true); empty.Show(false); window.Say("");
        filling = true; name.Text = made.Name; name.FlowDirection = Direction.IsRightToLeft(made.Name) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; filling = false;
        var account = desk.Work.Mailbox.Accounts.FirstOrDefault(a => a.Id == Account && made.Personal(a.Address)) ?? desk.Work.Mailbox.Accounts.FirstOrDefault(a => made.Personal(a.Address));
        var own = account == null ? null : await desk.Company.DetailsAsync(desk.Work, account, desk.Work.Life);
        var changed = account == null ? null : await CompanySignatures.ChangedAsync(desk.Work, made.Id, account.Address.Address, desk.Work.Life);
        if (mine != turn || disposed) return;
        whose = own != null || changed != null ? account!.Address.Address : null;
        ShowAbout(made, changed != null, changed != null ? ByHand : "Your name, title and numbers come from the company directory." + (whose != null ? " Change anything here, and it is yours from then on." : "") + (
            own != null ? "" : " " + (account != null ? "The directory can’t be read at the moment, so an example is shown." : $"An example is shown until you sign in with an address at {string.Join(" or ", made.People)}.")));
        Shape();
        string domain = made.People.FirstOrDefault() ?? "company.example";
        var text = made.Fill(own ?? new("Sara Example", "Senior Consultant", "+971 50 000 0000", "sara@" + domain));
        var next = whose == null ? null : changed ?? new Signature(CompanySignature.ChangedFor(made.Id, whose), made.Name, desk.Work.Formats.Sanitise(text.Html), []);
        foreach (var p in next?.Images ?? []) pictures[p.ContentId ?? ""] = p;
        await desk.Guard(async () =>
        {
            var drafts = desk.Work.Drafts;
            await editor.LoadAsync(new EditorDocument(next?.Html ?? desk.Work.Formats.Sanitise(text.Html), false, WritingFonts.With(window.Draft.Font), window.Draft.FontSize, Paper, "#1B1B1B", ReadOnly: next == null),
                async (cid, cancel) => pictures.TryGetValue(cid, out var p) ? (await drafts.ReadAsync(p, cancel), p.ContentType) : null);
            if (mine == turn) current = next;
        }, "Could not show the signature.");
    }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    void Touch() { if (filling || current == null || disposed) return; Dirty = true; saved.Text = ""; autosave.Stop(); autosave.Start(); }
    /// <summary>True when everything typed so far is in the store.</summary>
    public async Task<bool> FlushAsync()
    {
        autosave.Stop();
        await gate.WaitAsync();
        try
        {
            if (!disposed && current != null) await editor.CatchUpAsync();
            autosave.Stop();
            if (disposed || !Dirty || current is not { } was) return true;
            Dirty = false;
            bool company = CompanySignatures.Owns(was.Id); string label = company || Problem(name.Text) != null ? was.Name : name.Text.Trim(), html = await editor.HtmlAsync(); var formats = desk.Work.Formats;
            html = await Task.Run(() => SignatureImport.Clean(formats, html));
            var next = new Signature(was.Id, label, html, SignatureImport.Used(html, pictures.Values));
            await desk.Work.Drafts.SaveSignatureAsync(next, CancellationToken.None);
            current = next; all = all.Select(s => s.Id == next.Id ? next : s).ToList();
            if (!Dirty) saved.Text = "Saved";
            if (company && shown is { } made && whose != null && aboutText.Text != ByHand) ShowAbout(made, true, ByHand);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A closed page has no text left to lose, and its save went through before it closed.
            if (disposed) return true;
            Dirty = true; if (ex is not MailException) desk.Record(ex); saved.Text = "Not saved";
            window.Say("The signature could not be saved. " + Desk.Explain(ex), true);
            return false;
        }
        finally { gate.Release(); }
    }
    string? Problem(string text) => text.Trim() is not { Length: > 0 } t ? "Give the signature a name." :
        all.Any(s => s.Id != current?.Id && s.Name.Equals(t, StringComparison.CurrentCultureIgnoreCase)) ? "Another signature already has this name." : null;
    void Rename()
    {
        name.FlowDirection = Direction.IsRightToLeft(name.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (current == null) return;
        var why = Problem(name.Text); window.Say(why ?? "", why != null); if (why != null) return;
        string text = name.Text.Trim();
        // The entries follow the name as it is typed and keep their place until the page is opened again.
        foreach (var i in list.Items.OfType<ListBoxItem>()) if (i.Tag as string == current.Id) { ((TextBlock)i.Content).Bidi(text); i.Named(text); }
        foreach (var box in new[] { chooser, forNew, forReply }) foreach (var i in box.Items.OfType<ComboBoxItem>()) if (i.Tag as string == current.Id) i.Content = text;
        Touch();
    }

    // ---- New, copy, delete, import -----------------------------------------------------------------------------------

    string Free(string wish)
    {
        wish = wish.Trim(); if (wish.Length == 0) wish = "Signature"; if (wish.Length > 70) wish = wish[..70].TrimEnd();
        string next = wish; for (int i = 2; all.Any(s => s.Name.Equals(next, StringComparison.CurrentCultureIgnoreCase)); i++) next = $"{wish} {i}";
        return next;
    }
    internal async Task CreateAsync(string wish, string html, IReadOnlyList<DraftAttachment> images, bool rename)
    {
        if (!desk.Connected || !await FlushAsync()) return;
        await desk.Guard(async () =>
        {
            var made = new Signature(Guid.NewGuid().ToString("N"), Free(wish), html, images);
            await desk.Work.Drafts.SaveSignatureAsync(made, desk.Work.Life);
            all.Add(made); ShowNames(made.Id); await (Ready = OpenAsync(made.Id));
            if (rename) { name.Focus(); name.SelectAll(); }
        }, "Could not create the signature.");
    }
    internal async Task DuplicateAsync()
    {
        if (current == null || !await FlushAsync() || current is not { } s) return;
        await CreateAsync(s.Name + " copy", s.Html, s.Images, true);
    }
    internal async Task DeleteAsync()
    {
        if (shown is { } company)
        {
            if (Dialog.Warn(window, "Remove this company signature?", $"“{company.Name}” will no longer sign your new messages. Messages and drafts that already contain it keep it. You can import its file again at any time.", "Remove", "Cancel") != 0) return;
            await desk.Guard(async () =>
            {
                desk.Company.Remove(company.Id); window.ForgetSignature(company.Id); shown = null;
                string? after = all.FirstOrDefault()?.Id ?? desk.Company.All.FirstOrDefault()?.Id; ShowNames(after); await (Ready = OpenAsync(after));
            }, "Could not remove the signature.");
            return;
        }
        if (current is not { } s) return;
        if (Dialog.Warn(window, "Delete this signature?", $"“{s.Name}” will be deleted. Messages and drafts that already contain it keep it. This can't be undone.", "Delete", "Cancel") != 0) return;
        await desk.Guard(async () =>
        {
            autosave.Stop(); await gate.WaitAsync();
            try { await desk.Work.Drafts.DeleteSignatureAsync(s.Id, CancellationToken.None); Dirty = false; current = null; }
            finally { gate.Release(); }
            int at = all.FindIndex(x => x.Id == s.Id); all.RemoveAll(x => x.Id == s.Id);
            window.ForgetSignature(s.Id);
            var next = all.Count == 0 ? null : all[Math.Clamp(at, 0, all.Count - 1)].Id;
            ShowNames(next); await (Ready = OpenAsync(next));
            if (list.SelectedItem is ListBoxItem i && list.IsVisible) i.Focus();
        }, "Could not delete the signature.");
    }
    internal async Task ImportAsync()
    {
        if (!desk.Connected || Pick("Import a signature", "Signature files|*.htm;*.html;*.json", OutlookFolder) is not { } file) return;
        if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) { await AddCompanyAsync(file); return; }
        await desk.Guard(async () =>
        {
            var found = await SignatureImport.ReadAsync(file, desk.Work.Formats, desk.Work.Drafts, desk.Work.Life);
            await CreateAsync(found.Name, found.Html, found.Images, false);
            window.Say(string.Join(" ", found.Notes.Prepend($"Imported “{current?.Name ?? found.Name}”.")));
        }, "Could not import the signature.");
    }
    /// <summary>Takes a company signature in and lets it sign for every account here that belongs to the company.</summary>
    internal async Task AddCompanyAsync(string file)
    {
        if (!await FlushAsync()) return;
        await desk.Guard(async () =>
        {
            var made = desk.Company.Add(file); var mine = desk.Work.Mailbox.Accounts.Where(a => made.Covers(a.Address)).ToList();
            foreach (var a in mine) window.Draft.Signatures[desk.Work.Kind + "|" + a.Id] = new(made.Id, made.Id);
            ShowNames(made.Id); await (Ready = OpenAsync(made.Id));
            window.Say($"Added “{made.Name}”. " + (mine.Count > 0 ? $"Messages from {string.Join(" and ", mine.Select(a => a.Address.Address))} start with it." : $"It signs messages from {string.Join(" and ", made.People)} once you sign in with such an address."));
        }, "Could not add the company signature.");
    }
    /// <summary>Where classic Outlook keeps signatures. Only a starting point for the dialog.</summary>
    static string? OutlookFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Signatures") is var f && Directory.Exists(f) ? f : null;
    string? Pick(string title, string filter, string? start = null)
    {
#if CHECKS
        if (Picked != null) return Picked();
#endif
        return FilePick.Open(window, title, filter, start: start).FirstOrDefault();
    }

    // ---- Pictures ----------------------------------------------------------------------------------------------------

    async Task<DraftAttachment> KeepAsync(string file, string type, byte[] bytes)
    {
        var kept = await desk.Work.Drafts.AttachBytesAsync(file, type, bytes, true, SignatureImport.NewId(), desk.Work.Life);
        pictures[kept.ContentId!] = kept; return kept;
    }
    internal async Task PicturesAsync(IEnumerable<string> files)
    {
        foreach (var file in files)
            await desk.Guard(async () =>
            {
                if (new FileInfo(file).Length > SignatureImport.LargestPicture) throw new MailException(MailError.TooLarge, "Use a picture smaller than 5 MB.");
                var bytes = await File.ReadAllBytesAsync(file);
                var type = SignatureImport.Kind(bytes) ?? throw new MailException(MailError.Invalid, "Only PNG, JPEG, GIF, BMP and WebP pictures can go in a signature.");
                var kept = await KeepAsync(Path.GetFileName(file), type, bytes);
                await editor.InsertHtmlAsync($"<img src=\"cid:{kept.ContentId}\" alt=\"\"{StartWidth(bytes)}>"); Touch();
            }, $"Could not insert {Path.GetFileName(file)}.");
    }
    /// <summary>A photo straight from a camera would fill the message, so a wide picture starts at a signature's usual width.</summary>
    static string StartWidth(byte[] bytes)
    {
        try { var frame = System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(bytes), System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None); return frame.PixelWidth > 480 ? " width=\"320\"" : ""; }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException) { return ""; }
    }

    // ---- Formatting --------------------------------------------------------------------------------------------------

    readonly Dictionary<string, Button> toggles = [];
    readonly ComboBox font = new() { Width = 122 }, size = new() { Width = 68 };
    async Task ExecAsync(EditorCommand command, string? value = null)
    {
        if (current == null) return;
        if (await desk.Guard(() => editor.ExecAsync(command, value), "Could not apply the formatting.")) await desk.Guard(() => editor.FocusAsync(false), "Could not return to the text.");
    }
    readonly Border inkBar = ToolSigns.PenBar();
    void BuildTools()
    {
        Button Put(string hint, string glyph, Action run, string id) { var b = IconButton(hint, glyph, run).Id("Signature." + id); tools.Children.Add(b); return b; }
        void Format(string hint, string glyph, EditorCommand command, string toggle) => toggles[toggle] = Put(hint, glyph, () => _ = ExecAsync(command), command.ToString());
        foreach (var box in new[] { font, size }) { box.IsEditable = true; box.SetResourceReference(HeightProperty, "IconButtonSize"); box.VerticalAlignment = VerticalAlignment.Center; box.Margin = new(0, 0, Space.X2, 0); }
        font.Margin = new(Space.X2, 0, Space.X2, 0); font.Named("Font").Id("Signature.Font"); size.Named("Font size").Id("Signature.Size");
        foreach (var f in WritingFonts.Offered) font.Items.Add(f);
        foreach (var s in new[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24" }) size.Items.Add(s);
        void SetFont() { if (font.Text.Trim() is { Length: > 0 } f) _ = ExecAsync(EditorCommand.Font, WritingFonts.With(f)); }
        void SetSize() { if (double.TryParse(size.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v is >= 1 and <= 400) _ = ExecAsync(EditorCommand.Size, v.ToString(CultureInfo.InvariantCulture)); }
        // While the list is open, arrow keys only preview. The choice counts when it closes.
        font.DropDownClosed += (_, _) => { if (font.SelectedItem is string f) { font.Text = f; SetFont(); } }; size.DropDownClosed += (_, _) => { if (size.SelectedItem is string s) { size.Text = s; SetSize(); } };
        font.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && !font.IsDropDownOpen) { e.Handled = true; SetFont(); } }; size.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && !size.IsDropDownOpen) { e.Handled = true; SetSize(); } };
        tools.Children.Add(font); tools.Children.Add(size);
        Format("Bold  Ctrl+B", Icons.Bold, EditorCommand.Bold, "bold"); Format("Italic  Ctrl+I", Icons.Italic, EditorCommand.Italic, "italic"); Format("Underline  Ctrl+U", Icons.Underline, EditorCommand.Underline, "underline");
        Button colour = null!; colour = Put("Text colour", ToolSigns.InkSign, () => Colours(colour), "Color"); colour.Content = ToolSigns.PenFace(ToolSigns.InkSign, inkBar); inkBar.Background = ColorOf("#C00000");
        Put("Link  Ctrl+K", Icons.Link, AskLink, "Link");
        Put("Insert picture", Icons.Picture, () => { if (Pick("Insert picture", "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp") is { } f) _ = PicturesAsync([f]); }, "Picture");
        Button table = null!; table = Put("Table", Icons.Table, () => Pop(table, TableMenu()), "Table");
    }
    void Colours(Button at)
    {
        var grid = new UniformGrid { Columns = 5, Margin = new(Space.X2) };
        var popup = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = Space.X1 };
        foreach (var (label, c) in new[] { ("Black", "#1B1B1B"), ("Grey", "#595959"), ("Red", "#C00000"), ("Orange", "#C2410C"), ("Brown", "#8A5A00"), ("Green", "#107C41"), ("Teal", "#0B7285"), ("Blue", "#0B63B6"), ("Violet", "#5F3DC4"), ("Pink", "#A61E4D") })
        {
            var cell = Btn(label, new Border { Width = 20, Height = 20, CornerRadius = new(5), Background = ColorOf(c) }, () => { popup.IsOpen = false; inkBar.Background = ColorOf(c); _ = ExecAsync(EditorCommand.Color, c); });
            cell.Padding = new(Space.X1); grid.Children.Add(cell);
        }
        var more = Btn("More colours", "More colours…", () => { popup.IsOpen = false; if (Palette.Pick(window, Colors.Black) is { } c) { inkBar.Background = ColorOf(c); _ = ExecAsync(EditorCommand.Color, c); } }); more.Margin = new(Space.X2, 0, Space.X2, Space.X2); more.ToolTip = null;
        var stack = new StackPanel(); stack.Children.Add(grid); stack.Children.Add(more);
        var frame = new Border { Child = stack, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        KeyboardNavigation.SetTabNavigation(stack, KeyboardNavigationMode.Cycle); KeyboardNavigation.SetDirectionalNavigation(stack, KeyboardNavigationMode.Contained);
        frame.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; popup.IsOpen = false; at.Focus(); } };
        popup.Child = frame; popup.Opened += (_, _) => grid.Children[0].Focus(); popup.IsOpen = true;
    }
    IEnumerable<Control> TableMenu()
    {
        void Run(EditorCommand c, string? value = null) => _ = ExecAsync(c, value);
        if (editor.State.InTable) return TextMenus.Table(editor.State, Run, window);
        return new[] { (1, 2), (1, 3), (2, 2), (3, 2), (4, 2) }.Select(t => Option($"{Plural(t.Item1, "row")}, {t.Item2} columns", () => Run(EditorCommand.InsertTable, $"{t.Item1}x{t.Item2}")));
    }
    void AskLink()
    {
        if (current == null) return;
        var now = editor.State.Link;
        var url = Dialog.Prompt(window, now == null ? "Insert link" : "Edit link", "Web or email address", now ?? "https://", "Apply", t => Address(t) == null ? "Enter a web address or an email address." : null);
        if (url != null) _ = ExecAsync(EditorCommand.Link, Address(url));
    }
    internal static string? Address(string text)
    {
        text = text.Trim();
        if (Recipients.Valid(text)) return "mailto:" + text;
        if (!text.Contains("://") && !text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme is "http" or "https" && u.Host.Contains('.') || u.Scheme == "mailto" && Recipients.Valid(u.GetComponents(UriComponents.UserInfo | UriComponents.Host, UriFormat.Unescaped))) ? text : null;
    }
    void Reflect(EditorState s)
    {
        foreach (var (key, on) in new[] { ("bold", s.Bold), ("italic", s.Italic), ("underline", s.Underline) })
        {
            if (on) toggles[key].Tint("Pick"); else toggles[key].ClearValue(BackgroundProperty);
            AutomationProperties.SetItemStatus(toggles[key], on ? "On" : "");
        }
        if (!font.IsKeyboardFocusWithin) font.Text = s.Font; if (!size.IsKeyboardFocusWithin) size.Text = s.Size > 0 ? s.Size.ToString("0.#", CultureInfo.CurrentCulture) : "";
    }
    /// <summary>Calls into the browser fail inside its own key callback, so everything here is queued.</summary>
    void OnKey(object? sender, SurfaceKeyEventArgs e)
    {
        switch (e.Key, e.Modifiers)
        {
            case (Key.K, ModifierKeys.Control): e.Handled = true; Dispatcher.InvokeAsync(AskLink); break;
            case (Key.S, ModifierKeys.Control): e.Handled = true; Dispatcher.InvokeAsync(FlushAsync); break;
            // Escape would cancel the whole window. In the text it only leaves the text.
            case (Key.Escape, 0): e.Handled = true; Dispatcher.InvokeAsync(() => name.Focus()); break;
            case (Key.Tab, ModifierKeys.Shift): e.Handled = true; Dispatcher.InvokeAsync(() => ((UIElement)tools.Children[^1]).Focus()); break;
            case (Key.Tab, ModifierKeys.Control) or (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift): e.Handled = true; Dispatcher.InvokeAsync(() => window.Step(e.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1)); break;
        }
    }
    public void Dispose() { if (disposed) return; disposed = true; autosave.Stop(); editor.Dispose(); }
}
