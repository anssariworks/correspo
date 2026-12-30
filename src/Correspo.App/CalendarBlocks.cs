using System.Globalization;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Shapes;

namespace Correspo.Shell;

public enum BlockShape { Clock, Line, Row }

/// <summary>
/// One event on screen, a rounded piece of the page's own grey without line or edge. The stronger the grey, the surer the time is taken: faint for what is free or tentative, strongest for out of office. An invitation without an answer is woven from stripes.
/// Nothing is told apart by colour. With several calendars of one's own on show, the tool tip and the event itself say which one it is from.
/// </summary>
public sealed class EventBlock : ContentControl
{
    public CalendarItem Item { get; }
    readonly BlockShape shape;
    readonly Border frame = new() { ClipToBounds = true }, ring = new() { BorderThickness = new(1.5), BorderBrush = Brushes.Transparent, IsHitTestVisible = false };
    readonly TextBlock title, detail;
    readonly StackPanel cues = Line();
    bool selected; readonly string ground; readonly bool rounded;
    /// <summary>The time in a row of the agenda. Wide enough for "10:30 AM–12:30 PM".</summary>
    const double TimeColumn = 144;
    /// <summary>One line of a title or place inside a block on the grid.</summary>
    const double LineOfText = 18;
    public event Action<EventBlock>? Opened;
    public string Spoken { get; }

    /// <param name="book">For the user's zone and today's date.</param>
    /// <param name="clock">Text of the time column in a list row, or a time put before the title of a short line.</param>
    public EventBlock(CalendarBook book, CalendarItem item, BlockShape shape, string? clock = null)
    {
        Item = item; this.shape = shape;
        var e = item.Event; Focusable = true; FocusVisualStyle = null; Cursor = Cursors.Arrow; HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        bool open = e.MyResponse == ResponseStatus.NotResponded && !e.Cancelled, draft = CalendarBook.DraftOf(e) != null, unsent = book.Unsent(e); rounded = book.Desk.Pref.Rounded;
        ground = open && !draft ? "Stripes" : draft || e.Cancelled || e.ShowAs is BusyStatus.Free or BusyStatus.Tentative ? "EventSoft" : e.ShowAs == BusyStatus.OutOfOffice ? "Chosen" : "Pick";
        string ink = draft || e.Cancelled ? "Sub" : "Ink";

        bool row = shape == BlockShape.Row;
        title = LabelText("", ink, row ? Type.Body : Type.Secondary, shape != BlockShape.Line); title.Bidi((draft ? "Draft: " : e.Cancelled ? "Cancelled: " : unsent ? "Changes not sent: " : "") + CalendarBook.TitleOf(e));
        if (e.Cancelled) title.TextDecorations = TextDecorations.Strikethrough;
        detail = LabelText("", ink == "Ink" && row ? "Sub" : ink, row ? Type.Secondary : Type.Caption); detail.VerticalAlignment = VerticalAlignment.Top;
        var place = e.Location.Trim();
        var person = book.PersonOf(e); var who = CalendarBook.Mine(e) ? "" : e.Organizer.Display;
        // The question mark is half as wide as its box. Without that air it ends where the other signs end.
        void Cue(string glyph, string name) { var s = Symbol(glyph, ink == "Ink" ? "Sub" : ink, row ? Type.Body : Type.Caption); double air = glyph == Icons.Question ? s.FontSize / 4 : 0; s.Margin = new(Space.X1 + 2 - air, 0, -air, 0); s.ToolTip = name; cues.Children.Add(s); }
        // An event accepted for certain is the usual thing and says nothing. A tentative one has the question mark of its button, as quiet as the signs beside it.
        if (e.MyResponse == ResponseStatus.Tentative && !e.Cancelled && !CalendarBook.Mine(e)) Cue(Icons.Question, CalendarBook.Done(ResponseStatus.Tentative));
        if (e.HasFiles) Cue(Icons.Attach, "Has files");
        if (e.OnlineMeetingUrl != null) Cue(Icons.Video, "Online meeting");
        if (e.RecurrenceRule != null) Cue(e.IsException ? "\uE777" : Icons.Repeat, e.IsException ? "Changed occurrence of a series" : "Repeats");
        if (e.Private) Cue("\uE72E", "Private");
        foreach (var c in e.Categories.Take(3)) cues.Children.Add(new Border { Width = Space.X2, Height = Space.X2, CornerRadius = new(Space.X1), Background = Category.Brush(c), Margin = new(Space.X1 + 2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = c });

        var body = new DockPanel();
        if (row)
        {
            var time = LabelText(clock ?? "", "Ink", Type.Secondary); time.Width = TimeColumn; time.Margin = new(Space.X3, 0, Space.X2, 0);
            body.DockIn(time);
            cues.VerticalAlignment = VerticalAlignment.Center; cues.Margin = new(Space.X2, 0, Space.X4, 0); body.DockIn(cues, Dock.Right);
            detail.Bidi(string.Join("  ·  ", new[] { place, who, book.Work.Mailbox.Accounts.Count > 1 ? book.Work.AccountOf(e.Account)?.Name ?? "" : "" }.Where(s => s.Length > 0)));
            detail.Margin = new(0, 2, 0, 0);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(Space.X3, Space.X2, 0, Space.X2) }; text.Children.Add(title); if (detail.Text.Length > 0) text.Children.Add(detail);
            // As tall as a subject with its sender in the mail view, whether or not this event has a second line.
            body.DockIn(text); MinHeight = Metric.RowTwo;
            MouseEnter += (_, _) => Dress(); MouseLeave += (_, _) => Dress();
        }
        else
        {
            cues.VerticalAlignment = VerticalAlignment.Top; cues.Margin = new(0, Space.X1 + 1, Space.X1, 0); body.DockIn(cues, Dock.Right);
            detail.Bidi(place.Length > 0 || person != null ? place : who);
            if (clock != null && shape == BlockShape.Line) { var time = LabelText(clock, ink == "Ink" ? "Sub" : ink, Type.Caption); time.Margin = new(Space.X2, 0, 0, 0); body.DockIn(time); }
            double side = shape == BlockShape.Line && clock != null ? Space.X1 + 2 : Space.X2 + 1;
            var text = new StackPanel { Margin = new(side, 2, Space.X1, 0) }; text.Children.Add(title); if (shape == BlockShape.Clock) text.Children.Add(detail);
            if (shape == BlockShape.Line) { text.VerticalAlignment = VerticalAlignment.Center; text.Margin = new(side, 0, Space.X1, 1); cues.VerticalAlignment = VerticalAlignment.Center; cues.Margin = new(0, 0, Space.X1 + 2, 0); }
            body.DockIn(text);
            frame.Child = body; SizeChanged += (_, _) => Fit(); MouseEnter += (_, _) => Dress(); MouseLeave += (_, _) => Dress(); Dress();
        }
        if (shape == BlockShape.Row) { frame.Child = body; frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); ring.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); Dress(); }
        // Lighter while the change is on its way, so it is there at once and still doesn't claim to be done.
        bool going = book.OnItsWay(e); if (going) frame.Opacity = .55;
        var all = new Grid(); all.Children.Add(frame); all.Children.Add(ring); Content = all;

        string when = book.When(item);
        var said = new List<string> { CalendarBook.TitleOf(e), when };
        if (place.Length > 0) said.Add(place);
        if (draft) said.Add("Draft, not sent to anyone"); else if (going) said.Add("Being saved"); if (unsent) said.Add("Your changes to it were not sent yet");
        if (e.Cancelled) said.Add("Cancelled"); else if (open) said.Add("Not answered yet"); else if (e.MyResponse is ResponseStatus.Accepted or ResponseStatus.Tentative) said.Add(CalendarBook.Done(e.MyResponse));
        if (person == null && book.Several) said.Add("In " + book.NameOf(e.Account));
        if (who.Length > 0) said.Add((person != null ? "Calendar of " : "Organised by ") + who);
        said.Add(ShowAs(e.ShowAs)); if (e.RecurrenceRule != null) said.Add("Repeats"); if (e.Private) said.Add("Private"); if (e.HasFiles) said.Add("Has files"); said.AddRange(e.Categories);
        Spoken = string.Join(", ", said); this.Named(Spoken).Id("Event");
        ToolTip = string.Join("\n", said);
        MouseDoubleClick += (_, a) => { if (a.ChangedButton == MouseButton.Left) { a.Handled = true; Opened?.Invoke(this); } };
        GotKeyboardFocus += (_, _) => Dress(); LostKeyboardFocus += (_, _) => Dress();
    }
    public bool Selected { get => selected; set { selected = value; Dress(); } }
    void Dress()
    {
        // A line is only for whoever walks through the events with the keys.
        if (IsKeyboardFocused && Ring.Keys) ring.SetResourceReference(Border.BorderBrushProperty, "AccentMark"); else ring.BorderBrush = Brushes.Transparent;
        if (ground == "Stripes") { frame.Tint(selected ? "StripesOn" : IsMouseOver ? "StripesOver" : "Stripes"); return; }
        if (shape != BlockShape.Row) { frame.Tint(selected ? "EventOn" : !IsMouseOver ? ground : ground switch { "EventSoft" => "Pick", "Pick" => "Chosen", _ => "EventOn" }); return; }
        if (selected) frame.Tint("Pick"); else if (IsMouseOver) frame.Tint("Hover"); else frame.Background = Brushes.Transparent;
    }
    internal void Open() => Opened?.Invoke(this);
    internal string TitleText => title.Text;
    internal bool TitleVisible => title.ActualHeight >= 14 && title.ActualWidth >= 12;

    /// <summary>Gives the title every whole line that fits, and drops the place before the title when space runs out.</summary>
    void Fit()
    {
        cues.Show(ActualWidth > (shape == BlockShape.Line ? 76 : 92)); double round = rounded ? Math.Min(10, ActualHeight * .36) : 3; frame.CornerRadius = ring.CornerRadius = new(round);
        if (shape != BlockShape.Clock) return;
        const double line = LineOfText; int lines = Math.Max(1, (int)((ActualHeight - 4) / line));
        title.LineHeight = detail.LineHeight = line; title.LineStackingStrategy = detail.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap;
        int own = lines <= 2 || detail.Text.Length == 0 ? lines : lines - 1;
        title.MaxHeight = own * line;
        double inner = Math.Max(8, ActualWidth - 16 - (cues.IsVisible || cues.Visibility == Visibility.Visible ? cues.DesiredSize.Width : 0));
        title.Measure(new(inner, own * line));
        bool room = detail.Text.Length > 0 && title.DesiredSize.Height + line <= ActualHeight - 3;
        detail.Show(room); detail.TextWrapping = TextWrapping.NoWrap;
    }

    /// <summary>The ground of this event at rest, for checks.</summary>
    internal string Ground => ground;
    public static string ShowAs(BusyStatus s) => s switch { BusyStatus.Free => "Free", BusyStatus.Tentative => "Tentative", BusyStatus.OutOfOffice => "Out of office", BusyStatus.WorkingElsewhere => "Working elsewhere", _ => "Busy" };

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(EventBlock owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider, ISelectionItemProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(EventBlock);
        public override object? GetPattern(PatternInterface p) => p is PatternInterface.Invoke or PatternInterface.SelectionItem ? this : base.GetPattern(p);
        public void Invoke() => owner.Dispatcher.InvokeAsync(owner.Open);
        public bool IsSelected => owner.Selected;
        public IRawElementProviderSimple? SelectionContainer => null;
        public void Select() => owner.Focus();
        public void AddToSelection() => owner.Focus();
        public void RemoveFromSelection() { }
    }
}

/// <summary>Puts events that span days into as few lanes as possible, longest first.</summary>
static class Lanes
{
    public sealed record Spot(CalendarItem Item, int From, int To, int Lane);
    public static List<Spot> Lay(IEnumerable<CalendarItem> items, DateTime first, int days)
    {
        var ends = new List<HashSet<int>>(); var spots = new List<Spot>();
        foreach (var i in items.OrderByDescending(i => i.Banner).ThenBy(i => i.Start < first ? first : i.Start.Date).ThenByDescending(i => i.Banner ? i.End - i.Start : default).ThenBy(i => i.Start))
        {
            int from = Math.Max(0, (i.Start.Date - first).Days), to = Math.Min(days - 1, (int)Math.Ceiling((i.End - first).TotalDays) - 1);
            if (i.End == i.Start || to < from) to = from;
            if (from >= days || i.End <= first && i.End != i.Start) continue;
            var span = Enumerable.Range(from, to - from + 1).ToList();
            int lane = ends.FindIndex(taken => !span.Any(taken.Contains)); if (lane < 0) { lane = ends.Count; ends.Add([]); }
            ends[lane].UnionWith(span); spots.Add(new(i, from, to, lane));
        }
        return spots;
    }
}

/// <summary>What every calendar view shares: a chosen event or a chosen empty slot, and the keys that move between them.</summary>
public abstract class CalendarPane : Grid
{
    protected readonly CalendarBook Book;
    protected readonly List<EventBlock> Blocks = [];
    protected IReadOnlyList<CalendarItem> Items = [];
    public DateTime First { get; protected set; }
    public int Days { get; protected set; }
    public EventKey? Chosen { get; private set; }
    /// <summary>The empty place the arrow keys move and Enter fills.</summary>
    public DateTime Slot { get; protected set; }
    public event Action<CalendarItem>? Opened;
    public event Action? ChoiceChanged;
    public event Action<DateTime, DateTime, bool>? CreateRequested;
    /// <summary>A time was drawn in the empty part of the day. The answer is the menu that was opened for it.</summary>
    public event Func<DateTime, DateTime, ContextMenu>? SpanRequested;
    public event Action<CalendarItem, DateTime, DateTime>? MoveRequested;
    public event Action<DateTime>? DayRequested;
    /// <summary>The slot left the dates on show.</summary>
    public event Action<DateTime>? SlotLeft;
    /// <summary>The last argument is true when the keyboard asked, so the menu belongs beside the event and not at the pointer.</summary>
    public event Action<EventBlock?, DateTime, bool>? MenuRequested;
    /// <summary>The empty slot shows once somebody has used it. Until then it would only look like an event.</summary>
    protected bool SlotUsed { get; private set; }
    /// <summary>True while something is being dragged, when a refresh would pull it from under the pointer.</summary>
    public virtual bool Held => false;
    internal IReadOnlyList<EventBlock> Shown => Blocks;
    public CalendarItem? ChosenItem => Chosen is { } k ? Items.FirstOrDefault(i => i.Key == k) : null;

    protected CalendarPane(CalendarBook book)
    {
        Book = book; Focusable = true; FocusVisualStyle = null; Background = Brushes.Transparent; ContextMenu = new ContextMenu();
        GotKeyboardFocus += (_, e) => { if (e.NewFocus == this) { SlotUsed = true; ShowSlot(); } };
        ContextMenuOpening += (_, e) =>
        {
            e.Handled = true; bool key = e.CursorLeft < 0; var block = key ? Block(Chosen) : Ancestor<EventBlock>(e.OriginalSource as DependencyObject);
            if (block != null) { Choose(block.Item.Key, false); block.Focus(); MenuRequested?.Invoke(block, block.Item.Start, key); return; }
            if (!key && Under() is { } at) ChooseSlot(at);
            MenuRequested?.Invoke(null, Slot, key);
        };
    }
    /// <summary>The empty slot under the pointer.</summary>
    protected virtual DateTime? Under() => null;
    protected CultureInfo Culture => CultureInfo.CurrentCulture;
    public void Show(DateTime first, int days, IReadOnlyList<CalendarItem> items)
    {
        bool focused = IsKeyboardFocusWithin; var key = Chosen;
        First = first; Days = days; Items = items; Blocks.Clear();
        if (Slot < first || Slot >= first.AddDays(days)) { var today = Book.Today; Slot = (today >= first && today < first.AddDays(days) ? today : first) + (Slot == default ? TimeSpan.FromHours(9) : Slot.TimeOfDay); }
        Build();
        Choose(key is { } k && items.Any(i => i.Key == k) ? key : null, false);
        if (focused) (Block(Chosen) as UIElement ?? this).Focus();
    }
    protected abstract void Build();
    protected virtual void ShowSlot() { }
    protected EventBlock Add(CalendarItem item, BlockShape shape, string? clock = null)
    {
        var b = new EventBlock(Book, item, shape, clock); Blocks.Add(b);
        b.Opened += x => { Choose(x.Item.Key, false); Opened?.Invoke(x.Item); };
        b.PreviewMouseLeftButtonDown += (_, _) => { Choose(item.Key, false); b.Focus(); };
        b.GotKeyboardFocus += (_, _) => Choose(item.Key, false);
        return b;
    }
    protected EventBlock? Block(EventKey? key) => key is { } k ? Blocks.FirstOrDefault(b => b.Item.Key == k) : null;
    public void Choose(EventKey? key, bool focus)
    {
        bool changed = Chosen != key; Chosen = key;
        foreach (var b in Blocks) b.Selected = key is { } k && b.Item.Key == k;
        if (key != null && ChosenItem is { } item) Slot = item.Banner ? item.Start.Date.AddHours(9) : item.Start.Date.AddMinutes(Math.Floor(item.Start.TimeOfDay.TotalMinutes / 30) * 30);
        ShowSlot();
        if (focus && Block(key) is { } block) { block.BringIntoView(); block.Focus(); }
        if (changed) ChoiceChanged?.Invoke();
    }
    protected void ChooseSlot(DateTime slot, bool focus = true)
    {
        SlotUsed = true;
        if (slot < First || slot >= First.AddDays(Days)) { Choose(null, false); Slot = slot; SlotLeft?.Invoke(slot); return; }
        Choose(null, false); Slot = slot; ShowSlot(); if (focus) Focus();
    }
    /// <summary>Moves the empty slot to another day at the same time.</summary>
    public void PlaceSlot(DateTime day) { Choose(null, false); Slot = day.Date + Slot.TimeOfDay; ShowSlot(); }
    protected void Create(DateTime start, DateTime end, bool allDay) => CreateRequested?.Invoke(start, end, allDay);
    protected ContextMenu? Span(DateTime start, DateTime end) => SpanRequested?.Invoke(start, end);
    protected void Move(CalendarItem item, DateTime start, DateTime end) => MoveRequested?.Invoke(item, start, end);
    protected void GoTo(DateTime day) => DayRequested?.Invoke(day);

    protected virtual TimeSpan Step => TimeSpan.FromMinutes(30);
    protected virtual TimeSpan Turn => TimeSpan.FromDays(1);
    /// <summary>With an event chosen, arrows go to its neighbours. Otherwise they move the empty slot.</summary>
    public virtual bool Press(Key key, ModifierKeys mods)
    {
        if (mods is not (0 or ModifierKeys.Shift)) return false;
        bool shift = mods == ModifierKeys.Shift; var item = ChosenItem;
        switch (key)
        {
            case Key.Enter when !shift:
                if (item != null) Opened?.Invoke(item); else Create(Slot, Slot.AddMinutes(30), false);
                return true;
            case Key.Tab: return Cycle(shift ? -1 : 1);
            case Key.Escape when item != null: ChooseSlot(Slot); return true;
            case Key.Up or Key.Down when !shift && item != null: Neighbour(key == Key.Up ? -1 : 1); return true;
            case Key.Left or Key.Right when !shift && item != null: Beside(item, key == Key.Left ? -1 : 1); return true;
            case Key.Up or Key.Down when !shift: ChooseSlot(Slot + (key == Key.Up ? -Step : Step)); return true;
            case Key.Left or Key.Right when !shift: ChooseSlot(Slot + (key == Key.Left ? -Turn : Turn)); return true;
        }
        return false;
    }
    List<CalendarItem> Ordered => Blocks.Select(b => b.Item).DistinctBy(i => i.Key).OrderBy(i => i.Start.Date).ThenByDescending(i => i.Banner).ThenBy(i => i.Start).ToList();
    bool Cycle(int by)
    {
        var all = Ordered; if (all.Count == 0) return false;
        int at = Chosen is { } k ? all.FindIndex(i => i.Key == k) + by : by > 0 ? Math.Max(0, all.FindIndex(i => i.Start >= Slot)) : all.FindLastIndex(i => i.Start < Slot);
        if (at < 0 || at >= all.Count) return false;
        Choose(all[at].Key, true); return true;
    }
    void Neighbour(int by) { var all = Ordered; int at = all.FindIndex(i => i.Key == Chosen) + by; if (at >= 0 && at < all.Count) Choose(all[at].Key, true); }
    void Beside(CalendarItem from, int by)
    {
        var day = from.Start.Date.AddDays(by); var there = Ordered.Where(i => i.Start.Date == day).ToList();
        if (there.Count > 0) Choose(there.MinBy(i => Math.Abs((i.Start.TimeOfDay - from.Start.TimeOfDay).TotalMinutes))!.Key, true); else ChooseSlot(day + Slot.TimeOfDay);
    }
    // Tunnelling, because the scroll viewer around the events would take the arrow keys first.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase && Press(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
