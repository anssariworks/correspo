using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Correspo.Shell;

/// <summary>One attachment with a way to fetch exactly its bytes.</summary>
public sealed record AttachmentItem(string Name, string Type, long Size, AttachmentKind Kind, Func<CancellationToken, Task<byte[]>> Bytes, string? Url = null, Action? Remove = null, Func<Task>? Open = null)
{
    /// <summary>What can be done with a file before it is sent. Only a draft has this.</summary>
    public Func<IEnumerable<Control>>? Prepare { get; init; }
    /// <summary>The email it came with. Null for a file in a draft.</summary>
    public MessageHeader? From { get; init; }
}

/// <summary>
/// Places the files so that every name can be read whole. While all fit on one line each is as wide as its name. Otherwise they stand on common columns,
/// and a file with a long name takes as many columns as it needs. Room left beside a long one goes to the next file that fits it. A name wider than the pane goes on in a second line.
/// </summary>
sealed class FileGrid : Panel
{
    const double Gap = 8;
    /// <summary>The least width of a file, also where its name is cut, then how tall it is and how close together they stand.</summary>
    public const double Least = 210, Narrow = 138, Low = 28, Close = 4;
    /// <summary>How many files stand side by side where they need as little room as they can. None where each has the width that its name asks for.</summary>
    public int Columns { get; set; }
    /// <summary>Fits a file into a width by cutting its name.</summary>
    public Action<UIElement, double>? Cut { get; set; }
    public static int Beside(double width, double least) => Math.Max(1, (int)((width + Close) / (least + Close)));
    readonly List<Rect> places = [];
    /// <summary>What the last row leaves free at its end, and how tall that row is.</summary>
    public (double Room, double Tall) Last { get; private set; }
    /// <summary>What files that stand side by side may give up so they stay on one row.</summary>
    public double Give { get; set; }
    protected override Size MeasureOverride(Size room)
    {
        places.Clear(); if (Children.Count == 0) return default;
        int count = Children.Count;
        foreach (UIElement c in Children) c.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        double width = double.IsInfinity(room.Width) ? double.MaxValue : room.Width, line = Children.Cast<UIElement>().Sum(c => c.DesiredSize.Width) + Gap * (Children.Count - 1);
        double x = 0, y = 0, tall = 0;
        if (Columns > 0 && width < double.MaxValue)
        {
            double each = Math.Floor((width + Close) / Columns) - Close;
            for (int i = 0; i < count; i++)
            {
                Cut?.Invoke(Children[i], each); Children[i].Measure(new(each, double.PositiveInfinity)); places.Add(new(i % Columns * (each + Close), i / Columns * (Low + Close), each, Low));
            }
            Last = (width - (count - 1) % Columns * (each + Close) - each, Low); return new(width, (count + Columns - 1) / Columns * (Low + Close) - Close);
        }
        if (line <= width)
        {
            foreach (UIElement c in Children) { places.Add(new(x, 0, c.DesiredSize.Width, c.DesiredSize.Height)); x += c.DesiredSize.Width + Gap; tall = Math.Max(tall, c.DesiredSize.Height); }
            Last = (width - line, tall); return new(line, tall);
        }
        if (line <= width + Give)
        {
            // Each gives up its share, and a name that no longer fits goes on in a second line.
            double share = (width - Gap * (count - 1)) / (line - Gap * (count - 1));
            foreach (UIElement c in Children) { double wide = Math.Floor(c.DesiredSize.Width * share); c.Measure(new(wide, double.PositiveInfinity)); places.Add(new(x, 0, wide, 0)); x += wide + Gap; tall = Math.Max(tall, c.DesiredSize.Height); }
            for (int i = 0; i < count; i++) places[i] = places[i] with { Height = tall };
            Last = (0, tall); return new(width, tall);
        }
        int columns = Math.Max(1, (int)((width + Gap) / (Least + Gap))); double step = (width + Gap) / columns;
        int[] spans = [.. Children.Cast<UIElement>().Select(c => Math.Clamp((int)Math.Ceiling((c.DesiredSize.Width + Gap - .5) / step), 1, columns))];
        for (int i = 0; i < count; i++) places.Add(default);
        var left = Enumerable.Range(0, count).ToList();
        while (left.Count > 0)
        {
            // Each row begins with the next file in line, and what stays free beside it goes to the first ones after it that fit.
            var row = new List<int>(); int at = 0; tall = 0;
            foreach (int i in left.ToArray())
            {
                if (at + spans[i] > columns) continue;
                double wide = spans[i] * step - Gap; Children[i].Measure(new(wide, double.PositiveInfinity));
                places[i] = new(at * step, y, wide, 0); tall = Math.Max(tall, Children[i].DesiredSize.Height); at += spans[i]; row.Add(i); left.Remove(i);
                if (at == columns) break;
            }
            foreach (int i in row) places[i] = places[i] with { Height = tall };
            Last = (width - (at * step - Gap), tall); y += tall + Gap;
        }
        return new(width, y - Gap);
    }
    protected override Size ArrangeOverride(Size size) { for (int i = 0; i < places.Count && i < Children.Count; i++) Children[i].Arrange(places[i]); return size; }
}

/// <summary>The files, and at the end of their last row what is done with all of them. Where the row leaves no room for its words it shows its icon,
/// and where not even that fits the files give way a little. It never has a row to itself, which would look like a place where a file is missing.</summary>
sealed class FileSheet : Panel
{
    readonly ScrollViewer rows; readonly FileGrid grid; readonly FrameworkElement end, brief; double aside; bool wanted, small;
    /// <param name="end">What is done with all files, in words.</param>
    /// <param name="brief">The same as an icon.</param>
    /// <param name="dense">0 shows each file with its size in a second line, 1 in one line, and 2 also cuts long names.</param>
    public FileSheet(FileGrid grid, FrameworkElement end, FrameworkElement brief, Action<int> dense)
    {
        this.grid = grid; this.end = end; this.brief = brief; this.dense = dense; rows = new() { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        end.Visibility = brief.Visibility = Visibility.Collapsed; Children.Add(rows); Children.Add(end); Children.Add(brief);
    }
    readonly Action<int> dense; double most = double.PositiveInfinity;
    /// <summary>What there is for the files once everything else has given way to them.</summary>
    public double Most { get => most; set { if (Math.Abs(most - value) < .5 || double.IsInfinity(most) && double.IsInfinity(value)) return; most = value; InvalidateMeasure(); } }
    /// <summary>Whether there is anything to do with all of them.</summary>
    public bool Wanted { get => wanted; set { wanted = value; InvalidateMeasure(); } }
    protected override Size MeasureOverride(Size room)
    {
        // Every file is in sight, whatever that takes. In a window too low for that each has one line instead of two, then long names are cut in the middle and more files stand side by side.
        // Only when even the smallest don't fit do they scroll.
        rows.MaxHeight = double.PositiveInfinity; grid.Columns = 0; dense(0); var whole = Lay(room); if (whole.Height <= most || double.IsInfinity(room.Width)) return whole;
        dense(1); whole = Lay(room); if (whole.Height <= most) return whole;
        int count = grid.Children.Count, fit = Math.Max(1, (int)((most + FileGrid.Close) / (FileGrid.Low + FileGrid.Close))), widest = FileGrid.Beside(room.Width, FileGrid.Least), closest = FileGrid.Beside(room.Width, FileGrid.Narrow);
        grid.Columns = Math.Clamp((count + fit - 1) / fit, widest, Math.Max(widest, closest)); dense(2); whole = Lay(room); if (whole.Height <= most) return whole;
        rows.MaxHeight = most; return Lay(room);
    }
    Size Lay(Size room)
    {
        var open = new Size(double.PositiveInfinity, double.PositiveInfinity); aside = 0; grid.Give = 0; grid.InvalidateMeasure(); rows.InvalidateMeasure(); rows.Measure(new(room.Width, double.PositiveInfinity));
        See(end, wanted); See(brief, false); if (!wanted) return rows.DesiredSize;
        end.Measure(open); double words = Taken(end);
        if (double.IsInfinity(room.Width)) return new(rows.DesiredSize.Width + Space.X4 + words, rows.DesiredSize.Height);
        bool scrolls = grid.DesiredSize.Height > rows.MaxHeight; small = scrolls || grid.Last.Room < words + Space.X4;
        if (small)
        {
            See(end, false); See(brief, true); brief.Measure(open); double icon = brief.DesiredSize.Width;
            if (scrolls || grid.Last.Room < icon + Space.X2) { aside = icon + Space.X2; grid.Give = aside; grid.InvalidateMeasure(); rows.InvalidateMeasure(); rows.Measure(new(Math.Max(0, room.Width - aside), double.PositiveInfinity)); }
        }
        return new(room.Width, rows.DesiredSize.Height);
    }
    protected override Size ArrangeOverride(Size size)
    {
        rows.Arrange(new(0, 0, Math.Max(0, size.Width - aside), size.Height)); if (!wanted) return size;
        var shown = small ? brief : end; double low = shown.DesiredSize.Height, wide = shown.DesiredSize.Width;
        shown.Arrange(new(Math.Max(0, size.Width - wide), Math.Max(0, size.Height - (grid.Last.Tall + low) / 2), wide, low));
        return size;
    }
    static double Taken(FrameworkElement e) => e.DesiredSize.Width;
    static void See(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
}

/// <summary>The files on a message or a draft. All of them are in sight, however many rows that takes: "I should not have to scroll inside a box to see them because I may miss one of them" (the owner, 29 December 2026).</summary>
public sealed class AttachmentStrip : Border
{
    readonly Desk desk; readonly FrameWindow window;
    readonly FileGrid chips = new();
    readonly Button all, brief; readonly FileSheet sheet;
    IReadOnlyList<AttachmentItem> items = [];
    /// <summary>What was fetched of the files shown here, so that opening, previewing and dragging one of them fetches it once. Whoever saves a file and goes on to another email still gets it.</summary>
    readonly Dictionary<AttachmentItem, Task<byte[]>> fetched = new(ReferenceEqualityComparer.Instance);
    const long Keepable = 64 << 20;
    public IReadOnlyList<AttachmentItem> Items => items;
    internal IEnumerable<FrameworkElement> Chips => chips.Children.OfType<FrameworkElement>();
    public AttachmentStrip(Desk desk, FrameWindow window)
    {
        this.desk = desk; this.window = window;
        all = Tool("Save all attachments", "\uE896", () => _ = SaveAllAsync(), "Save all", "Sub", 14).Id("Attachments.SaveAll"); all.Margin = new(0, 0, -all.Padding.Right, 0); // its words end where the text does, and its shade reaches past them
        brief = IconButton("Save all attachments", "\uE896", () => _ = SaveAllAsync(), "Sub", 14).Id("Attachments.SaveAll");
        Child = sheet = new FileSheet(chips, all, brief, Dense); chips.Cut = Cut; Visibility = Visibility.Collapsed;
        KeyboardNavigation.SetDirectionalNavigation(chips, KeyboardNavigationMode.Contained);
        this.Named("Attachments");
    }
    public void Show(IReadOnlyList<AttachmentItem> next)
    {
        fetched.Clear();
        items = next; chips.Children.Clear();
        foreach (var item in next) chips.Children.Add(Chip(item));
        int whole = next.Count(i => i.Kind != AttachmentKind.CloudLink); sheet.Wanted = whole > 1 && next.All(i => i.Remove == null);
        ((TextBlock)((Panel)all.Content).Children[1]).Text = $"Save all ({whole})"; brief.ToolTip = $"Save all {whole} attachments";
        ((UIElement)this).Show(next.Count > 0);
    }
    /// <summary>The most height there is for them here. Whoever holds them says so, because only it knows what else has to stay.</summary>
    internal double Most { get => sheet.Most; set => sheet.Most = Math.Max(OneRow, value); }
    /// <summary>One row of the smallest files. However low the window is, they keep that much.</summary>
    const double OneRow = 30;
    /// <summary>How little room each file takes: 0 with its size in a second line, 1 in one line, 2 with a long name cut in the middle.</summary>
    internal int Density { get; private set; }
    sealed record Parts(string Full, TextBlock Name, UIElement Size) { public double Wide; }
    void Dense(int step)
    {
        if (step == Density) return; Density = step;
        foreach (var chip in chips.Children.OfType<Button>()) Dense(chip);
        chips.InvalidateMeasure();
    }
    void Dense(Button chip)
    {
        var part = (Parts)chip.Tag; chip.MinHeight = Density switch { 0 => 46, 1 => 30, _ => FileGrid.Low }; chip.Padding = Density switch { 0 => new(10, 5, 8, 5), 1 => new(10, 1, 8, 1), _ => new(8, 0, 6, 0) }; part.Size.Show(Density == 0);
        part.Name.TextWrapping = Density == 2 ? TextWrapping.NoWrap : TextWrapping.Wrap; if (Density != 2 && part.Wide > 0) { part.Wide = 0; part.Name.Bidi(Shown(part.Full)); }
    }
    /// <summary>Takes as much out of the middle of a name as it has to. Its beginning says what the file is, and its end which version and of what kind.</summary>
    static void Cut(UIElement chip, double wide)
    {
        var part = (Parts)((Button)chip).Tag; if (part.Wide == wide) return; part.Wide = wide; string full = part.Full; var open = new Size(double.PositiveInfinity, double.PositiveInfinity);
        double room = wide - (chip.DesiredSize.Width - part.Name.DesiredSize.Width); double Take(string text) { part.Name.Bidi(Shown(text)); part.Name.Measure(open); return part.Name.DesiredSize.Width; }
        if (Take(full) <= room) return;
        int end = Math.Min(full.Length / 2, Path.GetExtension(full).Length + 6), least = 1, most = full.Length - end - 1; if (char.IsLowSurrogate(full[^end])) end--;
        string With(int head) => string.Concat(full.AsSpan(0, char.IsHighSurrogate(full[head - 1]) ? head - 1 : head).TrimEnd(), "…", full.AsSpan(full.Length - end));
        while (least < most) { int middle = (least + most + 1) / 2; if (Take(With(middle)) <= room) least = middle; else most = middle - 1; }
        Take(With(least));
    }
    Button Chip(AttachmentItem item)
    {
        var (glyph, color) = MailIcons.ForFile(item.Name, item.Kind);
        var icon = Symbol(glyph, "Ink", 20); icon.Foreground = ColorOf(color); icon.Margin = new(0, 0, 9, 0);
        var name = LabelText("", "Ink", 13); name.Bidi(Shown(item.Name)); name.TextTrimming = TextTrimming.None; name.TextWrapping = TextWrapping.Wrap;
        var size = LabelText(item.Kind switch { AttachmentKind.CloudLink => "Cloud link", AttachmentKind.Message => "Email", _ => FileSize(item.Size) }, "Sub", 11);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(name); text.Children.Add(size);
        var row = new DockPanel(); row.DockIn(icon);
        var more = Btn("More for " + item.Name, Symbol("\uE70D", "Sub", 10), () => { }); more.Padding = new(6, 5, 6, 5); more.Margin = new(6, 0, -5, 0);
        var ends = Line(more);
        if (item.Remove != null)
        {
            var x = Btn("Remove " + item.Name, Symbol("\uE711", "Sub", 10), item.Remove).Id("Attachment.Remove"); x.Padding = new(6, 5, 6, 5); x.Margin = new(0, 0, -5, 0); x.Click += (_, e) => e.Handled = true;
            ends.Children.Add(x);
        }
        ends.VerticalAlignment = VerticalAlignment.Center; row.DockIn(ends, Dock.Right); row.DockIn(text);
        // One click chooses the file, two open it. Enter and a screen reader's own press open it at once: neither comes from a mouse.
        bool mouse = false, first = false;
        var chip = Btn(item.Name, row, () => { if (mouse) mouse = false; else _ = OpenAsync(item); }).Id("Attachment");
        chip.ToolTip = $"{item.Name}\n{(item.Kind == AttachmentKind.CloudLink ? item.Url : FileSize(item.Size))}{(Files.Blocked(item.Name) ? "\nThis type can run code, so it can't be opened here." : "\nDouble-click to open")}";
        chip.GotKeyboardFocus += (_, _) => chip.Tint("Pick"); chip.LostKeyboardFocus += (_, _) => chip.Tint("Field");
        chip.PreviewKeyDown += (_, e) => { mouse = false; if (e.Key == Key.Delete && Keyboard.Modifiers == 0 && item.Remove != null) { e.Handled = true; item.Remove(); } };
        chip.MouseDoubleClick += (_, e) =>
        {
            // Both presses have to be on this file. After its cross, the second press of a hasty hand lands on the next file, which must not open.
            if (e.ChangedButton != MouseButton.Left || !first || Ancestor<Button>(e.OriginalSource as DependencyObject) != chip) return;
            e.Handled = true; first = false; _ = OpenAsync(item);
        };
        chip.Tint("Field"); chip.Tag = new Parts(item.Name, name, size); Dense(chip); chip.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        chip.SetResourceReference(BorderBrushProperty, "Line");
        void Menu(FrameworkElement at) => Pop(at, Options(item));
        more.Click += (_, e) => { e.Handled = true; Menu(chip); };
        chip.ContextMenuOpening += (_, e) => { e.Handled = true; Menu(chip); };
        chip.ContextMenu = new ContextMenu();
        Point? start = null;
        chip.PreviewMouseLeftButtonDown += (_, e) => { bool body = Ancestor<Button>(e.OriginalSource as DependencyObject) == chip; mouse = body; if (e.ClickCount == 1) first = body; start = body ? e.GetPosition(chip) : null; if (body) Ready(item); };
        chip.PreviewMouseMove += async (_, e) =>
        {
            if (start is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(chip) - from;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            await DragAsync(chip, item);
        };
        return chip;
    }
    /// <summary>A name is shown whole. Only one longer than any person would write loses its middle, so that its version and extension at the end stay readable.</summary>
    internal const int Longest = 180;
    internal static string Shown(string name) => PlainMarks.Strip(name) is var text && text != name ? Shown(text) : name.Length <= Longest ? name : name[..110].TrimEnd() + "…" + name[^50..];

    /// <param name="alone">The file isn't one of those listed here.</param>
    internal IEnumerable<Control> Options(AttachmentItem item, bool alone = false)
    {
        bool blocked = Files.Blocked(item.Name);
        if (item.Kind == AttachmentKind.CloudLink)
        {
            yield return Option("Open link", () => Links.Open(window, item.Url));
            yield return Option("Copy link", () => Pasteboard.Set(desk, item.Url ?? ""));
        }
        else
        {
            if (CanPreview(item.Name)) yield return Option("Preview", () => _ = PreviewAsync(item));
            yield return Option("Open", () => _ = OpenAsync(item), "Enter", enabled: !blocked, why: "This file type can run code, so Correspo doesn't open it.");
            yield return Option("Save as…", () => _ = SaveAsync(item));
            // Foldera's picker has a row of Correspo's own, with a button for each of the two. Windows' window has no room for that.
            if (item.From != null && !QuickPick.There) yield return Option("Save with date and sender…", () => _ = SaveAsync(item, true)).Id("Attachment.SaveNamed");
            yield return Option("Copy", () => _ = CopyAsync(item));
            if (items.Count > 1 && item.Remove == null && !alone) yield return Option("Save all attachments…", () => _ = SaveAllAsync());
        }
        if (item.Prepare?.Invoke().ToList() is { Count: > 0 } before) { yield return new Separator(); foreach (var step in before) yield return step; }
        if (item.Remove != null) { yield return new Separator(); yield return Option("Remove", item.Remove); }
    }
    static bool CanPreview(string name) => Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".txt" or ".csv" or ".log" or ".md";

    /// <summary>Begins to fetch a file the mouse went down on, so that it is there or nearly there when it is to be opened or dragged. Says nothing if that fails: whoever really wants the file asks again.</summary>
    internal void Ready(AttachmentItem item) { if (item.Remove == null && item.Kind != AttachmentKind.CloudLink && item.Size <= Keepable && !Files.Blocked(item.Name)) _ = Fetch(item).ContinueWith(t => t.Exception, TaskScheduler.Default); }
    Task<byte[]> Fetch(AttachmentItem item)
    {
        if (fetched.TryGetValue(item, out var load) && !load.IsFaulted && !load.IsCanceled) return load;
        load = item.Bytes(CancellationToken.None); if (item.Remove == null && item.Size <= Keepable) fetched[item] = load; return load;
    }
    async Task<byte[]?> LoadAsync(AttachmentItem item)
    {
        byte[]? bytes = null; var load = Fetch(item); string said = "";
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            await desk.Guard(async () =>
            {
                // Most files are there at once. A large one says that it is on its way, for as long as it takes.
                for (int pause = 400; await Task.WhenAny(load, Task.Delay(pause)) != load; pause = 4000) desk.Say(said = $"Downloading {item.Name}, {FileSize(item.Size)}…");
                bytes = await load;
            }, $"Could not read {item.Name}.");
        }
        finally { Mouse.OverrideCursor = null; if (said.Length > 0) desk.Unsay(said); }
        return bytes;
    }
    public async Task OpenAsync(AttachmentItem item)
    {
        if (item.Open != null) { await item.Open(); return; }
        if (item.Kind == AttachmentKind.CloudLink) { Links.Open(window, item.Url); return; }
        if (Files.Blocked(item.Name)) { Dialog.Tell(window, "This attachment can't be opened", $"{item.Name} is a type that can run code. Save it only if you trust the sender."); return; }
        if (await LoadAsync(item) is not { } bytes) return;
        await desk.Guard(async () =>
        {
            var path = await desk.TemporaryAsync(item.Name, bytes);
#if CHECKS
            if (Launched != null) { Launched(path); return; }
#endif
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { throw new MailException(MailError.NotSupported, "No app on this PC opens this file type. Use Save as instead.", ex); }
        }, $"Could not open {item.Name}.");
    }
#if CHECKS
    internal static Action<string>? Launched;
    internal static Func<string, string?>? SavePath;
#endif
    /// <param name="named">With the date and the sender of its email in the name that is offered.</param>
    public async Task SaveAsync(AttachmentItem item, bool named = false)
    {
        var name = Files.SafeName(item.Name); string? path; var naming = Naming.Of(item.From, desk.Pref); if (named && naming != null) { naming.Dated = naming.Signed = true; name = naming.Apply(name); }
#if CHECKS
        if (SavePath != null) path = SavePath(name); else
#endif
            path = FilePick.Save(window, "Save attachment", name, naming: naming);
        if (path == null || await LoadAsync(item) is not { } bytes) return;
        await desk.Guard(async () => { await WriteAsync(path, bytes, item.From); FileManager.Saved(desk, window, [path]); }, $"Could not save {item.Name}.");
    }
    public async Task SaveAllAsync()
    {
        string? folder; var naming = Naming.Of(items.FirstOrDefault()?.From, desk.Pref);
#if CHECKS
        if (SavePath != null) folder = SavePath(""); else
#endif
            folder = FilePick.Folder(window, "Save all attachments", naming);
        if (folder == null) return;
        var saved = new List<string>(); var failed = new List<string>();
        foreach (var item in items.Where(i => i.Kind != AttachmentKind.CloudLink))
        {
            var bytes = await LoadAsync(item);
            // Two attachments may share a name. Both are kept.
            if (bytes == null || !await desk.Guard(async () => { string path = Files.Free(folder, naming?.Apply(item.Name) ?? item.Name); await WriteAsync(path, bytes, item.From); saved.Add(path); }, $"Could not save {item.Name}.")) failed.Add(item.Name);
        }
        if (failed.Count > 0) desk.Say($"Saved {saved.Count} of {saved.Count + failed.Count}. Not saved: {string.Join(", ", failed)}", problem: true);
        if (saved.Count > 0) FileManager.Saved(desk, window, saved, "attachment");
    }
    async Task WriteAsync(string path, byte[] bytes, MessageHeader? from)
    {
        // A failed save must not leave half a file under the final name.
        var part = path + "." + Guid.NewGuid().ToString("N")[..6] + ".part";
        try { await File.WriteAllBytesAsync(part, bytes); File.Move(part, path, true); }
        catch { File.Delete(part); throw; }
        string? code = from == null ? null : desk.Saved.Code(); await Files.MarkFromInternetAsync(path, code); await desk.Saved.NoteAsync(code, path, bytes, from);
    }
    /// <summary>A file on its way to another program or folder. Where it ends up nobody says, but its mark goes along.</summary>
    async Task<string> PassingAsync(AttachmentItem item, byte[] bytes)
    {
        string? code = item.From == null ? null : desk.Saved.Code(); var path = await desk.TemporaryAsync(item.Name, bytes, code); await desk.Saved.NoteAsync(code, null, bytes, item.From); return path;
    }
    async Task CopyAsync(AttachmentItem item)
    {
        if (await LoadAsync(item) is not { } bytes) return;
        await desk.Guard(async () =>
        {
            var files = new System.Collections.Specialized.StringCollection { await PassingAsync(item, bytes) };
            Clipboard.SetFileDropList(files); desk.Say("Copied " + item.Name);
        }, "Could not copy the file.");
    }
#if CHECKS
    /// <summary>What Windows would be given to drag. A check has no hand on the button.</summary>
    internal static Action<DataObject>? Dragged;
#endif
    /// <summary>Whether the button that drags is held right now, whichever window the mouse is over: the text of an email is a window of its own.</summary>
    static bool Holding => GetAsyncKeyState(GetSystemMetrics(23) != 0 ? 2 : 1) < 0;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int which);
    internal async Task DragAsync(FrameworkElement from, AttachmentItem item)
    {
        if (item.Kind == AttachmentKind.CloudLink) { DragDrop.DoDragDrop(from, new DataObject(DataFormats.UnicodeText, item.Url ?? ""), DragDropEffects.Copy); return; }
        var began = Stopwatch.GetTimestamp(); if (await LoadAsync(item) is not { } bytes) return;
        await desk.Guard(async () =>
        {
            var data = new DataObject(); data.SetFileDropList([await PassingAsync(item, bytes)]);
#if CHECKS
            if (Dragged != null) { Dragged(data); return; }
#endif
            // A large file can take longer than anybody holds the button. The next time it is there at once.
            if (Holding) DragDrop.DoDragDrop(from, data, DragDropEffects.Copy); else if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > 400) desk.Say($"{item.Name} is here now. Drag it once more.");
        }, "Could not drag the file.");
    }
    async Task PreviewAsync(AttachmentItem item)
    {
        if (await LoadAsync(item) is not { } bytes) return;
        await desk.Guard(() =>
        {
            FrameworkElement view;
            if (Path.GetExtension(item.Name).ToLowerInvariant() is ".txt" or ".csv" or ".log" or ".md")
            {
                using var reader = new StreamReader(new MemoryStream(bytes, 0, Math.Min(bytes.Length, 2_000_000)), detectEncodingFromByteOrderMarks: true);
                view = new TextBox { Text = reader.ReadToEnd(), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0), Padding = new(16) }.Named(item.Name);
            }
            else
            {
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 2400; image.StreamSource = new MemoryStream(bytes); image.EndInit(); image.Freeze();
                view = new Image { Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(16) }.Named(item.Name);
            }
            new PreviewWindow(desk, item.Name, view) { Owner = window }.Show();
            return Task.CompletedTask;
        }, $"Could not preview {item.Name}.");
    }
}

sealed class PreviewWindow : FrameWindow
{
    public PreviewWindow(Desk desk, string name, FrameworkElement view) : base(desk, name, 900, 680, 360, 260)
    {
        Caption(name, "\uE8FF"); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Root.DockIn(new Border { Child = view }.Tint("Paper"));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }
}

public static class Links
{
    /// <summary>Only web and mail links leave Correspo, and only after a click. The full address is shown first when the text hides it.</summary>
    public static void Open(FrameWindow owner, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) { owner.Desk.Say("That link isn't a valid web address.", problem: true); return; }
        Open(owner, uri);
    }
    public static void Open(FrameWindow owner, Uri uri)
    {
        if (uri.Scheme == Uri.UriSchemeMailto) { _ = MailTo.ComposeAsync(owner, uri.OriginalString); return; }
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) { owner.Desk.Say("Correspo only opens web and email links from messages.", problem: true); return; }
        // Practice mail points at reserved domains. Opening them would only show a browser error.
        string host = uri.IdnHost.ToLowerInvariant();
        if (host.EndsWith(".example") || host.EndsWith(".invalid") || host.EndsWith(".test")) { owner.Desk.Say("Practice link: " + uri.AbsoluteUri); return; }
        if (Dialog.Ask(owner, "Open this link?", uri.AbsoluteUri, "Open", "Cancel") == 0) Browse(owner, uri);
    }
    /// <summary>Opens a page that Correspo itself names on a button, so the question was asked already.</summary>
    public static void Browse(FrameWindow owner, Uri uri)
    {
#if CHECKS
        // A check never opens a browser.
        AccountSetup.Browser?.Invoke(uri); _ = owner;
#else
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { owner.Desk.Say("Windows could not open the link.", problem: true); }
#endif
    }
}

public static class Pasteboard
{
    public static void Set(Desk desk, string text)
    {
        try { Clipboard.SetDataObject(text, true); }
        catch (System.Runtime.InteropServices.COMException) { desk.Say("The clipboard is in use by another app. Try again.", problem: true); }
    }
}

public static class MailTo
{
    /// <param name="account">The account it is sent from, or null for the usual one.</param>
    public static async Task ComposeAsync(FrameWindow owner, string link, string? account = null)
    {
        var (to, cc, subject, body) = Parse(link);
        await owner.Desk.ComposeAsync(owner, ComposeMode.New, null, account, adjust: d => Task.FromResult(d with
        {
            To = to, Cc = cc, Subject = subject.Length > 0 ? subject : d.Subject,
            Html = body.Length > 0 ? string.Concat(body.ReplaceLineEndings("\n").Split('\n').Select(l => $"<p>{(l.Length == 0 ? "<br>" : System.Net.WebUtility.HtmlEncode(l))}</p>")) + d.Html : d.Html
        }));
    }
    /// <summary>Reads recipients, subject and body. Attachment and Bcc fields in a link are ignored on purpose.</summary>
    internal static (List<MailAddress> To, List<MailAddress> Cc, string Subject, string Body) Parse(string link)
    {
        var rest = link["mailto:".Length..]; int q = rest.IndexOf('?');
        var to = Recipients.Read(Uri.UnescapeDataString(q < 0 ? rest : rest[..q])).People.ToList(); var cc = new List<MailAddress>(); string subject = "", body = "";
        if (q >= 0)
            foreach (var part in rest[(q + 1)..].Split('&'))
            {
                int eq = part.IndexOf('='); if (eq < 0) continue;
                var value = Uri.UnescapeDataString(part[(eq + 1)..].Replace("+", "%2B"));
                switch (part[..eq].ToLowerInvariant())
                {
                    case "to": to.AddRange(Recipients.Read(value).People); break;
                    case "cc": cc.AddRange(Recipients.Read(value).People); break;
                    case "subject": subject = value.ReplaceLineEndings(" "); break;
                    case "body": body = value; break;
                }
            }
        return (to, cc, subject, body);
    }
}
