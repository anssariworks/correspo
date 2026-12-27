using System.Globalization;

namespace Correspo.Shell;

/// <summary>
/// Chooses people for one line of a message: saved contacts, the organisation's directory and the people written to before, in one list.
/// Several can be ticked, also across searches. It only reads, so it works in a mailbox that can't be changed.
/// </summary>
static class AddressBook
{
    const int Most = 500;
    const double Face = 32;

    /// <summary>The people chosen, in the order they were ticked. Empty when the dialog was closed without adding.</summary>
    /// <param name="line">To, Cc or Bcc, as the message names it.</param>
    /// <param name="already">People on that line now. They are shown, and can't be added twice.</param>
    public static IReadOnlyList<MailAddress> Ask(FrameWindow owner, Workspace work, string account, string line, IReadOnlyList<MailAddress> already)
    {
        var d = new Dialog(owner, "Choose people for " + line, 520);
        var query = new TextBox().Id("Book.Query");
        d.Put(Tools.SearchField(query, "Search people", () => { query.Clear(); query.Focus(); })); Ghost.On(query, text => work.Mailbox.RecentRecipients(text, 8).Select(p => p.Display));
        var list = d.Put(new ListBox { Height = 372, BorderThickness = new(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Multiple, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("People").Id("Book.List"), Space.X3);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var note = d.Put(Wrapped("", "Sub", Type.Secondary), Space.X2); note.Id("Book.Note");
        var chosen = new List<MailAddress>();
        var typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) }; var search = new CancellationTokenSource(); bool filling = false; string? listed = null; string trouble = ""; ListBoxItem? marked = null;

        void Tell()
        {
            string picked = chosen.Count == 0 ? "" : chosen.Count <= 3 ? string.Join(", ", chosen.Select(p => Phrases.Isolate(p.Display))) : Plural(chosen.Count, "person", "people");
            note.Text = trouble.Length > 0 ? trouble : chosen.Count > 0 ? $"Adding to {line}: {picked}" : list.Items.Count == 0 ? listed is { Length: > 0 } ? "Nobody matches." : "There is nobody to choose from yet." : "Tick the people to add.";
        }
        async Task FillAsync()
        {
            typing.Stop(); search.Cancel(); search = new(); var token = search.Token; string text = query.Text.Trim();
            try
            {
                var people = await FindAsync(work, account, text, token);
                if (token.IsCancellationRequested) return;
                filling = true;
                try
                {
                    list.Items.Clear();
                    foreach (var p in people.Take(Most))
                    {
                        var item = View(p, already.Any(a => a.Same(p.Address.Address)) ? "Already in " + line : null);
                        list.Items.Add(item); item.IsSelected = item.IsEnabled && chosen.Any(c => c.Same(p.Address.Address));
                    }
                }
                finally { filling = false; }
                listed = text; trouble = ""; marked = null; Tell();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (ex is not MailException) owner.Desk.Record(ex); list.Items.Clear(); trouble = "The people could not be listed. " + Desk.Explain(ex); Tell(); }
        }
        list.SelectionChanged += (_, e) =>
        {
            if (filling) return;
            foreach (var gone in e.RemovedItems.OfType<ListBoxItem>()) chosen.RemoveAll(c => c.Same(((Person)gone.Tag).Address.Address));
            foreach (var added in e.AddedItems.OfType<ListBoxItem>()) if (!chosen.Any(c => c.Same(((Person)added.Tag).Address.Address))) chosen.Add(((Person)added.Tag).Address);
            Tell();
        };
        typing.Tick += (_, _) => _ = FillAsync(); query.TextChanged += (_, _) => { typing.Stop(); typing.Start(); };
        void Mark(ListBoxItem next)
        {
            // The row the arrow keys are on, while the keyboard stays in the search field. Ticking is a step of its own, so walking past a name adds nobody.
            foreach (var i in list.Items.OfType<ListBoxItem>()) AddressRow.Of(i).Marked = ReferenceEquals(i, next);
            marked = next; list.ScrollIntoView(next);
        }
        query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && query.Text.Length > 0) { query.Clear(); e.Handled = true; return; }
            var rows = list.Items.OfType<ListBoxItem>().Where(i => i.IsEnabled).ToList(); if (rows.Count == 0 || Keyboard.Modifiers != 0) return;
            int at = marked == null ? -1 : rows.IndexOf(marked);
            if (e.Key is Key.Down or Key.Up) { Mark(rows[Math.Clamp(at + (e.Key == Key.Down ? 1 : -1), 0, rows.Count - 1)]); e.Handled = true; }
            // Enter ticks the name the keys are on, or the best match when none was walked to. Once it is ticked, Enter adds.
            else if (e.Key == Key.Enter && listed == query.Text.Trim() && (at >= 0 ? !rows[at].IsSelected : chosen.Count == 0)) { if (at < 0) Mark(rows[0]); marked!.IsSelected = true; e.Handled = true; }
        };
        // While a search is running the list still shows the earlier answer, so Add waits for the new one.
        d.Add("Add", 1, () => listed == query.Text.Trim() && chosen.Count > 0, true); d.Add("Cancel", -1);
        list.MouseDoubleClick += (_, e) =>
        {
            if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { IsEnabled: true, Tag: Person p }) return;
            // The second click of the pair has just taken the tick off again.
            if (!chosen.Any(c => c.Same(p.Address.Address))) chosen.Add(p.Address);
            d.DialogResult = true;
        };
        d.Loaded += (_, _) => { query.Focus(); _ = FillAsync(); }; d.Closed += (_, _) => { typing.Stop(); search.Cancel(); };
        return d.ShowDialog() == true ? chosen : [];
    }

    /// <summary>Saved contacts first stand for the same person in the directory. People only known from earlier mail come last in the same alphabet.</summary>
    static async Task<List<Person>> FindAsync(Workspace work, string account, string text, CancellationToken cancel)
    {
        var people = new List<Person>();
        if (work.Provider is IDirectory directory && work.Can(Capability.Directory))
        {
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var saved = await directory.ContactsAsync(account, cancel);
            people.AddRange(saved.Where(c => c.Address.Address.Length > 0 && Matches(c, words)));
            people.AddRange(await directory.FindPeopleAsync(account, text, Most, cancel));
        }
        people.AddRange(work.Mailbox.RecentRecipients(text, Most).Select(p => new Person(p)));
        return people.Where(p => p.Address.Address.Length > 0).DistinctBy(p => p.Address.Address, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Address.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    static bool Matches(Person p, string[] words)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo; const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return words.All(w => new[] { p.Address.Name, p.Address.Address, p.Title, p.Company, p.Department }.Any(f => f != null && compare.IndexOf(f, w, loose) >= 0));
    }

    static ListBoxItem View(Person p, string? state)
    {
        string about = string.Join("  ·  ", new[] { p.Group ? $"Group of {p.Members?.Count ?? 0}" : p.Address.Address, state ?? string.Join(", ", new[] { p.Title, p.Company }.Where(s => !string.IsNullOrWhiteSpace(s))) }.Where(s => s.Length > 0));
        var row = new AddressRow(p, about) { Opacity = state == null ? 1 : 0.5 };
        var item = new ListBoxItem { Content = row, Tag = p, IsEnabled = state == null, Style = (Style)Application.Current.FindResource("Suggestion") }.Named($"{p.Address.Display}, {about}");
        item.Selected += (_, _) => row.Ticked = true; item.Unselected += (_, _) => row.Ticked = false;
        return item;
    }

    /// <summary>One person: the circle with their initials, name, address and a tick once chosen.</summary>
    sealed class AddressRow : DockPanel
    {
        readonly TextBlock tick = Symbol(Icons.Tick, "Accent");
        readonly Border edge = new() { Width = 3, CornerRadius = new(1.5), Margin = new(0, Space.X2, 0, Space.X2) };
        public AddressRow(Person p, string about)
        {
            var face = PeopleWindow.Face(Face, Type.Caption, out var initials); PeopleWindow.Mark(initials, p, Metric.Glyph);
            face.Margin = new(Space.X2, Space.X2, Space.X3, Space.X2);
            var name = LabelText(""); name.Bidi(p.Address.Display);
            var detail = LabelText(about, "Sub", Type.Caption);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(name); text.Children.Add(detail);
            tick.Margin = new(Space.X3, 0, Space.X3, 0); tick.Visibility = Visibility.Hidden;
            this.DockIn(edge); this.DockIn(face); this.DockIn(tick, Dock.Right); this.DockIn(text);
        }
        public static AddressRow Of(ListBoxItem item) => (AddressRow)item.Content;
        public bool Ticked { set => tick.Visibility = value ? Visibility.Visible : Visibility.Hidden; }
        /// <summary>The row the arrow keys are on.</summary>
        public bool Marked { set { if (value) edge.Tint("AccentMark"); else edge.Background = Brushes.Transparent; } }
    }
}
