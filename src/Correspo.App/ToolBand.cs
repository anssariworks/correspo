using System.Globalization;
using Correspo.Surface;
using static Correspo.Shell.ToolSigns;

namespace Correspo.Shell;

/// <summary>
/// The tools of the writing window: what they are, how they stand, and what the text under the caret makes of them. It works on the text alone.
/// The large buttons at its end open things that only the draft knows, so the draft says what they do.
/// </summary>
sealed class ToolBand : Border
{
    readonly Desk desk; readonly FrameWindow window; readonly MailEditorView editor;
    /// <summary>What is started here and belongs to the draft: its files, its signature and everything under More.</summary>
    internal required Func<FrameworkElement, Task> OfferFiles; internal required Func<Button, Task> SignatureMenu; internal required Func<IEnumerable<Control>> MoreMenu;
    internal required Func<Task> AttachPicture; internal required Action PickPicture;
    /// <summary>Undo, or Redo with false. It can be meant for an address line or the subject.</summary>
    internal required Action<bool> Turn;
    internal ToolPopups Popups { get; }
    internal Button Attach => attach; internal Button Link => link; internal Button Picture => picture; internal Button Sign => sign; internal Button More => more;
    /// <summary>One of the two lists is open.</summary>
    internal bool IsOpen => fonts.IsDropDownOpen || sizes.IsDropDownOpen;

    public ToolBand(Desk desk, FrameWindow window, MailEditorView editor) { this.desk = desk; this.window = window; this.editor = editor; Popups = new(window); BuildTools(); }

    /// <summary>A few tools that belong together. A band too narrow for all of them hands whole groups to More, from the right.</summary>
    sealed class ToolGroup(FrameworkElement view, int row, string kind, Func<IEnumerable<Control>> menu)
    {
        public FrameworkElement View => view; public int Row => row;
        /// <summary>The heading these tools go under in More: Text, Paragraph or Clipboard.</summary>
        public string Kind => kind;
        /// <summary>Tools nobody should have to look for. They stay until Signature and Link have gone into More as well.</summary>
        public Func<IEnumerable<Control>> Menu => menu;
        /// <summary>How wide they are, and how wide where the tools stand closer.</summary>
        public double Width, Close; public bool Shed;
    }
    /// <summary>
    /// How the things that are put into a message stand at the end of the tools. Attach is one tall button at the very edge, beside all the rows, and the others stand before it, each on a row of the tools.
    /// They have their words where there is room to spare. In a low window everything stands in one row.
    /// </summary>
    internal enum Shape { Wide, Slim, Low }
    static readonly (string Colour, string Name)[] inks = [("#1B1B1B", "Black"), ("#595959", "Grey"), ("#C00000", "Dark red"), ("#E8590C", "Orange"), ("#9A6700", "Brown"), ("#107C41", "Green"), ("#0B7285", "Teal"), ("#0B63B6", "Blue"), ("#5F3DC4", "Purple"), ("#A61E4D", "Pink")];
    static readonly (string Colour, string Name)[] markers = [("transparent", "No highlight"), ("#FFF59D", "Yellow"), ("#C8E6C9", "Green"), ("#B3E5FC", "Blue"), ("#F8BBD0", "Pink"), ("#FFE0B2", "Orange"), ("#E1BEE7", "Purple"), ("#D7DBDF", "Grey")];
    static readonly string[] sizeNames = ["8", "9", "10", "10.5", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48"];
    static readonly Size open = new(double.PositiveInfinity, double.PositiveInfinity);
    readonly Border inkBar = PenBar(), markerBar = PenBar();
    readonly Decorator alignFace = new(), directionFace = new();
    Button undo = null!, redo = null!, cut = null!, copy = null!, painter = null!;
    bool keepPainting;
    const string justified = "M2,3 H14 M2,6.3 H14 M2,9.6 H14 M2,12.9 H14";
    static double ToolHeight => Metric.IconButton;
    readonly StackPanel[] lines = [Line(), Line(), Line()];
    readonly Grid side = new();
    readonly List<ToolGroup> groups = [];
    /// <summary>Every tool in the rows, its arrow included.</summary>
    readonly List<Button> small = [];
    readonly Dictionary<string, Button> toggles = [];
    /// <summary>The width of each with its word.</summary>
    readonly Dictionary<Button, double> wide = [];
    /// <summary>The width of Attach when it is as low as a tool and has its word beside it.</summary>
    double flat;
    /// <summary>Those of them the band has no room for. More offers them.</summary>
    readonly HashSet<Button> stowed = [];
    readonly ComboBox fonts = new(), sizes = new();
    Button attach = null!, link = null!, picture = null!, sign = null!, more = null!;
    /// <summary>What the two pens hold: the colours chosen last, as in Outlook.</summary>
    string ink = "#C00000", marker = "#FFF59D";
    string aligned = "left"; bool rightToLeft;
    bool reflecting, gauged, close;
    /// <summary>The height of one row of tools.</summary>
    double rowHeight;
    internal Shape Standing { get; private set; }

    internal void Exec(EditorCommand command, string? value = null) => _ = desk.Guard(() => editor.ExecAsync(command, value), "Could not apply the formatting.");
    void SetFont(string name) { Exec(EditorCommand.Font, WritingFonts.With(name)); if (editor.Ready) _ = editor.FocusAsync(false); }
    void SetSize(string points) { Exec(EditorCommand.Size, points); if (editor.Ready) _ = editor.FocusAsync(false); }
    void SetInk(string colour) { ink = colour; inkBar.Background = ColorOf(colour); Exec(EditorCommand.Color, colour); }
    void SetMarker(string colour)
    {
        if (colour != "transparent") { marker = colour; markerBar.Background = ColorOf(colour); }
        Exec(EditorCommand.Highlight, colour);
    }
    void BuildTools()
    {
        // The small tools leave the keyboard in the text, so a click on Bold doesn't take the caret away.
        Button Fmt(string hint, object icon, Action run, string id, string? toggle = null)
        {
            var b = (icon is string glyph ? IconButton(hint, glyph, run) : IconButton(hint, (UIElement)icon, run)).Id("Format." + id); b.Focusable = false; small.Add(b);
            if (toggle != null) toggles[toggle] = b;
            return b;
        }
        Button Cmd(string hint, object icon, EditorCommand command, string? toggle = null) => Fmt(hint, icon, () => Exec(command), command.ToString(), toggle);
        MenuItem Item(string name, EditorCommand command, string shortcut = "", bool? check = null, string? value = null, UIElement? icon = null, bool enabled = true) =>
            Option(name, () => { Exec(command, value); if (editor.Ready) _ = editor.FocusAsync(false); }, shortcut, check, enabled, icon).Id("Menu." + command + (value is null ? "" : "." + value));
        void Group(int row, string kind, Func<IEnumerable<Control>> menu, params UIElement[] tools)
        {
            var view = Line(tools);
            lines[row].Children.Add(view); groups.Add(new(view, row, kind, menu));
        }
        // A pen puts on the colour it holds. The arrow beside it changes the colour.
        FrameworkElement Pen(string hint, string choose, string glyph, Border bar, string id, Action apply, (string Colour, string Name)[] colours, Action<string> set)
        {
            var pen = Fmt(hint, PenFace(glyph, bar), apply, id + "Pen");
            var arrow = Fmt(choose, Symbol(Icons.ChevronDown, "Sub", 8), () => Popups.Swatches(pen, colours, set), id); arrow.Width = Space.X4;
            return Line(pen, arrow);
        }

        // A button that opens a short list: its picture where every tool has it, and the arrow where every arrow stands. The keyboard goes back to the text with the choice.
        Button Drop(string hint, FrameworkElement icon, string id, Func<IEnumerable<Control>> items)
        {
            var face = new Border { Child = icon }; face.SetResourceReference(WidthProperty, "IconButtonSize"); icon.HorizontalAlignment = HorizontalAlignment.Center;
            var arrow = new Border { Width = Space.X4, Child = Symbol(Icons.ChevronDown, "Sub", 8) }; ((FrameworkElement)arrow.Child).HorizontalAlignment = HorizontalAlignment.Center;
            Button b = null!; b = Fmt(hint, Line(face, arrow), () => Pop(b, items()), id); b.Width = double.NaN; b.Padding = new(0); return b;
        }

        // A list button makes the kind of list used last. The arrow beside it changes the bullet or the numbers.
        FrameworkElement Listed(Button make, string choose, string id, Func<IEnumerable<Control>> items)
        {
            Button arrow = null!; arrow = Fmt(choose, Symbol(Icons.ChevronDown, "Sub", 8), () => Pop(make, items()), id); arrow.Width = Space.X4; return Line(make, arrow);
        }
        IEnumerable<Control> BulletItems() => TextMenus.Bullets(editor.State, Mark, window); IEnumerable<Control> NumberItems() => TextMenus.Numbers(editor.State, Mark, window);
        void Mark(EditorCommand command, string? style) { Exec(command, style); if (editor.Ready) _ = editor.FocusAsync(false); }

        fonts.IsEditable = sizes.IsEditable = true; fonts.Width = FontLeast; fonts.Padding = sizes.Padding = new(Space.X2, 0, 0, 0); sizes.Margin = new(Space.X1, 0, 0, 0);
        fonts.VerticalAlignment = sizes.VerticalAlignment = VerticalAlignment.Center; fonts.Named("Font").Id("Format.Font"); sizes.Named("Font size").Id("Format.Size");
        // The theme makes room in these boxes for a row of its own height. Here they are as low as the tools beside them, a size needs its few digits whole, and a long name of a font ends before the arrow.
        foreach (var box in new[] { fonts, sizes }) box.Loaded += (_, _) => { if (box.Template.FindName("PART_EditableTextBox", box) is TextBox field) { field.MinHeight = 0; field.MinWidth = 0; field.Margin = new(0); field.Padding = new(Space.X2, 0, box == fonts ? 26 : 0, 0); field.VerticalAlignment = VerticalAlignment.Stretch; field.VerticalContentAlignment = VerticalAlignment.Center; } };
        foreach (var f in WritingFonts.Offered) fonts.Items.Add(f);
        foreach (var s in sizeNames) sizes.Items.Add(s);
        fonts.SelectionChanged += (_, _) => { if (!reflecting && fonts.SelectedItem is string f) SetFont(f); };
        sizes.SelectionChanged += (_, _) => { if (!reflecting && sizes.SelectedItem is string s) SetSize(s); };
        // Tab takes the name the box has completed, as Enter does. With the name of the text already in it there is nothing to take, and Tab goes on.
        fonts.PreviewKeyDown += (_, e) => { if ((e.Key == Key.Enter || e.Key == Key.Tab && Keyboard.Modifiers == 0 && fonts.Text.Trim() != editor.State.Font) && fonts.Text.Trim().Length > 0) { e.Handled = true; SetFont(fonts.Text.Trim()); } };
        sizes.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && double.TryParse(sizes.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v is >= 1 and <= 400) { e.Handled = true; SetSize(v.ToString(CultureInfo.InvariantCulture)); } };
        inkBar.Background = ColorOf(ink); markerBar.Background = ColorOf(marker);

        // Each short list, the same under its button and in More.
        IEnumerable<Control> CaseItems() => [Item("Sentence case.", EditorCommand.ChangeCase, value: "sentence"), Item("lowercase", EditorCommand.ChangeCase, value: "lower"), Item("UPPERCASE", EditorCommand.ChangeCase, value: "upper"),
            Item("Capitalize Each Word", EditorCommand.ChangeCase, value: "capitalize"), Item("tOGGLE cASE", EditorCommand.ChangeCase, value: "toggle")];
        IEnumerable<Control> StyleItems() => new[] { ("Normal", "normal"), ("Heading 1", "heading1"), ("Heading 2", "heading2"), ("Heading 3", "heading3") }.Select(s => (Control)Item(s.Item1, EditorCommand.Style, check: editor.State.Style == s.Item2, value: s.Item2));
        IEnumerable<Control> AlignItems() => [Item("Align left", EditorCommand.AlignLeft, "Ctrl+L", aligned == "left", icon: Symbol(Icons.AlignLeft)), Item("Centre", EditorCommand.AlignCenter, "Ctrl+E", aligned == "center", icon: Symbol(Icons.AlignCentre)),
            Item("Align right", EditorCommand.AlignRight, "Ctrl+R", aligned == "right", icon: Symbol(Icons.AlignRight)), Item("Justify", EditorCommand.Justify, "Ctrl+J", aligned == "justify", icon: Drawn(justified))];
        IEnumerable<Control> SpacingItems() =>
        [
            .. new[] { "1", "1.15", "1.5", "2", "2.5", "3" }.Select(s => (Control)Item(double.Parse(s, CultureInfo.InvariantCulture).ToString("0.0#"), EditorCommand.LineSpacing, check: Math.Abs(editor.State.Spacing - double.Parse(s, CultureInfo.InvariantCulture)) < 0.01, value: s)),
            new Separator(), Item("Space before paragraph", EditorCommand.LineSpacing, check: editor.State.SpaceBefore, value: "before"), Item("Space after paragraph", EditorCommand.LineSpacing, check: editor.State.SpaceAfter, value: "after")
        ];
        IEnumerable<Control> DirectionItems() => [Item("Left-to-right", EditorCommand.LeftToRight, "Ctrl+Left Shift", !editor.State.RightToLeft, icon: DirectionIcon(false)), Item("Right-to-left", EditorCommand.RightToLeft, "Ctrl+Right Shift", editor.State.RightToLeft, icon: DirectionIcon(true))];
        IEnumerable<Control> PasteItems() => [Item("Keep source formatting", EditorCommand.Paste, value: nameof(PasteMode.KeepSource)), Item("Match the message", EditorCommand.Paste, value: nameof(PasteMode.Merge)), Item("Text only", EditorCommand.PasteText, "Ctrl+Shift+V"), .. WritingTools.PictureCopied ? [Option("Paste as attachment", () => _ = AttachPicture()).Id("Compose.PasteFile")] : Array.Empty<Control>()];

        // First row: the look of the letters, then lists and paragraphs, and the way back.
        Group(0, "Text", () => [Folded("Font", WritingFonts.Offered.Select(f => (Control)Option(f, () => SetFont(f), check: editor.State.Font == f))), Folded("Size", sizeNames.Select(s => (Control)Option(s, () => SetSize(s), check: editor.State.Size.ToString("0.#", CultureInfo.InvariantCulture) == s)))], fonts, sizes);
        Group(0, "Text", () => [Folded("Change case", CaseItems()), Item("Clear formatting", EditorCommand.ClearFormatting, "Ctrl+Space")],
            Drop("Change case  Shift+F3", Letters("Aa", 14), "ChangeCase", CaseItems), Cmd("Clear formatting  Ctrl+Space", Icons.Eraser, EditorCommand.ClearFormatting));
        Group(0, "Paragraph", () => [Item("Bullets", EditorCommand.Bullets, "Ctrl+Shift+L", editor.State.Bullets), Folded("Bullet style", BulletItems()), Item("Numbering", EditorCommand.Numbering, check: editor.State.Numbering), Folded("Number style", NumberItems()), Item("Decrease indent", EditorCommand.Outdent), Item("Increase indent", EditorCommand.Indent)],
            Listed(Cmd("Bullets  Ctrl+Shift+L", Icons.Bullets, EditorCommand.Bullets, "bullets"), "Bullet style", "BulletStyle", BulletItems), Listed(Cmd("Numbering", ListIcon(), EditorCommand.Numbering, "numbering"), "Number style", "NumberStyle", NumberItems),
            Cmd("Decrease indent", Drawn("M2,3 H14 M8,6.5 H14 M8,9.5 H14 M2,13 H14 M5,6 L2.5,8 L5,10"), EditorCommand.Outdent), Cmd("Increase indent", Drawn("M2,3 H14 M8,6.5 H14 M8,9.5 H14 M2,13 H14 M2.5,6 L5,8 L2.5,10"), EditorCommand.Indent));
        // The font draws its quotation marks at the top of the line, where they stand in a text. In a row of tools they belong in the middle.
        var marks = Symbol(Icons.Quote); marks.RenderTransform = new TranslateTransform(0, 4);
        toggles["style"] = Drop("Styles", StyleIcon(), "Styles", StyleItems);
        Group(0, "Paragraph", () => [Folded("Styles", StyleItems()), Item("Quote", EditorCommand.Quote, check: editor.State.Quote)], toggles["style"], Cmd("Quote", marks, EditorCommand.Quote, "quote"));
        undo = Fmt("Undo  Ctrl+Z", Icons.Undo, () => Turn(true), "Undo"); redo = Fmt("Redo  Ctrl+Y", Icons.Redo, () => Turn(false), "Redo");
        Group(0, "Clipboard", () => [Option("Undo", () => Turn(true), "Ctrl+Z", enabled: undo.IsEnabled).Id("Menu.Undo"), Option("Redo", () => Turn(false), "Ctrl+Y", enabled: redo.IsEnabled).Id("Menu.Redo")], undo, redo);
        // Second row: emphasis and colour, then how the paragraph stands, then the clipboard.
        Group(1, "Text", () => [Item("Bold", EditorCommand.Bold, "Ctrl+B", editor.State.Bold), Item("Italic", EditorCommand.Italic, "Ctrl+I", editor.State.Italic), Item("Underline", EditorCommand.Underline, "Ctrl+U", editor.State.Underline), Item("Strikethrough", EditorCommand.Strike, check: editor.State.Strike)],
            Cmd("Bold  Ctrl+B", Icons.Bold, EditorCommand.Bold, "bold"), Cmd("Italic  Ctrl+I", Icons.Italic, EditorCommand.Italic, "italic"), Cmd("Underline  Ctrl+U", Icons.Underline, EditorCommand.Underline, "underline"), Cmd("Strikethrough", Icons.Strike, EditorCommand.Strike, "strike"));
        Group(1, "Text", () => [Folded("Highlight", Colours(markers, SetMarker, false)), Folded("Text colour", Colours(inks, SetInk, true))],
            Pen("Highlight  Ctrl+H", "Highlight colours", Icons.Highlight, markerBar, "Highlight", () => Exec(EditorCommand.ToggleHighlight, marker), markers, SetMarker),
            Pen("Text colour", "Text colours", InkSign, inkBar, "Color", () => Exec(EditorCommand.Color, ink), inks, SetInk));
        Group(1, "Text", () => [Item("Subscript", EditorCommand.Subscript, "Ctrl+=", editor.State.Subscript), Item("Superscript", EditorCommand.Superscript, "Ctrl+Shift+=", editor.State.Superscript)],
            Cmd("Subscript  Ctrl+=", Letters("x", 14, "2", false), EditorCommand.Subscript, "subscript"), Cmd("Superscript  Ctrl+Shift+=", Letters("x", 14, "2", true), EditorCommand.Superscript, "superscript"));
        // Alignment and direction show what the paragraph is now.
        alignFace.Child = Symbol(Icons.AlignLeft); directionFace.Child = DirectionIcon(false);
        Group(1, "Paragraph", () => [Folded("Alignment", AlignItems()), Folded("Line spacing", SpacingItems()), Folded("Text direction", DirectionItems())],
            Drop("Alignment", alignFace, "Alignment", AlignItems), Drop("Line spacing", Drawn("M7,3 H14 M7,8 H14 M7,13 H14 M3,2.8 V13.2 M1.2,4.6 L3,2.8 L4.8,4.6 M1.2,11.4 L3,13.2 L4.8,11.4"), "LineSpacing", SpacingItems), Drop("Text direction", directionFace, "Direction", DirectionItems));
        // The painter takes the look of the text once, or with a double click until it is switched off.
        painter = Fmt("Format painter  Ctrl+Shift+C. Double-click to use it several times", Icons.Painter, () => { Exec(EditorCommand.PaintFormat, keepPainting ? "keep" : null); keepPainting = false; }, "Painter", "painter"); painter.Named("Format painter");
        painter.PreviewMouseLeftButtonDown += (_, e) => keepPainting = e.ClickCount == 2;
        cut = Cmd("Cut  Ctrl+X", Icons.Cut, EditorCommand.Cut); copy = Cmd("Copy  Ctrl+C", Icons.Copy, EditorCommand.Copy);
        var pasteArrow = Fmt("Ways to paste", Symbol(Icons.ChevronDown, "Sub", 8), () => { }, "PasteMenu"); pasteArrow.Width = Space.X4; pasteArrow.Click += (_, _) => Pop(pasteArrow, PasteItems());
        Group(1, "Clipboard", () => [Folded("Paste", PasteItems()), Item("Cut", EditorCommand.Cut, "Ctrl+X", enabled: editor.State.HasSelection), Item("Copy", EditorCommand.Copy, "Ctrl+C", enabled: editor.State.HasSelection), Item("Format painter", EditorCommand.PaintFormat, "Ctrl+Shift+C", editor.State.Painting)],
            Cmd("Paste  Ctrl+V", Icons.Paste, EditorCommand.Paste), pasteArrow, cut, copy, painter);

        // To the right: what is put into a message. These take the keyboard like any other button.
        Button Put(string hint, string glyph, string word, Action run, string id)
        {
            var face = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; face.Children.Add(Symbol(glyph)); face.Children.Add(LabelText(word, "Ink", Type.Caption));
            var b = IconButton(hint, face, run).Id(id); side.Children.Add(b); return b;
        }
        link = Put("Link  Ctrl+K", Icons.Link, "Link", AskLink, "Format.Link");
        picture = Put("Picture", Icons.Picture, "Picture", () => PickPicture(), "Format.Picture");
        sign = Put("Signature", Icons.Signature, "Signature", () => _ = SignatureMenu(sign), "Compose.Signature");
        more = Put("More", Icons.More, "More", () => Pop(more, MoreMenu()), "Compose.Options");
        // Attach is wanted most, so it is the large one, at the edge, and has a ground of its own like Send above it.
        attach = Put("Attach files", Icons.Attach, "Attach", () => _ = OfferFiles(attach), "Compose.Attach"); attach.SetResourceReference(Control.BackgroundProperty, "HoverVeil");

        var rows = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }; foreach (var line in lines) rows.Children.Add(line);
        for (int i = 0; i < 3; i++) side.RowDefinitions.Add(new() { Height = GridLength.Auto }); for (int i = 0; i < 4; i++) side.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        // No line between the two: the distance and the shared rows say what belongs together.
        side.VerticalAlignment = VerticalAlignment.Center; side.Margin = new(Apart, 0, 0, 0);
        var tools = new Grid(); tools.ColumnDefinitions.Add(new()); tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        tools.Children.Add(rows); tools.Children.Add(side.At(0, 1));
        Child = tools; this.Id("Compose.Tools");
    }
    internal static MenuItem Folded(string name, IEnumerable<Control> items) { var m = new MenuItem { Header = name }.Signed(); foreach (var i in items) m.Items.Add(i); return m; }
    IEnumerable<Control> Colours((string Colour, string Name)[] list, Action<string> set, bool custom)
    {
        foreach (var (colour, name) in list) yield return Option(name, () => set(colour), icon: Dot(colour, 14));
        if (!custom) yield break;
        yield return new Separator(); yield return Option("More colours…", () => { if (Palette.Pick(window, Colors.Black) is { } c) set(c); });
    }
    /// <summary>The tools the band has no room for, under the headings they have in More.</summary>
    internal List<(string Kind, List<Control> Items)> Stowed() => new[] { "Text", "Paragraph", "Clipboard" }.Select(kind => (Kind: kind, Items: groups.Where(g => g.Shed && g.Kind == kind).OrderBy(g => g.Row).SelectMany(g => g.Menu()).ToList())).Where(k => k.Items.Count > 0).ToList();

    // ---- Positions, sizes and gaps -----------------------------------------------------------------------------------

    /// <param name="corner">The corner of a button.</param>
    internal void Restyle(double corner)
    {
        attach.Resources["IconCorner"] = new CornerRadius(desk.Pref.Rounded ? 12 : corner);
        Padding = new(ComposeView.Side, Space.X3, ComposeView.Side, Space.X3);
        foreach (var line in lines) line.Height = ToolHeight;
        foreach (var b in small) b.Height = ToolHeight;
        sizes.Width = groups[Raised].View.Width = 2 * Metric.IconButton; // Two tools stand under it, and begin where it begins.
        fonts.Height = sizes.Height = fonts.MinHeight = sizes.MinHeight = Metric.Compact ? 26 : 28;
    }
    /// <summary>The distance between the tools for the text and what is put into the message.</summary>
    const double Apart = Space.X4;
    /// <summary>The distance between two columns of tools: the least, the one that is meant, and the most in a wide window. Each button keeps some room around its picture already.</summary>
    const double Least = Space.X2, Usual = Space.X3, Most = Space.X6;
    /// <summary>The box with the name of the font. It takes some of the room its row has to spare, so that a long name can be read.</summary>
    const double FontLeast = 92, FontMore = 40;
    /// <summary>Three faces for one button: tall with its word under the icon, as high as a tool with its word after the icon, or the icon alone.</summary>
    static void Face(Button b, bool tall, bool word)
    {
        var face = (StackPanel)b.Content; var icon = (TextBlock)face.Children[0]; var label = (TextBlock)face.Children[1];
        face.Orientation = tall ? Orientation.Vertical : Orientation.Horizontal; icon.FontSize = tall ? 20 : Metric.Glyph; label.Show(tall || word); label.Margin = tall ? new(0, Space.X1, 0, 0) : new(Space.X2, 0, 0, 0);
        icon.HorizontalAlignment = label.HorizontalAlignment = HorizontalAlignment.Center; icon.VerticalAlignment = label.VerticalAlignment = VerticalAlignment.Center;
        b.Width = tall || word ? double.NaN : Metric.IconButton; b.Height = tall ? double.NaN : ToolHeight; b.MinWidth = tall ? Space.X8 + Space.X6 : 0;
        b.Padding = tall ? new(Space.X2, Space.X1, Space.X2, Space.X1) : word ? new(Space.X2, 0, Space.X3, 0) : new(0);
        // Under each other the icons stand in one line and the words begin in one line.
        b.HorizontalContentAlignment = !tall && word ? HorizontalAlignment.Left : HorizontalAlignment.Center; b.VerticalAlignment = tall ? VerticalAlignment.Stretch : VerticalAlignment.Center;
    }
    /// <summary>How wide each group and each large button wants to be. That changes with the text size and the density.</summary>
    internal void Gauge()
    {
        fonts.Width = FontLeast; Square(false); // The density may be another one than when they last stood closer.
        foreach (bool narrow in new[] { true, false })
        {
            Square(narrow);
            foreach (var g in groups) { g.View.Visibility = Visibility.Visible; g.View.Margin = new(0); Afresh(g.View); g.View.Measure(open); if (narrow) g.Close = g.View.DesiredSize.Width; else g.Width = g.View.DesiredSize.Width; }
        }
        // A tool that changes its size doesn't tell the row it stands in, and the row would answer with the size from before.
        static void Afresh(UIElement e) { e.InvalidateMeasure(); for (int i = 0; i < VisualTreeHelper.GetChildrenCount(e); i++) if (VisualTreeHelper.GetChild(e, i) is UIElement inner) Afresh(inner); }
        foreach (var b in new[] { attach, link, sign, picture, more }) { Face(b, b == attach, true); b.Margin = new(0); b.Visibility = Visibility.Visible; b.Measure(open); wide[b] = b.DesiredSize.Width; }
        Face(attach, false, true); attach.Measure(open); flat = attach.DesiredSize.Width;
        rowHeight = groups.Max(g => g.View.DesiredSize.Height); gauged = true;
    }
    /// <summary>How much narrower a tool is where they stand closer, so that a narrower draft keeps its two rows.</summary>
    const double Closer = Space.X1;
    /// <summary>How wide every tool in the rows is. One number for all of them keeps them in line. Their height stays.</summary>
    void Square(bool narrow)
    {
        if (narrow == close) return; close = narrow;
        if (narrow) Resources["IconButtonSize"] = Metric.IconButton - Closer; else Resources.Remove("IconButtonSize");
    }
    /// <summary>Where the small letters stand among the groups.</summary>
    const int Raised = 7;
    /// <summary>What stands in one column of one row: groups directly behind each other from its start, and one at its end.</summary>
    readonly record struct Cell(int[] Start, int End) { public IEnumerable<int> All => End < 0 ? Start : Start.Append(End); }
    /// <summary>
    /// One way for the tools to stand. The columns are shared: whatever stands in the second column begins on one line in every row, and so on. That, with one width for every tool and one for every arrow, is what puts them in line.
    /// The letters are the groups in the order they were made in: F for font and size, K for capitals and clearing, L for lists, S for styles and quote, U for undo, B for bold and its neighbours, P for the pens, X for the small letters, A for alignment and its neighbours, C for the clipboard.
    /// </summary>
    sealed class Plan
    {
        public readonly Cell[][] Rows; public readonly int Columns; public readonly HashSet<int> Holds;
        Plan(Cell[][] rows) { Rows = rows; Columns = rows.Length == 0 ? 0 : rows.Max(r => r.Length); Holds = [.. rows.SelectMany(r => r).SelectMany(c => c.All)]; }
        static int Of(char group) => "FKLSUBPXAC".IndexOf(group);
        /// <summary>Columns are divided by |. What comes after &gt; stands at the end of its column.</summary>
        public static Plan Read(params string[] rows) => new([.. rows.Select(r => r.Split('|').Select(c => c.Split('>')).Select(c => new Cell([.. c[0].Select(Of)], c.Length > 1 ? Of(c[1][0]) : -1)).ToArray())]);
        public static Plan OneRow(IEnumerable<int> some) => some.Select(i => new Cell([i], -1)).ToArray() is { Length: > 0 } row ? new([row]) : new([]);
    }
    /// <summary>All tools in two rows. Each pair of columns has one width: six tools under the two boxes, two pens under two pens' width, and paste, cut, copy and paint under styles, quote and the way back.</summary>
    static readonly Plan all = Plan.Read("F|K|L|SU", "B>X|P|A|C");
    /// <summary>In two rows without the clipboard, which most people use by its keys.</summary>
    static readonly Plan nearly = Plan.Read("F|K|L|>U", "B>X|P|A|S");
    /// <summary>And without the small letters.</summary>
    static readonly Plan fewer = Plan.Read("F|K|L|>U", "B|P|A|S");
    /// <summary>What comes after that, from much to little: where there is height for three rows, and where there is none.</summary>
    static readonly Plan[] high = [Plan.Read("F|K|SU", "B>X|P|C", "L|A"), Plan.Read("F|K|>U", "B>X|P|S", "L|A"), Plan.Read("F|K", "B>X|P", "L|U"), Plan.Read("F|K", "B|P", "L|U"), Plan.Read("F", "B>P", "L>U")],
        flatter = [Plan.Read("F|K|L", "B>X|P|A"), Plan.Read("F|L", "B>X|P"), Plan.Read("F|K", "B|P"), Plan.Read("F", "B>P")];
    static readonly Plan leastHigh = Plan.Read("F", "B", "P"), least = Plan.Read("F", "B");
    /// <summary>What the one row of a low window keeps first, and the order it stands in.</summary>
    static readonly int[] Wanted = [5, 6, 0, 2, 8, 1, 4, 3, 7, 9], Along = [0, 5, 6, 2, 8, 1, 3, 7, 4, 9];
    /// <summary>The room the text has, its margins included, before the tools go to one row.</summary>
    const double TextRoom = 180;
    /// <summary>The room the text has beside three rows of tools.</summary>
    const double TextWide = 300;
    /// <summary>
    /// Gives the band what fits. The tools for the text fill two rows from the first edge, and Attach stands at the other edge and is as tall as they are, with its small neighbours before it. In a narrower window they
    /// stand in three rows, where there is height for them. What finds no room goes into More: first the groups that are wanted least, then Signature and Link, then the last groups, and Attach last of all.
    /// More always stays, so nothing is out of reach.
    /// </summary>
    /// <param name="over">How much height everything else in the draft takes from the text.</param>
    /// <param name="height">The height of the whole draft.</param>
    /// <returns>Whether the tools went into the one row of a low window, or back out of it.</returns>
    internal bool Fit(double over, double height)
    {
        if (!gauged || ActualWidth <= 0) return false;
        double Tall(int n) => rowHeight * n + Space.X1 * (n - 1) + Padding.Top + Padding.Bottom;
        // A window too low for the lines above the tools, two rows of them and the text gets one row.
        bool low = over + Tall(2) + TextRoom > height; int most = low ? 1 : over + Tall(3) + TextWide > height ? 2 : 3;
        double room = ActualWidth - Padding.Left - Padding.Right, gap = Metric.ButtonGap, small = Metric.IconButton;
        var shape = low ? Shape.Low : Shape.Wide; int rows = low ? 1 : 2; bool named = low && room > 480;
        stowed.Clear();
        // The columns before Attach, from top to bottom. A picture has a button of its own where two rows would leave a hole, and More has it otherwise.
        List<Button[]> Columns() => rows == 2 && !stowed.Contains(sign) ? [[link, sign], [picture, more]] : [.. new[] { link, sign, more }.Where(b => !stowed.Contains(b)).Chunk(rows)];
        double Side()
        {
            var parts = Columns().Select(c => shape == Shape.Wide ? c.Max(b => wide[b]) : small).ToList(); double before = Apart + parts.Sum() + gap * (parts.Count - 1);
            return stowed.Contains(attach) ? before : before + Space.X2 + (!low ? wide[attach] : named ? flat : small);
        }
        bool narrow = false; double Nearest() => narrow ? Space.X1 : Least; double Of(int i) => narrow ? groups[i].Close : groups[i].Width; double Wide(Cell c) => c.All.Sum(Of);
        // The columns of a plan. One that nothing follows in its row may reach into the next.
        double[] Columned(Plan p) => [.. Enumerable.Range(0, p.Columns).Select(c => p.Rows.Where(r => c < r.Length - 1 || c == r.Length - 1 && c == p.Columns - 1).Select(r => Wide(r[c])).DefaultIfEmpty(0).Max())];
        double Across(Plan p) { var w = Columned(p); return p.Rows.Select(r => w.Take(r.Length - 1).Sum() + Nearest() * (r.Length - 1) + (r.Length == p.Columns ? w[^1] : Wide(r[^1]))).DefaultIfEmpty(0).Max(); }
        Plan plan = Plan.OneRow([]);
        bool Takes(Plan p, Shape look = Shape.Slim, bool closer = false) { narrow = closer; if (!low) (rows, shape) = (p.Rows.Length, look); if (Across(p) > room - Side()) return false; plan = p; return true; }
        bool Fits(Plan p) => Takes(p) || Takes(p, closer: true);
        if (low)
        {
            // The first two are kept as long as anything is, and Signature and Link make room for them.
            Plan First(int n) => Plan.OneRow(Along.Where(Wanted.Take(n).Contains)); if (!Fits(First(2))) stowed.Add(sign); if (!Fits(First(2))) stowed.Add(link);
            var kept = new List<int>(); foreach (int i in Wanted) { kept.Add(i); if (!Fits(Plan.OneRow(Along.Where(kept.Contains)))) kept.Remove(i); }
            if (kept.Count == 0) { plan = Plan.OneRow([]); stowed.Add(attach); } else Fits(Plan.OneRow(Along.Where(kept.Contains)));
        }
        // Closer together before one of them goes into More, and two rows as long as they hold nearly everything.
        else if (!Takes(all, Shape.Wide) && !new[] { all, nearly, fewer }.Any(Fits) && !(most > 2 ? high : flatter).Any(Fits))
        {
            var smallest = (most > 2 ? high : flatter)[^1]; var last = most > 2 ? leastHigh : least;
            stowed.Add(sign); if (!Fits(smallest)) { stowed.Add(link); if (!Fits(smallest) && !Fits(last)) { stowed.Add(attach); if (!Fits(last)) { rows = 2; plan = Plan.OneRow([]); } } }
        }
        Square(narrow); for (int i = 0; i < groups.Count; i++) groups[i].Shed = !plan.Holds.Contains(i);
        // Room to spare goes between the columns, then into the box with the font, and then once more between the columns. In a very wide window the rest stays before Link: tools that drift apart no longer belong together.
        double spare = Math.Max(0, room - Side() - Across(plan)), between = Nearest(); int gaps = Math.Max(0, plan.Columns - 1);
        // In steps of four, which are whole pixels at 125, 150 and 175% too. Anything else is rounded in one row and not in the next.
        static double Whole(double room) => Math.Floor(room / Space.X1) * Space.X1;
        void Apartness(double most) { if (gaps == 0) return; double more = Whole(Math.Min(spare / gaps, most - between)); between += more; spare -= more * gaps; }
        Apartness(Usual); double wider = plan.Holds.Contains(0) ? Whole(Math.Min(spare, FontMore)) : 0; spare -= wider; Apartness(Most);
        var width = Columned(plan); if (width.Length > 0) width[0] += wider; if (plan.Holds.Contains(0)) fonts.Width = width[0] - Space.X1 - sizes.Width;
        for (int r = 0; r < lines.Length; r++)
        {
            var now = new List<FrameworkElement>(); double at = 0, start = 0;
            void Put(int i, double x) { now.Add(groups[i].View); groups[i].View.Margin = new(x - at, 0, 0, 0); at = x + (i == 0 ? width[0] : Of(i)); }
            var row = r < plan.Rows.Length ? plan.Rows[r] : [];
            for (int c = 0; c < row.Length; start += width[c] + between, c++) { double x = start; foreach (int i in row[c].Start) { Put(i, x); x = at; } if (row[c].End >= 0) Put(row[c].End, start + width[c] - Of(row[c].End)); }
            // The ones in More wait at the end of their row, out of sight.
            var held = now.Concat(groups.Where(g => g.Shed && g.Row == r).Select(g => g.View)).ToList();
            if (!held.SequenceEqual(lines[r].Children.Cast<FrameworkElement>()))
            {
                lines[r].Children.Clear(); foreach (var view in held) { (view.Parent as Panel)?.Children.Remove(view); lines[r].Children.Add(view); }
            }
            lines[r].Show(now.Count > 0); lines[r].Margin = new(0, r > 0 ? Space.X1 : 0, 0, 0);
        }
        foreach (var g in groups) g.View.Show(!g.Shed);
        int column = 0; var columns = Columns(); foreach (var b in new[] { attach, link, sign, picture, more }) b.Show(b == attach ? !stowed.Contains(b) : columns.Any(c => c.Contains(b)));
        void Stand(Button b, int row, int span, bool tall, bool word, double before) { Face(b, tall, word); b.Margin = new(before, row > 0 ? Space.X1 : 0, 0, 0); Grid.SetColumn(b, column); Grid.SetRow(b, row); Grid.SetRowSpan(b, span); }
        foreach (var c in columns) { for (int r = 0; r < c.Length; r++) Stand(c[r], r, 1, false, shape == Shape.Wide, column > 0 ? gap : 0); column++; }
        Stand(attach, 0, rows, !low, named, column > 0 ? Space.X2 : 0);
        bool other = low != (Standing == Shape.Low); Standing = shape; return other;
    }

    // ---- What the text says ------------------------------------------------------------------------------------------

    internal void Reflect(EditorState s)
    {
        reflecting = true;
        void On(string key, bool on)
        {
            if (!toggles.TryGetValue(key, out var b)) return;
            if (on) b.Tint("Pick"); else b.ClearValue(BackgroundProperty);
            System.Windows.Automation.AutomationProperties.SetItemStatus(b, on ? "On" : "");
        }
        string was = aligned; aligned = s.Align is "center" or "justify" ? s.Align : s.Align == "right" || s.Align == "start" && s.RightToLeft ? "right" : "left";
        On("bold", s.Bold); On("italic", s.Italic); On("underline", s.Underline); On("bullets", s.Bullets); On("numbering", s.Numbering);
        On("strike", s.Strike); On("subscript", s.Subscript); On("superscript", s.Superscript); On("quote", s.Quote); On("style", s.Style != "normal"); On("painter", s.Painting);
        if (aligned != was) alignFace.Child = aligned == "justify" ? Drawn(justified) : Symbol(aligned switch { "center" => Icons.AlignCentre, "right" => Icons.AlignRight, _ => Icons.AlignLeft });
        if (s.RightToLeft != rightToLeft) directionFace.Child = DirectionIcon(rightToLeft = s.RightToLeft);
        cut.IsEnabled = copy.IsEnabled = s.HasSelection;
        if (!fonts.IsKeyboardFocusWithin) fonts.Text = s.Font; SayFont(s.Font); if (!sizes.IsKeyboardFocusWithin) sizes.Text = s.Size > 0 ? s.Size.ToString("0.#") : "";
        reflecting = false;
    }

    string named = "";
    /// <summary>A text can name a font this PC doesn't have, from somebody else's email or another PC. The name stays in the box and stays with the text, and the box says that something else is on the screen.</summary>
    void SayFont(string font)
    {
        if (font == named) return; named = font; bool here = font.Length == 0 || WritingFonts.Has(font);
        fonts.ToolTip = here ? null : Missing(font); System.Windows.Automation.AutomationProperties.SetHelpText(fonts, here ? "" : Missing(font)); fonts.SetResourceReference(Control.ForegroundProperty, here ? "Ink" : "Sub");
    }
    internal static string Missing(string font) => $"{font} isn’t on this PC, so another font is shown in its place. People who have {font} see it.";
    internal void Ways(bool back, bool again) { undo.IsEnabled = back; redo.IsEnabled = again; }

    // ---- Links -------------------------------------------------------------------------------------------------------

    internal void AskLink()
    {
        var now = editor.State.Link;
        var url = Dialog.Prompt(window, now == null ? "Insert link" : "Edit link", "Web or email address", now ?? "https://", "Apply", t => Address(t) == null ? "Enter a web address or an email address." : null);
        if (url != null) Exec(EditorCommand.Link, Address(url));
        // The Link button took the keyboard, and the words it was for are in the text.
        if (editor.Ready) _ = desk.Guard(() => editor.FocusAsync(false), "Could not return to the text.");
    }
    static string? Address(string text)
    {
        text = text.Trim();
        if (Recipients.Valid(text)) return "mailto:" + text;
        if (!text.Contains("://") && !text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" && text.Length > 8 && text.Contains('.') ? text : null;
    }
}
