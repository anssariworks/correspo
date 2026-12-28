using System.Text.RegularExpressions;

namespace Correspo.Shell;

public sealed partial class MainWindow
{
    readonly VirtualList list = new VirtualList("MessageRow") { SelectionMode = SelectionMode.Extended }.Named("Messages").Id("Messages");
    readonly Rows<MessageItem> rows = [];
    readonly Dictionary<MessageKey, MessageItem> rowsByKey = [];
    readonly SlidingSelector filter = new(("All", "Received and sent"), ("Inbox", "Received mail, wherever it is filed"), ("Sent", "Mail you sent"));
    readonly TextBlock title = LabelText("", "Ink", Type.Title, true), summary = LabelText("", "Sub", Type.Caption), empty = Wrapped("", "Sub", Type.Body);
    readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(140) }, typing = new() { Interval = TimeSpan.FromMilliseconds(130) },
        opening = new() { Interval = TimeSpan.FromMilliseconds(70) }, reading = new(), filling = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Stack<Place> history = new(), future = new();
    readonly HashSet<MessageKey> sticky = [], leaving = [];
    Place place = new(ListScope.Latest);
    CancellationTokenSource listing = new();
    int navigation, load, listed, settled; bool choosing, settingQuery, arriving, partial; long lastChoice;
    MessageRow? displayed; MessageKey? kept;
    TextBlock summaryTitle = null!; StackPanel summaryPane = null!;

    internal Place Place => place;
    internal Rows<MessageItem> Rows => rows;
    internal string ListTitle => title.Text;
    internal string ListSummary => summary.Text;
    double Extent => Look().Height + 4;
    /// <summary>Rows a command acts on: the list selection, or the message in the reader when the list has none.</summary>
    internal IReadOnlyList<MessageRow> Chosen => InCalendar || news != null ? [] : aside != null ? [aside.Row] : list.SelectedItems.Count > 0 ? Selection : active == null && reader.Row != null ? [reader.Row] : [];
    /// <summary>The emails selected in the list, also while a tab covers the one that is open. The list's own menu and keys act on these.</summary>
    IReadOnlyList<MessageRow> Selection => list.SelectedItems.Cast<MessageItem>().OrderBy(i => i.Position).Select(i => i.Row).ToList();
    RowLook Look() => new(Pref.Compact, place.Scope.Kind == ScopeKind.Subject, [.. (place.Scope.Kind == ScopeKind.Search ? Terms(place.Scope.Query ?? "") : []).Union(Terms(narrow))]) { Owners = Owners() };
    /// <summary>Plain words of a query, for highlighting. Operators and exclusions are left out.</summary>
    internal static string[] Terms(string text) => Regex.Matches(text, "(-?)(?:(\\w+):)?(?:\"([^\"]*)\"?|(\\S+))").Where(m => m.Groups[1].Length == 0 && (!m.Groups[2].Success || m.Groups[2].Value.ToLowerInvariant() is "subject" or "from" or "body"))
        .Select(m => (m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value).Trim('(', ')')).Where(t => t.Length > 1 && t is not ("OR" or "AND" or "NOT")).Distinct().ToArray();

    /// <summary>The words to look for inside an email that is opened from a search. Who it is from and other conditions are not part of its text.</summary>
    internal IReadOnlyList<string> Searched() => [.. new[] { place.Scope.Kind == ScopeKind.Search ? place.Scope.Query ?? "" : "", narrow }.SelectMany(BodyTerms).Distinct(StringComparer.OrdinalIgnoreCase)];
    internal static IEnumerable<string> BodyTerms(string text) => Regex.Matches(text, "(-?)(?:(\\w+):)?(?:\"([^\"]*)\"?|(\\S+))").Where(m => m.Groups[1].Length == 0 && (!m.Groups[2].Success || m.Groups[2].Value.ToLowerInvariant() is "subject" or "body"))
        .Select(m => m.Groups[3].Success ? "\"" + m.Groups[3].Value.Trim() + "\"" : m.Groups[4].Value.Trim('(', ')')).Where(t => t.Any(char.IsLetterOrDigit) && t is not ("OR" or "AND" or "NOT"));

    void BuildList()
    {
        // The name of the list with its count under it, All | Inbox | Sent at the other end, and one search field below them. Everything starts in line with the circles of the rows.
        var head = new StackPanel(); title.Id("List.Title"); summary.Id("List.Summary"); summary.Margin = new(0, 2, 0, 0); summary.MinHeight = 16;
        filter.Motion = () => Motion; filter.Named("Show");
        filter.Chosen += i => _ = NavigateAsync(place with { Filter = (BoxFilter)i }, still: true);
        heading.ColumnDefinitions.Add(new()); heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); for (int i = 0; i < 3; i++) heading.RowDefinitions.Add(new() { Height = GridLength.Auto });
        heading.Children.Add(title); heading.Children.Add(summary.At(1)); heading.Children.Add(filter);
        head.Children.Add(heading); head.Children.Add(BuildListSearch());
        void Fit() { head.Margin = new(RowLook.Edge, Metric.Pane, Metric.PaneWide, Space.X3); filter.Height = Metric.Field; ArrangeHeading(); }
        Fit(); Desk.Restyled += Fit; Desk.Restyled += Counted; Closed += (_, _) => { Desk.Restyled -= Fit; Desk.Restyled -= Counted; };
        heading.SizeChanged += (_, e) => { if (e.WidthChanged) ArrangeHeading(); };
        list.ItemsSource = rows; list.Speed = () => Pref.ScrollSpeed;
        list.SelectionChanged += OnChoice;
        list.MouseDoubleClick += (_, e) => { if (Row(e) is { } i) { e.Handled = true; _ = Commands.RunAsync(this, MailCommand.Open, [i.Row]); } };
        MessageItem? collapse = null;
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (collapse is { } one) { collapse = null; if (Row(e) == one) { list.SelectedItem = one; list.FocusRow(one); } }
            // The highlighted email opens again when a draft covers it.
            if (Row(e) is { } i && list.SelectedItems.Count == 1 && list.SelectedItem == i && (i.Key.IsLocalDraft ? active?.Id != i.Key.DraftId : Covered || Desk.Writable(i.Row))) _ = OpenAsync(i);
        };
        list.ContextMenu = new ContextMenu();
        list.ContextMenuOpening += (_, e) => { e.Handled = true; if (list.SelectedItems.Count > 0) Pop(list, Commands.Menu(this, Selection), System.Windows.Controls.Primitives.PlacementMode.MousePoint); };
        list.AddHandler(MessageRowView.CommandEvent, new EventHandler<RowCommandArgs>((_, e) =>
        {
            e.Handled = true; var h = e.Item.Header;
            // The row's flag switches between flagged and not flagged. Marking complete is the reader's and the menu's.
            _ = Commands.RunAsync(this, e.Command switch
            {
                RowCommand.Delete => MailCommand.Delete, RowCommand.ToggleRead => h.Unread ? MailCommand.MarkRead : MailCommand.MarkUnread,
                _ => h.Flag.State == FlagState.Flagged ? MailCommand.ClearFlag : MailCommand.ToggleFlag
            }, [e.Item.Row]);
        }));
        // Esc in the list ends the search of this list, as it ends a search of all mail.
        list.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.Modifiers == 0 && listSearch.Text.Length > 0) { e.Handled = true; listSearch.Clear(); } };
        Point? start = null; MessageItem? held = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            held = Row(e); start = held != null ? e.GetPosition(list) : null; collapse = null;
            // Ctrl+click opens the email in a tab of its own, as a browser does with a link, and the list stays as it is. With Shift as well it picks single emails out of the list.
            if (held != null && Keyboard.Modifiers == ModifierKeys.Control && e.ClickCount == 1) { e.Handled = true; start = null; _ = Commands.RunAsync(this, MailCommand.OpenTab, [held.Row]); return; }
            if (held != null && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; start = null; return; }
            if (held != null && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { e.Handled = true; start = null; Pick(held); return; }
            // Several selected emails stay selected until it is clear that this press is a click and not the start of a drag.
            if (held != null && Keyboard.Modifiers == 0 && e.ClickCount == 1 && list.SelectedItems.Count > 1 && list.SelectedItems.Contains(held)) { collapse = held; e.Handled = true; }
        };
        // The middle button does the same, also as in a browser.
        list.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle && Row(e) is { } under) { e.Handled = true; _ = Commands.RunAsync(this, MailCommand.OpenTab, [under.Row]); } };
        list.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } from || held == null || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(list) - from;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null; collapse = null;
            if (Carried(held) is { Length: > 0 } picked) DragDrop.DoDragDrop(list, new DataObject(typeof(MessageRow[]), picked), DragDropEffects.Move | DragDropEffects.Copy);
        };
        empty.TextAlignment = TextAlignment.Center; empty.Margin = new(28, 60, 28, 0); empty.VerticalAlignment = VerticalAlignment.Top; empty.IsHitTestVisible = false; empty.Id("List.Empty");
        var well = new Grid { Margin = new(0, 0, 0, 6) }; well.Children.Add(list); well.Children.Add(empty);
        var panel = new DockPanel(); panel.DockIn(head, Dock.Top); panel.DockIn(well);
        listFrame.Child = panel;
        static MessageItem? Row(MouseButtonEventArgs e) => Ancestor<System.Windows.Controls.Primitives.ButtonBase>(e.OriginalSource as DependencyObject) != null ? null : Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as MessageItem;
    }
    /// <summary>Adds one email to the selection, or takes it out again.</summary>
    internal void Pick(MessageItem item)
    {
        if (!list.SelectedItems.Contains(item)) list.SelectedItems.Add(item); else if (list.SelectedItems.Count > 1) list.SelectedItems.Remove(item);
        list.FocusRow(item);
    }
    readonly Grid heading = new();
    /// <summary>
    /// The three choices stand beside the name of the list. A name too long for that takes the whole first line and leaves them the line of the count.
    /// In a list too narrow for either they go below, as wide as the list.
    /// </summary>
    void ArrangeHeading()
    {
        double room = heading.ActualWidth; if (room <= 0) return;
        const double choices = 168; double beside = room - choices - Space.X3;
        bool name = TextWidth(title) <= beside, count = TextWidth(summary) <= beside, below = beside < 84 || !name && !count;
        Grid.SetColumnSpan(title, below || !name ? 2 : 1); Grid.SetColumnSpan(summary, below || !count ? 2 : 1);
        Grid.SetRow(filter, below ? 2 : name ? 0 : 1); Grid.SetRowSpan(filter, !below && name && count ? 2 : 1); Grid.SetColumn(filter, below ? 0 : 1); Grid.SetColumnSpan(filter, below ? 2 : 1);
        filter.Width = below ? Math.Min(232, room) : choices; filter.HorizontalAlignment = below ? HorizontalAlignment.Left : HorizontalAlignment.Right; filter.VerticalAlignment = VerticalAlignment.Center;
        filter.Margin = below ? new(0, Space.X2, 0, 0) : new(Space.X3, name ? 0 : Space.X1, 0, 0);
        summary.VerticalAlignment = !below && !name ? VerticalAlignment.Center : VerticalAlignment.Top;
    }
    /// <summary>What a drag that starts on this row takes along: the whole selection, or only the row when it isn't part of it.</summary>
    internal MessageRow[] Carried(MessageItem held) => (list.SelectedItems.Contains(held) ? Selection : [held.Row]).Where(r => !r.Key.IsLocalDraft).ToArray();
    FrameworkElement BuildSummary()
    {
        summaryTitle = LabelText("", "Ink", 20, true); summaryTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var actions = Line(); actions.HorizontalAlignment = HorizontalAlignment.Center; actions.Margin = new(0, 16, 0, 0);
        void Add(string text, UIElement icon, MailCommand c) { var b = Tool(text, icon, () => _ = Commands.RunAsync(this, c, Chosen), text); b.Tint("Field"); b.Margin = new(4); if (c == MailCommand.Delete) b.Red(); actions.Children.Add(b); }
        Add("Delete", Symbol("\uE74D"), MailCommand.Delete); Add("Archive", Symbol("\uE7B8", "ArchiveGreen"), MailCommand.Archive); Add("Move", Symbol("\uE8DE", "ForwardBlue"), MailCommand.Move); Add("Mark read", Symbol("\uE8C3"), MailCommand.MarkRead); Add("Forward", MailIcons.Forward(16), MailCommand.ForwardAsAttachment);
        summaryPane = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed }; summaryPane.Children.Add(summaryTitle); summaryPane.Children.Add(actions);
        return summaryPane;
    }

    // ---- Places ------------------------------------------------------------------------------------------------------

    static bool Same(Place a, Place b) => a.Scope == b.Scope && a.Filter == b.Filter && a.Account == b.Account;
    /// <summary>Records exactly what is on screen, so Back can return to it.</summary>
    async Task RememberAsync()
    {
        // What isn't on screen yet keeps the position it is about to return to.
        double read = settled == load ? 0 : place.ReaderOffset;
        if (settled == load && reader.Row != null && reader.Row.Key == place.Selected)
        {
            var offset = reader.OffsetAsync();
            if (await Task.WhenAny(offset, Task.Delay(200)) == offset && offset.IsCompletedSuccessfully) read = offset.Result;
        }
        // A list that is being searched is scrolled among its matches. The whole list is returned to at the open email instead.
        place = place with { ListOffset = shownNarrow.Length > 0 ? unsearched is { } u && u.Selected == place.Selected ? u.Offset : Unplaced : listed == load ? list.Offset : place.ListOffset, ReaderOffset = read };
    }
    /// <summary>A list position that isn't known. The open email is brought into view instead.</summary>
    const double Unplaced = -1;
    /// <param name="jump">Back returns to the email on screen even when the list stays the same.</param>
    /// <param name="typed">A search that is still being typed.</param>
    /// <param name="still">Leaves a draft that is being written on screen.</param>
    /// <param name="elsewhere">The place says itself which account it is in.</param>
    internal async Task NavigateAsync(Place next, bool remember = true, bool jump = false, bool typed = false, bool still = false, bool elsewhere = false)
    {
        // Wherever one goes, it is within the account that is shown, unless another one is asked for.
        if (!elsewhere) next = next with { Account = place.Account };
        int mine = ++navigation; typing.Stop();
        await RememberAsync();
        if (mine != navigation) return;
        if (remember && (jump || !Same(place, next))) { history.Push(place); future.Clear(); Trim(history); }
        // Within one context, for example a filter, the open email stays as it is when it still qualifies.
        if (Same(place with { Filter = next.Filter }, next)) next = next with { Selected = next.Selected ?? place.Selected, ListOffset = 0, ReaderOffset = 0 };
        bool restore = next.ListOffset != 0 || next.ReaderOffset > 0;
        place = next; await LoadAsync(restore, typed: typed, still: still);
    }
    static void Trim(Stack<Place> s) { if (s.Count <= 200) return; var keep = s.Take(150).Reverse().ToArray(); s.Clear(); foreach (var p in keep) s.Push(p); }
    /// <param name="still">Ends a search. A draft stays on screen, and so do letters typed in the meantime.</param>
    internal async Task TravelAsync(bool ahead, bool still = false)
    {
        if (calendarFrame.IsVisible) { ShowCalendar(false); return; }
        var from = ahead ? future : history; if (from.Count == 0) return;
        int mine = ++navigation; typing.Stop();
        await RememberAsync();
        if (mine != navigation || from.Count == 0) return;
        (ahead ? history : future).Push(place); place = from.Pop();
        await LoadAsync(true, true, still, still);
    }
    /// <summary>The count beside a subject opens the whole correspondence and keeps the email that is being read.</summary>
    internal void OpenSubject(MessageRow row) => _ = OpenSubjectAsync(row);
    internal async Task OpenSubjectAsync(MessageRow row)
    {
        var id = await Desk.Work.Mailbox.SubjectOfAsync(row.Key, CancellationToken.None) ?? row.SubjectId;
        if (id.Length == 0) { Desk.Say(Commands.NoSubject); return; }
        double offset = reader.Row?.Key == row.Key ? await reader.OffsetAsync() : 0;
        ShowCalendar(false); await NavigateAsync(new Place(ListScope.Subject(id), Selected: row.Key, ReaderOffset: offset, Apart: true));
    }

    /// <summary>Goes to exactly this email within its correspondence. Back returns to what was open.</summary>
    internal async Task OpenMessageAsync(MessageKey key)
    {
        // An invitation, or mail without a subject, has no correspondence around it. It is shown among the latest mail.
        var scope = await Desk.Work.Mailbox.SubjectOfAsync(key, CancellationToken.None) is { } id ? ListScope.Subject(id) : await Desk.Work.Mailbox.HeaderAsync(key, CancellationToken.None) != null ? ListScope.Latest : null;
        if (scope == null) { Desk.Say("That message is no longer in the mailbox."); return; }
        // A notice or a reminder may be about mail of an account that isn't shown.
        string? there = place.Account is { } shown && Around.Any(a => a.Id == key.Account) ? shown : null;
        ShowCalendar(false); await NavigateAsync(new Place(scope, Selected: key, Apart: true, Account: there), jump: true, elsewhere: true);
    }
    /// <summary>Where Correspo starts and where Latest mail leads: what came in. What was sent as well is one click away.</summary>
    internal static Place Start => new(ListScope.Latest, BoxFilter.Inbox);
    internal void ShowLatest() { Restore(); Go(Start); }
    /// <summary>The same from a notice or a reminder, which appear while the user is somewhere else.</summary>
    internal void Bring(MessageKey key) { Restore(); _ = Desk.Guard(() => OpenMessageAsync(key), "Could not open the message."); }

    // ---- Loading -----------------------------------------------------------------------------------------------------

    /// <summary>Lists the current place. Only the newest request may touch the screen.</summary>
    /// <param name="exact">Back and Forward return to the very same rows, even when the open email isn't among them.</param>
    /// <param name="same">The list that is on screen, searched or no longer searched. Like any search, that never replaces the open email.</param>
    async Task LoadAsync(bool restore, bool exact = false, bool typed = false, bool still = false, bool same = false)
    {
        int mine = ++load; listing.Cancel(); listing = new(); var token = listing.Token; var work = Desk.Work; var wanted = place;
        // The search of a list belongs to that list and ends when another one is shown.
        if (wanted.Scope != narrowed || wanted.Account != narrowedOf || work != narrowedIn) { if (narrow.Length > 0 || listSearch.Text.Length > 0) Unnarrow(); narrowed = wanted.Scope; narrowedOf = wanted.Account; narrowedIn = work; }
        FollowAccount();
        string within = narrow;
        refresh.Stop(); if (!same) sticky.Clear();
        // The box may already hold more than the text this search began with.
        if (!typed) { settingQuery = true; if (query.Text != wanted.Query) query.Text = wanted.Query; settingQuery = false; }
        ShowQuery();
        filter.Set((int)wanted.Filter, true); back.IsEnabled = history.Count > 0; forward.IsEnabled = future.Count > 0;
        MarkLinks(); ChooseSubject(); reader.Listed = wanted.Scope.Kind == ScopeKind.Subject ? wanted.Scope.Id : null;
        try
        {
            var before = work.Mailbox.Status; bool searching = wanted.Scope.Kind == ScopeKind.Search || within.Length > 0;
            var result = await work.Mailbox.ListAsync(Narrowed(wanted, within), wanted.Filter, token);
            if (mine != load || work != Desk.Work) return;
            // Unread mail that was read during this visit is still part of the list the search ends in.
            // A search of that list finds them like its other rows.
            if (same && wanted.Scope.Kind == ScopeKind.Unread && sticky.Count > 0) { result = within.Length == 0 ? await KeepReadAsync(result, false) : await FindReadAsync(result, within, wanted.Filter, token); if (mine != load) return; }
            var next = Items(result); var target = Find(next, wanted.Selected);
            var other = target == null && (searching || same || wanted.Apart) ? await ApartAsync(wanted.Selected) : null;
            bool found = target != null;
            // The email to return to may have been filed since. Its neighbour takes its place then, and the list stays where it was.
            if (target == null && other == null && !searching && restore && wanted.Selected is { IsLocalDraft: false } gone)
                target = (await work.Mailbox.HeaderAsync(gone, CancellationToken.None) is { } h ? next.SkipWhile(i => i.Header.Date > h.Date) : next.Skip((int)(wanted.ListOffset / Extent))).FirstOrDefault(i => !i.Header.Draft) ?? next.LastOrDefault(i => !i.Header.Draft);
            if (mine != load || work != Desk.Work) return;
            choosing = true;
            list.SetValue(MessageRowView.LookProperty, Look()); lastExtent = Extent;
            // People are suggested from the whole list, so its headers are kept while only matches are shown.
            if (within.Length == 0) basis = null; else if (shownNarrow.Length == 0) basis ??= [.. rows.Select(r => r.Header)];
            rows.Replace(next); MarkOutgoing(); shownNarrow = within;
            place = place with { Apart = target == null && other != null, ReaderOffset = found || other != null ? place.ReaderOffset : 0 };
            Describe(result, before, within);
            // While searching, results never replace the open email on their own. Choosing one does.
            if (target == null && other == null && !searching && !same) target = next.FirstOrDefault(i => !i.Header.Draft) ?? next.FirstOrDefault();
            list.UnselectAll(); if (target != null) list.SelectedItem = target;
            choosing = false;
            place = place with { Selected = target?.Key ?? other?.Key }; reader.Reconsider();
            // During the very first sync the newest email changes under the user until they choose one.
            arriving = !result.Complete && !searching && wanted.Selected == null;
            list.ScrollTo(restore ? Math.Max(0, wanted.ListOffset) : 0);
            // Scrolling happens at the next layout. Without it, the test below would see the previous list's position.
            list.UpdateLayout();
            // A new search starts at its best match even when the open email is further down.
            if (target != null && !(searching && !restore) && !(exact && target.Key == wanted.Selected && wanted.ListOffset != Unplaced)) Reveal(target);
            if (target != null && list.IsKeyboardFocusWithin) list.FocusRow(target);
            listed = mine;
            // A search that starts, changes or ends never takes away what is being written.
            if (Covered && (still || searching && !exact)) { }
            else if (target != null)
            {
                await OpenAsync(target, restore && found ? wanted.ReaderOffset : 0, exact);
                // A draft that doesn't open here must not leave the email of the last place beside it.
                if (mine == load && target.Key.IsLocalDraft && active?.Id != target.Key.DraftId && waitingFor != target.Key.DraftId) { displayed = null; reader.Clear(); ShowReader(); }
            }
            else if (other != null && (restore || reader.Row?.Key != other.Key)) await ReadAsync(other, restore ? wanted.ReaderOffset : 0);
            else if (other != null) ShowReader();
            else if (!searching || exact) { displayed = null; reader.Clear(); ShowReader(); }
            if (mine == load) settled = mine;
            ShowCommands(); Summarise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (mine != load) return;
            listed = settled = mine;
            choosing = false;
            if (ex is not MailException) Desk.Record(ex);
            rows.Replace([]); empty.Text = "This list could not be loaded. " + Desk.Explain(ex);
        }
    }
    /// <summary>The open email when the list beside it doesn't hold it. Null when it no longer exists.</summary>
    async Task<MessageRow?> ApartAsync(MessageKey? key)
    {
        if (key is not { } k || k.IsLocalDraft) return null;
        if (reader.Row?.Key == k) return reader.Row;
        var mailbox = Desk.Work.Mailbox;
        return await mailbox.HeaderAsync(k, CancellationToken.None) is { } h ? new(h, await mailbox.SubjectOfAsync(k, CancellationToken.None) ?? "", SubjectText.Display(h.Subject)) : null;
    }
    List<MessageItem> Items(MessageList result)
    {
        var now = Desk.Work.Now; var next = new List<MessageItem>(result.Rows.Count); var live = new HashSet<MessageKey>();
        foreach (var r in result.Rows)
        {
            if (!live.Add(r.Key)) continue;
            if (rowsByKey.TryGetValue(r.Key, out var item)) item.Update(r, now); else rowsByKey[r.Key] = item = new(r, now);
            next.Add(item);
        }
        if (rowsByKey.Count > live.Count + 2000) foreach (var k in rowsByKey.Keys.Where(k => !live.Contains(k)).ToArray()) rowsByKey.Remove(k);
        return next;
    }
    static MessageItem? Find(IReadOnlyList<MessageItem> items, MessageKey? key) => key is not { } k ? null : items.FirstOrDefault(i => i.Key == k) ?? items.FirstOrDefault(i => i.Row.Copies?.Contains(k) == true);
    void Reveal(MessageItem item)
    {
        int at = rows.IndexOf(item); if (at < 0 || list.Scroll is not { } view) return;
        double top = at * Extent, bottom = top + Extent;
        if (top < view.VerticalOffset) list.ScrollTo(top); else if (bottom > view.VerticalOffset + view.ViewportHeight) list.ScrollTo(bottom - view.ViewportHeight);
    }
    /// <param name="before">The state of the mailbox when the list was asked for.</param>
    /// <param name="within">What this list is being searched for, or nothing.</param>
    void Describe(MessageList result, SyncStatus before, string within)
    {
        // The rest may have arrived since, and then nothing else would ask for it.
        partial = !result.Complete || result.Notice != null; if (partial && Desk.Work.Mailbox.Status != before && !refresh.IsEnabled) refresh.Start();
        var s = place.Scope; string name = s.Kind switch
        {
            ScopeKind.Latest => place.Filter == BoxFilter.Sent ? "Sent" : "Latest mail", ScopeKind.Unread => "Unread", ScopeKind.Flagged => "Flagged", ScopeKind.Drafts => "Drafts", ScopeKind.Sent => "Sent",
            ScopeKind.Folder => Desk.Work.Mailbox.Folders.FirstOrDefault(f => f.Account == s.Account && f.Id == s.Id)?.Name ?? "Folder",
            // The Store names a searched list by what was searched. The list keeps its own name.
            ScopeKind.Subject => subjectsById.TryGetValue(s.Id!, out var f) ? f.Folder.Name : result.Title.Length > 0 ? within.Length > 0 && result.Title.StartsWith("Results in ", StringComparison.Ordinal) ? result.Title["Results in ".Length..] : result.Title : rows.FirstOrDefault()?.Row.SubjectName ?? "Subject",
            _ => "Search results"
        };
        title.Bidi(name); title.ToolTip = name;
        bool found = s.Kind == ScopeKind.Search || within.Length > 0;
        string where = within.Length == 0 ? "all mail" : s.Kind switch
        {
            ScopeKind.Subject => "this subject", ScopeKind.Folder => "this folder", ScopeKind.Unread => "unread mail", ScopeKind.Flagged => "flagged mail", ScopeKind.Drafts => "drafts", ScopeKind.Search => "these results",
            _ => s.Kind == ScopeKind.Sent || place.Filter == BoxFilter.Sent ? "sent mail" : "latest mail"
        };
        string text = found ? $"{(result.Rows.Count == 0 ? "No matches" : Plural(result.Rows.Count, "match", "matches"))} in {where}" : Plural(result.Rows.Count, "message");
        int unread = result.Rows.Count(r => r.Header.Unread); if (unread > 0 && result.Notice == null) text += $", {unread:N0} unread";
        // A partial list is always labelled, so nobody mistakes it for the whole answer.
        bool shut = !result.Complete && asking;
        if (shut) text = "Sign in again to get the rest of your mail.";
        else if (result.Notice != null) text = found ? $"{text}{(result.Complete ? "" : " so far")}. {result.Notice}" : result.Notice;
        summary.Text = text; summary.ToolTip = text; summary.TextWrapping = result.Notice != null ? TextWrapping.Wrap : TextWrapping.NoWrap; summary.SetResourceReference(TextBlock.ForegroundProperty, result.Complete && result.Notice == null ? "Sub" : "Warn");
        ArrangeHeading();
        empty.Text = result.Rows.Count > 0 ? "" : within.Length > 0 ? result.Complete ? "Nothing here matches. Esc shows the whole list again." : "Nothing found yet. Message text is still being indexed." : s.Kind switch
        {
            ScopeKind.Search => result.Complete ? "Nothing matches. Try fewer words." : "Nothing found yet. Message text is still being indexed.",
            ScopeKind.Subject when place.Apart => "Everything in this subject is in Deleted Items or Junk Email.",
            ScopeKind.Unread => "You're up to date.", ScopeKind.Drafts => "No drafts.", ScopeKind.Flagged => "Nothing is flagged.",
            _ => !result.Complete ? shut ? "Sign in again to get your mail." : "Mail is still arriving." : place.Filter switch { BoxFilter.Inbox => "No received mail here.", BoxFilter.Sent => "Nothing sent here.", _ => "No messages here." }
        };
    }

    /// <summary>Brings the list up to date without moving the reader, the selection or the rows under the pointer.</summary>
    internal async Task RefreshAsync()
    {
        if (!Desk.Connected || closing) return;
        int mine = load; var work = Desk.Work; var token = listing.Token; var wanted = place; var status = work.Mailbox.Status; string within = shownNarrow;
        try
        {
            var result = await work.Mailbox.ListAsync(Narrowed(wanted, within), wanted.Filter, token);
            if (mine != load || work != Desk.Work || !Same(wanted, place) || within != shownNarrow) return;
            if (wanted.Scope.Kind == ScopeKind.Unread) result = await KeepReadAsync(result, within.Length > 0);
            // The Unread filter is the Unread list of the place it is used in: what is read under it stays until the filter is left.
            else if (AsksUnread(within) || wanted.Scope is { Kind: ScopeKind.Search, Query: { } asked } && AsksUnread(asked)) result = await KeepReadAsync(result, true, true);
            if (mine != load) return;
            if (within.Length == 0) basis = null;
            var next = Items(result);
            double offset = list.Offset; int first = (int)(offset / Extent); double into = offset - first * Extent;
            var anchor = offset > 1 && first < rows.Count ? rows[first] : null;
            var before = list.SelectedItems.Cast<MessageItem>().ToList(); int was = list.SelectedItem is MessageItem s0 ? rows.IndexOf(s0) : -1; bool focus = list.IsKeyboardFocusWithin;
            choosing = true;
            rows.Merge(next); MarkOutgoing();
            var still = before.Where(next.Contains).ToList();
            if (still.Count == 0 && before.Count == 1)
            {
                // A moved message may come back under a new key. The internet message id proves it is the same email.
                var id = before[0].Header.InternetMessageId;
                // After my own delete, a copy that comes forward from another mailbox is not that email.
                // A draft from another device that is being written on here has become one of this PC.
                if (place.Selected is { IsLocalDraft: true } own && next.FirstOrDefault(i => i.Key == own) is { } draft) still.Add(draft);
                else if (id.Length > 0 && next.FirstOrDefault(i => i.Header.InternetMessageId == id && (i.Key.Account == before[0].Key.Account || !leaving.Contains(before[0].Key))) is { } same) still.Add(same);
            }
            MessageItem? replacement = null; bool mineGone = before.Count > 0 && still.Count == 0 && before.Any(b => leaving.Contains(b.Key));
            if (mineGone && next.Count > 0)
            {
                int at = Math.Clamp(before.Select(b => b.Position - 1).Min(), 0, next.Count - 1); var gone = before.Select(b => b.Header.InternetMessageId).Where(i => i.Length > 0).ToHashSet();
                replacement = next.Skip(at).Concat(next.Take(at).Reverse()).FirstOrDefault(i => !gone.Contains(i.Header.InternetMessageId)) ?? next[at]; still.Add(replacement);
            }
            // An open email that comes back into the list is selected there again.
            if (before.Count == 0 && !Covered && reader.Row is { } alone && next.FirstOrDefault(i => i.Key == alone.Key) is { } back) still.Add(back);
            if (arriving && offset < 2 && !Covered && next.FirstOrDefault(i => !i.Header.Draft) is { } newest && (still.Count == 0 || still.Count == 1 && still[0] != newest)) still = [newest];
            arriving &= !result.Complete;
            // Deleted from outside its list, or while an answer to it is being written.
            bool removed = reader.Row is { } r && leaving.Contains(r.Key) && next.All(i => i.Key != r.Key) && (still.Count == 0 || Covered);
            if (!still.SequenceEqual(list.SelectedItems.Cast<MessageItem>())) list.SelectMany(still);
            choosing = false; leaving.IntersectWith(next.Select(i => i.Key));
            if (anchor != null && next.IndexOf(anchor) is >= 0 and var top) list.ScrollTo(top * Extent + into);
            place = place with { Apart = still.Count == 0 && reader.Row != null && !removed && !(mineGone && next.Count == 0) };
            Describe(result, status, within);
            if (removed) { displayed = null; reader.Clear(); }
            if (still.Count == 1)
            {
                if (place.Selected != still[0].Key) place = place with { Selected = still[0].Key, ReaderOffset = 0 };
                if (focus) list.FocusRow(still[0]);
                if (reader.Row?.Key == still[0].Key) reader.Update(still[0].Row);
                else if (!Covered || replacement == null) { double read = replacement == null && reader.Row?.Header.InternetMessageId == still[0].Header.InternetMessageId ? await reader.OffsetAsync() : 0; if (!Covered) await OpenAsync(still[0], read, false); }
                if (replacement != null) Reveal(replacement);
            }
            else if (still.Count > 1) summaryTitle.Text = Several;
            else if (removed || mineGone && next.Count == 0) { place = place with { Selected = null }; displayed = null; reader.Clear(); }
            else if (reader.Row is { } open)
            {
                // The open email has left the list, for example because it isn't flagged any more. It stays open with its new state.
                place = place with { Selected = open.Key };
                if (await work.Mailbox.HeaderAsync(open.Key, CancellationToken.None) is { } h && mine == load && reader.Row?.Key == open.Key) reader.Update(reader.Row with { Header = h });
            }
            if (!Covered && list.SelectedItems.Count < 2 && summaryPane.Visibility == Visibility.Visible) ShowReader();
            ShowCommands(); Summarise();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { choosing = false; Desk.Record(ex); }
    }
    /// <summary>In Unread, rows read during this visit stay where they are until the user leaves the view.</summary>
    /// <param name="searched">Only matches are on screen, so only those can stay. The others come back when the search ends.</param>
    /// <param name="read">The list asks for more than unread mail, so a row stays only when being read is what took it out.</param>
    async Task<MessageList> KeepReadAsync(MessageList result, bool searched, bool read = false)
    {
        foreach (var r in rows) sticky.Add(r.Key);
        var have = result.Rows.Select(r => r.Key).ToHashSet(); var kept = new List<MessageRow>();
        foreach (var key in (searched ? rows.Select(r => r.Key) : sticky).Where(k => !have.Contains(k) && !leaving.Contains(k)).ToArray())
            if (rowsByKey.TryGetValue(key, out var item) && await Desk.Work.Mailbox.HeaderAsync(key, CancellationToken.None) is { } h && h.FolderId == item.Header.FolderId && !(read && h.Unread)) kept.Add(item.Row with { Header = h }); else sticky.Remove(key);
        return kept.Count == 0 ? result : result with { Rows = result.Rows.Concat(kept).OrderByDescending(r => r.Header.Date).ToList() };
    }
    /// <summary>In Unread, an email read during this visit is still a row of the list, so the search of the list finds it like the others.</summary>
    async Task<MessageList> FindReadAsync(MessageList result, string within, BoxFilter box, CancellationToken token)
    {
        var have = result.Rows.Select(r => r.Key).ToHashSet();
        var read = sticky.Where(k => !have.Contains(k) && !leaving.Contains(k) && rowsByKey.TryGetValue(k, out var item) && !item.Header.Unread).ToHashSet();
        if (read.Count == 0) return result;
        // The Store no longer counts them as unread. It is asked about all mail, and only what this list was showing is taken from the answer.
        var found = await Desk.Work.Mailbox.ListAsync(In(ListScope.Search(within), place.Account), box, token);
        var kept = found.Rows.Where(r => read.Contains(r.Key) && r.Header.FolderId == rowsByKey[r.Key].Header.FolderId).ToList();
        return kept.Count == 0 ? result : result with { Rows = result.Rows.Concat(kept).OrderByDescending(r => r.Header.Date).ToList() };
    }
    void OnRemoving(IReadOnlyList<MessageKey> keys) { foreach (var k in keys) leaving.Add(k); }
    void OnMailboxChanged(MailboxChange change) => Dispatcher.InvokeAsync(() =>
    {
        if (closing) return;
        if (mails.Count > 0) _ = FollowTabsAsync(change);
        if (!refresh.IsEnabled) refresh.Start();
        // The first time a mailbox is opened its accounts are known a moment later.
        if ((change.Aspects & MailboxAspect.Accounts) != 0) { ShowAccounts(); list.SetValue(MessageRowView.LookProperty, Look()); }
        if ((change.Aspects & (MailboxAspect.Subjects | MailboxAspect.Drafts | MailboxAspect.Messages)) != 0) { subjectsDue ??= LaterAsync(async () => { subjectsDue = null; await LoadSubjectsAsync(); }); }
        if ((change.Aspects & (MailboxAspect.Folders | MailboxAspect.Accounts | MailboxAspect.Messages | MailboxAspect.Drafts)) != 0) foldersDue ??= LaterAsync(() => { foldersDue = null; if (!closing) ShowFolders(); return Task.CompletedTask; });
        if (change.Added.Count is > 0 and <= 20 && Desk.Work.Mailbox.Status.LastSync != null) _ = AnnounceAsync(change.Added);
    });
    Task? subjectsDue, foldersDue;
    static async Task LaterAsync(Func<Task> run) { await Task.Delay(180); await run(); }
    async Task AnnounceAsync(IReadOnlyCollection<MessageKey> added)
    {
        var fresh = new List<MessageHeader>(); var work = Desk.Work;
        // Junk needs no announcement, and neither does what the user sent to one of their own accounts.
        bool Wanted(MessageHeader h) => work.Now - h.Received < TimeSpan.FromMinutes(5) && !work.Mailbox.Accounts.Any(a => a.IsSelf(h.From.Address)) && work.Mailbox.Folders.FirstOrDefault(f => f.Account == h.Key.Account && f.Id == h.FolderId)?.Kind is not (FolderKind.Junk or FolderKind.Deleted);
        foreach (var k in added) if (await work.Mailbox.HeaderAsync(k, CancellationToken.None) is { Unread: true, Outgoing: false, Draft: false } h && Wanted(h)) fresh.Add(h);
        // The same email in two of my mailboxes is one piece of news.
        fresh = fresh.DistinctBy(h => h.InternetMessageId.Length > 0 ? h.InternetMessageId : h.Key.ToString()).ToList();
        if (fresh.Count == 0 || closing || work != Desk.Work) return;
        Show(new(fresh.Count == 1 ? $"New from {fresh[0].From.Display}: {SubjectText.Display(fresh[0].Subject)}" : $"{fresh.Count} new messages"));
        if (IsActive) return;
        if (!Pref.Notifications) return; var now = work.Now; fresh = await Notices.WantedAsync(Desk, fresh); if (fresh.Count == 0 || closing || work != Desk.Work || IsActive) return;
        if (Notices.Quiet(Pref, now, Pref.QuietMeetings && CalendarBook.For(Desk).Reminders.Meeting(now)) != null) return;
        if (MailNotice.Show(this, fresh) && Pref.NoticeSound) Notices.Sound();
        if (!Pref.TaskbarCount) { TaskbarItemInfo ??= new(); TaskbarItemInfo.Overlay = Notices.Dot(); }
    }
    int badge = -1; bool? counting;
    /// <summary>The number was switched on or off.</summary>
    void Counted() { if (counting is { } was && was != Pref.TaskbarCount && Desk.Connected) _ = Desk.Guard(() => BadgeAsync(null), "The unread emails could not be counted."); }
    /// <summary>The number on the taskbar button counts the unread mail of all accounts, whichever is on screen.</summary>
    async Task BadgeAsync(int? known)
    {
        var work = Desk.Work; counting = Pref.TaskbarCount; int n = !Pref.TaskbarCount ? 0 : known ?? (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread), BoxFilter.All, work.Life)).Rows.Count(m => m.Header.Unread); if (closing || work != Desk.Work || n == badge) return;
        badge = n; if (n == 0 && TaskbarItemInfo == null) return; TaskbarItemInfo ??= new(); TaskbarItemInfo.Overlay = n > 0 ? Notices.Count(n) : null; TaskbarItemInfo.Description = n > 0 ? $"{n:N0} unread" : "";
    }

    // ---- Selection and reading ---------------------------------------------------------------------------------------

    void OnChoice(object sender, SelectionChangedEventArgs e)
    {
        if (choosing) return;
        arriving = false; Summarise(); ShowCommands();
        if (list.SelectedItems.Count == 1 && list.SelectedItem is MessageItem item)
        {
            place = place with { Selected = item.Key, ReaderOffset = 0 }; settled = load;
            // Holding an arrow key moves the selection at once and opens the email where it stops.
            long now = Environment.TickCount64; bool rushing = now - lastChoice < 90; lastChoice = now;
            opening.Stop(); if (rushing) opening.Start(); else _ = OpenAsync(item);
        }
        else if (list.SelectedItems.Count > 1) { opening.Stop(); LeaveMessage(null); ShowSummary(); }
    }
    string Several => $"{list.SelectedItems.Count:N0} messages selected";
    void ShowSummary()
    {
        ShowReader(); summaryTitle.Text = Several; summaryPane.Visibility = Visibility.Visible; reader.Visibility = Visibility.Hidden;
    }
    async Task OpenAsync(MessageItem item, double offset = 0, bool chosen = true)
    {
        if (item.Key.IsLocalDraft)
        {
            if (!chosen && place.Scope.Kind != ScopeKind.Drafts) return;
            if (OnItsWay(Desk.Work).FirstOrDefault(p => p.Draft == item.Key.DraftId) is { } moving) ShowWaiting(moving); else ShowDraft(item.Key.DraftId, false);
            return;
        }
        // A draft from another device opens for writing like any other. One that merely stands first in a list is only shown.
        if (chosen && offset == 0 && Desk.Writable(item.Row))
        {
            int mine = load; var id = await Desk.ContinueAsync(item.Row);
            if (mine != load && place.Selected != item.Key || (list.SelectedItem as MessageItem)?.Key is { } now && now != item.Key && now.DraftId != id) return;
            if (id is { } draft) { place = place with { Selected = MessageKey.ForDraft(item.Key.Account, draft), Apart = false }; ShowDraft(draft, false); if (rows.FirstOrDefault(i => i.Key == place.Selected) is { } own && list.SelectedItem != own) { choosing = true; list.SelectedItem = own; choosing = false; } return; }
        }
        await ReadAsync(item.Row, offset);
    }
    async Task ReadAsync(MessageRow row, double offset)
    {
        // My own copy that takes over from another one is still the same email, and nobody has moved on from it.
        if (displayed is { } d && d.Key != row.Key && d.Header.InternetMessageId is { Length: > 0 } id && id == row.Header.InternetMessageId) { if (kept == d.Key) kept = row.Key; displayed = null; }
        LeaveMessage(row.Key); ShowReader();
        if (reader.Row?.Key == row.Key && reader.Body.Shown == row.Key) { reader.Update(row); if (offset > 0) await reader.Body.ScrollToAsync(offset); return; }
        await reader.ShowAsync(row, offset);
    }
    /// <summary>Leaves a draft for the email that the list and the toolbar point at.</summary>
    void ReturnToReader()
    {
        if (list.SelectedItems.Count > 1) { ShowSummary(); return; }
        var item = list.SelectedItem as MessageItem; bool draft = (item?.Key ?? place.Selected) is { IsLocalDraft: true }; var key = draft ? reader.Row?.Key : item?.Key ?? place.Selected ?? reader.Row?.Key;
        if (item == null || draft)
        {
            item = rows.FirstOrDefault(i => i.Key == key);
            // The email of the last place doesn't belong beside this list.
            if (item == null && draft && place.Scope.Kind is not (ScopeKind.Drafts or ScopeKind.Search)) item = rows.FirstOrDefault(i => !i.Header.Draft);
            choosing = true; if (item != null) list.SelectedItem = item; else list.UnselectAll(); choosing = false;
            place = place with { Selected = item?.Key ?? key, Apart = item == null && key != null };
        }
        ShowReader();
        if (item != null) _ = OpenAsync(item); else if (key != reader.Row?.Key) _ = BesideAsync(key);
        ShowCommands(); Summarise();
    }
    /// <summary>Opens an email that the list doesn't hold.</summary>
    async Task BesideAsync(MessageKey? key)
    {
        int mine = load; var row = await ApartAsync(key); if (mine != load || Covered || place.Selected != key) return;
        if (row != null) await ReadAsync(row, 0); else { displayed = null; reader.Clear(); }
        ShowCommands();
    }
    void OnDisplayed(MessageRow row)
    {
        displayed = row; reading.Stop(); if (kept != row.Key) kept = null;
        if (row.Header.Unread && kept == null && Pref.MarkRead == MarkRead.AfterDelay && Desk.Work.Can(Capability.ChangeState)) { reading.Interval = TimeSpan.FromSeconds(Math.Max(.05, Pref.MarkReadSeconds)); reading.Start(); }
    }
    /// <summary>Outlook's default: an email counts as read when the selection moves on from it.</summary>
    void LeaveMessage(MessageKey? next)
    {
        reading.Stop();
        if (displayed is not { } d || d.Key == next) return;
        displayed = null; bool keep = kept == d.Key; if (keep) kept = null;
        if (keep || Pref.MarkRead != MarkRead.WhenLeaving) return;
        var now = reader.Row?.Key == d.Key ? reader.Row : d;
        if (now.Header.Unread) _ = Desk.SetUnreadAsync([now], false, true);
    }
    /// <summary>Marking the open email unread means "deal with this later", so leaving it doesn't undo that.</summary>
    void OnKeptUnread(IReadOnlyList<MessageKey> keys) { if (place.Selected is { } open && keys.Contains(open)) { kept = open; reading.Stop(); } }
    internal void ShowCommands()
    {
        var chosen = Chosen;
        foreach (var (b, _, _, c) in commands)
        {
            var why = c == MailCommand.Undo ? Desk.UndoTitle == null ? "There is nothing to undo." : null : InCalendar && c is not (MailCommand.New or MailCommand.NewMeeting or MailCommand.NewOnline) ? "Go back to Mail to use this." : Commands.Obstacle(Desk, c, chosen);
            b.IsEnabled = why == null; b.ToolTip = why ?? (c == MailCommand.Undo ? $"Undo {Desk.UndoTitle!.ToLowerInvariant()}  Ctrl+Z" : tips.TryGetValue(b, out var t) ? t : tips[b] = b.ToolTip);
            if (why != null) tips.TryAdd(b, b.ToolTip);
        }
    }
    readonly Dictionary<Button, object> tips = [];

    // ---- Search ------------------------------------------------------------------------------------------------------

    // The field in the title band searches all mail and nothing else. What is on screen is narrowed in the list itself.
    Place Origin => place.Scope.Kind == ScopeKind.Search ? history.FirstOrDefault(p => p.Scope.Kind != ScopeKind.Search) ?? new Place(place.Scope.Within ?? ListScope.Latest, Account: place.Account) : place;
    IEnumerable<Control> RefineMenu()
    {
        void Add(string term)
        {
            string now = query.Text.TrimEnd(); query.Text = now.Length > 0 ? now + " " + term : term; query.Focus();
            // Terms that need a value leave the caret where the value goes.
            query.CaretIndex = query.Text.Length;
        }
        foreach (var (name, term) in new[] { ("From…", "from:"), ("To…", "to:"), ("Subject contains…", "subject:"), ("Message text contains…", "body:"), ("Attachment name…", "attachment:") }) yield return Option(name, () => Add(term), term);
        yield return new Separator();
        foreach (var (name, term) in new[] { ("Has attachments", "hasattachments:yes"), ("Unread", "isread:no"), ("Flagged", "isflagged:yes"), ("High importance", "importance:high") }) yield return Option(name, () => Add(term), term);
        yield return new Separator();
        foreach (var (name, term) in new[] { ("Today", "received:today"), ("Yesterday", "received:yesterday"), ("This week", "received:\"this week\""), ("Last week", "received:\"last week\""), ("Last month", "received:\"last month\"") }) yield return Option(name, () => Add(term), term);
        yield return new Separator();
        var more = new MenuItem { Header = "More search terms" }.Signed();
        foreach (var (name, term) in new[] { ("Copied to…", "cc:"), ("In folder…", "folder:"), ("In account…", "account:"), ("Category…", "category:"), ("After a date…", "received:>"), ("Before a date…", "received:<"), ("Either word", "OR"), ("Leave out a word…", "-") }) more.Items.Add(Option(name, () => Add(term), term));
        yield return more;
    }
    void ShowQuery()
    {
        queryHint.Show(query.Text.Length == 0); clearQuery.Show(query.Text.Length > 0 || place.Scope.Kind == ScopeKind.Search);
        query.FlowDirection = Direction.IsRightToLeft(query.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
    void OnQueryTyped()
    {
        if (settingQuery) return;
        ShowQuery(); typing.Stop();
        if (query.Text.Trim().Length == 0) { suggest.Hide(); _ = LeaveSearchAsync(); return; }
        typing.Start(); suggest.Soon();
    }
    int beginning = -1;
    /// <summary>Typing refines one search entry in the history, so a single Back returns to where the search began.</summary>
    internal async Task SearchAsync()
    {
        string text = query.Text.Trim(); if (text.Length == 0) return;
        ShowCalendar(false);
        var scope = ListScope.Search(text);
        // The same text again also calls off a clearing that has only just begun.
        if (place.Scope == scope) { ++navigation; return; }
        var next = new Place(scope, place.Scope.Kind == ScopeKind.Search ? place.Filter : BoxFilter.All, place.Selected ?? reader.Row?.Key, Query: query.Text, Account: place.Account);
        if (place.Scope.Kind == ScopeKind.Search) { place = next; ++navigation; await LoadAsync(false, typed: true); } else { beginning = navigation + 1; await NavigateAsync(next, typed: true); }
    }
    internal void Find(string text) { settingQuery = true; query.Text = text; settingQuery = false; _ = SearchAsync(); }
    internal async Task LeaveSearchAsync()
    {
        // The box empties at once, so the next words can be typed without waiting for the list.
        typing.Stop(); settingQuery = true; query.Text = ""; settingQuery = false; ShowQuery();
        if (place.Scope.Kind != ScopeKind.Search)
        {
            // A search that is only just beginning doesn't open after all.
            if (navigation == beginning) ++navigation;
            return;
        }
        ShowCalendar(false);
        var origin = Origin; while (history.Count > 0 && history.Peek().Scope.Kind == ScopeKind.Search) history.Pop();
        if (history.Count > 0) await TravelAsync(false, true); else await NavigateAsync(origin, false, typed: true, still: true);
    }
    SuggestCard suggest = null!; (Workspace Work, DateTimeOffset At, Task<ListSearch.Known> People)? everyone;
    /// <summary>Everybody in this mailbox's mail, counted in the background when a search first asks, and again when that is some minutes old.</summary>
    Task<ListSearch.Known> EveryoneAsync()
    {
        var work = Desk.Work; if (everyone is { } e && e.Work == work && work.Now - e.At < TimeSpan.FromMinutes(5) && !e.People.IsFaulted && !e.People.IsCanceled) return e.People;
        var task = Task.Run(async () => ListSearch.Count([.. (await work.Mailbox.ListAsync(ListScope.Latest, BoxFilter.All, work.Life)).Rows.Select(r => r.Header)])); everyone = (work, work.Now, task); return task;
    }
    /// <summary>What the search of all mail offers while it is typed: the words it understands, the people this mailbox knows, and its subjects.</summary>
    async Task<IReadOnlyList<ListSearch.Offer>> OffersAsync(string text, int caret)
    {
        var (_, name, value) = ListSearch.Token(text, caret); if (!Desk.Connected) return [];
        var names = allSubjects.Select(s => s.Shared.Length > 0 ? s.Shared : s.Name).Distinct(StringComparer.CurrentCultureIgnoreCase);
        // People written to from here are known at once. Those who wrote are counted once, and may take a moment in a large mailbox.
        var counting = name is "from" or "to" or "cc" || name.Length == 0 && value.Length > 1 ? EveryoneAsync() : null; var known = counting != null && await Task.WhenAny(counting, Task.Delay(300)) == counting && counting.IsCompletedSuccessfully ? await counting : null;
        IEnumerable<ListSearch.Offer> People(string of, int most) => Desk.Work.Mailbox.RecentRecipients(value, most).Concat(((of == "from" ? known?.From : of == "to" ? known?.To : known?.Cc) ?? []).Select(s => s.Person).Where(p => ListSearch.Person(p, value)))
            .DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).Take(most).Select(p => ListSearch.Of(of, p, p.Name.Length > 0 && !p.Name.Contains('"') ? $"\"{p.Name}\"" : p.Address));
        switch (name)
        {
            case "from" or "to" or "cc": return [.. People(name, 8)];
            case "subject": return [.. ListSearch.Subjects(names, value)];
            case "" when value.Length > 1: return ListSearch.Ordered(value, [.. People("from", 4)], names);
            case "" or "folder" or "account" or "body" or "attachment" or "importance": return [];
            // Dates, states and categories read the same in every search field.
            default: return await listSearch.OffersAsync(text, caret);
        }
    }
#if CHECKS
    internal SuggestCard Suggest => suggest;
#endif
    void OnQueryKey(object sender, KeyEventArgs e)
    {
        if (suggest.Key(e.Key)) { e.Handled = true; return; }
        if (e.Key is Key.Enter or Key.Down) suggest.Hide();
        if (e.Key == Key.Escape) { e.Handled = true; _ = LeaveSearchAsync(); list.Focus(); }
        else if (e.Key is Key.Enter or Key.Down)
        {
            e.Handled = true;
            _ = Dispatcher.InvokeAsync(async () => { if (typing.IsEnabled) { typing.Stop(); await SearchAsync(); } if (rows.Count == 0) return; if (list.SelectedItem == null) { if (Covered && e.Key == Key.Enter) return; list.SelectedIndex = 0; } list.FocusRow(list.SelectedItem!); });
        }
    }
}
