using System.Globalization;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace Correspo.Shell;

/// <summary>
/// The card of suggestions under a search field, and the keys that go with it. The arrow keys walk through it, Tab takes the line it stands on or the first one,
/// Enter only one that was chosen, and Esc closes it. What is offered, and what taking an offer does to the text, is up to the field.
/// </summary>
sealed class SuggestCard
{
    readonly TextBox box; readonly FrameworkElement frame; readonly Popup popup; readonly ListBox options = new() { BorderThickness = new(0), MaxHeight = 340, Focusable = false, Background = Brushes.Transparent, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") };
    readonly Func<string, int, Task<IReadOnlyList<ListSearch.Offer>>> source; readonly Action<ListSearch.Offer> take; readonly Func<(Workspace? Work, string Account)?> mailbox; int asked;

    public SuggestCard(TextBox box, FrameworkElement frame, Func<string, int, Task<IReadOnlyList<ListSearch.Offer>>> source, Action<ListSearch.Offer> take, Func<(Workspace?, string)?> mailbox)
    {
        (this.box, this.frame, this.source, this.take, this.mailbox) = (box, frame, source, take, mailbox); options.Named("Suggestions");
        ScrollViewer.SetHorizontalScrollBarVisibility(options, ScrollBarVisibility.Disabled);
        var card = new Border { Child = options, BorderThickness = new(1), Padding = new(0, Space.X1, 0, Space.X1) }.Tint("Menu"); card.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); card.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        Type.Set(card);
        popup = new Popup { PlacementTarget = frame, Placement = PlacementMode.Bottom, VerticalOffset = Space.X1, StaysOpen = true, AllowsTransparency = true, Child = card };
        options.PreviewMouseLeftButtonUp += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is ListSearch.Offer o) take(o); };
        box.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not DependencyObject to || Ancestor<Popup>(to) != popup) Hide(); };
    }
    public bool Open => popup.IsOpen;
    public void Hide() { asked++; popup.IsOpen = false; }
    /// <summary>Asks once the caret stands where the typing left it.</summary>
    public void Soon() { if (box.IsKeyboardFocused) box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _ = AskAsync()); }
    public Task AskAsync() => Last = LookAsync();
    /// <summary>The question that was asked last. An earlier one gives way to it.</summary>
    internal Task Last { get; private set; } = Task.CompletedTask;
    async Task LookAsync()
    {
        int mine = ++asked; string text = box.Text; int caret = box.CaretIndex;
        var offers = await source(text, caret);
        if (mine != asked || box.Text != text) return;
        options.Items.Clear();
        foreach (var o in offers) options.Items.Add(View(o));
        if (options.Items.Count == 0) { popup.IsOpen = false; return; }
        options.Width = Math.Max(frame.ActualWidth, 240); options.SelectedIndex = -1; popup.IsOpen = true;
    }
    /// <summary>True when the key was for the card.</summary>
    public bool Key(Key key)
    {
        if (!popup.IsOpen) return false;
        switch (key)
        {
            case System.Windows.Input.Key.Down: options.SelectedIndex = Math.Min(options.Items.Count - 1, options.SelectedIndex + 1); options.ScrollIntoView(options.SelectedItem); return true;
            case System.Windows.Input.Key.Up: options.SelectedIndex = Math.Max(-1, options.SelectedIndex - 1); if (options.SelectedItem != null) options.ScrollIntoView(options.SelectedItem); return true;
            case System.Windows.Input.Key.Tab when Keyboard.Modifiers == 0: take((ListSearch.Offer)((ListBoxItem)(options.SelectedItem ?? options.Items[0])).DataContext); return true;
            case System.Windows.Input.Key.Enter when options.SelectedItem is ListBoxItem { DataContext: ListSearch.Offer o }: take(o); return true;
            case System.Windows.Input.Key.Escape: Hide(); return true;
        }
        return false;
    }
    ListBoxItem View(ListSearch.Offer o)
    {
        var title = LabelText("", "Ink", Type.Body); title.Bidi(o.Title); title.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = LabelText(o.Detail, "Sub", Type.Secondary); detail.Margin = new(Space.X3, 0, 0, 0);
        var row = new DockPanel { Margin = new(Space.X2, Space.X1, Space.X3, Space.X1), MinHeight = Space.X6 };
        if (o.Person is { } p)
        {
            var initials = LabelText(ReaderView.Initials(p.Display), "Ink", Type.Caption, true); initials.HorizontalAlignment = HorizontalAlignment.Center;
            var face = new Border { Width = Space.X6, Height = Space.X6, CornerRadius = new(Space.X3), Child = initials, Margin = new(0, 0, Space.X3, 0), VerticalAlignment = VerticalAlignment.Center };
            // The same circle as in the rows below: the person's picture when the mailbox has one.
            var (work, account) = mailbox() ?? (null, ""); Faces.Show(face, initials, work, account, p);
            row.DockIn(face);
        }
        else if (o.Glyph is { } glyph) { var icon = Symbol(glyph, "Sub", 14); icon.Width = Space.X6; icon.TextAlignment = TextAlignment.Center; icon.Margin = new(0, 0, Space.X3, 0); row.DockIn(icon); }
        else row.Margin = new(Space.X3, Space.X1, Space.X3, Space.X1);
        // The name keeps its room. The address beside it gives way first.
        row.DockIn(title); row.DockIn(detail);
        return new ListBoxItem { Content = row, DataContext = o, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(o.Detail.Length > 0 ? $"{o.Title}, {o.Detail}" : o.Title);
    }
#if CHECKS
    internal ListBox Options => options;
    internal FrameworkElement Card => (FrameworkElement)popup.Child;
#endif
}

/// <summary>
/// The rest of what is being typed, in grey behind the caret. It stands in fields that already filter while one types, where a card would cover what they filter.
/// Tab, or the right arrow at the end of the text, takes it. Without one, Tab goes on to the next field as ever.
/// </summary>
sealed class Ghost
{
    readonly TextBox box; readonly Func<string, IEnumerable<string>> known; readonly Run typed = new() { Foreground = Brushes.Transparent }, rest = new(); readonly TextBlock text = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };

    /// <param name="known">The names the field could mean, the likeliest first.</param>
    Ghost(TextBox box, Func<string, IEnumerable<string>> known)
    {
        this.box = box; this.known = known; rest.SetResourceReference(TextElement.ForegroundProperty, "Sub"); text.Inlines.Add(typed); text.Inlines.Add(rest);
        box.TextChanged += (_, _) => Show(); box.SelectionChanged += (_, _) => Show(); box.GotKeyboardFocus += (_, _) => Show(); box.LostKeyboardFocus += (_, _) => Show();
        // Before any other key handler of the field, so Tab reaches the suggestion first.
        box.PreviewKeyDown += (_, e) =>
        {
            if (rest.Text.Length == 0 || Keyboard.Modifiers != 0 || e.Key != Key.Tab && e.Key != Key.Right) return;
            e.Handled = true; Take();
        };
    }
    /// <summary>Joins a field whose text lies in a grid, as it does in every search field.</summary>
    public static Ghost On(TextBox box, Func<string, IEnumerable<string>> known)
    {
        var g = new Ghost(box, known);
        void Join() { if (g.text.Parent == null && box.Parent is Grid under) { g.text.FontSize = box.FontSize; g.text.Margin = new(box.Padding.Left + 2, 0, 0, 0); under.Children.Insert(under.Children.IndexOf(box), g.text); } }
        Join(); box.Loaded += (_, _) => Join(); return g;
    }
    public string Text => rest.Text;
    public void Take() { if (rest.Text.Length == 0) return; box.Text += rest.Text; box.CaretIndex = box.Text.Length; }
    void Show()
    {
        string now = box.Text; string more = box.IsKeyboardFocused && box.SelectionLength == 0 && box.CaretIndex == now.Length ? Rest(now, known(now)) : "";
        if (typed.Text == now && rest.Text == more) return;
        typed.Text = now; rest.Text = more; text.FlowDirection = box.FlowDirection;
        // A text that is wider than its field has moved on under the caret. A suggestion would stand in the wrong place.
        if (more.Length > 0) { text.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); var wide = new FormattedText(now, CultureInfo.CurrentUICulture, box.FlowDirection, new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, Brushes.Black, 1); if (wide.WidthIncludingTrailingWhitespace > box.ActualWidth - 24) rest.Text = ""; }
    }
    /// <summary>What is missing: up to the end of a name that begins with the text, or else up to the end of a word somewhere in a name.</summary>
    internal static string Rest(string typed, IEnumerable<string> names)
    {
        if (typed.Length < 2 || char.IsWhiteSpace(typed[0])) return "";
        var all = names as IReadOnlyList<string> ?? [.. names];
        if (all.FirstOrDefault(n => n.Length > typed.Length && n.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)) is { } whole) return whole[typed.Length..];
        int from = typed.LastIndexOf(' ') + 1; string word = typed[from..]; if (word.Length < 2) return "";
        foreach (string n in all)
            for (int at = n.IndexOf(word, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = at + 1 < n.Length ? n.IndexOf(word, at + 1, StringComparison.CurrentCultureIgnoreCase) : -1)
            {
                if (at > 0 && char.IsLetterOrDigit(n[at - 1])) continue;
                int end = at + word.Length; while (end < n.Length && (char.IsLetterOrDigit(n[end]) || n[end] is '-' or '\'' or '\u2019')) end++;
                if (end > at + word.Length) return n[(at + word.Length)..end];
            }
        return "";
    }
}
