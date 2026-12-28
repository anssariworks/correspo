using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Condition = System.Windows.Automation.Condition;

namespace Correspo.Shell;

/// <summary>
/// Stands in place of the last row of Foldera's Quick Picker while a folder is chosen in it: what is being saved, where to, and the button that does it.
/// Quick Picker only hands over files, so what it shows is read the way a screen reader does. Nothing in Foldera is changed.
/// </summary>
internal sealed class FolderBar : Window
{
    readonly string own, action; readonly bool named; readonly IReadOnlyList<(string Name, string End)> kinds; int kind;
    readonly TextBox name = new(); readonly TextBlock into = LabelText("", "Sub"), place = LabelText("", "Ink", 14, true), way = LabelText("", "Sub", 12); readonly UIElement icon = Symbol(Icons.Folder, "Accent");
    readonly Naming? naming; Button? date, sender;
    readonly Button accept; readonly TextBlock acceptText, ending = LabelText("", "Sub");
    string? folder, agreed; bool taken; double scale;
    /// <summary>The button was pressed. What the picker shows is read once more before anything is saved, because it may have moved on since the row last heard.</summary>
    public bool Pressed { get; private set; }
    /// <summary>The row has a name to write, so it takes the keyboard when it appears, as the name does in Windows' own window.</summary>
    public bool Writes => named;
    /// <summary>When the row was last pressed, in the computer's own count. Until something else is touched after that, the keyboard belongs here.</summary>
    public uint? Held { get; private set; }
    /// <summary>The file to write, or the folder when no name was asked for. Null until the button has been pressed.</summary>
    public string? Chosen { get; private set; }
    /// <summary>Cancel or Escape was pressed.</summary>
    public bool Refused { get; private set; }
    internal string? Folder => folder;
    internal TextBox Box => name;
    internal Button Accept => accept;
    internal ContextMenu? Offered { get; private set; }
    internal string Says => string.Join(' ', new[] { into, place }.Where(t => t.IsVisible).Select(t => t.Text));

    /// <param name="suggested">The name the file gets unless another is written. Null when only a folder is asked for.</param>
    /// <param name="kind">The extension a name without it gets, such as .pdf, or nothing.</param>
    /// <param name="naming">The email it comes with, whose date and sender a button each adds to the name.</param>
    /// <param name="kinds">The kinds of file it can be written as. None for a file that is saved as it is.</param>
    public FolderBar(string title, string? suggested, IReadOnlyList<(string Name, string End)> kinds, string action, Naming? naming = null)
    {
        this.naming = naming is { Sender.Length: > 0 } ? naming : null; this.kinds = kinds; this.action = action; named = suggested != null; own = Path.GetExtension(suggested ?? ""); Title = title;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.Manual; Width = Height = 1;
        UseLayoutRounding = true; FontFamily = Type.Text; this.Tint("Bar"); AutomationProperties.SetName(this, title);
        acceptText = LabelText(action, "OnAccent", 14, true);
        accept = Btn(action, acceptText, Take, "Primary").Id("Folder.Accept"); accept.MinWidth = 106; accept.Height = 35; accept.ToolTip = null;
        var cancel = Btn("Cancel", LabelText("Cancel"), () => Refused = true).Id("Folder.Cancel"); cancel.Height = 35; cancel.MinWidth = 76; cancel.Margin = new(Space.X2, 0, Space.X2, 0); cancel.ToolTip = null;
        var row = new DockPanel { Margin = new(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; row.DockIn(accept, Dock.Right); row.DockIn(cancel, Dock.Right);
        var where = Line(into, icon, place); into.Margin = new(0, 0, Space.X2, 0); ((FrameworkElement)icon).Margin = new(0, 0, Space.X2, 0); where.VerticalAlignment = VerticalAlignment.Center;
        if (named)
        {
            // Only what the row takes from the picker counts here, not what the rest of Correspo looks like.
            name.Bare(); name.SetResourceReference(ForegroundProperty, "Ink"); name.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink"); name.SetResourceReference(TextBoxBase.SelectionBrushProperty, "AccentFill"); name.Text = suggested!; name.Settled(); name.VerticalContentAlignment = VerticalAlignment.Center; name.Named("File name").Id("Folder.Name");
            name.TextChanged += (_, _) => { int typed = Kind(name.Text.Trim()); if (typed >= 0) kind = typed; Say(); }; name.GotKeyboardFocus += (_, _) => { if (name.SelectionLength == 0) name.Select(0, Path.GetFileNameWithoutExtension(name.Text).Length); };
            var field = new DockPanel(); ending.VerticalAlignment = VerticalAlignment.Center; ending.Margin = new(Space.X2, 0, 0, 0);
            if (kinds.Count > 1)
            {
                Button type = null!; type = Btn("File type", Line(ending, Symbol(Icons.ChevronDown, "Sub", 8)), () => Offered = Pop(type, kinds.Select((k, i) => Option($"{k.Name} ({k.End})", () => Choose(i), check: i == kind)), PlacementMode.Top)).Id("Folder.Kind");
                type.Height = 27; type.Padding = new(Space.X1, 0, Space.X2, 0); type.Margin = new(Space.X2, 0, -Space.X2, 0); ending.Margin = new(Space.X1, 0, Space.X2, 0); field.DockIn(type, Dock.Right);
            }
            else field.DockIn(ending, Dock.Right);
            if (this.naming is { } add)
            {
                sender = Adds("sender", Icons.Person, () => { name.Text = add.TurnSender(name.Text.Trim()); Written(); }); date = Adds("date", Icons.Calendar, () => { name.Text = add.TurnDate(name.Text.Trim()); Written(); });
                field.DockIn(sender, Dock.Right); field.DockIn(date, Dock.Right);
            }
            field.DockIn(name);
            var frame = new Border { Child = field, Height = 35, BorderThickness = new(1), CornerRadius = new(8), Padding = new(Space.X3, 0, Space.X3, 0), MinWidth = 120, Cursor = Cursors.IBeam }.Tint("Paper"); frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            frame.MouseLeftButtonDown += (_, _) => name.Focus();
            // A press here has to bring the keyboard along, whatever Windows makes of a row that belongs to one program and lies on the window of another.
            frame.PreviewMouseLeftButtonDown += (_, e) => { if (e.OriginalSource is DependencyObject at && Ancestor<Button>(at) == null) { Claim(); if (!name.IsKeyboardFocused) name.Focus(); } };
            place.MaxWidth = 260; where.Margin = new(Space.X3, 0, Space.X2, 0); row.DockIn(where, Dock.Right); row.DockIn(frame);
        }
        else
        {
            if (this.naming is { } all)
            {
                sender = Adds("sender", Icons.Person, () => { all.Signed = !all.Signed; Say(); }); date = Adds("date", Icons.Calendar, () => { all.Dated = !all.Dated; Say(); });
                row.DockIn(sender, Dock.Right); row.DockIn(date, Dock.Right);
            }
            way.TextTrimming = TextTrimming.CharacterEllipsis; way.Margin = new(Space.X3, 1, Space.X2, 0); row.DockIn(where); row.DockIn(way);
        }
        Content = row; PreviewKeyDown += (_, e) => Keys(e); PreviewMouseDown += (_, _) => { Held = (uint)Environment.TickCount; Claim(); };
        SourceInitialized += (_, _) => { nint h = new WindowInteropHelper(this).Handle; _ = SetWindowLongPtr(h, -20, GetWindowLongPtr(h, -20) | 0x80); };
        Say();
    }
    Button Adds(string what, string glyph, Action run) { var b = IconButton(what, glyph, run).Id("Folder." + what); b.Width = b.Height = 27; b.MinWidth = b.MinHeight = 0; b.Padding = new(0); b.Margin = new(Space.X1, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Center; return b; }
    void Written() { Claim(); name.Focus(); name.Select(name.Text.Length, 0); }
    /// <summary>Each of the two buttons says what it does next, and is filled while its part is in the name.</summary>
    void Tell()
    {
        if (naming is not { } n || date == null || sender == null) return; string text = name.Text.Trim(), many = named ? "the name" : "every name";
        Of(date, named ? n.HasDate(text) : n.Dated, named ? "date, " + n.Date : "date of the email"); Of(sender, named ? n.HasSender(text) : n.Signed, named ? "sender, " + n.Sender : "sender");
        void Of(Button b, bool on, string what) { b.IsEnabled = !named || text.Length > 0; b.Named(on ? $"Take the {what.Split(',')[0]} out of {many}" : $"Add the {what} to {many}"); b.ToolTip = AutomationProperties.GetName(b); if (on) b.SetResourceReference(BackgroundProperty, "Hover"); else b.ClearValue(BackgroundProperty); }
    }
    void Keys(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Refused = true; }
        // A file that is there already isn't replaced by the key that ends the name. The button is reached first, and says so.
        else if (e.Key == Key.Enter && name.IsKeyboardFocused) { e.Handled = true; if (taken) accept.Focus(); else if (accept.IsEnabled) Take(); }
    }
    /// <summary>Makes this the window the keyboard writes in.</summary>
    public void Claim() { SetForegroundWindow(new WindowInteropHelper(this).Handle); if (!IsActive) Activate(); }
    int Kind(string text) { for (int i = 0; i < kinds.Count; i++) if (text.EndsWith(kinds[i].End, StringComparison.OrdinalIgnoreCase)) return i; return -1; }
    void Choose(int next)
    {
        var text = name.Text.Trim(); if (Kind(text) is >= 0 and var old) text = text[..^kinds[old].End.Length];
        kind = next; name.Text = text + kinds[next].End; Claim(); name.Focus(); name.Select(0, text.Length);
    }
    /// <summary>What is added to a name that was written without the end that says what kind of file it is. "Cover v1.2" has none: no program on the PC knows a ".2" file.</summary>
    string Ending => name.Text.Trim() is not { Length: > 0 } n ? "" : kinds.Count > 0 ? Kind(n) < 0 ? kinds[kind].End : "" : own.Length > 0 && !(Path.GetExtension(n) is { Length: > 1 } e && (e.Equals(own, StringComparison.OrdinalIgnoreCase) || Known(e))) ? own : "";
    static bool Known(string end) { try { using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(end); return key != null; } catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return true; } }
    /// <summary>The name as it will be written.</summary>
    string Final => name.Text.Trim() + Ending;
    void Take()
    {
        Say(); if (accept.IsEnabled) { agreed = taken ? Path.Combine(folder!, Final) : null; Pressed = true; }
    }
    /// <summary>Ends the choice with the folder the picker has now. A file there is replaced only when the button said so about that very file.</summary>
    public void Settle()
    {
        Pressed = false; Say(); if (!accept.IsEnabled || folder == null) return;
        string target = named ? Path.Combine(folder, Final) : folder; if (!taken || string.Equals(target, agreed, StringComparison.OrdinalIgnoreCase)) Chosen = target;
    }
    static string Short(string path) => Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } s ? s : path;
    void Say()
    {
        string? wrong = null; taken = false; bool ready = folder != null;
        if (named && Final.Length == 0) ready = false;
        else if (named && (Final.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Final.EndsWith('.'))) { ready = false; wrong = "A name can't contain \\ / : * ? \" < > | or end in a dot"; }
        else if (named && folder != null)
        {
            var target = Path.Combine(folder, Final); taken = File.Exists(target);
            if (Directory.Exists(target)) { ready = false; wrong = "A folder there has this name"; }
        }
        into.Text = wrong ?? (folder == null ? "Choose a folder" : taken ? "Already in" : named ? "in" : ""); into.SetResourceReference(TextBlock.ForegroundProperty, wrong != null || taken ? "Problem" : "Sub"); into.Show(into.Text.Length > 0);
        bool shown = folder != null && wrong == null; icon.Show(shown); place.Show(shown); way.Show(shown);
        if (folder != null) { place.Bidi(Short(folder)); place.ToolTip = folder; way.Text = Short(folder) == folder ? "" : folder; way.ToolTip = folder; }
        ending.Text = kinds.Count > 1 ? kinds[kind].End : Ending; ending.Show(ending.Text.Length > 0);
        Tell(); acceptText.Text = taken ? "Replace" : action; accept.Named(acceptText.Text); accept.IsEnabled = ready;
    }
    /// <summary>Takes the colours the picker shows, so that the row looks like the rest of the window it lies on.</summary>
    public void Dress(PickerTone tone)
    {
        foreach (var (key, colour) in Palette.ColorsFor("Custom", $"#{tone.Accent.R:X2}{tone.Accent.G:X2}{tone.Accent.B:X2}", tone.Page)) Paint(key, colour);
        Paint("Bar", tone.Bar); Paint("Accent", tone.Accent); Paint("AccentMark", tone.Accent); if (Palette.Ratio(tone.Page, tone.Accent) >= 4.5) Paint("OnAccent", tone.Page);
        void Paint(string key, Color colour) { var b = new SolidColorBrush(colour); b.Freeze(); Resources[key] = b; }
    }
    public void Into(string? place) { if (folder == place) return; folder = place; Say(); }

    /// <summary>Lies over the last row, as wide as it and at its size, or hides.</summary>
    public void Lie(Int32Rect area, double size, bool seen)
    {
        if (!seen) { if (IsVisible) Hide(); return; }
        if (!IsVisible) Show();
        nint h = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(h, out var now) || now.Left != area.X || now.Top != area.Y || now.Right - now.Left != area.Width || now.Bottom - now.Top != area.Height) SetWindowPos(h, 0, area.X, area.Y, area.Width, area.Height, 0x14);
        double want = size / VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (Math.Abs(want - scale) > .01) { scale = want; ((FrameworkElement)Content).LayoutTransform = new ScaleTransform(want, want); }
    }
    internal struct Edges { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Edges edges);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
}

/// <summary>What Quick Picker shows at a moment.</summary>
/// <param name="Row">Its last row, on the screen.</param>
/// <param name="Size">How large it draws, 1 being 96 dots to the inch and text at its usual size.</param>
/// <param name="Folder">The folder that is open in it, or the one that is selected there.</param>
/// <param name="Use">The button that hands a file over, and whether it can be pressed.</param>
internal sealed record PickerView(Rect Row, double Size, string? Folder, Rect Use = default, bool Ready = false)
{
    /// <summary>Asks the picker, which takes a moment, so never on the thread that draws. Null while it has no answer.</summary>
    public static PickerView? Read(nint window)
    {
        try
        {
            var cache = new CacheRequest(); cache.Add(AutomationElement.NameProperty); cache.Add(AutomationElement.BoundingRectangleProperty); cache.Add(AutomationElement.ControlTypeProperty); cache.Add(AutomationElement.IsEnabledProperty);
            using (cache.Activate())
            {
                var whole = AutomationElement.FromHandle(window); var parts = All(whole, Condition.TrueCondition);
                if (parts.FirstOrDefault(p => Is(p, ControlType.Button) && p.Cached.Name.StartsWith("Cancel", StringComparison.Ordinal)) is not { } cancel) return null;
                Rect at = cancel.Cached.BoundingRectangle; double middle = at.Top + at.Height / 2, top = whole.Cached.BoundingRectangle.Top;
                var row = parts.Select(p => p.Cached.BoundingRectangle).Where(b => !b.IsEmpty && Math.Abs(b.Top + b.Height / 2 - middle) < at.Height * .6).Aggregate(at, Rect.Union);
                var use = parts.Where(p => Is(p, ControlType.Button) && p.Cached.BoundingRectangle is var b && b.Left >= at.Right - 1 && Math.Abs(b.Top - at.Top) < 3).OrderBy(p => p.Cached.BoundingRectangle.Left).LastOrDefault();
                Rect fill = use?.Cached.BoundingRectangle ?? default; bool ready = use?.Cached.IsEnabled == true;
                double size = at.Height / 35; row = new(row.Left - 8 * size, middle - 23 * size, row.Width + 16 * size, 46 * size);
                // The path of the folder in use stands below the tabs, one button for each folder on the way, the last one being the folder itself.
                var panes = parts.Where(p => Is(p, ControlType.Pane)).ToList(); string? folder = null;
                foreach (var pane in panes.Where(p => p.Cached.BoundingRectangle is var b && b.Height < at.Height * 2 && b.Top > top + at.Height / 2).OrderBy(p => p.Cached.BoundingRectangle.Top))
                    if (All(pane, buttons) is { Count: > 0 } way) { folder = way[^1].Cached.Name; break; }
                if (folder == null || !Path.IsPathFullyQualified(folder)) return new(row, size, null, fill, ready);
                // One folder selected in it is the one that is meant.
                foreach (var pane in panes.Where(p => p.Cached.BoundingRectangle.Height >= at.Height * 2))
                    if (All(pane, lists).FirstOrDefault(l => string.Equals(l.Cached.Name, folder, StringComparison.OrdinalIgnoreCase)) is { } list)
                    {
                        if (list.TryGetCurrentPattern(SelectionPattern.Pattern, out var found) && ((SelectionPattern)found).Current.GetSelection() is [var one] && one.Current.Name.Split('\n') is [var name, .., "Folder"] && Path.Combine(folder, name) is var inner && Directory.Exists(inner)) folder = inner;
                        break;
                    }
                return new(row, size, folder, fill, ready);
            }
        }
        // The picker closed, or was too busy to answer.
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
    }
    static readonly PropertyCondition buttons = new(AutomationElement.ControlTypeProperty, ControlType.Button), lists = new(AutomationElement.ControlTypeProperty, ControlType.List);
    static List<AutomationElement> All(AutomationElement of, Condition what) => [.. of.FindAll(TreeScope.Children, what).Cast<AutomationElement>()];
    static bool Is(AutomationElement e, ControlType type) => e.Cached.ControlType == type;
}
