using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace Correspo.Shell;

public abstract class RowItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public abstract string Spoken { get; }
    public int Position { get; set; }
    public int SetSize { get; set; }
    protected void Refresh() => PropertyChanged?.Invoke(this, new(null));
}

/// <summary>How message rows are drawn in one list. The sizes follow Compact here and not the shell's own density, because the preferences show a sample of a choice that isn't applied yet.</summary>
public sealed record RowLook(bool Compact, bool InSubject, SearchWords Sought)
{
    /// <summary>The accounts by the ids their rows carry, where one list holds mail of several. Null where all of it is from one.</summary>
    internal IReadOnlyDictionary<string, AccountFace>? Owners { get; init; }
    public double Height => Compact ? 52 : 92;
    /// <summary>The circle with the sender's initials.</summary>
    public double Face => Compact ? 28 : 36;
    /// <summary>From the row's edge to the circle. The unread switch lies here.</summary>
    public double Lead => LeadOf(Compact);
    public double Gap => Compact ? Space.X2 : Space.X3;
    /// <summary>Where the text starts, and with it the line between two rows.</summary>
    public double Text => Lead + Face + Gap;
    /// <summary>Above and below the text, as Metric.RowPad.</summary>
    public double Pad => Compact ? Space.X2 : Space.X3;
    /// <summary>The heights of the first two lines. The third takes what is left. Three even lines with air between them are what makes a row easy to read.</summary>
    public double One => Compact ? 19 : 23;
    public double Two => Compact ? 18 : 23;
    /// <summary>The text sizes of the name, the subject and the preview.</summary>
    public (double Name, double Subject, double Preview) Sizes => Compact ? (Type.Body, Type.Secondary, Type.Caption) : (15, Type.Body, Type.Secondary);
    /// <summary>From the row's last text to its edge. With the row's own outline this is the 12 px of the grid.</summary>
    public const double End = Space.X3 - 1;
    static double LeadOf(bool compact) => compact ? 13 : 15;
    /// <summary>What a heading takes above the row it stands over. The first one has the air of the list's own head above it already.</summary>
    public double Heading(bool first) => Compact ? first ? 24 : 28 : first ? 30 : 36;
    /// <summary>From the edge of a list to the circles in it, so a heading above the list can start in line with them.</summary>
    public static double Edge => ((Thickness)Application.Current.Resources["RowInset"]).Left + 1 + LeadOf(Metric.Compact);
}

/// <summary>The name of a part of a list, over the first row of that part.</summary>
/// <param name="First">It stands at the very top of the list.</param>
public sealed record RowHead(string Text, bool First);
public sealed class MessageItem(MessageRow row, DateTimeOffset now) : RowItem
{
    public RowHead? Head { get; set { if (field == value) return; field = value; Refresh(); } }
    public MessageRow Row { get; private set; } = row;
    public MessageHeader Header => Row.Header;
    public MessageKey Key => Row.Key;
    public DateTimeOffset Now { get; private set; } = now;
    public string Who => People(Header);
    public string Subject => SubjectText.Display(Header.Subject) is { Length: > 0 } s ? s : "(No subject)";
    public string Preview => Row.Snippet ?? PreviewText.Own(Header.Preview);

    /// <summary>What the row says about the user's own unsent message.</summary>
    public string Stage { get; set { if (field == value) return; field = value; Refresh(); } } = "Draft";

    public static string People(MessageHeader h)
    {
        if (!h.Outgoing && !h.Draft) return h.From.Display is { Length: > 0 } f ? f : "(Unknown sender)";
        var to = h.To.Count > 0 ? h.To : h.Cc;
        string names = to.Count == 0 ? "(no recipient)" : to[0].Display;
        return h.Draft ? names : "You → " + names;
    }
    public bool Update(MessageRow next, DateTimeOffset time)
    {
        // Of the clock, a row shows only which day it is read on: "Yesterday" was "14:05" the day before.
        bool changed = !Same(Row, next) || Day(Now) != Day(time);
        Row = next; Now = time;
        if (changed) Refresh();
        return changed;
    }
    /// <summary>The day a moment falls on here. A long list is brought up to date row by row with the same two moments, so the last two answers are kept.</summary>
    static DateTime Day(DateTimeOffset at)
    {
        if (at == lastDay.At) return lastDay.Day; if (at == dayBefore.At) return dayBefore.Day;
        dayBefore = lastDay; return (lastDay = (at, at.ToLocalTime().Date)).Day;
    }
    static (DateTimeOffset At, DateTime Day) lastDay = (DateTimeOffset.MinValue, default), dayBefore = (DateTimeOffset.MinValue, default);
    static bool Same(MessageRow a, MessageRow b) => a.Snippet == b.Snippet && a.Quoted == b.Quoted && a.SubjectId == b.SubjectId && (ReferenceEquals(a.Header, b.Header) ||
        a.Header.Stamp == b.Header.Stamp && a.Header.Unread == b.Header.Unread && a.Header.Flag == b.Header.Flag && a.Header.Preview == b.Header.Preview &&
        a.Header.Subject == b.Header.Subject && a.Header.Replied == b.Header.Replied && a.Header.Forwarded == b.Header.Forwarded &&
        a.Header.FolderId == b.Header.FolderId && a.Header.Date == b.Header.Date && a.Header.To.SequenceEqual(b.Header.To) &&
        a.Header.Categories.SequenceEqual(b.Header.Categories) && a.Header.AttachmentNames.SequenceEqual(b.Header.AttachmentNames));

    public override string Spoken
    {
        get
        {
            var h = Header;
            var parts = new List<string>(); if (Head != null) parts.Add(Head.Text);
            if (h.Draft) parts.Add(Stage); else if (h.Unread) parts.Add("Unread");
            if (h.Kind is ItemKind.MeetingRequest) parts.Add("Meeting request");
            if (h.Importance == Importance.High) parts.Add("High importance");
            if (h.Flag.State == FlagState.Flagged) parts.Add(h.Flag.Overdue(Now) ? "Flagged, overdue" : "Flagged"); else if (h.Flag.State == FlagState.Complete) parts.Add("Completed");
            parts.Add(Who); parts.Add(Subject);
            if (h.Replied) parts.Add("Replied"); if (h.Forwarded) parts.Add("Forwarded");
            if (h.AttachmentNames.Count > 0) parts.Add(Plural(h.AttachmentNames.Count, "attachment"));
            parts.Add(When.Long(h.Date));
            return string.Join(", ", parts);
        }
    }
}

/// <summary>A subject folder. Conversations that share one name have a row together, which opens to show them one by one under the names of their people.</summary>
/// <param name="parts">How many conversations the row holds. 0 for an ordinary subject folder.</param>
public sealed class SubjectItem(SubjectFolder folder, int parts = 0) : RowItem
{
    public SubjectFolder Folder { get; private set; } = folder;
    public int Parts { get; private set; } = parts;
    /// <summary>The row of several conversations. It opens and closes, and is no place itself.</summary>
    public bool Holds => Parts > 0;
    /// <summary>One of several conversations with the same name, shown under their row.</summary>
    public bool Within => !Holds && Folder.Shared.Length > 0;
    /// <summary>The name of the row at the end of the list that holds the subjects without recent mail.</summary>
    public const string Quiet = "quiet";
    /// <summary>That row itself.</summary>
    public bool Aside => Folder.Id == Quiet;
    /// <summary>One of the subjects in it.</summary>
    public bool Old { get; set { if (field == value) return; field = value; Refresh(); } }
    public static SubjectFolder Gather(IReadOnlyList<SubjectFolder> old) => new(Quiet, "No mail for 6 months", old.Sum(s => s.Count), old.Sum(s => s.Unread), old.Max(s => s.Latest), "", false, false, Quiet);
    public bool Open { get; set { if (field == value) return; field = value; Refresh(); } }
    public string Title => Within && Folder.Context.Length > 0 ? Folder.Context : Folder.Name;
    public void Update(SubjectFolder next, int parts = 0) { if (Folder == next && Parts == parts) return; Folder = next; Parts = parts; Refresh(); }
    public override string Spoken => Aside ? $"{Folder.Name}, {Plural(Parts, "subject")}, {(Open ? "open" : "closed")}{(Folder.Unread > 0 ? $", {Folder.Unread} unread" : "")}" : $"{Folder.Name}{(Within ? ", with " + Folder.Context : "")}{(Holds ? $", {Plural(Parts, "conversation")}, {(Open ? "open" : "closed")}" : "")}, {Plural(Folder.Count, "message")}{(Folder.Unread > 0 ? $", {Folder.Unread} unread" : "")}";

    /// <summary>The rows of the sidebar for these folders, which come in their order. A row that holds several takes the place of the first of them.</summary>
    /// <param name="busiest">The order is by how many messages there are, so what a row holds counts together.</param>
    public static List<(SubjectFolder Folder, IReadOnlyList<SubjectFolder> Parts)> Group(IReadOnlyList<SubjectFolder> folders, bool busiest)
    {
        var shared = folders.Where(f => f.Shared.Length > 0).GroupBy(f => f.Shared).ToDictionary(g => g.Key, g => (IReadOnlyList<SubjectFolder>)[.. g]); var rows = new List<(SubjectFolder, IReadOnlyList<SubjectFolder>)>(folders.Count);
        foreach (var f in folders)
        {
            if (f.Shared.Length == 0) { rows.Add((f, [])); continue; }
            var all = shared[f.Shared]; if (!ReferenceEquals(all[0], f)) continue;
            rows.Add((new("same:" + f.Shared, all.MaxBy(p => p.Latest)!.Name, all.Sum(p => p.Count), all.Sum(p => p.Unread), all.Max(p => p.Latest), "", true, all.Any(p => p.HasDraft), f.Shared), all));
        }
        return busiest ? [.. rows.OrderByDescending(r => r.Item1.Count)] : rows;
    }
}

/// <summary>Applies small changes in place so containers, focus and scroll survive a refresh. Large changes reset once.</summary>
public sealed class Rows<T> : ObservableCollection<T> where T : RowItem
{
    public void Replace(IReadOnlyList<T> next)
    {
        Items.Clear();
        foreach (var item in next) Items.Add(item);
        Number();
        OnPropertyChanged(new("Count")); OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
    public void Merge(IReadOnlyList<T> next)
    {
        if (Count == 0 || next.Count == 0 || Math.Abs(next.Count - Count) > 40) { if (!this.SequenceEqual(next)) Replace(next); return; }
        var keep = new HashSet<T>(next, ReferenceEqualityComparer.Instance);
        int edits = 0;
        for (int i = Count - 1; i >= 0; i--)
            if (!keep.Contains(this[i])) { if (++edits > 40) { Replace(next); return; } RemoveAt(i); }
        for (int i = 0; i < next.Count; i++)
        {
            if (i < Count && ReferenceEquals(this[i], next[i])) continue;
            if (++edits > 40) { Replace(next); return; }
            int at = -1;
            for (int k = i + 1; k < Count; k++) if (ReferenceEquals(this[k], next[i])) { at = k; break; }
            if (at >= 0) Move(at, i); else Insert(i, next[i]);
        }
        Number();
    }
    void Number() { for (int i = 0; i < Count; i++) { this[i].Position = i + 1; this[i].SetSize = Count; } }
}

/// <summary>A recycling, pixel-scrolled list box with Foldera's wheel feel.</summary>
public sealed class VirtualList : ListBox, System.Windows.Controls.Primitives.IContainItemStorage
{
    // ---- Where a row lies --------------------------------------------------------------------------------------------
    // The panel measures only what is on screen and guesses the rest from the average. With a heading over some rows that guess is wrong, and the list would jump. It keeps what it measured with its
    // list, so it is told here how high the rows it hasn't met are: there are only three kinds of them.

    /// <summary>The rows with a heading over them, by their place in the list.</summary>
    public IReadOnlyList<int> Parts { get; set; } = [];
    /// <summary>What the panel measured last: a plain row, the row under the first heading, and one under another heading.</summary>
    readonly object?[] sizes = new object?[3]; DependencyProperty? size; bool met;
    readonly Dictionary<(object, DependencyProperty), object> kept = [];
    static int Kind(MessageItem m) => m.Head == null ? 0 : m.Head.First ? 1 : 2;
    bool Asks(object item, DependencyProperty what) => item is MessageItem && (size ?? (what.Name == "ContainerSize" ? size = what : null)) == what;
    void System.Windows.Controls.Primitives.IContainItemStorage.StoreItemValue(object item, DependencyProperty what, object value) { if (Asks(item, what)) { int kind = Kind((MessageItem)item); sizes[kind] = value; met |= kind > 0; } else kept[(item, what)] = value; }
    object System.Windows.Controls.Primitives.IContainItemStorage.ReadItemValue(object item, DependencyProperty what)
    {
        if (!Asks(item, what)) return kept.GetValueOrDefault((item, what))!;
        int kind = Kind((MessageItem)item); if (sizes[kind] == null && kind > 0 && sizes[0] is Size plain) sizes[kind] = new Size(plain.Width, plain.Height + Sizes.Heading(kind == 1));
        return sizes[kind]!;
    }
    void System.Windows.Controls.Primitives.IContainItemStorage.ClearItemValue(object item, DependencyProperty what) => kept.Remove((item, what));
    void System.Windows.Controls.Primitives.IContainItemStorage.ClearValue(DependencyProperty what) { foreach (var k in kept.Keys.Where(k => k.Item2 == what).ToList()) kept.Remove(k); }
    void System.Windows.Controls.Primitives.IContainItemStorage.Clear() => kept.Clear();
    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e) { if (e.Action == NotifyCollectionChangedAction.Reset) { met = false; kept.Clear(); } base.OnItemsChanged(e); }
    RowLook Sizes => GetValue(MessageRowView.LookProperty) as RowLook ?? new(false, false, SearchWords.None);
    /// <summary>From one row to the next, where no heading stands between them.</summary>
    public double Pitch => sizes[0] is Size s ? s.Height : Sizes.Height + 4;
    /// <summary>What the heading over this row takes.</summary>
    public double HeadOf(int index) => !Parts.Contains(index) ? 0 : sizes[index == 0 ? 1 : 2] is Size s ? s.Height - Pitch : Sizes.Heading(index == 0);
    /// <summary>Where a row begins, its heading included.</summary>
    public double TopOf(int index) { double top = index * Pitch; foreach (int p in Parts) if (p < index) top += HeadOf(p); return top; }
    /// <summary>The row that lies there.</summary>
    public int IndexAt(double offset)
    {
        double top = 0; int from = 0;
        foreach (int p in Parts)
        {
            double begins = top + (p - from) * Pitch, ends = begins + HeadOf(p) + Pitch; if (offset < begins) break; if (offset < ends) return p;
            top = ends; from = p + 1;
        }
        return Math.Max(0, from + (int)((offset - top) / Pitch));
    }
    public Func<double> Speed { get; set; } = () => Wheel.Speed();
    public Func<bool> Smooth { get; set; } = () => Wheel.Smooth();
    public VirtualList(string template)
    {
        ItemTemplate = (DataTemplate)Application.Current.FindResource(template);
        // An email looks the same wherever a list shows one, the example in the settings included.
        ItemContainerStyle = (Style)Application.Current.FindResource(template == "MessageRow" ? "MessageItem" : "Item");
        Background = Brushes.Transparent; BorderThickness = new(0); Padding = new(0); FocusVisualStyle = null;
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        ScrollViewer.SetPanningMode(this, PanningMode.VerticalOnly);
        ScrollViewer.SetCanContentScroll(this, true);
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(.5));
        IsTextSearchEnabled = false;
        PreviewMouseWheel += (_, e) =>
        {
            if (Scroll is { } view && Wheel.Turn(view, e.Delta, Speed(), Smooth())) e.Handled = true;
        };
    }
    ScrollViewer? scroll;
    public ScrollViewer? Scroll => scroll ??= UI.Child<ScrollViewer>(this);
    public double Offset => Scroll?.VerticalOffset ?? 0;
    public void ScrollTo(double offset)
    {
        UpdateLayout();
        // The panel takes all rows for equally high until it has met one that isn't. So it meets the first heading before it goes any further.
        if (offset > 0 && !met && Parts.Count > 0) { Scroll?.ScrollToVerticalOffset(0); UpdateLayout(); }
        Scroll?.ScrollToVerticalOffset(offset);
    }
    /// <summary>Puts a row at the top of the list. Where it lies is asked only once everything that has changed is laid out, otherwise the list would stop beside it.</summary>
    /// <param name="into">How far below the beginning of the row.</param>
    public void ScrollToRow(int index, double into = 0)
    {
        UpdateLayout();
        if (index > 0 && !met && Parts.Count > 0) { Scroll?.ScrollToVerticalOffset(0); UpdateLayout(); }
        ScrollTo(TopOf(index) + into);
    }
    /// <summary>Between large and compact rows all of them change at once, the ones that aren't on screen as well.</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.Property == MessageRowView.LookProperty && e.OldValue is RowLook old && e.NewValue is RowLook look && old.Compact != look.Compact)
            for (int kind = 0; kind < sizes.Length; kind++) if (sizes[kind] is Size s) sizes[kind] = new Size(s.Width, look.Height + 4 + (kind == 0 ? 0 : look.Heading(kind == 1)));
        base.OnPropertyChanged(e);
    }
    public void SelectMany(IEnumerable<object> items) => SetSelectedItems(items);
    public void FocusRow(object item)
    {
        UpdateLayout();
        if (ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row) row.Focus(); else Focus();
    }
    protected override void OnItemsSourceChanged(System.Collections.IEnumerable oldValue, System.Collections.IEnumerable newValue) { scroll = null; base.OnItemsSourceChanged(oldValue, newValue); }
}

/// <summary>The name of a part of the list on the thin line that begins it. It belongs to the row under it but not to what is chosen or pressed there. Rows without one make nothing for it.</summary>
public sealed class RowHeading : DockPanel
{
    TextBlock? word; Border? line; MessageItem? item;
    public RowHeading()
    {
        IsHitTestVisible = false; Visibility = Visibility.Collapsed;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MessageItem old) PropertyChangedEventManager.RemoveHandler(old, Changed, "");
            item = e.NewValue as MessageItem; if (item != null) PropertyChangedEventManager.AddHandler(item, Changed, "");
            Fill();
        };
    }
    void Changed(object? sender, PropertyChangedEventArgs e) => Fill();
    internal void Fill()
    {
        if (item?.Head is not { } head || GetValue(MessageRowView.LookProperty) is not RowLook look) { if (Visibility != Visibility.Collapsed) { Visibility = Visibility.Collapsed; this.Remeasure(); } return; }
        if (word == null)
        {
            word = LabelText("", "Sub", Type.Secondary); word.VerticalAlignment = VerticalAlignment.Center; word.Margin = new(0, 0, Space.X3, 0); AutomationProperties.SetHeadingLevel(word, AutomationHeadingLevel.Level2);
            line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true }.Tint("PartLine"); this.DockIn(word); this.DockIn(line);
        }
        // From the left edge of the circles to the right edge of the times. The row's inset and its outline come before both.
        double inset = ((Thickness)Application.Current.Resources["RowInset"]).Left + 1;
        word.Text = head.Text; Margin = new(inset + look.Lead, 0, inset + RowLook.End, 0); if (Height == look.Heading(head.First) && Visibility == Visibility.Visible) return;
        Height = look.Heading(head.First); Visibility = Visibility.Visible; this.Remeasure();
    }
}

static class RowSize
{
    /// <summary>
    /// Has everything from a part of a row up to its container measured again, in one go. Windows would measure the part alone at first and its container only afterwards. In between the list notes the container's old height,
    /// and keeps it for every row of that kind when the container is given to another row before its turn comes.
    /// </summary>
    public static void Remeasure(this UIElement part)
    {
        for (DependencyObject? at = part; at != null; at = VisualTreeHelper.GetParent(at)) { (at as UIElement)?.InvalidateMeasure(); if (at is ListBoxItem) return; }
    }
}

/// <summary>The ground of a chosen row, which each list says for itself.</summary>
public static class RowShade
{
    public static readonly DependencyProperty ChosenProperty = DependencyProperty.RegisterAttached("Chosen", typeof(Brush), typeof(RowShade));
    public static Brush? GetChosen(DependencyObject o) => (Brush?)o.GetValue(ChosenProperty);
    public static void SetChosen(DependencyObject o, Brush? shade) => o.SetValue(ChosenProperty, shade);
    /// <summary>The shade of a row under the pointer.</summary>
    public static readonly DependencyProperty OverProperty = DependencyProperty.RegisterAttached("Over", typeof(Brush), typeof(RowShade));
    public static Brush? GetOver(DependencyObject o) => (Brush?)o.GetValue(OverProperty);
    public static void SetOver(DependencyObject o, Brush? shade) => o.SetValue(OverProperty, shade);
}

public enum RowCommand { ToggleFlag, Delete, OpenDraft, ToggleRead }
public sealed class RowCommandArgs(RoutedEvent e, object source, RowCommand command, MessageItem item) : RoutedEventArgs(e, source)
{
    public RowCommand Command { get; } = command;
    public MessageItem Item { get; } = item;
}

/// <summary>The circle that stands for a person: their initials on a soft tint that is always the same for one address.</summary>
public static class Faces
{
    static readonly string[] hues = ["#3B7DD8", "#2A9D8F", "#4F9A3F", "#C7911B", "#D9663B", "#C2577E", "#8A5CC7", "#6B7FA3"];
    // A see-through hue is pale on a light page and deep on a dark one, so the text colour reads on it in both.
    static readonly Brush[] light = Soft(.20), dark = Soft(.34);
    static Brush[] Soft(double strength) => hues.Select(h => { var c = ColorOf(h).Color; var b = new SolidColorBrush(Color.FromArgb((byte)(255 * strength), c.R, c.G, c.B)); b.Freeze(); return (Brush)b; }).ToArray();
    public static Brush Tint(string address)
    {
        uint hash = 2166136261; foreach (char c in address) hash = (hash ^ char.ToLowerInvariant(c)) * 16777619;
        return (Palette.IsDark ? dark : light)[hash % hues.Length];
    }
    /// <summary>Who a row is about: the sender, or the first recipient of mail the user wrote.</summary>
    public static MailAddress? Of(MessageHeader h) => !h.Outgoing && !h.Draft ? h.From : h.To.Count > 0 ? h.To[0] : h.Cc.Count > 0 ? h.Cc[0] : null;

    /// <summary>The address a circle shows now. A picture that arrives later is only for the circle that still shows its person.</summary>
    static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached("Shown", typeof(string), typeof(Faces));
    /// <summary>
    /// Puts a person into a circle: their picture when the mailbox has one, and their initials on their tint when it has none or while it is on its way.
    /// The initials keep their text under a picture, so the circle is still named for a screen reader and for a check.
    /// </summary>
    public static void Show(Border face, TextBlock initials, Workspace? work, string account, MailAddress? person)
    {
        string address = person?.Address ?? ""; face.SetValue(ShownProperty, address);
        Brush? picture = null;
        // Only a person who hasn't been asked about, or whose answer is on its way, needs to hear of it later.
        if (work != null && address.Length > 0 && Portraits.For(work) is var portraits && !portraits.Settled(address, out picture)) Await(portraits, face, initials, account, address);
        Paint(face, initials, address, picture);
    }
    // Apart from Show, so a row that is filled while it scrolls past makes nothing new for a person whose answer is known.
    static void Await(Portraits portraits, Border face, TextBlock initials, string account, string address) =>
        portraits.Ask(account, address, arrived => { if ((string)face.GetValue(ShownProperty) == address) Paint(face, initials, address, arrived); });
    /// <summary>What a circle without a picture is filled with instead of its person's tint.</summary>
    static readonly DependencyProperty InsteadProperty = DependencyProperty.RegisterAttached("Instead", typeof(Brush), typeof(Faces));
    /// <summary>A tint would sink into a row that is filled with the accent. There the circle is black or white, whichever stands out, and the initials have the colour of the row. A picture stays as it is.</summary>
    public static void Contrast(Border face, Brush? ground, Brush? letters)
    {
        face.SetValue(InsteadProperty, ground); if (letters != null) face.Resources["Ink"] = letters; else face.Resources.Remove("Ink");
        if (face.Background is not ImageBrush && face.GetValue(ShownProperty) is string address) face.Background = ground ?? Tint(address);
    }
    static void Paint(Border face, TextBlock initials, string address, Brush? picture)
    {
        face.Background = picture ?? (Brush?)face.GetValue(InsteadProperty) ?? Tint(address);
        var show = picture != null ? Visibility.Hidden : Visibility.Visible; if (initials.Visibility != show) initials.Visibility = show;
    }
}

/// <summary>
/// The pictures the people of one mailbox show beside their mail. A picture is asked for once, read and made small away from the window,
/// and kept. What comes from the mailbox is not trusted to be a picture: it may be too large or no image at all, and then the person has none.
/// </summary>
public sealed class Portraits
{
    /// <summary>Twice the largest circle that shows one, so a picture stays sharp on a dense screen and at large text.</summary>
    const int Side = 96;
    const int MostBytes = 512 * 1024, MostSide = 4096, MostKept = 400;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, Portraits> all = [];
    readonly Workspace work;
    /// <summary>Null for somebody who has no picture, or whose picture hasn't arrived yet.</summary>
    readonly Dictionary<string, Brush?> known = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Action<Brush>>> waiting = new(StringComparer.OrdinalIgnoreCase);
    Portraits(Workspace work) => this.work = work;
    /// <summary>The pictures of one mailbox. They are let go with it.</summary>
    public static Portraits For(Workspace work) => all.GetValue(work, static w => new(w));

    /// <summary>True when it is known whether this person has a picture, and then which.</summary>
    public bool Settled(string address, out Brush? picture) => known.TryGetValue(address, out picture) && (picture != null || !waiting.ContainsKey(address));
    /// <summary>Asks the mailbox once. <paramref name="arrived"/> is called if the person turns out to have a picture, and never otherwise.</summary>
    public void Ask(string account, string address, Action<Brush> arrived)
    {
        if (waiting.TryGetValue(address, out var others)) { others.Add(arrived); return; }
        // Pictures are an extra. A mailbox with very many correspondents keeps those it met first and shows initials for the rest.
        if (known.ContainsKey(address) || work.Provider is not IDirectory directory || account.Length == 0 || known.Count >= MostKept) return;
        known[address] = null; waiting[address] = [arrived];
        _ = LoadAsync(directory, account, address);
    }
    async Task LoadAsync(IDirectory directory, string account, string address)
    {
        Brush? picture = null;
        try { picture = await Task.Run(async () => Read(await directory.PictureAsync(account, address, work.Life).ConfigureAwait(false))); }
        // No connection, no such person, a mailbox that is closing: all of them mean no picture, and the initials stay.
        catch (Exception) { }
        if (!waiting.Remove(address, out var callers) || picture == null) return;
        known[address] = picture;
        foreach (var call in callers) call(picture);
    }
    /// <summary>Runs away from the window. The brush is frozen, so the window may use it.</summary>
    static Brush? Read(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 and <= MostBytes }) return null;
        try
        {
            using var stream = new MemoryStream(bytes, false);
            // The size is read before anything is drawn, so a picture that claims to be enormous is never opened.
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int wide = frame.PixelWidth, high = frame.PixelHeight;
            if (wide < 1 || high < 1 || wide > MostSide || high > MostSide) return null;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // The shorter side fills the circle. The rest of a picture that isn't square lies outside it.
            if (wide <= high) image.DecodePixelWidth = Math.Min(wide, Side); else image.DecodePixelHeight = Math.Min(high, Side);
            image.StreamSource = stream;
            image.EndInit(); image.Freeze();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            brush.Freeze();
            return brush;
        }
        catch (Exception) { return null; }
    }
#if CHECKS
    /// <summary>For a check that hands over bytes of its own, to see what becomes of them.</summary>
    internal static Brush? Try(byte[]? bytes) => Read(bytes);
    internal bool Has(string address) => known.GetValueOrDefault(address) != null;
#endif
}

/// <summary>One flat message row. Every element has a fixed place, so state changes never move the text beside them.</summary>
public sealed class MessageRowView : Grid
{
    public static readonly DependencyProperty LookProperty = DependencyProperty.RegisterAttached("Look", typeof(RowLook), typeof(MessageRowView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (d, _) => { if (d is MessageRowView row) row.Fill(); else if (d is RowHeading head) head.Fill(); }));
    public static readonly RoutedEvent CommandEvent = EventManager.RegisterRoutedEvent("RowCommand", RoutingStrategy.Bubble, typeof(EventHandler<RowCommandArgs>), typeof(MessageRowView));
    /// <summary>The row a list item shows, so that a row can ask its neighbour.</summary>
    static readonly DependencyProperty ViewProperty = DependencyProperty.RegisterAttached("View", typeof(MessageRowView), typeof(MessageRowView));
    /// <summary>The unread switch is this wide, however thin the bar in it.</summary>
    public const double SwitchWidth = 16;
    const double Faint = .35, Soft = .6;

    readonly Border tint = new() { IsHitTestVisible = false, Opacity = 0 }, rule = new() { Height = 1, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Opacity = 0 },
        bar = new() { Width = 3, CornerRadius = new(1.5), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0 }, face = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    readonly Button flip;
    readonly Border owner = new() { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed }; internal Border OwnerMark => owner;
    readonly TextBlock initials = LabelText("", "Ink", Type.Secondary, true), who = LabelText(""), time = LabelText("", "Sub", Type.Caption), subject = LabelText("", "Ink", Type.Secondary), preview = LabelText("", "Sub", Type.Caption);
    readonly TextBlock stage = LabelText("", "Problem", Type.Caption), due = LabelText("", "Sub", Type.Caption), meeting = Sign(Icons.Calendar, "Accent", "Meeting"), high = Sign(Icons.Important, "Problem", "High importance"),
        low = Sign(Icons.SortDown, "Accent", "Low importance"), files = Sign(Icons.Attach, "Sub"), done = Sign(Icons.Tick, "ArchiveGreen", "Completed"); readonly FlagSign flag = new(FlagShape.Filled, Type.Caption + 3) { Margin = new(Space.X2, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly FrameworkElement replied = Sign(MailIcons.Reply(Type.Caption), "Replied"), forwarded = Sign(MailIcons.Forward(Type.Caption), "Forwarded");
    readonly Border[] dots = [Dot(), Dot(), Dot()];
    readonly StackPanel marks = Line(), moment = Line();
    /// <summary>The dot beside the time of an unread email.</summary>
    readonly Border news = new() { Width = 7, Height = 7, CornerRadius = new(3.5), Margin = new(0, 1, Space.X2, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    readonly Grid text = new(), first = new();
    readonly DockPanel second = new(), third = new();
    StackPanel? actions; Button? flagAction, deleteAction;
    MessageItem? item; RowLook? shaped; ListBoxItem? host; ListBox? box; Desk? desk;
    bool over, onSwitch, flagged, late, resting; string tinted = "FlagTint";

    /// <summary>A virtualising list remembers its widest row and lays every row out that wide. Asking for no width makes rows follow the list.</summary>
    protected override Size MeasureOverride(Size available) => new(0, base.MeasureOverride(available).Height);
    public MessageRowView()
    {
        // The whole row takes the pointer, not only the text in it.
        Background = Brushes.Transparent;
        SetResourceReference(OpenReadyProperty, "OpenReady"); tint.Tint(tinted); tint.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); rule.Tint("Line"); bar.Tint("AccentMark");
        // The system's own button style centres a button. This one is as high as its row.
        flip = new Button { Template = plain, Content = bar, Width = SwitchWidth, MinWidth = 0, MinHeight = 0, Padding = new(0), Margin = new(0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Focusable = false, Cursor = Cursors.Hand }.Id("Row.Unread");
        flip.Click += (_, _) => Raise(RowCommand.ToggleRead);
        flip.MouseEnter += (_, _) => { onSwitch = true; Hint(); }; flip.MouseLeave += (_, _) => { onSwitch = false; Hint(); };
        ToolTipService.SetShowOnDisabled(flip, true);
        initials.HorizontalAlignment = HorizontalAlignment.Center; face.Child = initials;

        // Three lines. The time ends the middle one, so it stands halfway up the row, and what the pointer brings has the end of the first line to itself.
        text.ColumnDefinitions.Add(new()); text.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        for (int i = 0; i < 3; i++) text.RowDefinitions.Add(new());
        news.Tint("Accent"); moment.Margin = new(Space.X3, 0, 0, 0); moment.VerticalAlignment = VerticalAlignment.Center; moment.Children.Add(news); moment.Children.Add(time);
        // A name and a subject are what a row is found by, so they are always strong. The colour of the name says how things stand.
        who.FontWeight = FontWeights.SemiBold;
        stage.Margin = due.Margin = new(Space.X2, 0, 0, 0); DockPanel.SetDock(marks, Dock.Right);
        foreach (var mark in new FrameworkElement[] { stage, dots[0], dots[1], dots[2], meeting, replied, forwarded, high, low, files, due, flag, done }) marks.Children.Add(mark);
        first.Children.Add(who); second.Children.Add(subject); third.Children.Add(preview);
        text.Children.Add(first); text.Children.Add(second.At(1)); text.Children.Add(third.At(2, 0, 2)); text.Children.Add(moment.At(1, 1));
        // Inside a subject the message's own words run over both lines, so they are divided again when the list gets wider or narrower.
        // Only the width of the whole row is asked, which the list decides. The width of a line can depend on the words in it, and a row that follows its own words never comes to rest.
        SizeChanged += (_, e) => { if (!e.WidthChanged || item == null || shaped == null) return; double now = lastRoom = Room; if (now < Tight != slim || shaped is { InSubject: true, Compact: false } && Math.Abs(now - fitted) > .5) Fill(); };
        Children.Add(tint); Children.Add(rule); Children.Add(face); Children.Add(owner); Children.Add(text); Children.Add(flip);
        Loaded += (_, _) => Join();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MessageItem old) PropertyChangedEventManager.RemoveHandler(old, Changed, "");
            item = e.NewValue as MessageItem;
            if (item != null) PropertyChangedEventManager.AddHandler(item, Changed, "");
            Fill(); Later();
        };
    }
    /// <summary>What is written on an email that is filled with the accent. A new theme brings a new one, which is how a row hears of it.</summary>
    static readonly DependencyProperty OpenReadyProperty = DependencyProperty.Register("OpenReady", typeof(Brush), typeof(MessageRowView), new(null, (d, _) => ((MessageRowView)d).Dress(true)));
    static readonly (string Key, string Now)[] filled = [("Ink", "OpenInk"), ("Sub", "OpenSub"), ("Accent", "OpenInk"), ("AccentMark", "OpenInk"), ("Problem", "OpenInk"), ("ArchiveGreen", "OpenInk"), ("ReplyPurple", "OpenInk"), ("ForwardBlue", "OpenInk"), ("Flag", "OpenFlag")];
    bool dressed;
    /// <summary>An open email that is filled with the accent has everything on it in black or white, whichever reads there. The names of the colours stay, and only this row takes others for them.</summary>
    void Dress(bool again = false)
    {
        bool now = Palette.OpenFilled && host?.IsSelected == true; if (now == dressed && !(again && now)) return;
        dressed = now;
        foreach (var (key, use) in filled) if (now) Resources[key] = Application.Current.Resources[use]; else Resources.Remove(key);
        if (now) { var ink = Palette.Of("OpenInk"); foreach (var (key, strength) in new[] { ("HoverVeil", .16), ("PickVeil", .26), ("Hover", .16), ("Pick", .26) }) { var veil = new SolidColorBrush(Color.FromArgb((byte)(255 * strength), ink.R, ink.G, ink.B)); veil.Freeze(); Resources[key] = veil; } }
        else foreach (string key in new[] { "HoverVeil", "PickVeil", "Hover", "Pick" }) Resources.Remove(key);
        Faces.Contrast(face, now ? (Brush)Application.Current.Resources["OpenInk"] : null, now ? (Brush)Application.Current.Resources["AccentFill"] : null);
        Own();
    }
    /// <summary>The colour of the account, and black or white where it would be lost on the filled row. There the circle is black or white too, so a gap in the row's colour keeps the two apart.</summary>
    void Own()
    {
        if (item == null || shaped?.Owners?.GetValueOrDefault(item.Header.Key.Account) is not { } of) return;
        owner.Background = dressed && of.Brush is SolidColorBrush own && Palette.Ratio(own.Color, Palette.Of("AccentFill")) < 1.8 ? (Brush)Application.Current.Resources["OpenInk"] : of.Brush;
        double mark = shaped.Compact ? 8 : 10, gap = dressed ? 2 : 0; owner.Width = owner.Height = mark + 2 * gap; owner.CornerRadius = new(mark * .32 + gap); owner.BorderThickness = new(gap); owner.BorderBrush = dressed ? (Brush)Application.Current.Resources["AccentFill"] : null;
        owner.Margin = new(shaped.Lead + shaped.Face - mark + 1 - gap, shaped.Compact ? shaped.Face - mark + 2 : shaped.Pad + 1 + shaped.Face - mark + 1 - gap, 0, 0);
    }
    /// <summary>Set by the shell when the connected mailbox can't be changed.</summary>
    public static bool ReadOnly { get; set; }
    void Changed(object? sender, PropertyChangedEventArgs e) => Fill();
    void Raise(RowCommand command) { if (item != null) RaiseEvent(new RowCommandArgs(CommandEvent, this, command, item)); }

    static readonly ControlTemplate plain = Plain();
    /// <summary>A button that is nothing but its content: the unread bar is the whole look of its switch.</summary>
    static ControlTemplate Plain()
    {
        var area = new FrameworkElementFactory(typeof(Border)); area.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        area.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = area }; template.Seal();
        return template;
    }
    static TextBlock Sign(string glyph, string colour, string? hint = null) { var s = Symbol(glyph, colour, Type.Caption); s.Margin = new(Space.X2, 0, 0, 0); s.ToolTip = hint; s.Visibility = Visibility.Collapsed; return s; }
    static FrameworkElement Sign(FrameworkElement icon, string hint) { icon.Margin = new(Space.X2, 0, 0, 0); icon.ToolTip = hint; icon.Visibility = Visibility.Collapsed; return icon; }
    static Border Dot() => new() { Width = Space.X2, Height = Space.X2, CornerRadius = new(Space.X1), Margin = new(Space.X1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    /// <summary>Setting a colour by name again and again would look the name up each time a row scrolls into view.</summary>
    static void Colour(TextBlock block, string key) { if (ReferenceEquals(block.Tag, key)) return; block.Tag = key; block.SetResourceReference(TextBlock.ForegroundProperty, key); }

    // ---- State that comes from the list: selection, the pointer, the row above ---------------------------------------

    /// <summary>Finds the list item this row lies in. A recycled item keeps its row, so this happens once.</summary>
    void Join()
    {
        desk ??= (Window.GetWindow(this) as FrameWindow)?.Desk;
        if (Ancestor<ListBoxItem>(this) is { } now && !ReferenceEquals(now, host))
        {
            host = now; host.SetValue(ViewProperty, this);
            host.Selected += (_, _) => Rest(); host.Unselected += (_, _) => Rest();
            host.MouseEnter += (_, _) => { over = true; Guard(); Rest(); }; host.MouseLeave += (_, _) => { over = false; Rest(); };
            box = ItemsControl.ItemsControlFromItemContainer(host) as ListBox;
            // Rows that arrive or leave change which row lies above which. The list makes new rows each time it is filled again and lives
            // much longer than they do, so it only knows them loosely: a row it has let go is gone, and is not told about the lists that follow.
            if (box != null) WeakEventManager<ItemContainerGenerator, System.Windows.Controls.Primitives.ItemsChangedEventArgs>.AddHandler(box.ItemContainerGenerator, nameof(ItemContainerGenerator.ItemsChanged), Around);
        }
        Fill();
    }
    void Around(object? sender, System.Windows.Controls.Primitives.ItemsChangedEventArgs e) { if (IsLoaded) Later(); }
    /// <summary>Once the list has settled, for what a neighbour could not say yet.</summary>
    void Later()
    {
        if (resting) return;
        resting = true; Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { resting = false; Rest(false); });
    }
    /// <summary>The line above the row, the flag's tint and the quick actions depend on the pointer and the selection. Nothing moves here: at most a long name ends sooner.</summary>
    void Rest(bool tell = true)
    {
        bool busy = over || host?.IsSelected == true; Dress();
        // A flagged email stays yellow whatever is done with it: a step greyer under the pointer, and another when it is chosen. Only a row that is filled with the accent has no room for a second colour, and there the flag itself says it.
        tint.Opacity = flagged && !dressed ? 1 : 0; string yellow = host?.IsSelected == true ? "FlagOpen" : over ? "FlagOver" : "FlagTint"; if (yellow != tinted) tint.Tint(tinted = yellow);
        // The name is red when a follow-up is overdue, in the accent while the email is unread or chosen, and black otherwise.
        Colour(who, late ? "Problem" : item?.Header is { Unread: true, Draft: false } || host?.IsSelected == true ? "Accent" : "Ink");
        int at = host != null && box != null ? box.ItemContainerGenerator.IndexFromContainer(host) : -1;
        // A tinted row is set apart by its tint. A line along its edge would only fray it.
        rule.Opacity = at <= 0 || busy || flagged || item?.Head != null || Busy(box!.ItemContainerGenerator.ContainerFromIndex(at - 1)) ? 0 : Soft;
        if (tell && at >= 0 && box!.ItemContainerGenerator.ContainerFromIndex(at + 1) is ListBoxItem next) (next.GetValue(ViewProperty) as MessageRowView)?.Rest(false);
        Act(over);
    }
    static bool Busy(DependencyObject? row) => row is ListBoxItem i && (i.IsSelected || i.GetValue(ViewProperty) is MessageRowView { } v && (v.over || v.flagged));
    void Hint() => bar.Opacity = item?.Header.Unread == true ? 1 : onSwitch && flip.IsEnabled ? Faint : 0;
    /// <summary>In a mailbox that can't be changed the switch stays in its place and says why. That can change while the row is on screen, so the pointer asks again.</summary>
    void Guard()
    {
        if (item is not { Header: var h }) return;
        string? locked = h.Key.Account.Length == 0 || h.Draft ? null : desk?.Obstacle(Capability.ChangeState); string hint = h.Unread ? "Mark as read" : "Mark as unread";
        flip.IsEnabled = locked == null; flip.ToolTip = locked ?? hint; flip.Named(hint);
        Hint();
    }

    /// <summary>Flag and Delete stand above the time while the pointer is on the row. They are made when a row first needs them.
    /// Read or unread is switched at the row's other end, by its bar.</summary>
    void Act(bool show)
    {
        show &= item is { Key.Account.Length: > 0 };
        if (!show) { if (actions != null) actions.Visibility = Visibility.Hidden; Give(0); return; }
        if (actions == null)
        {
            Button Make(string id, RowCommand command) { var b = (command == RowCommand.ToggleFlag ? IconButton("", FlagOf(FlagShape.Plain), () => Raise(command)) : IconButton("", Icons.Delete, () => Raise(command))).Id(id); b.Focusable = false; ToolTipService.SetShowOnDisabled(b, true); return b; }
            actions = Line(flagAction = Make("Row.Flag", RowCommand.ToggleFlag), deleteAction = Make("Row.Delete", RowCommand.Delete).Red());
            actions.HorizontalAlignment = HorizontalAlignment.Right; actions.VerticalAlignment = VerticalAlignment.Top;
            Children.Add(actions);
        }
        var h = item!.Header;
        // A draft has no flag. It can only be thrown away.
        flagAction!.Show(!h.Draft); Place(h.Draft ? 1 : 2);
        Set(flagAction!, flagged ? MailCommand.ClearFlag : MailCommand.ToggleFlag, flagged ? "Remove flag" : "Flag"); ((FlagSign)flagAction!.Content).Shape = flagged ? FlagShape.Filled : FlagShape.Plain;
        Set(deleteAction!, MailCommand.Delete, h.Draft ? "Discard draft" : "Delete");
        actions.Visibility = Visibility.Visible;
    }
    void Set(Button b, MailCommand command, string hint)
    {
        // In a mailbox that can't be changed the action stays in its place and says why, like every other command.
        string? why = desk == null ? null : Commands.Obstacle(desk, command, [item!.Row]);
        b.IsEnabled = why == null; b.ToolTip = why ?? hint; b.Named(hint);
    }
    /// <summary>The actions are on the first line, and the glyph of the last one ends where the time below it ends. A compact row has no line to spare,
    /// so there they stand before the time, in the middle of the row like it.</summary>
    void Place(int count)
    {
        if (shaped is not { } look) return;
        double button = (double)Application.Current.Resources["IconButtonSize"], air = (button - Metric.Glyph) / 2;
        actions!.Margin = look.Compact ? new(0, (look.Height - button) / 2 - 1, RowLook.End + moment.ActualWidth + moment.Margin.Left - air, 0) : new(0, look.Pad + (look.One - button) / 2 - 2, RowLook.End - air, 0);
        Give(count * button - air);
    }
    /// <summary>The room the actions take from the words beside them.</summary>
    void Give(double room)
    {
        if (first.Margin.Right == room) return;
        first.Margin = new(0, 0, room, 0); second.Margin = new(0, 0, shaped?.Compact == true ? room : 0, 0);
    }

    // ---- What the row says ---------------------------------------------------------------------------------------------

    /// <summary>Sizes change only when the look does, not each time a row takes another message.</summary>
    void Shape(RowLook look)
    {
        shaped = look; Height = look.Height; this.Remeasure();
        double size = look.Compact ? Type.Caption : Type.Secondary;
        // The switch reaches past the row's own edge, so the very edge of the list is part of it.
        flip.Margin = new(look.Lead - SwitchWidth, 0, 0, 0); bar.Margin = new(0, look.Pad, 0, look.Pad);
        face.Width = face.Height = look.Face; face.CornerRadius = new(look.Face / 2); face.Margin = new(look.Lead, look.Compact ? 0 : look.Pad + 1, 0, 0); face.VerticalAlignment = look.Compact ? VerticalAlignment.Center : VerticalAlignment.Top;
        initials.FontSize = size; initials.FontFamily = Type.For(size);
        // The account's own colour, as a small square on the lower right of the circle.
        owner.VerticalAlignment = face.VerticalAlignment;
        text.Margin = new(look.Text, look.Pad, RowLook.End, look.Pad - 1); text.RowDefinitions[0].Height = new(look.One); text.RowDefinitions[1].Height = new(look.Two);
        (who.FontSize, subject.FontSize, preview.FontSize) = look.Sizes; foreach (var line in new[] { who, subject, preview }) line.FontFamily = Type.For(line.FontSize);
        // The line lies in the middle of the gap between two rows, which is outside both.
        rule.Margin = new(look.Text, -2, RowLook.End, 0);
        // The time stands in the middle of the row: at the end of the second of three lines, or beside both of a compact row's two.
        Grid.SetColumnSpan(first, look.Compact ? 1 : 2); Grid.SetRow(moment, look.Compact ? 0 : 1); Grid.SetRowSpan(moment, look.Compact ? 2 : 1); Give(0);
        // Compact rows have two lines, and the marks move up beside the subject.
        text.RowDefinitions[2].Height = look.Compact ? new(0) : new(1, GridUnitType.Star);
        var last = look.Compact ? second : third; third.Show(!look.Compact);
        if (!ReferenceEquals(marks.Parent, last)) { (marks.Parent as Panel)?.Children.Remove(marks); last.Children.Insert(0, marks); }
    }
    void Fill()
    {
        if (item == null || GetValue(LookProperty) is not RowLook look) return;
        if (!ReferenceEquals(look, shaped)) Shape(look);
        double room = ActualWidth > 0 ? Room : lastRoom; slim = room > 0 && room < Tight;
        var h = item.Header; bool sample = h.Key.Account.Length == 0;
        subject.FontWeight = look.InSubject ? FontWeights.Normal : FontWeights.SemiBold; time.FontWeight = h.Unread ? FontWeights.SemiBold : FontWeights.Normal; news.Show(h.Unread && !h.Draft);
        who.Bidi(item.Who);
        time.Text = slim ? When.Brief(h.Date, item.Now) : When.Short(h.Date, item.Now); time.ToolTip = When.Long(h.Date);
        late = h.Flag.Overdue(item.Now); flagged = h.Flag.State == FlagState.Flagged;
        Colour(time, late ? "Problem" : h.Unread ? "Accent" : "Sub");

        var person = Faces.Of(h);
        initials.Text = ReaderView.Initials(person?.Display ?? ""); face.ToolTip = person?.ToString();
        // A sample row in the preferences belongs to no mailbox, so nobody in it has a picture.
        Faces.Show(face, initials, sample || desk is not { Connected: true } ? null : desk.Work, h.Key.Account, person);

        owner.Show(look.Owners?.GetValueOrDefault(h.Key.Account) is not null);
        if (look.Owners?.GetValueOrDefault(h.Key.Account) is { } of) { Own(); owner.ToolTip = of.Label; }
        // A draft on this computer has no read state. A sample row in the preferences has, but nothing to switch.
        flip.Visibility = h.Draft ? Visibility.Hidden : Visibility.Visible; flip.IsHitTestVisible = !sample;
        Guard();

        // Inside one subject the subject line would repeat on every row, so the message itself moves up.
        bool body = look.InSubject;
        string words = string.IsNullOrWhiteSpace(item.Preview) ? (h.AttachmentNames.Count > 0 ? string.Join(", ", h.AttachmentNames) : h.Draft ? "Nothing written yet" : "No preview") : item.Preview;
        Colour(subject, body && !h.Unread ? "Sub" : "Ink");
        // Found words are looked for in the whole text, so they are marked together where a line ends between them.
        bool names = string.IsNullOrWhiteSpace(item.Preview) || item.Row.Snippet is { } line && h.AttachmentNames.Contains(line); var found = look.Sought.In(words, names ? SearchPlace.File : SearchPlace.Text);
        if (body && look.Compact) { Mark(subject, words, found); Mark(preview, "", []); }
        else if (body)
        {
            // The first line takes the words it has room for, and the second goes on from there.
            // Words that are marked as found are drawn stronger, and so a little wider.
            int cut = Cut(words, Fits(words, (fitted = room) - Clock, look.Sought.Any));
            Mark(subject, words[..cut].TrimEnd(), found);
            int rest = cut; while (rest < words.Length && char.IsWhiteSpace(words[rest])) rest++;
            if (h.AttachmentNames.Count > 0 && cut >= words.Length) { string all = string.Join(", ", h.AttachmentNames); Mark(preview, all, look.Sought.In(all, SearchPlace.File)); }
            else Mark(preview, words[rest..], found, rest);
        }
        else { Mark(subject, item.Subject, look.Sought.In(item.Subject, SearchPlace.Subject)); Mark(preview, words, found); }

        stage.Show(h.Draft); if (h.Draft) { stage.Text = item.Stage; Colour(stage, item.Stage is "Draft" or "Not sent" ? "Problem" : "Accent"); }
        for (int i = 0; i < dots.Length; i++)
        {
            bool on = i < h.Categories.Count; dots[i].Show(on);
            if (on) { dots[i].Background = Category.Brush(h.Categories[i]); dots[i].ToolTip = h.Categories[i]; }
        }
        meeting.Show(h.Kind is ItemKind.MeetingRequest or ItemKind.MeetingResponse or ItemKind.MeetingCancelled);
        replied.Show(h.Replied); forwarded.Show(h.Forwarded); high.Show(h.Importance == Importance.High); low.Show(h.Importance == Importance.Low);
        files.Show(h.AttachmentNames.Count > 0); if (h.AttachmentNames.Count > 0) files.ToolTip = string.Join("\n", h.AttachmentNames.Take(12));
        // A flagged row says so three times over: its tint, the filled flag and the day it is due.
        flag.Show(flagged); due.Show(flagged && h.Flag.Due != null); done.Show(h.Flag.State == FlagState.Complete);
        Colour(due, late ? "Problem" : "Sub"); due.Text = flagged && h.Flag.Due is { } day ? Day(day, item.Now) : "";
        if (flagged) flag.ToolTip = h.Flag.Due is { } by ? $"Follow up by {by.ToLocalTime():dddd d MMMM}{(late ? ", overdue" : "")}" : "Flagged";
        Rest();
    }
    // Every row of a list is as wide as the others, so a row that hasn't been laid out yet takes the width the last one found.
    static double lastRoom;
    /// <summary>The width this row has for its lines.</summary>
    double Room => Math.Max(0, ActualWidth - text.Margin.Left - text.Margin.Right);
    /// <summary>What the time takes of its line. The font says it, so the words beside it can be divided before anything is laid out.</summary>
    double Clock { get { var letters = Letters.Of(time.FontFamily, time.FontWeight); double wide = moment.Margin.Left + 1 + (news.Visibility == Visibility.Visible ? news.Width + news.Margin.Right : 0); foreach (char c in time.Text) wide += letters.Wide(c) * time.FontSize; return wide; } }
    /// <summary>In a row this narrow words and a full time have no room beside each other. The time says only the day.</summary>
    const double Tight = 240;
    bool slim;
    /// <summary>The width the words were last divided for.</summary>
    double fitted;
    /// <summary>
    /// How many letters of the words the second line shows whole. The font says how wide each letter is, so the line is filled and never
    /// runs over: a line that ran over would lose its last words, while the third line went on after them.
    /// </summary>
    int Fits(string words, double width, bool strong)
    {
        if (width <= 0) return 46;
        var letters = Letters.Of(subject.FontFamily, strong ? FontWeights.SemiBold : FontWeights.Normal); double size = subject.FontSize, used = 1;
        for (int i = 0; i < words.Length; i++)
            if ((used += letters.Wide(words[i]) * size) > width) return i;
        return words.Length;
    }
    /// <summary>The widths a font gives its letters, in parts of the text size. Asked once for each letter, because a row asks again whenever it takes another message.</summary>
    sealed class Letters(GlyphTypeface? font)
    {
        static readonly Dictionary<(FontFamily, int), Letters> fonts = [];
        readonly Dictionary<char, double> widths = [];
        public static Letters Of(FontFamily family, FontWeight weight) => fonts.TryGetValue((family, weight.ToOpenTypeWeight()), out var have) ? have
            : fonts[(family, weight.ToOpenTypeWeight())] = new(new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var found) ? found : null);
        /// <summary>A letter this font doesn't hold is drawn by another one. It counts as a full square, which is on the safe side.</summary>
        public double Wide(char c) => widths.TryGetValue(c, out double wide) ? wide : widths[c] = font != null && font.CharacterToGlyphMap.TryGetValue(c, out ushort glyph) ? font.AdvanceWidths[glyph] : 1;
    }
    /// <summary>The day a follow-up is due, as briefly as the list's own times.</summary>
    static string Day(DateTimeOffset due, DateTimeOffset now)
    {
        var day = due.LocalDateTime.Date; int days = (day - now.LocalDateTime.Date).Days;
        return days switch { 0 => "Today", 1 => "Tomorrow", -1 => "Yesterday", > 1 and < 7 => day.ToString("ddd", CultureInfo.CurrentCulture), _ => day.ToString("d MMM", CultureInfo.CurrentCulture) };
    }
    static int Cut(string text, int at)
    {
        if (text.Length <= at) return text.Length;
        int space = text.LastIndexOf(' ', at);
        // A word longer than the line is divided where the line ends, but never inside one sign made of two.
        return space > 12 ? space : at > 0 && char.IsLowSurrogate(text[at]) ? at - 1 : at;
    }
    /// <param name="found">Where the found words stand in the whole text, of which this line begins at <paramref name="from"/>.</param>
    static void Mark(TextBlock block, string text, IReadOnlyList<(int Start, int End)> found, int from = 0)
    {
        var hits = found.Select(f => (Start: Math.Max(0, f.Start - from), End: Math.Min(text.Length, f.End - from))).Where(f => f.End > f.Start).ToArray();
        // A line that was marked from end to end is one piece as well, and has to lose its colour with the search.
        if (hits.Length > 0 || block.Inlines.Count > 1 || block.Inlines.FirstInline?.ReadLocalValue(TextElement.FontWeightProperty) is FontWeight) { block.Inlines.Clear(); block.Text = ""; }
        block.Bidi(text); if (hits.Length == 0) return;
        block.Inlines.Clear();
        int pos = 0;
        foreach (var (start, end) in hits)
        {
            if (start > pos) block.Inlines.Add(new Run(text[pos..start]));
            var run = new Run(text[start..end]) { FontWeight = FontWeights.SemiBold };
            run.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            block.Inlines.Add(run); pos = end;
        }
        if (pos < text.Length) block.Inlines.Add(new Run(text[pos..]));
    }
#if CHECKS
    /// <summary>What a check can't see from outside: the line above the row, the flag's tint, the unread bar and the time.</summary>
    internal Color Yellow => ((SolidColorBrush)tint.Background).Color;
    internal (bool Line, bool Tint, double Bar, bool Time) Seen => (rule.Opacity > 0, tint.Opacity > 0, bar.Opacity, moment.IsVisible);
    internal FrameworkElement Moment => moment;
    internal bool News => news.IsVisible;
    internal string NameColour => (string)who.Tag;
    internal TextBlock Who => who;
    internal double LineStart => rule.Margin.Left;
    internal FrameworkElement Bar => bar;
    internal Button Switch => flip;
    internal FrameworkElement Face => face;
    internal string Initials => initials.Text;
    internal double TextStart => text.Margin.Left;
#endif
}

/// <summary>Outlook's category names and colours. Unknown names get a stable colour of their own.</summary>
public static class Category
{
    public static readonly (string Name, string Color)[] Standard =
    [
        ("Red category", "#D6424B"), ("Orange category", "#E8872D"), ("Yellow category", "#D9B300"), ("Green category", "#3E9B4F"), ("Blue category", "#3B7DD8"), ("Purple category", "#8A5CC7")
    ];
    static readonly string[] others = ["#2A9D8F", "#C2577E", "#6B7FA3", "#A0713A", "#5E8C31", "#B0508E"];
    static readonly Dictionary<string, Brush> made = new(StringComparer.OrdinalIgnoreCase);
    public static Brush Brush(string name)
    {
        if (made.TryGetValue(name, out var have)) return have;
        var known = Standard.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).Color;
        uint hash = 2166136261; foreach (char c in name.ToLowerInvariant()) hash = (hash ^ c) * 16777619;
        var b = ColorOf(known ?? others[hash % others.Length]); b.Freeze(); return made[name] = b;
    }
}

public sealed class SubjectRowView : Grid
{
    /// <summary>Whether this is the subject whose emails are on show. Its folder has the accent then, as the icon of every place in this pane has.</summary>
    static readonly DependencyProperty HereProperty = DependencyProperty.Register("Here", typeof(bool), typeof(SubjectRowView), new(false, (d, e) => ((SubjectRowView)d).icon.SetResourceReference(TextBlock.ForegroundProperty, (bool)e.NewValue ? "Accent" : "Sub")));
    internal TextBlock Sign => icon;
    readonly TextBlock icon = Symbol(Icons.Folder, "Sub", Metric.Glyph), name = LabelText(""), count = LabelText("", "Sub", 12), draft = Symbol("\uE70F", "Problem", 11);
    readonly StackPanel right = Line();
    SubjectItem? item;
    /// <summary>A virtualising list remembers its widest row and lays every row out that wide. Asking for no width makes rows follow the list.</summary>
    protected override Size MeasureOverride(Size available) => new(0, base.MeasureOverride(available).Height);
    public SubjectRowView()
    {
        ColumnDefinitions.Add(new() { Width = GridLength.Auto }); ColumnDefinitions.Add(new()); ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        SetBinding(HereProperty, new Binding("IsSelected") { RelativeSource = new(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1) });
        icon.Width = Space.X5; icon.TextAlignment = TextAlignment.Center;
        name.VerticalAlignment = VerticalAlignment.Center;
        draft.Margin = new(6, 0, 0, 0); draft.ToolTip = "Has a draft"; count.Margin = new(8, 0, 0, 0);
        right.Children.Add(draft); right.Children.Add(count); right.Margin = new(0, 0, 9, 0);
        Children.Add(icon); Children.Add(name.At(0, 1)); Children.Add(right.At(0, 2));
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SubjectItem old) PropertyChangedEventManager.RemoveHandler(old, Changed, "");
            item = e.NewValue as SubjectItem;
            if (item != null) PropertyChangedEventManager.AddHandler(item, Changed, "");
            Fill();
        };
    }
    void Changed(object? sender, PropertyChangedEventArgs e) => Fill();
    /// <summary>Takes the sizes of the Compact preference when it changes.</summary>
    internal void Restyle() => Fill();
    void Fill()
    {
        if (item == null) return;
        var f = item.Folder;
        Height = Metric.SubjectRow;
        // The icon stands in the column of the sidebar's other icons, and the count ends where their counts end.
        double pad = Metric.Pane - ((Thickness)Application.Current.Resources["RowInset"]).Left - 1; icon.Margin = new(pad + (item.Within ? Space.X4 : 0) + (item.Old ? Space.X4 : 0), 0, Metric.IconLabel, 0); right.Margin = new(0, 0, pad, 0);
        // What opens has the arrow of the mail folders above. What lies in it is set in, as folders in folders are, and goes by the names of its people: the subject is the row above.
        icon.Text = !item.Holds ? Icons.Folder : item.Open ? Icons.ChevronDown : Icons.ChevronRight; icon.FontSize = item.Holds ? Type.Caption : Metric.Glyph;
        name.Bidi(item.Title); name.FontWeight = f.Unread > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        name.SetResourceReference(TextBlock.ForegroundProperty, item.Aside ? "Sub" : "Ink");
        draft.Show(f.HasDraft);
        // The total stays quiet. Emphasised, it reads as the number of unread messages.
        count.Text = (item.Aside ? item.Parts : f.Count).ToString("N0");
        if (item.Aside) { ToolTip = $"{Plural(item.Parts, "subject")} without mail for 6 months{(f.Unread > 0 ? $", {f.Unread} unread" : "")}"; return; }
        ToolTip = f.Name + (item.Holds ? $"\n{item.Parts} separate conversations have this name" : f.Context.Length > 0 ? "\n" + f.Context : "") + $"\n{Plural(f.Count, "message")}{(f.Unread > 0 ? $", {f.Unread} unread" : "")}";
    }
}

/// <summary>All | Inbox | Sent. One rectangle whose selection slides.</summary>
public sealed class SlidingSelector : Border
{
    readonly Grid grid = new();
    readonly Border thumb = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly TranslateTransform shift = new();
    readonly RadioButton[] parts;
    int selected;
    public Func<bool> Motion { get; set; } = () => true;
    public event Action<int>? Chosen;
    public SlidingSelector(params (string Text, string Hint)[] options)
    {
        // No outline: its shade says where it is, as with the fields.
        Height = 30; Padding = new(3); this.Tint("Field"); SetResourceReference(CornerRadiusProperty, "ControlRadius");
        thumb.Tint("AccentFill"); thumb.SetResourceReference(CornerRadiusProperty, "SegmentRadius");
        thumb.RenderTransform = shift; grid.Children.Add(thumb);
        string group = Guid.NewGuid().ToString("N");
        parts = options.Select((o, i) =>
        {
            grid.ColumnDefinitions.Add(new());
            var r = new RadioButton { Content = o.Text, GroupName = group, ToolTip = o.Hint, Style = (Style)Application.Current.FindResource("Segment"), IsChecked = i == 0 }.Named(o.Text).Id("Filter." + o.Text);
            r.Click += (_, _) => { if (selected != i) { Set(i, true); Chosen?.Invoke(i); } };
            r.Checked += (_, _) => { if (selected != i && r.IsKeyboardFocused) { Set(i, true); Chosen?.Invoke(i); } };
            grid.Children.Add(r.At(0, i));
            return r;
        }).ToArray();
        SetColumnSpan();
        Child = grid;
        grid.SizeChanged += (_, _) => Place(false);
    }
    void SetColumnSpan() => Grid.SetColumnSpan(thumb, parts.Length);
    public int Selected => selected;
    public void Set(int index, bool animate = false)
    {
        selected = index;
        for (int i = 0; i < parts.Length; i++) if (parts[i].IsChecked != (i == index)) parts[i].IsChecked = i == index;
        Place(animate);
    }
    internal RadioButton Part(int i) => parts[i];
    void Place(bool animate)
    {
        double w = grid.ActualWidth / parts.Length;
        if (w <= 0) return;
        thumb.Width = w;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        if (animate && Motion())
        {
            double from = shift.X; shift.X = w * selected;
            shift.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(from, w * selected, TimeSpan.FromMilliseconds(130))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase(), FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        }
        else shift.X = w * selected;
    }
}
