using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

public sealed partial class MainWindow
{
    readonly VirtualList subjects = new VirtualList("SubjectRow").Named("Subjects").Id("Subjects");
    readonly Rows<SubjectItem> subjectRows = [];
    readonly Dictionary<string, SubjectItem> subjectsById = [];
    IReadOnlyList<SubjectFolder> allSubjects = [];
    readonly TextBox subjectQuery = new(); readonly TextBlock subjectHint = LabelText("Search subjects", "Sub"), noSubjects = Wrapped("", "Sub", Type.Secondary), orderText = LabelText("", "Ink", Type.Secondary);
    readonly StackPanel quick = new(), folderRows = new();
    /// <summary>The links and the mail folders are one list, and they scroll as one.</summary>
    readonly ScrollViewer linkScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    /// <summary>The subjects the sidebar keeps in view however low the window is.</summary>
    const int LeastSubjects = 2;
    Action fitSidebar = () => { };
    readonly DockPanel subjectsHead = new();
    Ghost ghost = null!; internal Ghost SubjectGhost => ghost;
    Button orderLink = null!, foldersLink = null!, addFolder = null!; readonly Grid foldersRow = new(); Border subjectFrame = null!;
    readonly List<(Button Row, Func<bool> On)> links = [];
    TextBlock unreadCount = null!, draftCount = null!;
    bool choosingSubject; int subjectLoad;

    /// <summary>How far a row's highlight stands in from the edge of its pane. The lists use the same.</summary>
    static double Inset => ((Thickness)Application.Current.Resources["RowInset"]).Left;
    /// <summary>A row of the sidebar. Its icon starts where the pane's padding ends, and its highlight reaches further out, as in the lists.</summary>
    static Button Sized(Button row)
    {
        double pad = Metric.Pane - Inset - 1;
        row.Height = Metric.SidebarRow; row.Margin = new(Inset, 1, Inset, 1); row.Padding = new(pad, 0, pad, 0);
        return row;
    }
    /// <summary>The column every icon of the sidebar stands in.</summary>
    static TextBlock SideIcon(string glyph, string color = "Sub", double size = Metric.Glyph) { var icon = Symbol(glyph, color, size); icon.Width = Space.X5; icon.TextAlignment = TextAlignment.Center; return icon; }

    void BuildSidebar()
    {
        var side = new DockPanel { Margin = new(0, Space.X2, 0, Space.X2) };
        Button Link(string name, string glyph, Action run, Func<bool> on, TextBlock? count = null, string? id = null, double indent = 0)
        {
            var row = new DockPanel(); var icon = SideIcon(glyph); icon.Margin = new(indent, 0, 0, 0); row.DockIn(icon);
            if (count != null) { count.Margin = new(Space.X2, 0, 0, 0); row.DockIn(count, Dock.Right); }
            var label = LabelText(""); label.Bidi(name); label.SetResourceReference(MarginProperty, "IconLabelGap"); row.DockIn(label);
            var b = Sized(Btn(name, row, run).Id("Go." + (id ?? name))); b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.ToolTip = null;
            links.Add((b, on)); return b;
        }
        makeLink = Link;
        unreadCount = LabelText("", "Accent", Type.Caption, true); draftCount = LabelText("", "Sub", Type.Caption);
        quick.Children.Add(Link("Latest mail", Icons.Clock, () => Go(Start), () => place.Scope.Kind == ScopeKind.Latest && place.Filter != BoxFilter.Sent, id: "Latest"));
        quick.Children.Add(Link("Unread", Icons.Read, () => Go(new Place(new ListScope(ScopeKind.Unread))), () => place.Scope.Kind == ScopeKind.Unread, unreadCount));
        quick.Children.Add(Link("Sent", Icons.Sent, () => Go(new Place(ListScope.Latest, BoxFilter.Sent)), () => place.Scope.Kind == ScopeKind.Latest && place.Filter == BoxFilter.Sent));
        quick.Children.Add(Link("Drafts", Icons.Edit, () => Go(new Place(new ListScope(ScopeKind.Drafts))), () => place.Scope.Kind == ScopeKind.Drafts, draftCount));
        quick.Children.Add(Link("Flagged", Icons.Flag, () => Go(new Place(new ListScope(ScopeKind.Flagged))), () => place.Scope.Kind == ScopeKind.Flagged));
        KeyboardNavigation.SetDirectionalNavigation(quick, KeyboardNavigationMode.Contained); KeyboardNavigation.SetTabNavigation(quick, KeyboardNavigationMode.Once);

        // The next row of the same list, so it looks like the links above it. The little arrow after its name says that it opens.
        var chevron = Symbol(Icons.ChevronRight, "Sub", 10); chevron.Margin = new(Space.X2, 1, 0, 0); chevron.VerticalAlignment = VerticalAlignment.Center; var folders = LabelText("Mail folders"); folders.SetResourceReference(MarginProperty, "IconLabelGap");
        var heading = new DockPanel { LastChildFill = false }; heading.DockIn(SideIcon(Icons.Folder)); heading.DockIn(folders); heading.DockIn(chevron);
        void Unfold() { chevron.Text = Pref.FoldersOpen ? Icons.ChevronDown : Icons.ChevronRight; folderRows.Show(Pref.FoldersOpen); fitSidebar(); }
        foldersLink = Sized(Btn("Show or hide mail folders", heading, () => { Pref.FoldersOpen = !Pref.FoldersOpen; Unfold(); Desk.SavePreferences(); }).Id("Go.Folders")); foldersLink.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        // The plus lies over the end of the row, as the row's own button can't hold another.
        addFolder = IconButton("New mail folder", Icons.Add, () => _ = NewFolderAsync(null)).Id("Folders.Add"); addFolder.HorizontalAlignment = HorizontalAlignment.Right; addFolder.VerticalAlignment = VerticalAlignment.Center; ToolTipService.SetShowOnDisabled(addFolder, true);
        foldersRow.Children.Add(foldersLink); foldersRow.Children.Add(addFolder);
        Unfold();
        KeyboardNavigation.SetDirectionalNavigation(folderRows, KeyboardNavigationMode.Contained); KeyboardNavigation.SetTabNavigation(folderRows, KeyboardNavigationMode.Once);

        // Subjects: one heading, the order they come in, and their own search field.
        orderText.Margin = new(Space.X2, 0, 0, 0);
        orderLink = Btn("Subject order", Line(Symbol(Icons.Sort, "Sub", 14), orderText), () => _ = SetOrderAsync(NextOrder)).Id("Subjects.Order").Tint("Field");
        orderLink.ContextMenu = new ContextMenu(); orderLink.ContextMenuOpening += (_, e) => { e.Handled = true; Pop(orderLink, orders.Select(o => Option(o.Menu, () => _ = SetOrderAsync(o.Order), check: Pref.SubjectOrder == o.Order))); };
        orderLink.Padding = new(Space.X2, 0, Space.X3, 0);
        subjectsHead.DockIn(orderLink, Dock.Right); subjectsHead.DockIn(LabelText("Subjects", "Ink", Type.Body, true));
        subjectQuery.Named("Search subjects").Id("Subjects.Search");
        var clear = SearchBox.Inside("Clear", Icons.Close, () => { subjectQuery.Text = ""; subjectQuery.Focus(); }); clear.Visibility = Visibility.Collapsed;
        subjectFrame = SearchBox.Ground(SearchBox.Frame(subjectQuery, subjectHint, clear), subjectQuery);
        ghost = Ghost.On(subjectQuery, _ => allSubjects.Select(s => s.Shared.Length > 0 ? s.Shared : s.Name));
        subjectQuery.TextChanged += (_, _) => { clear.Show(subjectQuery.Text.Length > 0); FilterSubjects(true); };
        subjectQuery.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && subjectQuery.Text.Length > 0) { e.Handled = true; subjectQuery.Text = ""; }
            else if (e.Key == Key.Down && subjectRows.Count > 0) { e.Handled = true; subjects.FocusRow(subjects.SelectedItem ?? subjectRows[0]); }
            else if (e.Key == Key.Enter && subjectRows.Count > 0) { e.Handled = true; if (subjectRows[0] is { Holds: true, Open: false } closed) Divide(closed); Go(new Place(ListScope.Subject(subjectRows.First(s => !s.Holds).Folder.Id))); }
        };
        // A list box keeps one pixel around its rows. Taken back here, subject icons stand under the icons above them.
        subjects.ItemsSource = subjectRows; subjects.Speed = () => Pref.ScrollSpeed; subjects.Margin = new(-1, 0, -1, 0);
        // A row that holds several conversations opens and closes. Walked over with the arrow keys, it leaves what is open alone.
        subjects.SelectionChanged += (_, _) => { if (choosingSubject || subjects.SelectedItem is not SubjectItem s) return; if (s.Holds) ChooseSubject(); else Go(new Place(ListScope.Subject(s.Folder.Id))); };
        subjects.PreviewMouseLeftButtonDown += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: SubjectItem { Holds: true } s } row) { e.Handled = true; row.Focus(); Divide(s); } };
        subjects.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != 0 || (Keyboard.FocusedElement as ListBoxItem)?.DataContext is not SubjectItem s) return;
            if (s.Holds && (e.Key is Key.Enter or Key.Space || e.Key == (s.Open ? Key.Left : Key.Right))) { e.Handled = true; Divide(s); }
            else if (s.Within && e.Key == Key.Left && subjectRows.FirstOrDefault(r => r.Holds && r.Folder.Shared == s.Folder.Shared) is { } above) { e.Handled = true; subjects.FocusRow(above); }
            else if (s.Old && e.Key == Key.Left && subjectRows.FirstOrDefault(r => r.Aside) is { } drawer) { e.Handled = true; subjects.FocusRow(drawer); }
        };
        // Clicking the open subject again returns to it from a search or from a draft.
        subjects.PreviewMouseLeftButtonUp += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is SubjectItem s && s == subjects.SelectedItem && place.Scope.Kind == ScopeKind.Subject && place.Scope.Id == s.Folder.Id && active != null) ReturnToReader(); };
        noSubjects.VerticalAlignment = VerticalAlignment.Top; noSubjects.IsHitTestVisible = false;
        var well = new Grid(); well.Children.Add(subjects); well.Children.Add(noSubjects);
        var above = new StackPanel(); above.Children.Add(quick); above.Children.Add(foldersRow); above.Children.Add(folderRows); linkScroll.Content = above;
        side.DockIn(linkScroll, Dock.Top); side.DockIn(subjectsHead, Dock.Top); side.DockIn(subjectFrame, Dock.Top); side.DockIn(well);
        // Links and folders take what they need, up to a little over half of the pane. The subjects have the rest.
        // In a low window they give way further, so the subjects keep their heading, their search field and their first rows.
        fitSidebar = () =>
        {
            double subjectsNeed = subjectsHead.Margin.Top + orderLink.Height + subjectsHead.Margin.Bottom + subjectFrame.Height + subjectFrame.Margin.Bottom + LeastSubjects * (Metric.SubjectRow + 4);
            // Closed, the list is short and never scrolls while the window has room for it.
            double most = side.ActualHeight - subjectsNeed, share = Pref.FoldersOpen ? Math.Max(side.ActualHeight * .56, (quick.Children.Count + 1) * (Metric.SidebarRow + 2)) : most;
            linkScroll.MaxHeight = Math.Max(Metric.SidebarRow + 2, Hinted(Math.Min(most, share)));
        };
        // The list never ends just under a whole row while there is more. A row cut in half says that it goes on.
        double Hinted(double room)
        {
            if (!Pref.FoldersOpen) return room;
            double end = 0, cut = room; var parts = quick.Children.Cast<FrameworkElement>().Append(foldersRow).Concat(folderRows.Children.Cast<FrameworkElement>()).ToList();
            foreach (var part in parts) { double tall = part is Button b ? b.Height + b.Margin.Top + b.Margin.Bottom : part.DesiredSize.Height; if (end + tall * .6 <= room) cut = end + tall * .6; end += tall; }
            return end <= room ? room : cut;
        }
        side.SizeChanged += (_, _) => fitSidebar();
        sideFrame.Child = side;
        ShowOrder(); DressSidebar();
    }
    Func<string, string, Action, Func<bool>, TextBlock?, string?, double, Button> makeLink = null!;
    /// <summary>Sizes that follow the Compact preference. Rows that exist already take them at once.</summary>
    void DressSidebar()
    {
        double pad = Metric.Pane - Inset - 1;
        foreach (var (row, _) in links) Sized(row);
        Sized(foldersLink); addFolder.Margin = new(0, 0, Inset + 2, 0);
        // More space above the heading than below it: it belongs to what follows.
        subjectsHead.Margin = new(Metric.Pane, Space.X4, Inset, Space.X2); orderLink.Height = Metric.IconButton - Space.X1;
        // The spec gives this button a radius of 8, a little under the fields'.
        orderLink.Resources["ControlRadius"] = new CornerRadius(Pref.Rounded ? 8 : 5);
        SearchBox.Fit(subjectFrame, Metric.Field); subjectFrame.Margin = new(Inset, 0, Inset, Space.X2); subjectFrame.Padding = new(pad, 0, 3, 0);
        noSubjects.Margin = new(Metric.Pane, Space.X3, Metric.Pane, 0); fitSidebar();
        if (allSubjects.Count > 0 && gathered != Pref.GatherQuiet) FilterSubjects(false);
        foreach (var view in Views(subjects)) view.Restyle();
        static IEnumerable<SubjectRowView> Views(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is SubjectRowView view) yield return view; else foreach (var deep in Views(child)) yield return deep;
            }
        }
    }
    void Go(Place next) { ShowCalendar(false); _ = NavigateAsync(next); }
    /// <summary>The orders in the order a click goes through them.</summary>
    static readonly (SubjectOrder Order, string Word, string Menu, string Name, string Says, string Next)[] orders =
    [
        (SubjectOrder.LatestActivity, "Latest", "Latest: newest mail first", "Subjects by latest mail", "The subject with the newest mail comes first.", "the latest first"),
        (SubjectOrder.MostMessages, "Activity", "Activity: most messages first", "Subjects by activity", "The subject with the most messages comes first.", "the most active first"),
        (SubjectOrder.Alphabetical, "A–Z", "A to Z", "Subjects from A to Z", "Subjects come in alphabetical order.", "A to Z")
    ];
    int OrderAt => Math.Max(0, Array.FindIndex(orders, o => o.Order == Pref.SubjectOrder));
    SubjectOrder NextOrder => orders[(OrderAt + 1) % orders.Length].Order;
    void ShowOrder()
    {
        var now = orders[OrderAt]; orderText.Text = now.Word;
        orderLink.Named(now.Name).ToolTip = $"{now.Says} Click for {orders[(OrderAt + 1) % orders.Length].Next}, or right-click to choose.";
    }
    internal async Task SetOrderAsync(SubjectOrder order) { Pref.SubjectOrder = order; ShowOrder(); Desk.SavePreferences(); await LoadSubjectsAsync(true); }

    void ShowFolders()
    {
        // Someone who walks through the folders with the keyboard keeps their place.
        var held = pinned.Concat(folderRows.Children.OfType<Button>()).FirstOrDefault(b => b.IsKeyboardFocused); bool atTop = held != null && pinned.Contains(held);
        links.RemoveAll(l => folderRows.Children.Contains(l.Row) || pinned.Contains(l.Row)); folderRows.Children.Clear();
        foreach (var p in pinned) quick.Children.Remove(p); pinned.Clear();
        var accounts = Around; var folders = Desk.Work.Mailbox.Folders.Where(f => accounts.Any(a => a.Id == f.Account)).ToList();
        var favourites = Pref.Favourites.GetValueOrDefault(Desk.Work.Kind) ?? [];
        Button Row(MailFolder f, double indent)
        {
            int n = f.Kind is FolderKind.Drafts or FolderKind.Outbox ? f.Total : f.Unread;
            var count = LabelText(n > 0 ? n.ToString("N0") : "", n > 0 && f.Kind != FolderKind.Drafts ? "Accent" : "Sub", Type.Caption, n > 0);
            var b = makeLink(f.Name, Folders.Glyph(f.Kind), () => Go(new Place(ListScope.Folder(f.Account, f.Id))), () => place.Scope.Kind == ScopeKind.Folder && place.Scope.Id == f.Id && place.Scope.Account == f.Account, count, "Folder", indent);
            b.Tag = f.Account + "|" + f.Id; b.Named($"{f.Name}{(n > 0 ? $", {n} unread" : "")}");
            b.ContextMenu = new ContextMenu(); b.ContextMenuOpening += (_, e) => { e.Handled = true; Pop(b, FolderMenu(f)); };
            b.AllowDrop = true;
            b.DragOver += (_, e) => { e.Handled = true; e.Effects = e.Data.GetDataPresent(typeof(MessageRow[])) && Desk.Obstacle(Capability.Move) == null ? (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? DragDropEffects.Copy : DragDropEffects.Move) : DragDropEffects.None; if (e.Effects != 0) b.Tint("Pick"); };
            b.DragLeave += (_, _) => MarkLinks();
            b.Drop += (_, e) => { e.Handled = true; MarkLinks(); if (e.Data.GetData(typeof(MessageRow[])) is MessageRow[] rows) _ = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) ? Desk.CopyAsync(rows, f) : Desk.MoveAsync(rows, f); };
            return b;
        }
        foreach (var f in folders.Where(f => favourites.Contains(f.Account + "|" + f.Id))) { var b = Row(f, 0); pinned.Add(b); quick.Children.Add(b); }
        foreach (var a in accounts)
        {
            if (accounts.Count > 1) { var name = LabelText(a.Name, "Sub", Type.Caption, true); name.Margin = new(Metric.Pane, Space.X3, Metric.Pane, Space.X1); name.ToolTip = a.Address.Address; folderRows.Children.Add(name); }
            foreach (var (f, depth) in Folders.Ordered(folders.Where(f => f.Account == a.Id))) folderRows.Children.Add(Row(f, depth * Space.X4));
        }
        if (held != null) (atTop ? pinned : folderRows.Children.OfType<Button>()).FirstOrDefault(b => Equals(b.Tag, held.Tag))?.Focus();
        string? closed = Desk.Obstacle(Capability.ManageFolders); addFolder.IsEnabled = closed == null; addFolder.ToolTip = closed ?? "New mail folder";
        _ = CountAsync(); MarkLinks(); fitSidebar();
    }
    readonly List<Button> pinned = [];
    async Task CountAsync()
    {
        var work = Desk.Work; string? account = place.Account; var mine = Around.Select(a => a.Id).ToHashSet();
        try
        {
            int n = (await work.Drafts.AllAsync(work.Life)).Count(d => d.State is DraftState.Editing or DraftState.Failed && mine.Contains(d.Account)) + (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Drafts, account), BoxFilter.All, work.Life)).Rows.Count(r => !r.Key.IsLocalDraft && mine.Contains(r.Key.Account));
            // Counted the way the Unread list counts, where a message in two folders is one message.
            int unread = (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread, account), BoxFilter.All, work.Life)).Rows.Count(m => m.Header.Unread);
            if (work != Desk.Work || account != place.Account) return;
            draftCount.Text = n > 0 ? n.ToString("N0") : ""; unreadCount.Text = unread > 0 ? unread.ToString("N0") : "";
            await CountAccountsAsync(); await BadgeAsync(account == null ? unread : null);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or MailException) { }
    }
    internal IEnumerable<Control> FolderMenu(MailFolder f)
    {
        var kind = Desk.Work.Kind; var id = f.Account + "|" + f.Id; var all = Pref.Favourites.TryGetValue(kind, out var known) ? known : Pref.Favourites[kind] = [];
        bool pinnedNow = all.Contains(id);
        yield return Option(pinnedNow ? "Remove from Quick access" : "Add to Quick access", () => { if (pinnedNow) all.Remove(id); else all.Add(id); Desk.SavePreferences(); ShowFolders(); });
        string? why = Desk.Obstacle(Capability.ManageFolders);
        yield return Option("New folder…", () => _ = NewFolderAsync(f), enabled: why == null, why: why).Id("Folder.New");
        if (f.Kind == FolderKind.Other)
        {
            yield return Option("Rename…", () => _ = RenameFolderAsync(f), enabled: why == null, why: why);
            yield return Option("Delete…", () => _ = DeleteFolderAsync(f), enabled: why == null, why: why).Red();
        }
        why = Desk.Obstacle(Capability.ChangeState);
        yield return Option("Mark all as read", () => _ = MarkAllAsync(f), enabled: why == null && f.Unread > 0, why: why ?? "There is no unread mail here.");
        if (f.Kind is not (FolderKind.Deleted or FolderKind.Junk)) yield break;
        why = Desk.Obstacle(Capability.Delete);
        yield return new Separator();
        yield return Option($"Empty {f.Name}…", () => _ = Desk.EmptyAsync(this, f), enabled: why == null && f.Total > 0, why: why ?? "This folder is already empty.").Red();
    }
    string? NameProblem(MailFolder near, string text, string? self = null) => string.IsNullOrWhiteSpace(text) ? "Enter a name." : Desk.Work.Mailbox.Folders.Any(f => f.Id != self && f.Account == near.Account && f.ParentId == near.ParentId && f.Name.Equals(text.Trim(), StringComparison.CurrentCultureIgnoreCase)) ? "A folder with this name already exists here." : null;
    async Task RenameFolderAsync(MailFolder f)
    {
        var name = Dialog.Prompt(this, "Rename folder", "Folder name", f.Name, "Rename", t => NameProblem(f, t, f.Id))?.Trim();
        if (name != null && name != f.Name) await Desk.Guard(async () => { await Desk.Work.Provider.RenameFolderAsync(f.Account, f.Id, name, Desk.Work.Life); await Desk.Work.Mailbox.SyncAsync(Desk.Work.Life); ShowFolders(); if (place.Scope == ListScope.Folder(f.Account, f.Id)) await RefreshAsync(); }, "Could not rename the folder.");
    }
    async Task DeleteFolderAsync(MailFolder f)
    {
        await Desk.DeleteFolderAsync(this, f); ShowFolders();
        if (place.Scope is { Kind: ScopeKind.Folder } s && !Desk.Work.Mailbox.Folders.Any(x => x.Account == s.Account && x.Id == s.Id)) Go(Start);
    }
    async Task NewFolderAsync(MailFolder? near)
    {
        if ((near?.Account ?? place.Account ?? Desk.Work.Primary?.Id) is not { } account || await NewFolder.AskAsync(this, account, near) is null) return;
        // It has to be seen where it was put.
        if (!Pref.FoldersOpen) foldersLink.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ShowFolders();
    }
    async Task MarkAllAsync(MailFolder f) => await Desk.Guard(async () => await Desk.SetUnreadAsync((await Desk.Work.Mailbox.ListAsync(ListScope.Folder(f.Account, f.Id), BoxFilter.All, Desk.Work.Life)).Rows.Where(r => r.Header.Unread).ToList(), false), "Could not mark the folder as read.");
    /// <summary>The place whose emails are on show: the shade behind it, its icon in the accent and its name heavier, as the settings mark the page they show.</summary>
    void MarkLinks()
    {
        foreach (var (row, on) in links)
        {
            bool here = on(); if (here) row.Tint("Pick"); else row.ClearValue(BackgroundProperty);
            var line = (DockPanel)row.Content; line.Children.OfType<TextBlock>().First().SetResourceReference(TextBlock.ForegroundProperty, here ? "Accent" : "Sub");
            line.Children.OfType<TextBlock>().Last().FontWeight = here ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    // ---- Subjects ----------------------------------------------------------------------------------------------------

    async Task LoadSubjectsAsync(bool top = false)
    {
        int mine = ++subjectLoad; var work = Desk.Work;
        try
        {
            var next = await work.Mailbox.SubjectsAsync(Pref.SubjectOrder, place.Account, work.Life);
            if (mine != subjectLoad || work != Desk.Work) return;
            allSubjects = next;
            var ids = next.Select(s => s.Id).Concat(next.Select(s => "same:" + s.Shared)).Append(SubjectItem.Quiet).ToHashSet(); foreach (var gone in subjectsById.Keys.Where(k => !ids.Contains(k)).ToArray()) subjectsById.Remove(gone);
            FilterSubjects(top);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { Desk.Record(ex); Desk.Say("Subjects could not be loaded. " + Desk.Explain(ex), problem: true); }
    }
    /// <summary>The names whose conversations are shown one by one.</summary>
    readonly HashSet<string> unfolded = [];
    /// <summary>Opens or closes the row of several conversations.</summary>
    internal void Divide(SubjectItem row)
    {
        if (!unfolded.Remove(row.Folder.Shared)) unfolded.Add(row.Folder.Shared); FilterSubjects(false);
        // It stands at the end of the list, so what it opens would stay out of sight below it.
        if (row is { Aside: true, Open: true }) subjects.ScrollTo(Math.Max(subjects.Offset, (subjectRows.IndexOf(row) + 6) * (Metric.SubjectRow + 4) - subjects.ActualHeight));
        if (Keyboard.FocusedElement == null || subjects.IsKeyboardFocusWithin) subjects.FocusRow(row);
    }
    /// <summary>Whether the quiet subjects were put together when the list was last filled.</summary>
    bool gathered;
    /// <summary>Filters folders only. The message list, the open email and any draft are left alone.</summary>
    void FilterSubjects(bool top)
    {
        var words = SubjectText.Normalise(subjectQuery.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string text) { text = SubjectText.Normalise(text); return words.All(w => text.Contains(w, StringComparison.Ordinal)); }
        var next = new List<SubjectItem>(); var old = new List<SubjectItem>(); var quiet = new List<SubjectFolder>(); var limit = Desk.Work.Now.AddMonths(-6); gathered = Pref.GatherQuiet;
        // Whoever searches wants the subject, wherever it stands. And a mailbox in which nothing is recent has nothing to put away.
        bool gather = gathered && words.Length == 0 && allSubjects.Any(s => s.Latest >= limit); bool Old(SubjectFolder s) => gather && s.Latest < limit && !s.HasDraft;
        SubjectItem Row(SubjectFolder s, int parts = 0) { if (subjectsById.TryGetValue(s.Id, out var item)) item.Update(s, parts); else subjectsById[s.Id] = item = new(s, parts); return item; }
        foreach (var (s, parts) in SubjectItem.Group(allSubjects, Pref.SubjectOrder == SubjectOrder.MostMessages))
        {
            bool named = words.Length == 0 || Has(s.Name), away = Old(s); var into = away ? old : next; if (away) quiet.Add(s);
            if (parts.Count == 0) { if (named) { var one = Row(s); one.Old = away; into.Add(one); } continue; }
            // Someone who looks for a person finds the conversation with them, not only the name it shares.
            var found = named ? parts : [.. parts.Where(p => Has(p.Name + " " + p.Context))]; if (found.Count == 0) continue;
            var row = Row(s, parts.Count); row.Open = !named || unfolded.Contains(s.Shared); row.Old = away; into.Add(row);
            foreach (var p in parts) { var part = Row(p); part.Old = away; if (row.Open && found.Contains(p)) into.Add(part); }
        }
        if (quiet.Count > 0) { var drawer = Row(SubjectItem.Gather(quiet), quiet.Count); drawer.Open = unfolded.Contains(SubjectItem.Quiet); next.Add(drawer); if (drawer.Open) next.AddRange(old); }
        choosingSubject = true;
        double tall = Metric.SubjectRow + 4, offset = subjects.Offset; int first = (int)(offset / tall);
        var anchor = offset > 1 && first < subjectRows.Count ? subjectRows[first] : null; double rest = offset - first * tall;
        subjectRows.Merge(next);
        ChooseSubject();
        if (top) subjects.ScrollTo(0);
        else if (anchor != null && next.IndexOf(anchor) is >= 0 and var at) subjects.ScrollTo(at * tall + rest);
        choosingSubject = false;
        noSubjects.Text = next.Count > 0 ? "" : words.Length > 0 ? "No subjects match." : "Subjects appear here as mail arrives.";
    }
    string? shownSubject;
    void ChooseSubject()
    {
        bool was = choosingSubject; choosingSubject = true;
        var s = place.Scope.Kind == ScopeKind.Subject ? subjectsById.GetValueOrDefault(place.Scope.Id!) : null;
        // A conversation that is opened from elsewhere is shown among those it shares its name with. After that the row is the user's to close, and then it stands for what it holds.
        string? id = s?.Folder.Id; bool fresh = id != shownSubject; shownSubject = id;
        if (fresh && s != null && ((s.Within && unfolded.Add(s.Folder.Shared)) | (s.Old && unfolded.Add(SubjectItem.Quiet)))) { FilterSubjects(false); choosingSubject = was; return; }
        subjects.SelectedItem = s == null ? null : subjectRows.Contains(s) ? s : (s.Within ? subjectRows.FirstOrDefault(r => r.Holds && r.Folder.Shared == s.Folder.Shared) : null) ?? (s.Old ? subjectRows.FirstOrDefault(r => r.Aside) : null);
        choosingSubject = was;
    }
}
