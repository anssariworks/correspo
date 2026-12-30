using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

public static partial class Recipients
{
    [GeneratedRegex(@"^[^\s@<>,;""\\()\[\]]+@[^\s@<>,;""\\()\[\]]+\.[^\s@<>,;""\\()\[\].]+$")] private static partial Regex Address();
    public static bool Valid(string text) => text.Length < 320 && Address().IsMatch(text);

    /// <summary>Reads pasted or typed recipients: "Name" &lt;a@b.example&gt;; c@d.example. Anything unclear stays as text and is never dropped.</summary>
    public static (IReadOnlyList<MailAddress> People, string Left) Read(string text)
    {
        var people = new List<MailAddress>(); var rest = new List<string>();
        foreach (var raw in Split(text))
        {
            var part = raw.Trim(); if (part.Length == 0) continue;
            int open = part.LastIndexOf('<');
            if (open >= 0 && part.EndsWith('>') && Valid(part[(open + 1)..^1].Trim())) people.Add(new(part[..open].Trim().Trim('"', '\'').Replace("\\\"", "\""), part[(open + 1)..^1].Trim()));
            else if (Valid(part)) people.Add(new("", part));
            else rest.Add(part);
        }
        return (people, string.Join("; ", rest));
    }
    static IEnumerable<string> Split(string text)
    {
        // Commas separate only between complete addresses, so "Haddad, Sam <sam@…>" stays one person.
        int start = 0; bool quoted = false, angle = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') quoted = !quoted; else if (c == '<') angle = true; else if (c == '>') angle = false;
            bool end = !quoted && !angle && (c is ';' or '\n' or '\r' or '؛' || c is ',' or '،' && text.AsSpan(start, i - start).Contains('@'));
            if (end) { yield return text[start..i]; start = i + 1; }
        }
        yield return text[start..];
    }
}

/// <summary>A field of one line cuts a paste off at its first line break and says nothing. These fields take every line instead, so no pasted word is lost.</summary>
static class OneLine
{
    static readonly char[] breaks = ['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029'], cells = ['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029', '\t'];
    /// <param name="between">What stands between two pasted lines in the field.</param>
    /// <param name="columns">A tab ends a line too, as between the cells of a copied table row.</param>
    public static void Paste(TextBox box, string between, bool columns = false) => DataObject.AddPastingHandler(box, (_, e) =>
    {
        var ends = columns ? cells : breaks;
        if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true) || e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is not string text || text.IndexOfAny(ends) < 0) return;
        // The clipboard itself can't be changed, so the field is handed the same words on one line.
        e.DataObject = new DataObject(DataFormats.UnicodeText, string.Join(between, text.Split(ends, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    });
}

/// <summary>
/// What was done to the address lines of one message, so that Ctrl+Z can take it back. The names in them are not text, so a text field's own undo knows nothing of them.
/// All lines of a message share one history: a name moved from To to Cc goes back in one step.
/// </summary>
public sealed class RecipientHistory
{
    sealed record Entry(RecipientBox Box, MailAddress[] People, string Text);
    /// <param name="Typed">The line that was being typed in, while what stands there is not a name yet.</param>
    sealed record State(Entry[] Lines, RecipientBox? Typed);
    /// <summary>After this long without a key, in milliseconds, further typing is a step of its own.</summary>
    const long Pause = 1500; const int Most = 200;
    readonly List<RecipientBox> boxes = []; readonly List<State> past = [], future = [];
    State now = new([], null); int held; long last; bool turning;
    public event Action? Changed;
    public bool CanUndo => past.Count > 0;
    public bool CanRedo => future.Count > 0;
    internal void Join(RecipientBox box) { boxes.Add(box); Reset(); }
    internal void Leave(RecipientBox box) { boxes.Remove(box); Reset(); }
    internal void Reset() { if (turning) return; past.Clear(); future.Clear(); now = Read(null); Changed?.Invoke(); }
    /// <summary>Everything done in here is one step.</summary>
    /// <param name="typed">The line that is left with text to finish.</param>
    internal void Step(Action change, RecipientBox? typed = null) { held++; try { change(); } finally { held--; } if (typed != null) last = 0; Note(typed); }
    internal void Note(RecipientBox? typed)
    {
        if (turning || held > 0) return;
        var next = Read(typed); if (Same(next, now)) return;
        long time = Environment.TickCount64;
        if (typed != null && now.Typed == typed && time - last < Pause) now = next;
        else
        {
            // What was typed has become a name. The typing and the name are one step, however long the typing took.
            if (typed == null && now.Typed is { } line && Text(next, line) != Text(now, line)) while (now.Typed == line && past.Count > 0) now = Take(past);
            past.Add(now); now = next; if (past.Count > Most) past.RemoveAt(0);
        }
        // Typed and wiped out again: nothing to take back.
        if (past.Count > 0 && Same(past[^1], now)) now = Take(past);
        future.Clear(); last = time; Changed?.Invoke();
    }
    public bool Undo() => Turn(past, future);
    public bool Redo() => Turn(future, past);
    bool Turn(List<State> from, List<State> to)
    {
        if (from.Count == 0) return false;
        var next = Take(from); to.Add(now); var before = Read(null); var moved = new List<RecipientBox>();
        turning = true;
        try { foreach (var line in next.Lines) if (before.Lines.FirstOrDefault(l => l.Box == line.Box) is { } was && !Same(was, line)) { line.Box.Put(line.People, line.Text); moved.Add(line.Box); } }
        finally { turning = false; }
        now = next; last = 0; Changed?.Invoke();
        // The keyboard goes where something changed.
        if (moved.Count > 0) (moved.FirstOrDefault(b => b.IsKeyboardFocusWithin) ?? moved[0]).Focus(true);
        return true;
    }
    State Read(RecipientBox? typed) => new([.. boxes.Select(b => new Entry(b, [.. b.People], b.Input.Text))], typed);
    static State Take(List<State> from) { var s = from[^1]; from.RemoveAt(from.Count - 1); return s; }
    static string? Text(State s, RecipientBox box) => s.Lines.FirstOrDefault(l => l.Box == box)?.Text;
    static bool Same(Entry a, Entry b) => a.Text == b.Text && a.People.SequenceEqual(b.People);
    static bool Same(State a, State b) => a.Lines.Length == b.Lines.Length && a.Lines.Zip(b.Lines).All(p => p.First.Box == p.Second.Box && Same(p.First, p.Second));
}

/// <summary>To, Cc or Bcc. Resolved people are chips. Unresolved text stays visible, is saved with the draft and blocks sending.</summary>
public sealed class RecipientBox : Border
{
    sealed class Suggestion(MailAddress person, string? detail, bool recent)
    {
        public MailAddress Person => person; public string? Detail => detail; public bool Recent => recent;
        public override string ToString() => person.ToString();
    }
    readonly Desk desk; readonly string label; readonly bool slim;
    readonly NamePanel panel = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer rows;
    /// <summary>The width something else needs at the end of the first row of names.</summary>
    internal double Kept { get => panel.Kept; set => panel.Kept = value; }
    /// <summary>The middle of the first row of names. A label beside the line stands there, however many rows follow.</summary>
    internal double Middle => panel.TranslatePoint(new(0, panel.First / 2), this).Y;
    /// <summary>Where names that are being carried would go in.</summary>
    readonly Border marker = new() { Width = 2, CornerRadius = new(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Hidden };
    readonly Grid sheet = new();
    readonly List<MailAddress> picked = [];
    /// <summary>The name a range starts from, and the place a sweep of the pointer started from.</summary>
    int anchor; int? swept;
    /// <summary>The names that are chosen, in the order of the line.</summary>
    internal IReadOnlyList<MailAddress> Marked => picked;
    readonly TextBox input;
    readonly Popup popup; readonly ListBox options;
    readonly List<MailAddress> people = [];
    readonly DispatcherTimer lookup = new() { Interval = TimeSpan.FromMilliseconds(90) };
    /// <summary>A complete address becomes a person once the typing has rested this long, without Enter.</summary>
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(900) };
    /// <summary>The person before whom the text stands while a name among the others is edited. Null when it stands after them all, as it does otherwise.</summary>
    int? seat;
    FrameworkElement ChipOf(int i) => (FrameworkElement)panel.Children[seat <= i ? i + 1 : i];
    /// <summary>Endings that may be the first letters of a longer one, such as .co on the way to .com. They wait until the writer goes on.</summary>
    static readonly HashSet<string> begun = new(["co", "ne", "or", "in", "inf", "ed", "go", "bi", "na", "nam", "onl"], StringComparer.OrdinalIgnoreCase);
    /// <summary>The address that was taken by itself just now. A dot straight after it means that it went on, as in .com.au.</summary>
    MailAddress? taken;
    CancellationTokenSource search = new();
    /// <summary>The text the list of suggestions was made for. Enter and Tab take from the list only while the line still reads that.</summary>
    string? listed;
    bool loading;
    /// <summary>The text is a name that was opened to be changed. It is whole from the start, so neither that nor a pause ends it. A space or a comma at its end does, and so do Enter, Tab, a semicolon and leaving the line.</summary>
    bool opened;
    public event Action? Changed;
    public string Account { get; set; } = "";
    /// <summary>Lets the other boxes take part in moving a chip between them.</summary>
    public Func<IEnumerable<RecipientBox>> Group { get; set; } = () => [];
    RecipientHistory history = new();
    /// <summary>What Ctrl+Z takes back in this line. The lines of one message share it.</summary>
    public RecipientHistory History { get => history; set { history.Leave(this); history = value; history.Join(this); } }
    /// <summary>Height of a name, and of the text beside it, in the header of a draft.</summary>
    double Low => Close ? 22 : Metric.Compact ? 24 : 28;
    double Air => Close ? 1 : 4;
    /// <summary>Less air above and below each name, for a window without room.</summary>
    public bool Close
    {
        get;
        set { if (field == value) return; field = value; if (slim) input.MinHeight = Low; foreach (var chip in panel.Children.OfType<FrameworkElement>().Where(c => c != input)) { chip.Margin = new(0, Air, 5, Air); chip.MinHeight = Low; } }
    }
    /// <summary>The height of one line of the header. A single row of names stands in the middle of it, and more rows start at the same place.</summary>
    internal double Tall { get; set { field = value; MinHeight = value; double air = Math.Max(0, (value - Low - 2 * Air) / 2); Padding = new(0, air, 0, air); } }
    public IReadOnlyList<MailAddress> People => people;
    public string Unresolved => input.Text.Trim();
    internal TextBox Input => input;
    internal ListBox Suggestions => options;
    /// <summary>The list of suggestions is showing, so Escape belongs to it.</summary>
    internal bool IsOpen => popup.IsOpen;

    /// <param name="slim">One line of a compact header, which draws the lines between its fields itself.</param>
    public RecipientBox(Desk desk, string label, bool slim = false)
    {
        this.desk = desk; this.label = label; this.slim = slim;
        BorderThickness = new(0, 0, 0, 1); SetResourceReference(BorderBrushProperty, "Line"); Background = Brushes.Transparent; Cursor = Cursors.IBeam;
        MinHeight = 36; Padding = new(0, 3, 0, 3); AllowDrop = true; if (slim) { BorderThickness = new(0); MinHeight = 0; Padding = new(0); }
        // An empty line is wide enough to be found. After a name the text is as wide as what is typed, so the caret alone never begins another row: a click anywhere on the line comes here.
        input = new TextBox { MinWidth = 56, MinHeight = slim ? Low : 26, FontSize = 14, IsUndoEnabled = false, BorderThickness = new(0), VerticalContentAlignment = VerticalAlignment.Center }.Bare().Named(label).Id("Compose." + label);
        input.SetResourceReference(Control.ForegroundProperty, "Ink"); input.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        panel.Children.Add(input);
        marker.Tint("AccentMark"); sheet.Children.Add(panel); sheet.Children.Add(marker);
        CornerRadius = new(slim ? 6 : 0);
        Child = rows = new ScrollViewer { Content = sheet, MaxHeight = slim ? 148 : 118, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        // Names that scroll would pass under what stands at the end of the first row.
        rows.ScrollChanged += (_, e) => { if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) panel.Throughout = panel.Kept > 0 && (panel.Throughout ? panel.ActualHeight : rows.ExtentHeight) > rows.MaxHeight + 0.5; };
        options = new ListBox { BorderThickness = new(0), MaxHeight = 330, MinWidth = 340, MaxWidth = 560, Focusable = false, Background = Brushes.Transparent, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("Suggestions");
        var frame = new Border { Child = options, BorderThickness = new(1), CornerRadius = new(10), Padding = new(0, 5, 0, 5) }.Tint("Menu"); frame.SetResourceReference(BorderBrushProperty, "MenuEdge");
        popup = new Popup { PlacementTarget = input, Placement = PlacementMode.Bottom, VerticalOffset = 5, StaysOpen = true, AllowsTransparency = true, Child = frame };
        // A press beside the names puts the caret after them. Held and moved, it sweeps over the names and chooses those it passes, as over words.
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not TextBox) { input.Focus(); input.CaretIndex = input.Text.Length; e.Handled = true; Unpick(); if (people.Count > 0) { swept = At(e.GetPosition(panel)); CaptureMouse(); } } };
        MouseMove += (_, e) => { if (swept is { } from && IsMouseCaptured) Pick(Range(from, At(e.GetPosition(panel)))); };
        MouseLeftButtonUp += (_, _) => EndSweep(); LostMouseCapture += (_, e) => { if (e.OriginalSource == this) EndSweep(); };
        // Begun in the text and moved to the left of it, the same sweep goes on over the names.
        input.PreviewMouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && swept == null && people.Count > 0 && input.IsMouseCaptured && Out(e.GetPosition(input))) { swept = people.Count; input.Select(0, 0); Mouse.Capture(this); } };
        bool Out(Point p) => p.X < -4 || p.Y < -6;
        input.GotKeyboardFocus += (_, _) => { if (swept == null) Unpick(); };
        // A menu over the names borrows the keyboard and gives it back.
        LostKeyboardFocus += (_, e) => { if (e.NewFocus is Visual next && next is not (MenuItem or System.Windows.Controls.ContextMenu) && !IsAncestorOf(next)) Unpick(); };
        input.TextChanged += (_, _) =>
        {
            if (loading) return;
            input.SetResourceReference(Control.ForegroundProperty, "Ink"); input.ClearValue(ToolTipProperty);
            input.FlowDirection = Direction.IsRightToLeft(input.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (taken is { } early && input.Text == "." && people.Contains(early)) { taken = null; Reopen(early); return; }
            taken = null; settle.Stop();
            history.Note(this); Changed?.Invoke();
            // No address goes on after a space or a closing bracket. One that was opened to be changed is whole from the start, bracket, comma in the name and all. So it ends only with what somebody puts at its end.
            if (input.Text.Length == 0) opened = false; bool ends = input.Text.Length > 0 && (input.Text[^1] is ' ' or '\u00a0' || input.Text[^1] == '>' && !opened);
            if (ends && Recipients.Read(input.Text) is { People.Count: > 0, Left.Length: 0 }) { Take(true); return; }
            if (!opened && Recipients.Valid(input.Text.Trim()) && !begun.Contains(input.Text.Trim().Split('.')[^1]) && input.Text.Trim().Split('.')[^1].Length > 1) settle.Start();
            if (input.Text.AsSpan().ContainsAny(";؛\n\r") || (opened ? input.Text.EndsWith(',') : input.Text.Contains(',')) && input.Text.Contains('@')) { Take(true); return; }
            lookup.Stop(); if (input.Text.Trim().Length == 0) Hide(); else lookup.Start();
        };
        lookup.Tick += (_, _) => { lookup.Stop(); _ = SuggestAsync(); };
        settle.Tick += (_, _) => { settle.Stop(); if (input.CaretIndex != input.Text.Length || !Recipients.Valid(Unresolved)) return; string address = Unresolved; Take(true); taken = people.FirstOrDefault(p => p.Same(address)); };
        SizeChanged += (_, e) => { if (e.WidthChanged) foreach (var chip in panel.Children.OfType<Button>()) chip.MaxWidth = Widest; };
        PreviewKeyDown += (_, e) => { if (Turns(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        history.Join(this);
        input.PreviewKeyDown += Keys;
        // A column or a row of addresses copied from a table arrives whole, one person for each cell.
        OneLine.Paste(input, "; ", columns: true);
        input.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject to && Ancestor<Popup>(to) == popup) return;
            Hide(); settle.Stop(); if (seat != null && input.Text.Trim().Length == 0) { seat = null; Draw(); } _ = ResolveAsync();
        };
        options.PreviewMouseLeftButtonUp += (_, e) => { if (Ancestor<Button>(e.OriginalSource as DependencyObject) == null && Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is Suggestion s) Accept(s); };
        // Words dragged out of a line come from here, as long as the drag goes on.
        input.PreviewQueryContinueDrag += (_, _) => { writing = this; wrote = Environment.TickCount64; };
        Landing(this, () => [this]);
    }

    // ---- Choosing names ----------------------------------------------------------------------------------------------

    IEnumerable<MailAddress> Range(int from, int to) => people.Skip(Math.Min(from, to)).Take(Math.Abs(to - from));
    internal void Pick(IEnumerable<MailAddress> next)
    {
        var wanted = next.ToHashSet(); picked.Clear(); picked.AddRange(people.Where(wanted.Contains)); Paint();
        if (picked.Count > 0) foreach (var other in Group().Where(b => b != this)) other.Unpick();
    }
    void Unpick() { if (picked.Count == 0) return; picked.Clear(); Paint(); }
    void Paint() { for (int i = 0; i < people.Count && i < panel.Children.Count - 1; i++) ((Button)ChipOf(i)).Tint(picked.Contains(people[i]) ? "Chosen" : "Field"); }
    void EndSweep()
    {
        if (swept is not { } from) return;
        swept = null; if (IsMouseCaptured) ReleaseMouseCapture();
        // The keys that follow, such as Delete or Ctrl+C, are for the names that were chosen.
        if (picked.Count > 0) { anchor = Math.Clamp(people.IndexOf(picked[0]) < from ? people.IndexOf(picked[^1]) : people.IndexOf(picked[0]), 0, people.Count - 1); ChipOf(people.IndexOf(picked[^1])).Focus(); }
    }
    /// <summary>Goes to a name with the keyboard. With <paramref name="more"/> everything from where the walk began up to it is chosen.</summary>
    void Reach(int at, bool more = false)
    {
        if (at < 0 || at >= people.Count) return;
        if (!more) anchor = at;
        Pick(more ? Range(Math.Min(anchor, at), Math.Max(anchor, at) + 1) : [people[at]]); ChipOf(at).Focus();
    }
    /// <summary>What a command on this name is for: everything that is chosen, or only this name when it isn't part of that.</summary>
    MailAddress[] Held(MailAddress p) => picked.Contains(p) ? [.. picked] : [p];
    static string Written(IEnumerable<MailAddress> names) => string.Join("; ", names);

    // ---- Carrying names from line to line ----------------------------------------------------------------------------

    internal sealed record Moving(RecipientBox Box, MailAddress[] People);
    static RecipientBox? writing; static long wrote;
    /// <summary>
    /// Makes a part of the window take names and addresses for the line that is nearest to the pointer. A line is low, and the hand that carries a name is not that exact.
    /// The tunnelling events are used, because a text field in the line would turn everything away that isn't text.
    /// </summary>
    /// <param name="own">Parts of the area that take dragged words themselves.</param>
    internal static void Landing(UIElement area, Func<IEnumerable<RecipientBox>> lines, Func<DependencyObject?, bool>? own = null)
    {
        area.AllowDrop = true; RecipientBox? aimed = null;
        bool Takes(DragEventArgs e) => e.Data.GetDataPresent(typeof(Moving)) || e.Data.GetDataPresent(DataFormats.UnicodeText) && !e.Data.GetDataPresent(DataFormats.FileDrop) && own?.Invoke(e.OriginalSource as DependencyObject) != true;
        RecipientBox? Near(DragEventArgs e) => lines().Where(b => b.IsVisible).MinBy(b => { double y = e.GetPosition(b).Y; return y < 0 ? -y : Math.Max(0, y - b.ActualHeight); });
        void Aim(RecipientBox? box, Point at = default) { if (aimed != box) aimed?.Mark(null); aimed = box; box?.Mark(box.At(at)); }
        void Over(object sender, DragEventArgs e)
        {
            if (!Takes(e)) { Aim(null); return; }
            e.Handled = true; var box = Near(e); if (box == null) { e.Effects = DragDropEffects.None; return; }
            Aim(box, e.GetPosition(box.panel)); e.Effects = e.Data.GetDataPresent(typeof(Moving)) ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        area.PreviewDragEnter += Over; area.PreviewDragOver += Over; area.PreviewDragLeave += (_, _) => Aim(null);
        area.PreviewDrop += (_, e) =>
        {
            bool takes = Takes(e); var box = Near(e); Aim(null); if (!takes || box == null) return;
            e.Handled = true; int at = box.At(e.GetPosition(box.panel));
            if (e.Data.GetData(typeof(Moving)) is Moving m) { e.Effects = DragDropEffects.Move; box.Land(m, at); }
            else if (e.Data.GetData(DataFormats.UnicodeText) is string text) { e.Effects = DragDropEffects.Copy; box.Land(text, Environment.TickCount64 - wrote < 1000 ? writing : null); }
        };
    }
    /// <summary>Before which name a point in the line lies. Above or below the names it counts for the nearest row of them.</summary>
    internal int At(Point p)
    {
        double y = Math.Clamp(p.Y, 0, Math.Max(0, panel.ActualHeight - 1));
        for (int i = 0; i < people.Count; i++)
        {
            var chip = (FrameworkElement)ChipOf(i); var r = new Rect(chip.TranslatePoint(default, panel), chip.RenderSize);
            if (y < r.Top - Air || y <= r.Bottom + Air && p.X < r.Left + r.Width / 2) return i;
        }
        return people.Count;
    }
    /// <summary>Shows the line as the one that will take the names, and the place among its names.</summary>
    void Mark(int? at)
    {
        marker.Visibility = at == null ? Visibility.Hidden : Visibility.Visible;
        if (at is not { } i) { Background = Brushes.Transparent; return; }
        this.Tint("Hover"); double x = 0, y = Math.Max(0, (panel.TranslatePoint(default, sheet).Y)), tall = Low;
        if (people.Count > 0)
        {
            var chip = (FrameworkElement)ChipOf(Math.Min(i, people.Count - 1)); var place = chip.TranslatePoint(default, sheet);
            x = i < people.Count ? Math.Max(0, place.X - 3.5) : place.X + chip.ActualWidth + 1.5; y = place.Y; tall = chip.ActualHeight;
        }
        marker.Margin = new(x, y, 0, 0); marker.Height = tall;
    }
    /// <summary>Puts carried names into this line, before the name with this number.</summary>
    internal void Land(Moving m, int at)
    {
        if (m.Box == this)
        {
            var next = people.Where(p => !m.People.Contains(p)).ToList(); next.InsertRange(at - people.Take(at).Count(m.People.Contains), people.Where(m.People.Contains));
            if (!next.SequenceEqual(people)) { people.Clear(); people.AddRange(next); Draw(); Report(); }
        }
        else history.Step(() =>
        {
            m.Box.Remove(m.People);
            var fresh = m.People.Where(p => !people.Any(x => x.Same(p.Address))).ToList();
            if (fresh.Count > 0) { people.InsertRange(Math.Min(at, people.Count), fresh); Draw(); Report(); }
        });
        // They stay chosen where they are now, so they can go on to the next line or be taken out again.
        Pick(m.People); if (picked.Count > 0) { anchor = people.IndexOf(picked[0]); ChipOf(people.IndexOf(picked[^1])).Focus(); }
    }
    /// <param name="from">The line the words were taken from, when they come from this draft. There they are gone afterwards.</param>
    internal void Land(string text, RecipientBox? from)
    {
        if (from == this) return;
        history.Step(() =>
        {
            if (from != null) from.input.SelectedText = "";
            string had = input.Text.Trim(); input.Text = had.Length > 0 ? had + "; " + text.Trim() : text.Trim(); Take(true);
        }, this);
        input.Focus(); _ = ResolveAsync(true);
    }
    /// <summary>Carries names with the pointer. They fade where they are, and a small label goes along.</summary>
    void Carry(MailAddress[] held, Button from)
    {
        var chips = people.Select((p, i) => (p, Chip: ChipOf(i))).Where(x => held.Contains(x.p)).Select(x => x.Chip).ToList();
        foreach (var c in chips) c.Opacity = .4;
        var label = LabelText("", "Ink", Type.Secondary); label.Bidi(held.Length == 1 ? held[0].Display : Plural(held.Length, "person", "people"));
        var card = new Border { Child = label, Padding = new(Space.X3, Space.X1 + 1, Space.X3, Space.X1 + 1), CornerRadius = new(8), BorderThickness = new(1) }.Tint("Chosen"); card.SetResourceReference(BorderBrushProperty, "Line"); Type.Set(card);
        var ghost = new Popup { Child = card, AllowsTransparency = true, Placement = PlacementMode.AbsolutePoint, IsHitTestVisible = false, StaysOpen = true };
        void Follow(object s, GiveFeedbackEventArgs e)
        {
            // Below and beside the pointer, never under it: what lies under the pointer is what takes the names.
            if (!GetCursorPos(out var at)) return;
            var dpi = VisualTreeHelper.GetDpi(this); ghost.HorizontalOffset = at.X / dpi.DpiScaleX + 14; ghost.VerticalOffset = at.Y / dpi.DpiScaleY + 16; ghost.IsOpen = true;
        }
        from.GiveFeedback += Follow;
        try { DragDrop.DoDragDrop(from, new DataObject(typeof(Moving), new Moving(this, held)), DragDropEffects.Move); }
        finally { from.GiveFeedback -= Follow; ghost.IsOpen = false; foreach (var c in chips) c.Opacity = 1; }
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct Pixel { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel at);

    // ---- The line itself ---------------------------------------------------------------------------------------------

    /// <summary>As wide as a name may be drawn: the line, less the gap after a name.</summary>
    double Widest => ActualWidth > 0 ? Math.Max(64, ActualWidth - 5) : double.PositiveInfinity;
    public void Set(IReadOnlyList<MailAddress> next, string unresolved)
    {
        loading = true; seat = null; settle.Stop();
        people.Clear(); people.AddRange(next); input.Text = unresolved; Draw();
        loading = false; history.Reset();
    }
    /// <summary>Puts the line back as it once was.</summary>
    internal void Put(IReadOnlyList<MailAddress> next, string text)
    {
        loading = true; seat = null; settle.Stop(); people.Clear(); people.AddRange(next); input.Text = text; input.CaretIndex = text.Length; Draw(); loading = false;
        input.SetResourceReference(Control.ForegroundProperty, "Ink"); input.ClearValue(ToolTipProperty); Hide(); Changed?.Invoke();
    }
    /// <summary>Undo and redo, in the text and on the names alike.</summary>
    internal bool Turns(Key key, ModifierKeys mods)
    {
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        switch (key, mods) { case (Key.Z, ctrl): history.Undo(); return true; case (Key.Y, ctrl): case (Key.Z, ctrl | shift): history.Redo(); return true; default: return false; }
    }
    void Report() { history.Note(null); Changed?.Invoke(); }
    public void Focus(bool _) { input.Focus(); input.CaretIndex = input.Text.Length; }
    public void Add(IEnumerable<MailAddress> next)
    {
        bool any = false;
        // Whoever was edited among the others comes back to the same place.
        foreach (var p in next) if (!people.Any(x => x.Same(p.Address))) { if (seat is { } at) { people.Insert(Math.Min(at, people.Count), p); seat = at + 1; } else people.Add(p); any = true; }
        if (seat != null && input.Text.Length == 0) seat = null;
        if (any) { Draw(); Report(); }
    }
    public void Remove(MailAddress person)
    {
        if (people.Remove(person)) { Draw(); Report(); }
    }
    void Remove(IReadOnlyCollection<MailAddress> names) { if (people.RemoveAll(names.Contains) > 0) { Draw(); Report(); } }
    void Draw()
    {
        bool focused = input.IsKeyboardFocused;
        if (seat >= people.Count) seat = null;
        for (int i = panel.Children.Count - 1; i >= 0; i--) if (ChildAt(i) != input) panel.Children.RemoveAt(i);
        int before = seat ?? people.Count; for (int i = 0; i < people.Count; i++) panel.Children.Insert(i < before ? i : i + 1, Chip(people[i]));
        picked.RemoveAll(p => !people.Contains(p)); input.MinWidth = people.Count > 0 ? 8 : 56; Paint();
        if (focused && !input.IsKeyboardFocused) input.Focus();
    }
    UIElement ChildAt(int i) => panel.Children.Cast<UIElement>().ElementAt(i);
    Button Chip(MailAddress p)
    {
        var name = LabelText("", "Ink", slim ? Type.Body : 13); name.Bidi(p.Display); name.MaxWidth = 280;
        var x = Btn("Remove " + p.Display, Symbol("\uE711", "Sub", 9), () => { Remove(p); input.Focus(); }).Id("Recipient.Remove"); x.Padding = new(6, 5, 6, 5); x.Margin = new(4, 0, -5, 0); x.Focusable = false;
        // On a line shorter than the name, the name ends in an ellipsis and the chip keeps its cross.
        var face = new DockPanel(); face.DockIn(x, Dock.Right); face.DockIn(name);
        var chip = Btn(p.ToString(), face, () => { }).Id("Recipient"); chip.MaxWidth = Widest;
        chip.Named($"{label} {p}"); chip.Tint("Field"); chip.Padding = slim ? new(10, 0, 6, 0) : new(9, 1, 6, 1); chip.Margin = slim ? new(0, Air, 5, Air) : new(0, 2, 5, 2); chip.MinHeight = slim ? Low : 26; chip.Cursor = Cursors.Arrow;
        // Tab goes from one line to the next, however many names a line holds. Backspace or the left arrow at the start of the text reaches the names.
        chip.IsTabStop = false;
        // An address outside the sender's own organisation is marked, because that's the mistake that matters.
        if (desk.Connected && desk.Work.AccountOf(Account) is { } account && p.Domain.Length > 0 && p.Domain != account.Address.Domain && !account.IsSelf(p.Address))
        { chip.SetResourceReference(BorderBrushProperty, "Line"); chip.ToolTip = p + "\nOutside " + account.Address.Domain; }
        chip.PreviewKeyDown += (_, e) =>
        {
            const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift; var mods = Keyboard.Modifiers;
            if (e.Key is Key.Delete or Key.Back) { e.Handled = true; Remove(Held(p)); input.Focus(); }
            else if (e.Key is Key.Left or Key.Right && mods is 0 or shift)
            {
                // The arrows walk along the names, and from the last one back into the text. With Shift they take the names along.
                e.Handled = true; int at = people.IndexOf(p) + (e.Key == Key.Right ? 1 : -1);
                if (at < people.Count) Reach(at, mods == shift); else if (mods == 0) { input.Focus(); input.CaretIndex = 0; }
            }
            else if (e.Key == Key.A && mods == ctrl) { e.Handled = true; Pick(people.ToArray()); }
            else if (e.Key is Key.C or Key.X && mods == ctrl) { e.Handled = true; var held = Held(p); Pasteboard.Set(desk, Written(held)); if (e.Key == Key.X) { Remove(held); input.Focus(); } }
        };
        chip.MouseDoubleClick += (_, e) => { e.Handled = true; Edit(p); };
        chip.ContextMenu = new ContextMenu();
        chip.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            if (!picked.Contains(p)) { Pick([p]); anchor = people.IndexOf(p); }
            var held = Held(p); var items = new List<Control>(); if (held.Length == 1) items.Add(Option("Edit", () => Edit(p)));
            items.Add(Option(held.Length == 1 ? "Copy address" : "Copy addresses", () => Pasteboard.Set(desk, Written(held)), "Ctrl+C"));
            foreach (var other in Group().Where(b => b != this)) items.Add(Option("Move to " + other.label, () => history.Step(() => { Remove(held); other.Add(held); })));
            items.Add(new Separator()); items.Add(Option(held.Length == 1 ? "Remove" : $"Remove {held.Length} people", () => Remove(held), "Delete"));
            Pop(chip, items);
        };
        // A click chooses, Ctrl adds or takes out one name, Shift takes everything up to it. Moved, all that is chosen goes along.
        Point? start = null; bool settle = false;
        chip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Ancestor<Button>(e.OriginalSource as DependencyObject) != chip) return;
            start = e.GetPosition(this); settle = false; int at = people.IndexOf(p); var mods = Keyboard.Modifiers;
            if (mods.HasFlag(ModifierKeys.Shift)) { anchor = Math.Clamp(anchor, 0, people.Count - 1); Pick(Range(Math.Min(anchor, at), Math.Max(anchor, at) + 1)); }
            else if (mods.HasFlag(ModifierKeys.Control)) { Pick(picked.Contains(p) ? picked.Where(x => x != p).ToArray() : [.. picked, p]); anchor = at; }
            // Several stay chosen until it is clear that this press is a click and not the start of a drag.
            else if (picked.Count > 1 && picked.Contains(p)) settle = true;
            else { Pick([p]); anchor = at; }
        };
        chip.PreviewMouseLeftButtonUp += (_, _) => { start = null; if (settle) { settle = false; Pick([p]); anchor = people.IndexOf(p); } };
        chip.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - from; if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null; settle = false; Carry(Held(p), chip);
        };
        return chip;
    }
    /// <summary>The name turns back into text where it stands, and comes back there.</summary>
    void Edit(MailAddress p)
    {
        Take(false); int at = people.IndexOf(p); if (at < 0) return;
        history.Step(() => { seat = null; Remove(p); seat = at < people.Count ? at : null; Draw(); opened = true; input.Text = p.ToString(); }, this); settle.Stop(); input.Focus(); input.SelectAll(); Hide();
    }
    void Reopen(MailAddress p) { string more = p.Address + "."; history.Step(() => { Remove(p); input.Text = more; }, this); input.Focus(); input.CaretIndex = more.Length; }

    /// <summary>Turns complete addresses in the text into chips. Returns true when nothing unresolved is left.</summary>
    public bool Take(bool keepFocus)
    {
        opened = false; string was = input.Text; var (found, rest) = Recipients.Read(was);
        history.Step(() =>
        {
            loading = true; input.Text = rest; if (keepFocus) input.CaretIndex = rest.Length; loading = false;
            // Only a real change is reported. Leaving a line as it was is not one, and must not make an untouched draft look written in.
            Add(found.Select(Known)); if (rest != was.Trim()) Changed?.Invoke();
        });
        Hide();
        return rest.Length == 0;
    }
    MailAddress Known(MailAddress p) => p.Name.Length > 0 || !desk.Connected ? p : desk.Work.Mailbox.RecentRecipients(p.Address, 3).FirstOrDefault(r => r.Same(p.Address)) ?? p;

    /// <summary>Resolves what was typed when exactly one person matches. Several matches stay unresolved so the user decides.</summary>
    public Task ResolveAsync() => ResolveAsync(false);
    /// <param name="stay">The caret is still in this line and keeps its place after the text.</param>
    async Task ResolveAsync(bool stay)
    {
        if (Take(stay) || !desk.Connected) return;
        string text = Unresolved; if (text.Contains(';')) { Mark(); return; }
        // Everyone who fits counts, also who is on this line already. Otherwise a word that fits two people would quietly add the second one.
        var found = await FindAsync(text, CancellationToken.None, everyone: true);
        if (Unresolved != text) return;
        var exact = found.Where(s => string.Equals(s.Person.Name, text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (exact.Count != 1 && (found.Count != 1 || text.Length < 3)) { Mark(); return; }
        var person = (exact.Count == 1 ? exact : found)[0].Person; bool whole = exact.Count == 1 && !deaf;
        Become(person); if (!whole) guesses.Add((text, person, Environment.TickCount64));
    }
    /// <summary>The directory did not answer the last question, so others may fit as well.</summary>
    bool deaf;
    /// <summary>People this line took for a part of their name, and when.</summary>
    readonly List<(string Words, MailAddress Person, long At)> guesses = [];
    /// <summary>
    /// Whom this line took for a few letters so shortly before Send was pressed that the writer can't have seen it. Mail to the wrong person can't be taken back,
    /// so it is told once, and only the next Send counts.
    /// </summary>
    /// <param name="asked">When Send was pressed, on the clock of <see cref="Environment.TickCount64"/>.</param>
    internal IReadOnlyList<string> Unseen(long asked)
    {
        var late = guesses.Where(g => asked - g.At < 2000 && people.Any(p => p.Same(g.Person.Address))).Select(g => $"“{g.Words}” was taken to mean {g.Person}. If that is right, send it again.").ToList();
        guesses.Clear(); return late;
    }
    void Mark() { if (Unresolved.Length > 0) { input.SetResourceReference(Control.ForegroundProperty, "Problem"); input.ToolTip = "This name isn't resolved yet. Choose a person or enter an address."; } }

    /// <summary>
    /// Enter came before the list had caught up with the typing. Nobody is taken from a list made for other letters:
    /// the one person who fits what the line reads now is taken, and several are listed for the writer to choose from.
    /// </summary>
    async Task CatchUpAsync()
    {
        string text = Unresolved;
        await ResolveAsync(true);
        if (Unresolved != text || !input.IsKeyboardFocused) return;
        await SuggestAsync();
        // With people to choose from under the line, the text is not yet a name nobody knows.
        if (popup.IsOpen && Unresolved == text) { input.SetResourceReference(Control.ForegroundProperty, "Ink"); input.ClearValue(ToolTipProperty); }
    }

    /// <summary>Tab came before the list had caught up with the typing. It goes on to the next field only when nobody fits.</summary>
    async Task CompleteAsync()
    {
        await CatchUpAsync();
        if (Unresolved.Length > 0 && !popup.IsOpen && input.IsKeyboardFocused) input.MoveFocus(new(FocusNavigationDirection.Next));
    }

    /// <param name="everyone">Also the people who are on this line already. The list of suggestions leaves them out.</param>
    /// <summary>Everybody this line would offer for the text, whether they are in it already or not.</summary>
    internal async Task<IReadOnlyList<MailAddress>> KnownAsync(string text) => desk.Connected ? [.. (await FindAsync(text, desk.Work.Life, everyone: true)).Select(s => s.Person)] : [];
    async Task<List<Suggestion>> FindAsync(string text, CancellationToken cancel, bool everyone = false)
    {
        deaf = false; var list = desk.Work.Mailbox.RecentRecipients(text, 6).Select(p => new Suggestion(p, null, true)).ToList();
        if (desk.Work.Provider is IDirectory directory && desk.Work.Can(Capability.Directory))
            try
            {
                foreach (var p in await directory.FindPeopleAsync(Account, text, 8, cancel))
                {
                    var detail = string.Join(", ", new[] { p.Group ? $"Group of {p.Members?.Count ?? 0}" : p.Title, p.Company }.Where(s => !string.IsNullOrEmpty(s)));
                    int at = list.FindIndex(s => s.Person.Same(p.Address.Address));
                    if (at < 0) list.Add(new(p.Address, detail, false)); else list[at] = new(p.Address.Name.Length > 0 ? p.Address : list[at].Person, detail, true);
                }
            }
            catch (MailException) { deaf = true; /* The directory is optional. Recent people still help. */ }
        return everyone ? list : list.Where(s => !people.Any(p => p.Same(s.Person.Address))).ToList();
    }
    async Task SuggestAsync()
    {
        search.Cancel(); search = new(); var token = search.Token; string text = input.Text.Trim();
        if (!desk.Connected || text.Length == 0) { Hide(); return; }
        try
        {
            var found = await FindAsync(text, token);
            if (token.IsCancellationRequested || input.Text.Trim() != text || !input.IsKeyboardFocused) return;
            listed = text; options.Items.Clear();
            foreach (var s in found.Take(9)) options.Items.Add(View(s));
            if (options.Items.Count == 0) { Hide(); return; }
            options.SelectedIndex = 0; popup.IsOpen = true;
        }
        catch (OperationCanceledException) { }
    }
    ListBoxItem View(Suggestion s)
    {
        var name = LabelText("", "Ink", 14); name.Bidi(s.Person.Display);
        var detail = LabelText(s.Person.Address + (string.IsNullOrEmpty(s.Detail) ? "" : "  ·  " + s.Detail), "Sub", 12);
        var text = new StackPanel(); text.Children.Add(name); text.Children.Add(detail);
        var row = new DockPanel { Margin = new(8, 4, 4, 4) };
        if (s.Recent)
        {
            var forget = Btn("Remove this suggestion", Symbol("\uE711", "Sub", 10), () => { desk.Work.Mailbox.ForgetRecipient(s.Person.Address); _ = SuggestAsync(); }); forget.Focusable = false;
            row.DockIn(forget, Dock.Right);
        }
        row.DockIn(text);
        return new ListBoxItem { Content = row, DataContext = s, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(s.Person.ToString());
    }
    void Accept(Suggestion s) { Hide(); Become(s.Person); input.Focus(); }
    /// <summary>What was typed is this person.</summary>
    void Become(MailAddress person) => history.Step(() => { loading = true; input.Text = ""; loading = false; Add([person]); });
    void Hide() { lookup.Stop(); search.Cancel(); popup.IsOpen = false; }
    void Keys(object sender, KeyEventArgs e)
    {
        // The list is looked up a moment after the typing, and a directory may take longer. Until it has caught up, it shows people for other letters.
        bool open = popup.IsOpen, current = listed == Unresolved, back = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Down when open: options.SelectedIndex = Math.Min(options.Items.Count - 1, options.SelectedIndex + 1); options.ScrollIntoView(options.SelectedItem); e.Handled = true; break;
            case Key.Up when open: options.SelectedIndex = Math.Max(0, options.SelectedIndex - 1); options.ScrollIntoView(options.SelectedItem); e.Handled = true; break;
            case Key.Escape when open: Hide(); e.Handled = true; break;
            // Tab takes the suggestion and stays in the line. The next Tab, with nothing left to complete, goes on.
            case Key.Enter or Key.Tab when !back && open && current && options.SelectedItem is ListBoxItem { DataContext: Suggestion s } && !Recipients.Valid(Unresolved): Accept(s); e.Handled = true; break;
            case Key.Tab when !back && !current && Unresolved.Length > 0 && !Recipients.Valid(Unresolved): e.Handled = true; _ = CompleteAsync(); break;
            case Key.Enter when !current && Unresolved.Length > 0 && !Recipients.Valid(Unresolved): e.Handled = true; _ = CatchUpAsync(); break;
            case Key.Enter: e.Handled = true; Take(true); break;
            case Key.Left when input.CaretIndex == 0 && input.SelectionLength == 0 && people.Count > 0 && Keyboard.Modifiers == 0 && input.FlowDirection == FlowDirection.LeftToRight:
                e.Handled = true; Reach((seat ?? people.Count) - 1); break;
            // Everything in the line: the text first, and the names once there is no text left to take.
            case Key.A when Keyboard.Modifiers == ModifierKeys.Control && people.Count > 0 && input.SelectionLength == input.Text.Length: e.Handled = true; Pick(people.ToArray()); anchor = 0; ChipOf(people.Count - 1).Focus(); break;
            case Key.Delete when open && options.SelectedItem is ListBoxItem { DataContext: Suggestion { Recent: true } old } && input.CaretIndex == input.Text.Length:
                desk.Work.Mailbox.ForgetRecipient(old.Person.Address); e.Handled = true; _ = SuggestAsync(); break;
            case Key.Back when input.Text.Length == 0 && people.Count > 0:
                e.Handled = true; Reach((seat ?? people.Count) - 1); break;
            case Key.K when Keyboard.Modifiers == ModifierKeys.Control: e.Handled = true; _ = ResolveAsync(); break;
        }
    }
}
