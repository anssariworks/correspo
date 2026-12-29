using System.Globalization;
using System.Windows.Controls.Primitives;
using Correspo.Outgoing;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// Writes one draft. Everything typed is saved within a second and before any pane, window or mailbox change.
/// Sending hands the saved draft to the outbox. The view itself never talks to a mail system.
/// </summary>
public sealed class ComposeView : DockPanel, IDisposable
{
    readonly Desk desk; readonly FrameWindow window;
    /// <summary>The mailbox this draft belongs to. It never changes, so a late save can't reach another one.</summary>
    readonly Workspace work;
    readonly MailEditorView editor;
    readonly RecipientBox to, cc, bcc;
    /// <summary>Send beside every line from the sender to the subject, and the words that name the lines under each other in one column. Lines that come and go keep their own row.</summary>
    readonly Grid form = new();
    readonly List<UIElement> fromLine = [], bccLine = [];
    readonly TextBox subject = new();
    readonly AttachmentStrip files;
    readonly StackPanel bars = new(), arriving = new();
    readonly TextBlock saved = LabelText("", "Sub", Type.Caption), fromText = LabelText("");
    readonly Button from, send, later, showBcc, popOut, shut; readonly Grid sendPair; readonly Border sendGround = new() { IsHitTestVisible = false }; readonly TextBlock sendIcon, sendWord;
    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly SemaphoreSlim gate = new(1, 1);
    Draft? draft;
    List<DraftAttachment> attachments = [];
    Importance importance; Sensitivity sensitivity; bool readReceipt, deliveryReceipt; DateTimeOffset? defer; BodyFormat format; string? signature; SealedSignature? company;
    Identity identity = new(new("", ""));
    string account = "";
    /// <summary>The account whose default signature this message started with, that default, and its own text as the editor holds it.</summary>
    string signedFor = "", signedText = ""; string? standard; bool chosen; Task signing = Task.CompletedTask;
    /// <summary>The text as last loaded or saved. A difference means words the editor hasn't reported yet.</summary>
    string? seen; Task sending = Task.CompletedTask;
    bool filling, dirty, touched, finished, disposed, showingBcc;

    public Guid Id { get; private set; }
    public Draft? Draft => draft;
    public MailEditorView Editor => editor;
    public bool Ready { get; private set; }
    public string TitleText { get; private set; } = "New message";
    public event Action<string>? TitleChanged;
    /// <summary>The draft was sent, discarded or no longer exists, so its tab or window should close.</summary>
    public event Action? Finished;
    public event Action? PopOutRequested;
    public event Action? CloseRequested;
    public event EventHandler<SurfaceKeyEventArgs>? SurfaceKey;
    internal RecipientBox To => to; internal RecipientBox Cc => cc; internal RecipientBox Bcc => bcc;
    internal TextBox SubjectBox => subject; internal AttachmentStrip Files => files; internal Button SendButton => send; /* Send and the times together. */ internal FrameworkElement SendPiece => sendPair; internal string FromLabel => fromText.Text; internal StackPanel Bars => bars;
    internal string SavedText => told; internal bool Dirty => dirty;

    public ComposeView(Desk desk, FrameWindow window, Guid id)
    {
        this.desk = desk; this.window = window; work = desk.Work; Id = id;
        editor = new MailEditorView(desk.Surface).Named("Message text").Id("Compose.Body"); editor.WebPicture = MessagePictures.Written(work, PicturesWelcomeAsync);
        RecipientBox Box(string label) { var b = new RecipientBox(desk, label, slim: true); b.Changed += Touch; b.Group = () => [to!, cc!, bcc!]; b.History = names; return b; }
        to = Box("To"); cc = Box("Cc"); bcc = Box("Bcc");
        editor.Suggest = line => work.Phrases.SuggestAsync(line, to.People, work.Life); editor.Suggested += (line, words, taken) => work.Phrases.Answer(line, words, taken, to.People);

        // One shaded header holds the addresses and the tools. Rows 1 to 5 are From, To, Cc, Bcc and Subject, each with a thin line under it; row 0 is for the strip where no line has room for it.
        form.Margin = new(Side, Space.X4, Side, Space.X3);
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) form.ColumnDefinitions.Add(new() { Width = width });
        for (int i = 0; i < 6; i++) form.RowDefinitions.Add(new() { Height = GridLength.Auto });
        T Put<T>(T element, int row, int column, List<UIElement>? line = null, int span = 1) where T : UIElement { form.Children.Add(element.At(row, column, span)); line?.Add(element); return element; }
        void Under(int row, List<UIElement>? line = null) { var rule = Rule(); rule.VerticalAlignment = VerticalAlignment.Bottom; rule.IsHitTestVisible = false; Put(rule, row, 1, line, 3); }
        void Label(string word, int row, List<UIElement>? line = null) { var t = LabelText(word, "Sub", Type.Secondary); t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new(0, 0, Space.X5, 0); labels.Add(t); Put(t, row, 1, line); }

        var sendFace = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sendIcon = Symbol(Icons.Sent, "OnAccent", 20); sendIcon.HorizontalAlignment = HorizontalAlignment.Center;
        sendWord = LabelText("Send", "OnAccent", Type.Body, true); sendWord.HorizontalAlignment = HorizontalAlignment.Center; sendWord.Margin = new(0, Space.X1, 0, 0);
        sendFace.Children.Add(sendIcon); sendFace.Children.Add(sendWord);
        send = Btn("Send  Ctrl+Enter", sendFace, () => _ = SendAsync(), "Part").Id("Compose.Send"); send.MinWidth = SendWide; send.Padding = new(Space.X1, Space.X2, Space.X1, 0);
        // One tall piece with Send in it and the other times at its foot. Nothing shows where the foot begins until the pointer is on it.
        later = Btn("Send at another time", Symbol(Icons.ChevronDown, "OnAccent", 10), () => { }, "Part").Named("Send later").Id("Compose.SendLater"); later.MinWidth = 0; later.Padding = new(0);
        later.Click += (_, _) => Pop(later, SendMenu()); send.MouseRightButtonUp += (_, e) => { e.Handled = true; Pop(later, SendMenu()); }; send.IsEnabledChanged += (_, _) => { later.IsEnabled = send.IsEnabled; sendPair!.Opacity = send.IsEnabled ? 1 : .38; };
        sendPair = Put(new Grid { Margin = new(0, 0, Space.X5, 0), VerticalAlignment = VerticalAlignment.Center }, 1, 0); sendPair.RowDefinitions.Add(new()); sendPair.RowDefinitions.Add(new() { Height = GridLength.Auto }); Grid.SetRowSpan(sendGround, 2); sendPair.Children.Add(sendGround.Tint("AccentFill")); sendPair.Children.Add(send); sendPair.Children.Add(later.At(1, 0));

        // From is the one label that opens something: the other senders. Its word is a label like the others, so it stands exactly above them. The button lies around it and keeps its place inside.
        fromText.TextTrimming = TextTrimming.CharacterEllipsis; fromText.VerticalAlignment = VerticalAlignment.Center; fromText.Margin = new(2, 0, Space.X2, 0);
        var fromPlace = LabelText("From", "Ink", Type.Secondary); fromPlace.Visibility = Visibility.Hidden; var fromArrow = Symbol(Icons.ChevronDown, "Sub", 8); fromArrow.Margin = new(Space.X1, 1, 0, 0);
        from = Put(Btn("Choose who this is from", Line(fromPlace, fromArrow), () => { }).Named("From").Id("Compose.From"), 1, 1, fromLine); from.Padding = new(5, 0, 5, 0); from.Margin = new(-6, 0, Space.X1, 1); from.HorizontalAlignment = HorizontalAlignment.Left; from.Click += (_, _) => Pop(from, FromMenu());
        Label("From", 1, fromLine); labels[^1].IsHitTestVisible = false; labels[^1].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        Put(fromText, 1, 2, fromLine); Under(1, fromLine);
        Label("To", 2); Put(to, 2, 2, null, 2); Under(2);
        // Bcc is asked for now and then, so it waits as a quiet link at the end of the Cc line.
        var bccWord = LabelText("Bcc", "Accent", Type.Secondary);
        // A line that was never shown has no place for the caret until it has been laid out once.
        showBcc = Btn("Add Bcc", bccWord, () => { showingBcc = true; Fields(); form.UpdateLayout(); bcc.Focus(true); }).Id("Compose.ShowBcc"); showBcc.Padding = new(Space.X2, 0, Space.X2, 0); showBcc.Margin = new(Space.X2, 0, 0, 1); showBcc.VerticalAlignment = VerticalAlignment.Top;
        showBcc.MouseEnter += (_, _) => bccWord.TextDecorations = TextDecorations.Underline; showBcc.MouseLeave += (_, _) => bccWord.TextDecorations = null;
        // The names first and the link after them, which is also the order Tab takes.
        showBcc.HorizontalAlignment = HorizontalAlignment.Right; var ccLine = new Grid(); ccLine.Children.Add(cc); ccLine.Children.Add(showBcc); showBcc.SizeChanged += (_, _) => Fields();
        Label("Cc", 3); Put(ccLine, 3, 2, null, 2); Under(3);
        Label("Bcc", 4, bccLine); Put(bcc, 4, 2, bccLine, 2); Under(4, bccLine);
        Label("Subject", 5);
        subject.Bare(); subject.FontSize = Type.Body; subject.Named("Subject").Id("Compose.Subject"); subject.FontWeight = FontWeights.SemiBold; subject.SpellCheck.IsEnabled = false; subject.VerticalContentAlignment = VerticalAlignment.Center;
        subject.SetResourceReference(Control.ForegroundProperty, "Ink"); subject.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        subject.TextChanged += (_, _) => { subject.FlowDirection = Direction.IsRightToLeft(subject.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; SetTitle(); Touch(); Dispatcher.InvokeAsync(Ways); };
        subject.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Tab && Keyboard.Modifiers == 0) { e.Handled = true; _ = TextAsync(true); } };
        // A subject copied as two lines stays whole, on one line.
        OneLine.Paste(subject, " ");
        // The line under the subject is the one between the addresses and the tools, so it has none of its own.
        subjectLine = new Border { Child = subject, Background = Brushes.Transparent }; Put(subjectLine, 5, 2, null, 2);
        // At the end of the first line: what became of the draft, and the three ways out of it. Added last, so Tab reaches Send and the addresses first.
        saved.Margin = new(Space.X2, 0, Space.X1, 0); saved.Id("Compose.Saved");
        popOut = IconButton("Open in a separate window", Icons.OpenWindow, () => PopOutRequested?.Invoke(), size: Way).Id("Compose.PopOut");
        shut = IconButton("Close. The draft is kept  Esc", Icons.Close, () => CloseRequested?.Invoke(), size: Way).Id("Compose.Close");
        discard = IconButton("Discard draft", Icons.Delete, () => _ = desk.DiscardAsync(Id, work), size: Way).Id("Compose.Discard").Red();
        strip = Line(saved, discard, popOut, shut); strip.HorizontalAlignment = HorizontalAlignment.Right; strip.VerticalAlignment = VerticalAlignment.Top; Put(strip, 1, 3);
        // The strip grows and shrinks with the saved state, and the sender's address ends where it begins.
        strip.SizeChanged += (_, _) => Fields(); form.SizeChanged += (_, e) => { if (e.WidthChanged) Fields(); };

        // A name that is carried from one line to another lands wherever it is let go in the header, in the line nearest to it. Words for the subject stay the subject's.
        RecipientBox.Landing(form, () => [to, cc, bcc], at => at != null && (at == subject || Ancestor<TextBox>(at) == subject));

        // What goes along with the message stands under the tools, at the top of what is written.
        files = new AttachmentStrip(desk, window) { Margin = new(Side, Space.X3, Side, Space.X3) };
        var along = new DockPanel(); along.DockIn(arriving, Dock.Bottom); along.DockIn(files); enclosed.Child = along; enclosed.Id("Compose.Enclosed").Tint(Ground);
        BuildTools();
        // Everything above the tools. In a very low window these lines scroll, so that the tools and some of the text are always there.
        head.Children.Add(form); head.Children.Add(bars); above.Content = head;
        // They move a whole line at a time, so none is left half in sight.
        var cut = Rule(); // from edge to edge, like the line under the tools
        above.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) Step(e.VerticalChange > 0, true); Trim(); };
        int turned = 0;
        above.PreviewMouseWheel += (_, e) =>
        {
            if (above.ScrollableHeight <= 0.5) return;
            // A line with many names scrolls its own names first, while it can.
            if (Ancestor<ScrollViewer>(e.OriginalSource as DependencyObject) is { } inner && inner != above && (e.Delta < 0 ? inner.VerticalOffset < inner.ScrollableHeight - 0.5 : inner.VerticalOffset > 0.5)) return;
            // A touchpad tells of one move in many small parts. Only together are they a line.
            e.Handled = true; if (Math.Sign(turned) != Math.Sign(e.Delta)) turned = 0;
            turned += e.Delta; if (Math.Abs(turned) < 40) return; turned = 0; Step(e.Delta < 0, false);
        };
        var parts = new StackPanel(); parts.Children.Add(above); parts.Children.Add(cut); parts.Children.Add(band);
        header.Child = parts; header.Tint(Ground); header.BorderThickness = new(0, 0, 0, 1); header.SetResourceReference(Border.BorderBrushProperty, "Line"); header.Id("Compose.Header");
        // Undo and Redo belong to what was written in last: an address line, the subject or the text.
        form.GotKeyboardFocus += (_, e) => { if (e.NewFocus is DependencyObject at) Took(Ancestor<RecipientBox>(at) is { } box ? box : at == subject ? subject : wrote); };
        editor.GotFocus += (_, _) => Took(null); names.Changed += Ways;
        this.DockIn(header, Dock.Top); this.DockIn(enclosed, Dock.Top);
        this.DockIn(editor);
        SizeChanged += (_, _) => { if (close != ActualHeight < Low || nearer != ActualHeight < Middling) Rows(); Fit(); Room(); }; band.SizeChanged += (_, _) => Room(); enclosed.SizeChanged += (_, _) => { Fit(); Room(); }; head.SizeChanged += (_, _) => { Fit(); Room(); }; Loaded += (_, _) => { Gauge(); Fit(); Room(); };

        editor.CleanPaste = html => work.Formats.CleanPaste(html, desk.Pref.Paste);
        editor.CleanPasteAs = (html, way) => work.Formats.CleanPaste(html, Enum.Parse<PasteMode>(way));
        editor.ImagePasted = InlineAsync; WritingTools.Equip(editor, desk, window, attach: AttachPictureAsync); WritingTools.Mentions(editor, to, cc, bcc);
        editor.Ended += () => { torn = dirty || touched; }; editor.Returned += back => { if (disposed || finished) return; stuck = !back; ShowBars(); if (back && waiting) _ = FocusAsync(true); if (back && dirty) _ = SaveAsync(); };
        editor.FileLost += name => { string what = name is "" or "image.png" ? "The copied picture" : name; lost.Add((what, $"{what} could not be read, so it is not in this email.", null)); ShowArriving(); Touch(); };
        editor.Changed += () => { if (!Ready) return; if (bars.Tag is "blockers" && !dirty) _ = LateAsync(); else Touch(); };
        editor.StateChanged += Reflect;
        editor.FilesDropped += paths => _ = AttachAsync(paths);
        editor.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(window, uri));
        editor.SurfaceKey += (s, e) =>
        {
            Ring.Keys = true;
            // Shift+Tab that the text has no use for goes back the way Tab came, to the Subject. From a field the key never arrives here.
            if (e.Key == Key.Tab && e.Modifiers == ModifierKeys.Shift) { e.Handled = true; Dispatcher.InvokeAsync(() => { subject.Focus(); subject.CaretIndex = subject.Text.Length; }); }
            else if (Press(e.Key, e.Modifiers)) e.Handled = true; else SurfaceKey?.Invoke(s, e);
        };
        autosave.Tick += (_, _) => { autosave.Stop(); _ = SaveAsync(); }; desk.DraftTold += Hear;
        AllowDrop = true;
        DragOver += (_, e) => { if (Takes(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        Drop += (_, e) => { if (Takes(e.Data)) { e.Handled = true; Take(e.Data); } };
        Restyle();
    }
    /// <summary>Whether what is carried can be attached: files, and emails of the list.</summary>
    internal static bool Takes(IDataObject carried) => carried.GetDataPresent(DataFormats.FileDrop) || carried.GetDataPresent(typeof(MessageRow[]));
    internal void Take(IDataObject carried)
    {
        if (carried.GetData(DataFormats.FileDrop) is string[] paths) _ = AttachAsync(paths);
        else if (carried.GetData(typeof(MessageRow[])) is MessageRow[] rows) _ = AttachMessagesAsync(rows);
    }
    /// <summary>One edge for everything: Send, the files, the first tool and the first letter of the text, whose page keeps this much at its sides as editor.html sets it.</summary>
    const double Side = Space.X6;
    /// <summary>The glyphs of the three ways out of a draft. Larger than a tool's, because they stand alone and are looked for in a hurry.</summary>
    const double Way = 18;
    /// <summary>One line of the addresses.</summary>
    internal static double Slot => Metric.Compact ? 34 : 42;
    /// <summary>In a lower view the lines move closer together first, and in one as low as in the smallest main window they close up, before any of them goes out of sight.</summary>
    const double Low = 400, Middling = 580, Close = 28, Nearer = 34;
    bool close, nearer;
    double Row => close ? Close : nearer ? Math.Min(Nearer, Slot) : Slot;
    void Rows()
    {
        close = ActualHeight > 0 && ActualHeight < Low; nearer = ActualHeight > 0 && ActualHeight < Middling; double row = Row;
        form.Margin = new(Side, close ? Space.X2 : nearer ? Space.X3 : Space.X4, Side, close || nearer ? Space.X2 : Space.X3);
        foreach (var t in labels) { t.Height = row; t.Padding = new(0, (row - 18) / 2, 0, 0); }
        foreach (var b in new[] { discard, popOut, shut }) { b.Height = Math.Min(row, 38); b.Width = Math.Max(Metric.IconButton, Math.Min(row, 38)); b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new(close ? 0 : 2, 0, 0, 0); }
        strip.Height = row;
        from.Height = showBcc.Height = row - 1; subjectLine.Height = row;
        foreach (var box in new[] { to, cc, bcc }) { box.Close = close; box.Tall = row; }
        Fields();
    }
    /// <summary>The room the text has, its margins included, before the tools go to one row.</summary>
    const double TextRoom = 180;
    /// <summary>The least the text itself is given. It gives way down to this before a line from the sender to the subject goes out of sight.</summary>
    const double TextLeast = 60;
    /// <summary>What the text keeps for itself before the notes under the subject and the files under the tools scroll.</summary>
    const double TextKept = 104;
    /// <summary>Beside the strip, From keeps at least this much of the sender's address: all but a very long one, and in few words the name alone.</summary>
    const double FromFull = 150, FromLeast = 40;
    /// <summary>The width of Send with its word, and in a page narrower than the last of these.</summary>
    const double SendWide = 84, SendNarrow = 64, Narrow = 400;
    /// <summary>The room for the saved state whatever it says at the moment, with the time and without it.</summary>
    const double SavedFull = 88, SavedBrief = 36;
    readonly ScrollViewer above = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly StackPanel strip, head = new();
    readonly Border header = new();
    /// <summary>The files of the message, and those that are still on their way into it.</summary>
    readonly Border enclosed = new();
    internal Border Enclosed => enclosed;
    /// <summary>One row of files. However low the window is, they keep that much and scroll in it.</summary>
    const double OneRow = 48;
    readonly Button discard;
    readonly List<TextBlock> labels = [];
    readonly Border subjectLine;
    /// <summary>The strip stands at the end of the first line wherever that line is long enough for both, in few words if need be, so it takes a row of its own only when it has to.</summary>
    bool beside = true, brief, quiet;
    /// <summary>Send stands beside all the lines. When they don't all fit it stands beside the people only, so that the lines can scroll and Send stays whole.</summary>
    bool parted;
    string told = "";
    void Tell(string text) { told = text; saved.Text = brief && text.StartsWith("Saved ", StringComparison.Ordinal) ? quiet ? "" : "Saved" : text; saved.ToolTip = !finished && desk.Connected && text.StartsWith("Saved ", StringComparison.Ordinal) && work.Online.Refusal(Id) is { } why ? $"{text}, on this PC only. {why}" : saved.Text == text ? null : text; }

    /// <summary>The lines above the tools as the blocks they scroll by, each named by its last line and measured from the top of them all. Send keeps the lines beside it together.</summary>
    List<(double Top, double End, FrameworkElement Line)> Blocks()
    {
        var all = new List<(double, double, FrameworkElement)>();
        var top = from.IsVisible ? (FrameworkElement)from : to;
        void Add(FrameworkElement first, FrameworkElement? last = null)
        {
            last ??= first; if (!first.IsVisible || !last.IsVisible || last.ActualHeight <= 0) return;
            all.Add((first.TranslatePoint(new(0, 0), head).Y, last.TranslatePoint(new(0, last.ActualHeight), head).Y, last));
        }
        if (!beside) Add(strip);
        if (parted) { Add(top, cc); Add(bcc); Add(subjectLine); } else Add(top, subjectLine);
        foreach (FrameworkElement bar in bars.Children) Add(bar);
        return all;
    }
    /// <summary>Where the lines may stand when they scroll: at rest, and then each with the start of a block at the very top, so that nothing is left of the one before it.</summary>
    static IEnumerable<double> Stops(List<(double Top, double End, FrameworkElement Line)> blocks) => blocks.Select((b, i) => i == 0 ? 0 : b.Top);
    /// <summary>
    /// Shares the height between the lines above the tools and the text. The text gives way first: down to a few lines of it for the lines from the sender to the subject,
    /// less far for the notes under them. The files under the tools take what is left over above that, one row of them at the least. When that is not enough the lines scroll, and they end with a whole line, after Cc at the least, so that Send and the people are in sight.
    /// </summary>
    void Room()
    {
        double free = ActualHeight - band.ActualHeight - 2 - editor.Margin.Top - editor.Margin.Bottom;
        if (ActualHeight > 0) files.MaxHeight = Math.Max(OneRow, free - head.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Height) - TextKept);
        free -= enclosed.ActualHeight;
        bool apart = ActualHeight > 0 && form.DesiredSize.Height + TextLeast > free;
        if (apart != parted) { parted = apart; Fields(); head.UpdateLayout(); }
        double whole = head.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Height), fold = double.PositiveInfinity, under = 0;
        if (ActualHeight > 0 && whole + TextKept > free)
        {
            // A line keeps a little air under it, so that the rule doesn't sit on it.
            var blocks = Blocks(); var ends = blocks.Select(b => b.End + Space.X1).ToList(); if (ends.Count > 0) ends[^1] = whole;
            int subjectAt = blocks.FindIndex(b => b.Line == subjectLine), peopleAt = parted ? blocks.FindIndex(b => b.Line == cc) : subjectAt;
            double kept = ends.LastOrDefault(e => e <= free - TextKept), bare = ends.Take(subjectAt + 1).LastOrDefault(e => e <= free - TextLeast), people = peopleAt < 0 ? 0 : ends[peopleAt];
            fold = Math.Max(kept, bare);
            if (fold >= whole - 0.5 && ends.Count > 0) fold = double.PositiveInfinity;
            else if (fold <= 0 || fold < people) fold = Math.Max(Metric.Field, free - TextLeast);
            // The last place to scroll to is the start of a line as well, with nothing under the last line if need be.
            if (!double.IsInfinity(fold) && blocks.Count > 0) { double end = whole - fold; under = Math.Max(0, Stops(blocks).Where(s => s >= end - 0.5).DefaultIfEmpty(end).First() - end); }
        }
        above.MaxHeight = fold; if (Math.Abs(head.Margin.Bottom - under) > 0.5) head.Margin = new(0, 0, 0, under);
        // Lines that changed their height under a scrolled view leave it between two of them.
        if (above.VerticalOffset > 0.5) Dispatcher.InvokeAsync(() => Step(false, true), DispatcherPriority.Loaded);
    }
    /// <summary>A line that reaches below the others in sight is not drawn in part. It waits whole, one step further down.</summary>
    void Trim()
    {
        double top = above.VerticalOffset, end = above.ScrollableHeight <= 0.5 ? 0 : Blocks().Select(b => b.End).LastOrDefault(e => e <= top + above.ViewportHeight + 0.5);
        head.Clip = end > top ? new RectangleGeometry(new(0, 0, head.ActualWidth, end)) : null;
    }
    /// <summary>Scrolls the lines to the start of a line: the next one that way, or after scrolling of another kind the nearest one that way.</summary>
    void Step(bool down, bool settle)
    {
        if (above.ScrollableHeight <= 0.5 || Blocks() is not { Count: > 0 } blocks) return;
        double at = above.VerticalOffset, last = above.ScrollableHeight, edge = settle ? -0.5 : 0.5;
        var stops = Stops(blocks).Where(s => s < last - 0.5).Append(last).ToList();
        double next = down ? stops.Where(s => s >= at + edge).DefaultIfEmpty(last).First() : stops.Where(s => s <= at - edge).DefaultIfEmpty(0).Last();
        if (Math.Abs(next - at) > 0.5) above.ScrollToVerticalOffset(next);
    }
    public void Restyle()
    {
        editor.Zoom = desk.Pref.ReaderZoom * window.TextScale; double corner = ((CornerRadius)Application.Current.Resources["ControlRadius"]).TopLeft;
        // One piece as large as this has rounder corners than a button.
        double around = desk.Pref.Rounded ? 14 : corner; sendGround.CornerRadius = new(around); send.Resources["ControlRadius"] = new CornerRadius(around, around, 0, 0); later.Resources["ControlRadius"] = new CornerRadius(0, 0, around, around);
        var (back, text) = Sheet; editor.Surround = ColorOf(back).Color;
        // The page follows the theme while the draft is open. Its colours are for the screen only and never reach the draft.
        if (editor.Ready) _ = desk.Guard(() => editor.PaperAsync(back, text), "Could not change the colours of the page.");
        // A window of its own has its own way to open and to close: the strip keeps only what the window lacks.
        bool own = window is DraftWindow; popOut.Show(!own); shut.Show(!own);
        fromText.Height = double.NaN; Rows();
        // The header fills the top of the pane, corners included. The page under it stays clear of the pane's round corners.
        double round = !own && desk.Pref.Rounded ? Metric.PanelRadius - (desk.Pref.PanelOutlines ? 1 : 0) : 0; header.CornerRadius = new(round, round, 0, 0);
        attach.Resources["IconCorner"] = new CornerRadius(desk.Pref.Rounded ? 12 : corner);
        editor.Margin = new(0, 0, 0, desk.Pref.Rounded ? Space.X3 : 0);
        band.Padding = new(Side, Space.X3, Side, Space.X3);
        Fields();
        foreach (var line in lines) line.Height = ToolHeight;
        fonts.Height = sizes.Height = fonts.MinHeight = sizes.MinHeight = Metric.Compact ? 26 : 28;
        if (IsLoaded) { Gauge(); Fit(); }
    }
    (string Back, string Text) Sheet => desk.Pref.DarkMessages && Palette.IsDark ? (Palette.Hex(Ground), Palette.Hex("Ink")) : (Palette.Hex("Paper") == "#FFFFFF" ? Palette.Hex(Ground) : "#FFFFFF", "#1B1B1B");
    /// <summary>The shade of the pane the draft lies on, by its name in the palette. The header and the page both take it, so a draft is one surface. On screen only.</summary>
    public string Ground
    {
        get;
        set
        {
            if (field == value) return; field = value; header.Tint(value); enclosed.Tint(value); var (back, text) = Sheet; editor.Surround = ColorOf(back).Color;
            if (editor.Ready) _ = desk.Guard(() => editor.PaperAsync(back, text), "Could not change the colours of the page.");
        }
    } = "Paper";

    // ---- Loading -----------------------------------------------------------------------------------------------------

    public async Task OpenAsync(bool focus) => await desk.Guard(async () =>
    {
        // A draft can be closed, or its mailbox let go, while it is still being read. Then nobody waits for it and nothing went wrong.
        try { await ReadAsync(focus); } catch (ObjectDisposedException) when (disposed) { }
        // A draft that couldn't be opened takes nothing, and what was waiting for it is told so.
        finally { loaded.TrySetCanceled(); }
    }, "Could not open the draft.");
    async Task ReadAsync(bool focus)
    {
        var stored = await work.Drafts.GetAsync(Id, work.Life);
        if (disposed) return;
        if (stored == null) { desk.Say("That draft no longer exists.", problem: true); End(); return; }
        if (stored.State is DraftState.Queued)
        {
            // Opening a waiting message takes it back first, so it can't leave while it is being edited.
            if (!await work.Outbox.CancelAsync(Id, work.Life)) { desk.Say("This message has already been sent."); End(); return; }
            stored = await work.Drafts.GetAsync(Id, work.Life) ?? stored;
        }
        else if (stored.State is DraftState.Sending or DraftState.Checking) { desk.Say("This message is being sent and can't be edited."); End(); return; }
        desk.Writes(Id, true);
        turn = await work.Online.UnreadAsync(Id); goes = turn != null && await work.Online.GoesAsync(Id); if (lost.Count == 0) lost.AddRange(stored.Missing.Select(n => (n, $"{n} was chosen for this email and is not in it.", (Func<CancellationToken, Task>?)null)));
        await FillAsync(stored); if (lost.Count > 0 && !disposed) ShowArriving(); await ElsewhereAsync(stored);
        if ((focus || waiting) && !disposed) await FocusAsync();
    }
    /// <summary>What happened to this draft on another device, until it is read and clicked away.</summary>
    DraftTurn? turn; bool goes;
    void Hear(DraftNews news) { if (news.Draft != Id || finished || news.Turn is DraftTurn.Vanished or DraftTurn.Parted) return; (turn, goes) = (news.Turn, news.Goes); if (bars.Tag == null) ShowBars(); }
    /// <summary>The address an email asks its answers to be sent to, where that is another organisation than the one it came from. A familiar name can stand before both.</summary>
    (MailAddress Goes, MailAddress Came)? elsewhere;
    async Task ElsewhereAsync(Draft d)
    {
        if (d.Mode is not (ComposeMode.Reply or ComposeMode.ReplyAll) || d.Source is not { } key) return;
        try
        {
            if (await work.Mailbox.HeaderAsync(key, work.Life) is not { Outgoing: false } h || h.ReplyTo.FirstOrDefault(r => r.Domain.Length > 0 && r.Domain != h.From.Domain) is not { } goes) return;
            elsewhere = (goes, h.From); if (!finished && bars.Tag == null) ShowBars();
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { }
    }
    /// <summary>What is attached before the draft was read from the disk waits for it. Otherwise the draft would come in over it, and the file would be gone without a word.</summary>
    readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task FillAsync(Draft d)
    {
        filling = true;
        try
        {
            draft = d; account = d.Account; attachments = d.Attachments.ToList(); importance = d.Importance; sensitivity = d.Sensitivity; readReceipt = d.ReadReceipt; deliveryReceipt = d.DeliveryReceipt; defer = d.DeferUntil; format = d.Format == BodyFormat.PlainText ? BodyFormat.PlainText : BodyFormat.Html; signature = d.SignatureId; company = d.Sealed;
            var known = work.AccountOf(d.Account)?.Identities.Where(i => i.Address.Same(d.From.Address)).ToList();
            identity = known?.FirstOrDefault(i => i.SharedMailbox == d.SharedMailbox) ?? known?.FirstOrDefault() ?? new(d.From, SharedMailbox: d.SharedMailbox);
            // From can be changed while the text still loads.
            signedFor = Sender; standard = Standard(Signer);
            to.Account = cc.Account = bcc.Account = d.Account;
            to.Set(d.To, d.UnresolvedTo); cc.Set(d.Cc, d.UnresolvedCc); bcc.Set(d.Bcc, d.UnresolvedBcc);
            subject.Text = d.Subject; subject.Settled(); ShowFrom(); Fields(); ShowFiles(); SetTitle(); ShowBars();
            Tell(d.Updated == default ? "" : "Saved " + d.Updated.ToLocalTime().ToString("t"));
            // The fields are live from here on, while the body still loads. What is typed into them now counts.
            filling = false;
            var (back, text) = Sheet; string start = d.Html[..Math.Min(400, d.Html.Length)];
            await editor.LoadAsync(new EditorDocument(d.Html, start.Contains("dir=\"rtl\"", StringComparison.OrdinalIgnoreCase), WritingFonts.With(desk.Pref.Font), desk.Pref.FontSize, back, text), ImageAsync);
            seen = await editor.HtmlAsync(); signedText = SignatureIn(seen); Ready = true; loaded.TrySetResult();
            FollowFrom();
        }
        finally { filling = false; }
    }
    /// <summary>New mail starts in To, replies start in the text, as in Outlook.</summary>
    /// <param name="resume">Coming back to a draft that is already open, so the caret stays where the user left it.</param>
    public Task FocusAsync(bool resume = false)
    {
        // The text is still on its way, or on its way back. Whoever wanted to write in it gets there as soon as it is.
        if (!Ready || !editor.Ready) { waiting = true; return Task.CompletedTask; }
        waiting = false; if (resume) return editor.FocusAsync(false);
        if (to.People.Count == 0 && to.Unresolved.Length == 0) { to.Focus(true); return Task.CompletedTask; }
        if (subject.Text.Length == 0) { subject.Focus(); return Task.CompletedTask; }
        return editor.FocusAsync(true);
    }
    bool waiting;
    /// <summary>Into the text itself, wherever else something is still empty.</summary>
    Task TextAsync(bool atStart) { if (Ready && editor.Ready) return editor.FocusAsync(atStart); waiting = true; return Task.CompletedTask; }
    async Task<(byte[] Bytes, string Type)?> ImageAsync(string cid, CancellationToken cancel) =>
        attachments.FirstOrDefault(a => a.ContentId == cid) is { } a ? (await work.Drafts.ReadAsync(a, cancel), a.ContentType) : null;
    /// <summary>The quoted email's pictures load when they do in the reader. If that email is gone, nobody can tell whether it was junk, so they don't.</summary>
    async Task<bool> PicturesWelcomeAsync() => draft?.Source is not { } source ? desk.Pref.AutoPictures : await work.Mailbox.HeaderAsync(source, work.Life) is { } h && ReaderView.Welcome(desk, h);
    void SetTitle()
    {
        string s = subject.Text.Trim(), next = s.Length > 0 ? s : draft?.Mode is null or ComposeMode.New ? "New message" : "(No subject)";
        if (TitleText != next) { TitleText = next; TitleChanged?.Invoke(next); }
    }
    /// <summary>Whether there is another sender to choose, or the one in use is a shared mailbox, which the writer should always see named.</summary>
    internal static bool Senders(IReadOnlyList<Account> accounts, Identity now) => accounts.Sum(a => Math.Max(1, a.Identities.Count)) > 1 || now.SharedMailbox != null;
    /// <summary>From shows only where there is a choice of sender, and Bcc once it is asked for or filled.</summary>
    void Fields()
    {
        // A Bcc line that is shown stays for as long as the draft is open. Taking its last name off must not take the line from under the caret.
        bool b = showingBcc |= bcc.People.Count > 0 || bcc.Unresolved.Length > 0, f = Senders(work.Mailbox.Accounts, identity);
        foreach (var e in bccLine) e.Show(b); showBcc.Show(!b); foreach (var e in fromLine) e.Show(f);
        // The strip needs no row for itself where the first line holds both: with the time and the whole address, or in fewer words.
        double line = form.ActualWidth - form.ColumnDefinitions[0].ActualWidth - form.ColumnDefinitions[1].ActualWidth, ways = strip.ActualWidth - saved.ActualWidth;
        if (form.ActualWidth > 0 && strip.ActualWidth > 0)
        {
            // In a narrow page Send gives some of its width to the lines beside it. They are measured once it has.
            double wide = form.ActualWidth < Narrow ? SendNarrow : SendWide;
            if (send.MinWidth != wide) { send.MinWidth = wide; sendPair.Margin = new(0, 0, wide == SendWide ? Space.X5 : Space.X3, 0); Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Fields); }
            bool few = line - ways - SavedFull < FromFull;
            if (few != brief) { brief = few; ShowFrom(); }
            // Where even the name would be cut, "Saved" gives way to it. Anything else about the draft is always said.
            quiet = brief && line - ways - SavedBrief < UI.TextWidth(fromText) + fromText.Margin.Left + fromText.Margin.Right; Tell(told);
            beside = line - ways - (quiet ? 0 : brief ? SavedBrief : SavedFull) >= FromLeast;
        }
        int first = f ? 1 : 2; Grid.SetRow(strip, beside ? first : 0); Grid.SetColumn(strip, beside ? 3 : 0); Grid.SetColumnSpan(strip, beside ? 1 : 4);
        Grid.SetColumnSpan(fromText, beside ? 1 : 2);
        // Only the first row of names makes room for what stands at the end of its line.
        to.Kept = beside && !f ? strip.ActualWidth : 0; cc.Kept = b ? 0 : showBcc.ActualWidth + showBcc.Margin.Left;
        // Send is as tall as To, Cc and Subject are with one row each, and stands in the middle of the lines however tall they grow.
        Grid.SetRow(sendPair, first); Grid.SetRowSpan(sendPair, (parted ? 3 : 5) - first + 1); sendPair.Height = Row * (parted && !f ? 2 : 3); later.Height = Math.Round(sendPair.Height * .29);
    }
    /// <summary>The notes under the subject begin and end with everything else in the header.</summary>
    void BarsAir() { foreach (FrameworkElement bar in bars.Children) bar.Margin = new(Side, 0, Side, Space.X2); }
    /// <summary>The address book for one line. Whatever was typed there stays, and complete addresses in it become names first.</summary>
    internal void Choose(RecipientBox box, string line)
    {
        box.Take(false);
        var chosen = AddressBook.Ask(window, work, account, line, box.People);
        if (chosen.Count > 0) box.Add(chosen);
        box.Focus(true);
    }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    void Touch()
    {
        if (filling || finished) return;
        // Whoever types on without a pause is saved in between as well.
        long now = Environment.TickCount64; if (!dirty) since = now;
        dirty = touched = true; Fields(); Tell(""); if (!autosave.IsEnabled || now - since < Longest) { autosave.Stop(); autosave.Start(); }
        if (bars.Tag is "blockers") ShowBars();
    }
    /// <summary>What is just being said is about this draft, whichever window is in front.</summary>
    internal bool Speaking { get; private set; }
    /// <summary>How long a change may wait for a pause in the typing, in milliseconds.</summary>
    const int Longest = 4000; long since;
    /// <summary>The page ended before the last words were saved, and that it isn't there again.</summary>
    bool torn, stuck;
    /// <summary>The editor reports typing a moment after it happens. Words that were already saved when Send said why it can't send must not take that reason off the screen.</summary>
    async Task LateAsync()
    {
        try { if (await editor.HtmlAsync() != seen) Touch(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Touch(); }
        catch (OperationCanceledException) { }
    }
    /// <summary>Saves whatever is on screen. True only when the store has confirmed it.</summary>
    public async Task<bool> SaveAsync()
    {
        if (draft == null) return true;
        // The editor reports typing a moment after it happens. A save asked for in that moment takes those words along.
        if (Ready && !dirty && !finished && seen != null)
            try { if (await editor.HtmlAsync() != seen) Touch(); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { if (!disposed) dirty = true; }
        autosave.Stop();
        await gate.WaitAsync();
        try
        {
            if (!dirty || finished) return true;
            dirty = false;
            string html = Ready ? seen = await editor.HtmlAsync() : draft.Html;
            var next = draft with
            {
                Account = account, From = work.Named(identity.Address), SharedMailbox = identity.SharedMailbox, To = to.People.ToList(), Cc = cc.People.ToList(), Bcc = bcc.People.ToList(),
                UnresolvedTo = to.Unresolved, UnresolvedCc = cc.Unresolved, UnresolvedBcc = bcc.Unresolved, Subject = subject.Text, Html = html, Attachments = attachments.ToList(), Missing = [.. lost.Select(l => l.Name)],
                Importance = importance, Sensitivity = sensitivity, ReadReceipt = readReceipt, DeliveryReceipt = deliveryReceipt, DeferUntil = defer, Format = format, SignatureId = signature, Sealed = company, State = DraftState.Editing, Problem = null
            };
            try { draft = await work.Drafts.SaveAsync(next, CancellationToken.None); }
            catch (MailException ex) when (ex.Error == MailError.Conflict)
            {
                // Another window saved this draft. Neither version may be lost, so this one becomes its own draft.
                draft = await work.Drafts.SaveAsync(next with { Id = Guid.NewGuid(), Revision = 0, Token = null }, CancellationToken.None);
                desk.Writes(Id, false); Id = draft.Id; if (!disposed) desk.Writes(Id, true);
                desk.Say("This draft was also changed somewhere else. Your version is saved as a separate draft.", problem: true);
            }
            if (!dirty) Tell("Saved " + draft.Updated.ToLocalTime().ToString("t"));
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dirty = true; desk.Record(ex); Tell("Not saved yet");
            // While the page is on its way back, that is said at the draft itself.
            Speaking = true; try { if (editor.Ready) desk.Say("The draft could not be saved. Correspo keeps trying. " + Desk.Explain(ex), problem: true); } finally { Speaking = false; }
            if (!disposed) { autosave.Interval = TimeSpan.FromSeconds(4); autosave.Start(); }
            return false;
        }
        finally { if (!dirty) autosave.Interval = TimeSpan.FromMilliseconds(700); gate.Release(); }
    }
    /// <summary>The save before the view goes away. It waits for a send in progress and for files still being attached, and includes the words typed a moment ago.</summary>
    internal async Task<bool> KeepAsync()
    {
        await sending; await signing;
        TellWaiting(); await FilesAsync();
        return await SaveAsync();
    }
    /// <summary>A send or a file is still in progress, so this draft can't be let go yet.</summary>
    internal bool Busy => !sending.IsCompleted || incoming.Count > 0 || editor.Pasting;
    /// <summary>Names the file that everything waits for, with a way to do without it.</summary>
    internal void TellWaiting() { if (incoming.Count > 0) desk.Say($"Waiting for {incoming[0].Name} to be attached…", "Stop", StopFiles); }
    void StopFiles() { foreach (var i in incoming.ToArray()) i.Stop.Cancel(); }
    /// <summary>Nothing more can be typed while the mailbox under this draft is being let go.</summary>
    internal void Seal(bool on) { IsEnabled = !on; editor.Visibility = on ? Visibility.Hidden : Visibility.Visible; }
    /// <summary>Called before the view closes. An untouched new draft disappears, anything else is kept.</summary>
    /// <param name="settled">Whoever closes has already saved this draft or was told to lose it, so nothing is asked or said again.</param>
    public async Task<bool> LeaveAsync(bool settled = false)
    {
        bool kept = await KeepAsync();
        if (finished || draft == null) return true;
        // One that also lies in the mailbox was begun somewhere else. Only looking at it must not throw it away there.
        // The first version of a draft can hold words as well: one that was kept beside another, or came along from another place. Those stay.
        if (!touched && draft.Revision <= 1 && (desk.Begun.Contains(Id) || Blank) && draft.State == DraftState.Editing && !await work.Online.LinkedAsync(Id))
        {
            finished = true;
            await desk.Guard(() => work.Drafts.DiscardAsync(Id, CancellationToken.None), "Could not remove the empty draft.");
            return true;
        }
        if (settled) return true;
        if (!kept) return Dialog.Ask(window, "This draft is not saved", "Correspo could not save your latest changes. Close anyway and lose them?", "Keep writing", "Close and lose changes") == 1;
        // Another device sent it or threw it away, and nothing new is in it. It said so, and it goes now.
        if (await work.Online.GoesAsync(Id)) return true;
        var id = Id; desk.Say("Draft kept in Drafts", "Discard", () => _ = desk.DiscardAsync(id, work));
        return true;
    }
    /// <summary>Saves the last words, removes the draft and closes the view. No save can come in between. When removing fails, the view stays usable.</summary>
    internal async Task DiscardAsync(Func<Guid, Task> remove)
    {
        StopFiles();
        await KeepAsync(); await gate.WaitAsync();
        try { await remove(Id); finished = true; } finally { gate.Release(); }
        End();
    }
    void End() { finished = true; autosave.Stop(); Finished?.Invoke(); }

    // ---- Sending -----------------------------------------------------------------------------------------------------

    public Task SendAsync() => sending.IsCompleted ? sending = SendNowAsync() : sending;
    async Task SendNowAsync()
    {
        if (!Ready || draft == null || finished || !IsEnabled) return;
        send.IsEnabled = false; long asked = Environment.TickCount64;
        try
        {
            // A message never leaves without a file its writer has already chosen.
            if ((await FilesAsync()).Except(lost.Select(l => l.Why)).ToList() is { Count: > 0 } missing) { Block(missing); return; }
            if (lost.Count > 0 && Dialog.Ask(window, lost.Count == 1 ? "A file is missing" : "Files are missing", $"{string.Join(", ", lost.Select(l => l.Name))} could not be attached.", "Keep writing", "Send without " + (lost.Count == 1 ? "it" : "them")) != 1) return;
            foreach (var box in new[] { to, cc, bcc }) await box.ResolveAsync();
            await signing;
            // Asked before the save, so that whatever is typed meanwhile is in it.
            if (!await desk.StillToSendAsync(window, work, draft.Id)) return;
            dirty = true; var own = draft.Id;
            if (!await SaveAsync()) return;
            // Saved beside another version, this is a second message. The first may already be on its way, so its writer decides.
            if (draft.Id != own) { Block(["This draft was changed or sent somewhere else in the meantime, so nothing was sent from here. Your version is now a draft of its own."]); return; }
            // Told after the save, which brings in the last words typed. Those would take the note away again.
            if (new[] { to, cc, bcc }.SelectMany(b => b.Unseen(asked)).ToList() is { Count: > 0 } guessed) { Block(guessed); return; }
            if (draft.DeferUntil <= work.Now) { Block(["The time chosen for this email has passed. Choose another one, or send it without delay."]); return; }
            if (desk.Obstacle(Capability.Send) is { } why) { Block([why + " Your draft is saved."]); return; }
            var owner = work.AccountOf(account) ?? throw new MailException(MailError.NotFound, "The sending account is no longer connected.");
            var check = work.Outbox.Check(draft, owner);
            if (check.Blockers.Count > 0) { Block(check.Blockers); if (to.People.Count + cc.People.Count + bcc.People.Count == 0) to.Focus(true); return; }
            if (check.Warnings.Count > 0 && Dialog.Ask(window, "Send this message?", string.Join("\n\n", check.Warnings), "Send", "Keep writing") != 0) return;
            // One that waits for its time can be taken back until then, so it needs no pause of its own.
            await work.Outbox.QueueAsync(draft.Id, draft.DeferUntil != null ? TimeSpan.Zero : TimeSpan.FromSeconds(desk.Pref.HoldSeconds), CancellationToken.None);
            work.Mailbox.RememberRecipients(draft.To.Concat(draft.Cc).Concat(draft.Bcc));
            End(); if (draft.DeferUntil is { } due) SendTimes.Tell(desk, draft.Id, due);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ex is not MailException) desk.Record(ex); Block(["Not sent. " + Desk.Explain(ex)]); }
        finally { send.IsEnabled = true; }
    }
    void Block(IReadOnlyList<string> why) { ShowBars(); foreach (var w in why) bars.Children.Insert(0, ReaderView.Bar("\uE7BA", w, true)); bars.Tag = "blockers"; BarsAir(); }
    void ShowBars()
    {
        bars.Children.Clear(); bars.Tag = null;
        if (stuck) bars.Children.Add(ReaderView.Bar("\uE7BA", "The page you write on has ended and could not be opened again. What you wrote before your last sentence is saved.", true, ("Try again", editor.Reopen)).Id("Compose.Stuck"));
        else if (torn) bars.Children.Add(ReaderView.Bar("\uE7BA", MailEditorView.Torn, true, ("Close", () => { torn = false; ShowBars(); })).Id("Compose.Torn"));
        if (draft?.Problem != null) bars.Children.Add(ReaderView.Bar("\uE7BA", draft.Problem, true));
        const string leaves = "Unless you write something new here, it goes from this PC too when you close it.";
        if (turn is { } happened) bars.Children.Add(ReaderView.Bar("\uE7BA", happened switch
        {
            DraftTurn.Both => "This draft was also changed on another device. You see your version from this PC. The other one is in Deleted Items.",
            DraftTurn.Sent => "This email was sent from another device. " + (goes ? leaves : "What you see here is still a draft."),
            DraftTurn.Deleted => "This draft was deleted on another device. " + (goes ? leaves : "Here it is still a draft."),
            _ => "This draft is no longer in your mailbox. It may have been sent from another device. " + (goes ? leaves : "Here it is still a draft.")
        }, happened != DraftTurn.Both, ("Close", () => { turn = null; ShowBars(); _ = work.Online.ReadAsync(Id); })).Id("Compose.Elsewhere"));
        if (elsewhere is { } way && new[] { to, cc, bcc }.Any(b => b.People.Any(p => p.Same(way.Goes.Address)))) bars.Children.Add(ReaderView.Bar("\uE7BA", $"This answer goes to {way.Goes.Address}. The email came from {way.Came.Address}, and asks for answers to be sent there instead.", false));
        if (format == BodyFormat.PlainText) bars.Children.Add(ReaderView.Bar("\uE8A4", "This message will be sent as plain text. Formatting is left out, and pictures go along as files.", false, ("Use HTML", () => { format = BodyFormat.Html; ShowBars(); Touch(); })));
        if (defer is { } due) bars.Children.Add(ReaderView.Bar(Icons.Clock, due > work.Now ? $"Goes out {SendTimes.Words(due, work.Now)}.{(work.Outbox.HoldsHere(account) ? " Correspo has to be open then." : "")}" : $"This was to go out {SendTimes.Words(due, work.Now)}.", false, ("Change", AskTime), ("Send without delay", () => Defer(null))));
        sendIcon.Text = defer == null ? Icons.Sent : Icons.Clock; sendWord.Text = defer == null ? "Send" : "Schedule"; send.ToolTip = defer is { } at ? $"Send {SendTimes.Words(at, work.Now)}  Ctrl+Enter" : "Send  Ctrl+Enter"; send.Named(sendWord.Text);
        if (importance != Importance.Normal) bars.Children.Add(ReaderView.Bar(importance == Importance.High ? "\uE8C9" : "\uE74B", importance == Importance.High ? "High importance." : "Low importance.", false, ("Clear", () => { importance = Importance.Normal; ShowBars(); Touch(); })));
        if (sensitivity != Sensitivity.Normal) bars.Children.Add(ReaderView.Bar("\uE72E", $"Marked {sensitivity.ToString().ToLowerInvariant()}.", false, ("Clear", () => { sensitivity = Sensitivity.Normal; ShowBars(); Touch(); })));
        BarsAir();
    }

    // ---- Attachments and pictures ------------------------------------------------------------------------------------

    void ShowFiles()
    {
        files.Show(attachments.Where(a => !a.Inline).Select(a => new AttachmentItem(a.Name, a.ContentType, a.Size, a.Kind, cancel => work.Drafts.ReadAsync(a, cancel), a.Url,
        () => { attachments.Remove(a); ShowFiles(); Touch(); }) { Prepare = () => Prepare(a) }).ToList()); Air();
    }
#if CHECKS
    internal static Func<string[]>? Picked;
    /// <summary>Stands for a slow disk or a file that is only in the cloud.</summary>
    internal static Func<string, Task>? Slow;
#endif
    void PickFiles()
    {
#if CHECKS
        if (Picked != null) { _ = AttachAsync(Picked()); return; }
#endif
        if (FilePick.Open(window, "Attach files", "All files|*.*", many: true) is { Length: > 0 } files) _ = AttachAsync(files);
    }
    /// <summary>The files opened last, then everywhere else a file can come from.</summary>
    internal Task OfferFilesAsync(FrameworkElement at)
    {
#if CHECKS
        if (Picked != null) { PickFiles(); return Task.CompletedTask; }
#endif
        return AttachMenu.ShowAsync(at, [.. attachments.Select(a => a.SourcePath).OfType<string>()], PickFiles, path => _ = AttachAsync([path]), MoreFilesAsync);
    }
    async Task<IReadOnlyList<Control>> MoreFilesAsync()
    {
        List<Control> more = [Option("Attach an email…", () => _ = AttachMessagesAsync(MailPicker.Ask(window, work)), icon: Symbol(Icons.Mail)).Id("Attach.Email")];
        // An answer leaves the files of the email behind. Whoever answers often wants to send one of them back.
        if (draft is not { Source: { } source, Mode: ComposeMode.Reply or ComposeMode.ReplyAll }) return more;
        try
        {
            var load = work.Mailbox.ContentAsync(source, work.Life); if (await Task.WhenAny(load, Task.Delay(300)) != load) return more;
            var there = (await load).Attachments.Where(a => a.Listed && a.Kind != AttachmentKind.CloudLink).ToList(); if (there.Count == 0) return more;
            var under = new MenuItem { Header = "From the email you're answering", Icon = Symbol(Icons.Attach) }.Id("Attach.Answered");
            void Take(AttachmentInfo a) => _ = BringAsync(a.Name, async cancel =>
            {
                var kept = await work.Drafts.AttachBytesAsync(a.Name, a.ContentType, await work.Mailbox.AttachmentAsync(source, a.Id, cancel), false, null, cancel); cancel.ThrowIfCancellationRequested();
                if (attachments.Any(x => !x.Inline && x.Name == kept.Name && x.Sha256 == kept.Sha256)) { desk.Say(kept.Name + " is already attached."); return; }
                attachments.Add(kept with { Kind = a.Kind }); ShowFiles(); Touch();
            });
            foreach (var a in there.Take(15)) { var (glyph, colour) = MailIcons.ForFile(a.Name, a.Kind); var icon = Symbol(glyph); icon.Foreground = ColorOf(colour); var row = Option(AttachMenu.Brief(a.Name), () => Take(a), FileSize(a.Size)); row.Icon = icon; under.Items.Add(row); }
            if (there.Count > 1) { under.Items.Add(new Separator()); under.Items.Add(Option($"All {there.Count}", () => { foreach (var a in there) Take(a); }, icon: Symbol(Icons.All))); }
            more.Add(under);
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { }
        return more;
    }

    /// <summary>What an attached file is made ready with: another name, less weight. Either can be taken back.</summary>
    IEnumerable<Control> Prepare(DraftAttachment a)
    {
        if (a.Kind == AttachmentKind.CloudLink) yield break;
        yield return Option("Rename…", () => RenameFile(a)).Id("Attachment.Rename");
        if (a.Kind == AttachmentKind.File && Smaller.Can(a.Name, a.Size)) yield return Option("Compress", () => _ = ShrinkAsync(a)).Id("Attachment.Compress");
    }
    void RenameFile(DraftAttachment a)
    {
        string end = Path.GetExtension(a.Name), stem = Path.GetFileNameWithoutExtension(a.Name);
        string Whole(string typed) => typed.Trim() + (typed.Trim().EndsWith(end, StringComparison.OrdinalIgnoreCase) ? "" : end);
        if (Dialog.Prompt(window, "Rename the file", $"Name{(end.Length > 0 ? $" (without {end})" : "")}", stem, "Rename", typed => typed.Trim().Length == 0 ? "Write a name." : Shell.Files.SafeName(Whole(typed)) != Whole(typed) ? "A name can't contain \\ / : * ? \" < > |, or end in a dot." : null) is not { } typed) return;
        string name = Whole(typed); int at = attachments.IndexOf(a); if (at < 0 || name == a.Name) return;
        var made = a with { Id = Guid.NewGuid().ToString("N"), Name = name }; attachments[at] = made; ShowFiles(); Touch(); desk.Say($"Renamed to {name}. The file on your PC keeps its name.", "Undo", () => Back([a], made));
    }
    internal Task ShrinkAsync(DraftAttachment a) => ChangeAsync([a], "Compressing", async cancel =>
    {
        var bytes = await work.Drafts.ReadAsync(a, cancel); if (await Task.Run(() => Smaller.Make(a.Name, bytes, cancel), cancel) is not { } made) { desk.Say(a.Name + " is already about as small as it gets."); return null; }
        return (made.Name, made.Name == a.Name ? a.ContentType : "", made.Bytes, $"{made.Name} went from {FileSize(a.Size)} to {FileSize(made.Bytes.Length)}. The file on your PC is unchanged.");
    });
    /// <summary>Puts one file in the place of others. What was there stays in the draft's store for days, so it can come back.</summary>
    Task ChangeAsync(DraftAttachment[] old, string doing, Func<CancellationToken, Task<(string Name, string Type, byte[] Bytes, string Said)?>> make) => BringAsync(old[0].Name, async cancel =>
    {
        if (await make(cancel) is not { } m) return;
        var made = await work.Drafts.AttachBytesAsync(m.Name, m.Type, m.Bytes, false, null, cancel); cancel.ThrowIfCancellationRequested();
        int at = attachments.IndexOf(old[0]); if (at < 0) return; foreach (var a in old) attachments.Remove(a);
        attachments.Insert(Math.Min(at, attachments.Count), made); ShowFiles(); Touch(); desk.Say(m.Said, "Undo", () => Back(old, made));
    }, doing);
    void Back(DraftAttachment[] old, DraftAttachment made)
    {
        int at = attachments.IndexOf(made); if (disposed || at < 0) return;
        attachments.RemoveAt(at); attachments.InsertRange(at, old); ShowFiles(); Touch();
    }
    public Task AttachAsync(IReadOnlyList<string> paths) => Task.WhenAll(paths.Select(path => BringAsync(Path.GetFileName(path), async cancel =>
    {
#if CHECKS
        if (Slow != null) await Slow(path).WaitAsync(cancel);
#endif
        var a = await work.Drafts.AttachFileAsync(path, cancel); cancel.ThrowIfCancellationRequested();
        if (attachments.Any(x => !x.Inline && x.Name == a.Name && x.Sha256 == a.Sha256)) { desk.Say(a.Name + " is already attached."); return; }
        bool twin = attachments.Any(x => !x.Inline && x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
        attachments.Add(a); ShowFiles(); Touch();
        if (twin) desk.Say($"Two different files named {a.Name} are attached.", problem: true);
        if (Shell.Files.Blocked(a.Name)) desk.Say($"Many mail systems block files like {a.Name}.", problem: true);
    })).ToList());
    internal Task AttachMessagesAsync(IReadOnlyList<MessageRow> rows) => Task.WhenAll(rows.Where(r => !r.Key.IsLocalDraft).Select(r =>
    {
        var name = Shell.Files.Titled(r.Header.Subject, ".eml");
        return BringAsync(name, async cancel =>
        {
            var a = await work.Drafts.AttachBytesAsync(name, "message/rfc822", await desk.ExportAsync(r, cancel, work), false, null, cancel); cancel.ThrowIfCancellationRequested();
            attachments.Add(a with { Kind = AttachmentKind.Message }); ShowFiles(); Touch();
        });
    }).ToList());
    /// <summary>The picture somebody copied goes along as a file and not in the text.</summary>
    async Task AttachPictureAsync()
    {
        if (await WritingTools.PictureAsync() is not { } png) { desk.Say("There is no copied picture to attach.", problem: true); return; }
        bool Taken(string n) => attachments.Any(a => !a.Inline && a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) || incoming.Any(i => i.Name == n);
        string name = "Picture.png"; for (int i = 2; Taken(name); i++) name = $"Picture {i}.png";
        await BringAsync(name, async cancel => { var a = await work.Drafts.AttachBytesAsync(name, "image/png", png, false, null, cancel); cancel.ThrowIfCancellationRequested(); attachments.Add(a); ShowFiles(); Touch(); });
    }
    async Task<string> InlineAsync(DroppedImage image)
    {
        string cid = Guid.NewGuid().ToString("N")[..16] + "@correspo.invalid";
        var problem = await BringAsync(image.Name, async cancel => attachments.Add(await work.Drafts.AttachBytesAsync(image.Name, image.ContentType, image.Bytes, true, cid, cancel)), inText: true);
        return problem == null ? cid : throw new MailException(MailError.Invalid, problem);
    }

    /// <summary>Something on its way into the draft. Done holds the reason when it didn't arrive.</summary>
    sealed class Incoming(string name, string? doing) { public string Name => name; public string? Doing => doing; public CancellationTokenSource Stop { get; } = new(); public Task<string?> Done = Task.FromResult<string?>(null); }
    readonly List<Incoming> incoming = [];
    /// <summary>What was chosen for this email and didn't arrive. It stays on the screen until it is attached after all or its writer lets it go.</summary>
    readonly List<(string Name, string Why, Func<CancellationToken, Task>? Bring)> lost = [];
    /// <summary>Takes files in one after the other, so they keep their order. One that takes a while is shown and can be stopped.</summary>
    /// <param name="doing">What happens to it, when it is in the draft already.</param>
    /// <param name="inText">It is a picture whose place is in the text, so it is seen at once that it isn't there.</param>
    Task<string?> BringAsync(string name, Func<CancellationToken, Task> bring, string? doing = null, bool inText = false)
    {
        var item = new Incoming(name, doing); var before = incoming.LastOrDefault()?.Done; incoming.Add(item);
        _ = RevealAsync(); return item.Done = RunAsync();
        async Task RevealAsync() { await Task.Delay(250); if (incoming.Contains(item)) ShowArriving(); }
        async Task<string?> RunAsync()
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(item.Stop.Token, work.Life);
            try
            {
                if (!Ready) await loaded.Task.WaitAsync(stop.Token); if (before != null) await before.WaitAsync(stop.Token);
                await bring(stop.Token).LetGo().WaitAsync(stop.Token); if (doing == null) lost.RemoveAll(l => l.Name == name); return null;
            }
            catch (Exception ex)
            {
                bool stopped = ex is OperationCanceledException; if (!stopped && ex is not MailException) desk.Record(ex);
                string why = doing != null ? $"{name} stays as it was. {(stopped ? "" : Desk.Explain(ex))}".Trim() : stopped ? name + " was not attached." : $"Could not attach {name}. {Desk.Explain(ex)}";
                if (!stopped && doing == null && !inText) { lost.RemoveAll(l => l.Name == name); lost.Add((name, why, bring)); Touch(); }
                else if (!disposed && !work.Life.IsCancellationRequested) desk.Say(why, problem: !stopped);
                return doing != null ? null : why;
            }
            finally { incoming.Remove(item); if (arriving.Children.Count > 0 || lost.Count > 0) ShowArriving(); }
        }
    }
    void ShowArriving()
    {
        arriving.Children.Clear();
        foreach (var l in lost.ToArray()) 
        {
            (string, Action) leave = ("Leave it out", () => { lost.Remove(l); ShowArriving(); Touch(); });
            arriving.Children.Add(ReaderView.Bar("\uE7BA", l.Why, true, l.Bring is { } bring ? [("Try again", () => { lost.Remove(l); ShowArriving(); _ = BringAsync(l.Name, bring); }), leave] : [leave]));
        }
        foreach (var i in incoming) arriving.Children.Add(ReaderView.Bar("\uE723", $"{i.Doing ?? "Attaching"} {i.Name}…", false, ("Stop", i.Stop.Cancel)));
        Air();
    }
    /// <summary>Waits for everything that is still being attached and returns what didn't arrive.</summary>
    async Task<List<string>> FilesAsync()
    {
        var missing = new List<string>(); if (incoming.Count == 0 && !editor.Pasting) return missing;
        while (incoming.Count > 0 || editor.Pasting)
            if (incoming.Count == 0) await Task.Delay(20); else if (await incoming[0].Done is { } why) missing.Add(why);
        // A picture is put into the text right after its file has arrived.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        return missing;
    }

    // ---- Menus -------------------------------------------------------------------------------------------------------

    // On a short line the name stands for the address, so the tool tip says all of it.
    void ShowFrom()
    {
        var known = work.Named(identity.Address); string behalf = identity.SharedMailbox != null && identity.OnBehalf ? "  (on behalf of)" : "", whole = known + behalf;
        fromText.ToolTip = whole; fromText.Text = brief ? known.Display + behalf : whole;
    }
    internal IEnumerable<Control> FromMenu()
    {
        bool first = true;
        foreach (var a in work.Mailbox.Accounts)
        {
            if (!first) yield return new Separator(); first = false;
            foreach (var i in a.Identities.Count > 0 ? a.Identities : [new Identity(a.Address, true)])
                yield return Option(work.Named(i.Address).ToString(), () => { account = a.Id; identity = i; to.Account = cc.Account = bcc.Account = a.Id; ShowFrom(); Touch(); FollowFrom(); }, check: a.Id == account && i.Address.Same(identity.Address.Address));
        }
    }
    /// <summary>The mailbox whose signature belongs here: the shared one while writing for it.</summary>
    string Signer => identity.SharedMailbox ?? account;
    /// <summary>Whom the signature is for. A company signature depends on the address as well as on the mailbox.</summary>
    string Sender => Signer + "|" + identity.Address.Address.ToLowerInvariant();
    void FollowFrom() { if (Ready && signing.IsCompleted) signing = FollowFromAsync(); }
    /// <summary>Another sender brings its own default signature. One the user picked or edited stays.</summary>
    async Task FollowFromAsync()
    {
        while (signedFor != Sender && !finished)
        {
            string? was = standard, next = Standard(Signer); signedFor = Sender; standard = next;
            // The company's own is filled in anew for every address, or goes where the address has none. Whoever picked another one, or none, keeps that.
            if (CompanySignatures.Owns(signature)) { string? stays = chosen || next == null ? signature : next; await desk.Guard(() => PutAsync(stays), "Could not change the signature."); continue; }
            if (chosen || was == next || signature != was) continue;
            if (CompanySignatures.Owns(next) && was == null) { await desk.Guard(() => PutAsync(next), "Could not change the signature."); continue; }
            await desk.Guard(async () =>
            {
                var all = await work.Drafts.SignaturesAsync(work.Life);
                string now = SignatureIn(await editor.HtmlAsync());
                if (was != null && (now != signedText || Plain(now) != Plain(all.FirstOrDefault(s => s.Id == was)?.Html ?? ""))) return;
                if (!chosen) await PutAsync(next);
            }, "Could not change the signature.");
        }
        string Plain(string html) => string.Join(" ", work.Formats.PlainText(html).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
    string? Standard(string id) => work.AccountOf(id)?.ServiceSignature == true ? null : desk.Signed(work, id).For(draft?.Mode ?? ComposeMode.New);
    /// <summary>Nobody wrote anything into it yet. Its signature doesn't count.</summary>
    bool Blank
    {
        get
        {
            if (draft is not { Mode: ComposeMode.New } d || d.To.Count + d.Cc.Count + d.Bcc.Count + d.Attachments.Count(a => a.ContentId == null) > 0 || d.Subject.Trim().Length > 0) return false;
            var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(d.Html); foreach (var s in page.QuerySelectorAll("[data-signature]").ToList()) s.Remove();
            return page.Body is not { } body || body.TextContent.Trim().Length == 0 && body.QuerySelector("img,table") == null;
        }
    }
    static string SignatureIn(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html).QuerySelector("[data-signature]")?.InnerHtml ?? "";
    async Task SignatureMenuAsync(Button at)
    {
        var all = await work.Drafts.SignaturesAsync(work.Life);
        var items = new List<Control>();
        foreach (var s in desk.Company.All) items.Add(Option(s.Name, () => { chosen = true; _ = desk.Guard(() => PutAsync(s.Id), "Could not add the signature."); }, check: signature == s.Id));
        if (items.Count > 0 && all.Count > 0) items.Add(new Separator());
        foreach (var s in all) items.Add(Option(s.Name, () => _ = SignAsync(s), check: signature == s.Id));
        items.Add(Option("No signature", () => _ = SignAsync(null), check: signature == null));
        items.Add(new Separator()); items.Add(Option("Edit signatures…", () => Preferences.Open(window, "Signatures")));
        Pop(at, items);
    }
    public Task SignAsync(Signature? s) { chosen = true; return desk.Guard(() => PutSignatureAsync(s), "Could not change the signature."); }
    /// <summary>Puts a signature in by its id. The choice of a company signature stays with the draft where the address has none, because the next address may have one.</summary>
    async Task PutAsync(string? id)
    {
        if (!CompanySignatures.Owns(id)) { await PutSignatureAsync(id == null ? null : (await work.Drafts.SignaturesAsync(work.Life)).FirstOrDefault(s => s.Id == id)); return; }
        // Taken out first: were the directory out of reach, the signature of another sender must not stay.
        if (company != null) await PutSignatureAsync(null);
        signature = id;
        if (work.AccountOf(account) is { } owner && await desk.Company.ForAsync(work, id!, owner, identity.Address, work.Life) is { } filled) await PutSignatureAsync(filled);
        signature = id; Touch();
    }
    async Task PutSignatureAsync(Signature? s)
    {
        // An earlier message in the quote can carry the same signature with an older logo, so these pictures get ids of their own.
        string html = s?.Html ?? "";
        foreach (var image in s?.Images ?? [])
        {
            string unique = $"{Guid.NewGuid():N}@signature.correspo.invalid";
            if (image.ContentId is not { Length: > 0 } old || !html.Contains("cid:" + old, StringComparison.OrdinalIgnoreCase)) continue;
            html = html.Replace("cid:" + old, "cid:" + unique, StringComparison.OrdinalIgnoreCase);
            attachments.Add(image with { Id = Guid.NewGuid().ToString("N"), Inline = true, ContentId = unique });
        }
        await editor.ReplaceSignatureAsync(s?.Id ?? "", s == null ? "" : work.Formats.Sanitise(html));
        signature = s?.Id; company = s?.Sealed; signedText = SignatureIn(await editor.HtmlAsync()); Touch();
    }
    /// <summary>Everything that has no button of its own, and every tool the band had no room for.</summary>
    internal IEnumerable<Control> MoreMenu()
    {
        MenuItem Choice<T>(string name, T now, Action<T> set, params (string, T)[] values) where T : notnull
        {
            var g = new MenuItem { Header = name }.Signed();
            foreach (var (text, value) in values) g.Items.Add(Option(text, () => { set(value); ShowBars(); Touch(); }, check: now.Equals(value)));
            return g;
        }
        if (!attach.IsVisible) yield return Option("Attach files…", () => _ = OfferFilesAsync(more), icon: Symbol(Icons.Attach)).Id("More.Attach");
        if (!link.IsVisible) yield return Option("Link…", AskLink, "Ctrl+K", icon: Symbol(Icons.Link)).Id("More.Link");
        if (!sign.IsVisible) yield return Option("Signature…", () => _ = SignatureMenuAsync(more), icon: Symbol(Icons.Signature)).Id("More.Signature");
        // Three parts. First everything that is put into the message, each with its icon: the large buttons the band had no room for stand with the others of their kind.
        if (!editor.State.InTable) yield return Option("Table…", () => TableGrid(more), icon: Symbol(Icons.Table));
        if (!picture.IsVisible) yield return Option("Picture…", PickPicture, icon: Symbol(Icons.Picture)).Id("More.Picture");
        yield return Option("Attach an email…", () => _ = AttachMessagesAsync(MailPicker.Ask(window, work)), icon: Symbol(Icons.Mail)).Id("Compose.AttachEmail");
        yield return new Separator();
        // Then the text: the table the caret stands in, and the tools the band had no room for.
        var stowedTools = new[] { "Text", "Paragraph", "Clipboard" }.Select(kind => (Kind: kind, Items: groups.Where(g => g.Shed && g.Kind == kind).OrderBy(g => g.Row).SelectMany(g => g.Menu()).ToList())).Where(k => k.Items.Count > 0).ToList();
        if (editor.State.InTable) yield return Folded("Table", TableItems());
        foreach (var (kind, items) in stowedTools) yield return Folded(kind, items);
        if (editor.State.InTable || stowedTools.Count > 0) yield return new Separator();
        // And how the message is sent.
        yield return Choice("Importance", importance, v => importance = v, ("High", Importance.High), ("Normal", Importance.Normal), ("Low", Importance.Low));
        yield return Choice("Sensitivity", sensitivity, v => sensitivity = v, ("Normal", Sensitivity.Normal), ("Personal", Sensitivity.Personal), ("Private", Sensitivity.Private), ("Confidential", Sensitivity.Confidential));
        yield return Choice("Format", format, v => format = v, ("HTML", BodyFormat.Html), ("Plain text", BodyFormat.PlainText));
        yield return Option("Ask for a delivery receipt", () => { deliveryReceipt = !deliveryReceipt; Touch(); }, check: deliveryReceipt);
        yield return Option("Ask for a read receipt", () => { readReceipt = !readReceipt; Touch(); }, check: readReceipt);
        yield return Option("Schedule send…", AskTime, check: defer != null);
        yield return Option("Save now", () => { dirty = true; _ = SaveAsync(); }, "Ctrl+S");
    }
    void Defer(DateTimeOffset? at) { defer = at; ShowBars(); Touch(); }
    /// <summary>Sets a time without sending yet. Send then says what it will do.</summary>
    void AskTime() { if (SendTimeDialog.Ask(window, account, defer) is { } at) Defer(at); }
    /// <summary>What hangs at Send: at once, the times most people pick, and any other one.</summary>
    internal IEnumerable<Control> SendMenu()
    {
        var now = work.Now.LocalDateTime;
        yield return Option("Send now", () => { Defer(null); _ = SendAsync(); }, defer == null ? "Ctrl+Enter" : "", icon: Symbol(Icons.Sent, "Ink", 16)).Id("Send.Now");
        yield return new Separator();
        foreach (var o in SendTimes.For(now, CalendarBook.For(desk).Week)) yield return Option(o.Name, () => _ = SendAtAsync(new(o.At)), (o.At.Date > now.Date.AddDays(1) ? o.At.ToString("d MMM, ", CultureInfo.CurrentCulture) : "") + o.At.ToString("t", CultureInfo.CurrentCulture)).Id("Send." + o.At.ToString("ddHH", CultureInfo.InvariantCulture));
        yield return Option("Choose a time…", () => { if (SendTimeDialog.Ask(window, account, defer) is { } at) _ = SendAtAsync(at); }, icon: Symbol(Icons.Clock, "Ink", 16)).Id("Send.Choose");
    }
    /// <summary>The time stays with the draft when something still stops it from being sent.</summary>
    internal Task SendAtAsync(DateTimeOffset at) { if (!Ready) return Task.CompletedTask; Defer(at); return SendAsync(); }

    // ---- Formatting --------------------------------------------------------------------------------------------------

    /// <summary>A few tools that belong together. A band too narrow for all of them hands whole groups to More, from the right.</summary>
    sealed class ToolGroup(FrameworkElement view, int row, string kind, bool floor, Func<IEnumerable<Control>> menu)
    {
        public FrameworkElement View => view; public int Row => row;
        /// <summary>The heading these tools go under in More: Text, Paragraph or Clipboard.</summary>
        public string Kind => kind;
        /// <summary>Tools nobody should have to look for. They stay until Signature and Link have gone into More as well.</summary>
        public bool Floor => floor;
        public Func<IEnumerable<Control>> Menu => menu;
        public double Width; public bool Shed;
        /// <summary>The row it stands in now. In a narrow window it can be the other one, when that has room.</summary>
        public int At;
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
    readonly Border band = new(), inkBar = PenBar(), markerBar = PenBar();
    readonly Decorator alignFace = new(), directionFace = new();
    Button undo = null!, redo = null!, cut = null!, copy = null!, painter = null!;
    bool keepPainting;
    const string justified = "M2,3 H14 M2,6.3 H14 M2,9.6 H14 M2,12.9 H14";
    static double ToolHeight => Metric.IconButton;
    readonly StackPanel[] lines = [Line(), Line(), Line()];
    readonly Grid side = new();
    readonly List<ToolGroup> groups = [];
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
    bool reflecting, gauged;
    /// <summary>The height of one row of tools.</summary>
    double rowHeight;
    internal Shape Standing { get; private set; }

    void Exec(EditorCommand command, string? value = null) => _ = desk.Guard(() => editor.ExecAsync(command, value), "Could not apply the formatting.");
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
            var b = (icon is string glyph ? IconButton(hint, glyph, run) : IconButton(hint, (UIElement)icon, run)).Id("Format." + id); b.Focusable = false;
            if (toggle != null) toggles[toggle] = b;
            return b;
        }
        Button Cmd(string hint, object icon, EditorCommand command, string? toggle = null) => Fmt(hint, icon, () => Exec(command), command.ToString(), toggle);
        MenuItem Item(string name, EditorCommand command, string shortcut = "", bool? check = null, string? value = null, UIElement? icon = null, bool enabled = true) =>
            Option(name, () => { Exec(command, value); if (editor.Ready) _ = editor.FocusAsync(false); }, shortcut, check, enabled, icon).Id("Menu." + command + (value is null ? "" : "." + value));
        void Group(int row, string kind, bool floor, Func<IEnumerable<Control>> menu, params UIElement[] tools)
        {
            var view = Line(tools); view.Margin = new(Least, 0, 0, 0);
            lines[row].Children.Add(view); groups.Add(new(view, row, kind, floor, menu));
        }
        // A pen puts on the colour it holds. The arrow beside it changes the colour.
        FrameworkElement Pen(string hint, string choose, string glyph, Border bar, string id, Action apply, (string Colour, string Name)[] colours, Action<string> set)
        {
            var pen = Fmt(hint, PenFace(glyph, bar), apply, id + "Pen");
            var arrow = Fmt(choose, Symbol(Icons.ChevronDown, "Sub", 8), () => Swatches(pen, colours, set), id); arrow.Width = Space.X4;
            return Line(pen, arrow);
        }

        // A button that opens a short list, as wide as its picture and the arrow. The keyboard goes back to the text with the choice.
        Button Drop(string hint, FrameworkElement icon, string id, Func<IEnumerable<Control>> items)
        {
            var arrow = Symbol(Icons.ChevronDown, "Sub", 8); arrow.Margin = new(3, 1, 0, 0);
            Button b = null!; b = Fmt(hint, Line(icon, arrow), () => Pop(b, items()), id); b.Width = double.NaN; b.Padding = new(7, 0, 5, 0); return b;
        }

        // A list button makes the kind of list used last. The arrow beside it changes the bullet or the numbers.
        FrameworkElement Listed(Button make, string choose, string id, Func<IEnumerable<Control>> items)
        {
            Button arrow = null!; arrow = Fmt(choose, Symbol(Icons.ChevronDown, "Sub", 8), () => Pop(make, items()), id); arrow.Width = Space.X4; return Line(make, arrow);
        }
        IEnumerable<Control> BulletItems() => TextMenus.Bullets(editor.State, Mark, window); IEnumerable<Control> NumberItems() => TextMenus.Numbers(editor.State, Mark, window);
        void Mark(EditorCommand command, string? style) { Exec(command, style); if (editor.Ready) _ = editor.FocusAsync(false); }

        fonts.IsEditable = sizes.IsEditable = true; fonts.Width = FontLeast; sizes.Width = 68; fonts.Padding = sizes.Padding = new(Space.X2, 0, 0, 0); sizes.Margin = new(Space.X1, 0, 0, 0);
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
        IEnumerable<Control> PasteItems() => [Item("Keep source formatting", EditorCommand.Paste, value: nameof(PasteMode.KeepSource)), Item("Match the message", EditorCommand.Paste, value: nameof(PasteMode.Merge)), Item("Text only", EditorCommand.PasteText, "Ctrl+Shift+V"), .. WritingTools.PictureCopied ? [Option("Paste as attachment", () => _ = AttachPictureAsync()).Id("Compose.PasteFile")] : Array.Empty<Control>()];

        // First row: the look of the letters, then lists and paragraphs, and the way back.
        Group(0, "Text", true, () => [Folded("Font", WritingFonts.Offered.Select(f => (Control)Option(f, () => SetFont(f), check: editor.State.Font == f))), Folded("Size", sizeNames.Select(s => (Control)Option(s, () => SetSize(s), check: editor.State.Size.ToString("0.#", CultureInfo.InvariantCulture) == s)))], fonts, sizes);
        Group(0, "Text", false, () => [Folded("Change case", CaseItems()), Item("Clear formatting", EditorCommand.ClearFormatting, "Ctrl+Space")],
            Drop("Change case  Shift+F3", Letters("Aa", 14), "ChangeCase", CaseItems), Cmd("Clear formatting  Ctrl+Space", Icons.Eraser, EditorCommand.ClearFormatting));
        Group(0, "Paragraph", false, () => [Item("Bullets", EditorCommand.Bullets, "Ctrl+Shift+L", editor.State.Bullets), Folded("Bullet style", BulletItems()), Item("Numbering", EditorCommand.Numbering, check: editor.State.Numbering), Folded("Number style", NumberItems()), Item("Decrease indent", EditorCommand.Outdent), Item("Increase indent", EditorCommand.Indent)],
            Listed(Cmd("Bullets  Ctrl+Shift+L", Icons.Bullets, EditorCommand.Bullets, "bullets"), "Bullet style", "BulletStyle", BulletItems), Listed(Cmd("Numbering", ListIcon(), EditorCommand.Numbering, "numbering"), "Number style", "NumberStyle", NumberItems),
            Cmd("Decrease indent", Drawn("M2,3 H14 M8,6.5 H14 M8,9.5 H14 M2,13 H14 M5,6 L2.5,8 L5,10"), EditorCommand.Outdent), Cmd("Increase indent", Drawn("M2,3 H14 M8,6.5 H14 M8,9.5 H14 M2,13 H14 M2.5,6 L5,8 L2.5,10"), EditorCommand.Indent));
        // The font draws its quotation marks at the top of the line, where they stand in a text. In a row of tools they belong in the middle.
        var marks = Symbol(Icons.Quote); marks.RenderTransform = new TranslateTransform(0, 4);
        toggles["style"] = Drop("Styles", StyleIcon(), "Styles", StyleItems);
        Group(0, "Paragraph", false, () => [Folded("Styles", StyleItems()), Item("Quote", EditorCommand.Quote, check: editor.State.Quote)], toggles["style"], Cmd("Quote", marks, EditorCommand.Quote, "quote"));
        undo = Fmt("Undo  Ctrl+Z", Icons.Undo, () => Turn(true), "Undo"); redo = Fmt("Redo  Ctrl+Y", Icons.Redo, () => Turn(false), "Redo");
        Group(0, "Clipboard", false, () => [Option("Undo", () => Turn(true), "Ctrl+Z", enabled: undo.IsEnabled).Id("Menu.Undo"), Option("Redo", () => Turn(false), "Ctrl+Y", enabled: redo.IsEnabled).Id("Menu.Redo")], undo, redo);
        // Second row: emphasis and colour, then how the paragraph stands, then the clipboard.
        Group(1, "Text", true, () => [Item("Bold", EditorCommand.Bold, "Ctrl+B", editor.State.Bold), Item("Italic", EditorCommand.Italic, "Ctrl+I", editor.State.Italic), Item("Underline", EditorCommand.Underline, "Ctrl+U", editor.State.Underline), Item("Strikethrough", EditorCommand.Strike, check: editor.State.Strike)],
            Cmd("Bold  Ctrl+B", Icons.Bold, EditorCommand.Bold, "bold"), Cmd("Italic  Ctrl+I", Icons.Italic, EditorCommand.Italic, "italic"), Cmd("Underline  Ctrl+U", Icons.Underline, EditorCommand.Underline, "underline"), Cmd("Strikethrough", Icons.Strike, EditorCommand.Strike, "strike"));
        Group(1, "Text", true, () => [Folded("Highlight", Colours(markers, SetMarker, false)), Folded("Text colour", Colours(inks, SetInk, true))],
            Pen("Highlight  Ctrl+H", "Highlight colours", Icons.Highlight, markerBar, "Highlight", () => Exec(EditorCommand.ToggleHighlight, marker), markers, SetMarker),
            Pen("Text colour", "Text colours", InkSign, inkBar, "Color", () => Exec(EditorCommand.Color, ink), inks, SetInk));
        Group(1, "Text", false, () => [Item("Subscript", EditorCommand.Subscript, "Ctrl+=", editor.State.Subscript), Item("Superscript", EditorCommand.Superscript, "Ctrl+Shift+=", editor.State.Superscript)],
            Cmd("Subscript  Ctrl+=", Letters("x", 14, "2", false), EditorCommand.Subscript, "subscript"), Cmd("Superscript  Ctrl+Shift+=", Letters("x", 14, "2", true), EditorCommand.Superscript, "superscript"));
        // Alignment and direction show what the paragraph is now.
        alignFace.Child = Symbol(Icons.AlignLeft); directionFace.Child = DirectionIcon(false);
        Group(1, "Paragraph", false, () => [Folded("Alignment", AlignItems()), Folded("Line spacing", SpacingItems()), Folded("Text direction", DirectionItems())],
            Drop("Alignment", alignFace, "Alignment", AlignItems), Drop("Line spacing", Drawn("M7,3 H14 M7,8 H14 M7,13 H14 M3,2.8 V13.2 M1.2,4.6 L3,2.8 L4.8,4.6 M1.2,11.4 L3,13.2 L4.8,11.4"), "LineSpacing", SpacingItems), Drop("Text direction", directionFace, "Direction", DirectionItems));
        // The painter takes the look of the text once, or with a double click until it is switched off.
        painter = Fmt("Format painter  Ctrl+Shift+C. Double-click to use it several times", Icons.Painter, () => { Exec(EditorCommand.PaintFormat, keepPainting ? "keep" : null); keepPainting = false; }, "Painter", "painter"); painter.Named("Format painter");
        painter.PreviewMouseLeftButtonDown += (_, e) => keepPainting = e.ClickCount == 2;
        cut = Cmd("Cut  Ctrl+X", Icons.Cut, EditorCommand.Cut); copy = Cmd("Copy  Ctrl+C", Icons.Copy, EditorCommand.Copy);
        var pasteArrow = Fmt("Ways to paste", Symbol(Icons.ChevronDown, "Sub", 8), () => { }, "PasteMenu"); pasteArrow.Width = Space.X4; pasteArrow.Click += (_, _) => Pop(pasteArrow, PasteItems());
        Group(1, "Clipboard", false, () => [Folded("Paste", PasteItems()), Item("Cut", EditorCommand.Cut, "Ctrl+X", enabled: editor.State.HasSelection), Item("Copy", EditorCommand.Copy, "Ctrl+C", enabled: editor.State.HasSelection), Item("Format painter", EditorCommand.PaintFormat, "Ctrl+Shift+C", editor.State.Painting)],
            Cmd("Paste  Ctrl+V", Icons.Paste, EditorCommand.Paste), pasteArrow, cut, copy, painter);

        // To the right: what is put into a message. These take the keyboard like any other button.
        Button Put(string hint, string glyph, string word, Action run, string id)
        {
            var face = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; face.Children.Add(Symbol(glyph)); face.Children.Add(LabelText(word, "Ink", Type.Caption));
            var b = IconButton(hint, face, run).Id(id); side.Children.Add(b); return b;
        }
        link = Put("Link  Ctrl+K", Icons.Link, "Link", AskLink, "Format.Link");
        picture = Put("Picture", Icons.Picture, "Picture", PickPicture, "Format.Picture");
        sign = Put("Signature", Icons.Signature, "Signature", () => _ = SignatureMenuAsync(sign), "Compose.Signature");
        more = Put("More", Icons.More, "More", () => Pop(more, MoreMenu()), "Compose.Options");
        // Attach is wanted most, so it is the large one, at the edge, and has a ground of its own like Send above it.
        attach = Put("Attach files", Icons.Attach, "Attach", () => _ = OfferFilesAsync(attach), "Compose.Attach"); attach.SetResourceReference(Control.BackgroundProperty, "HoverVeil");

        var rows = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }; foreach (var line in lines) rows.Children.Add(line);
        for (int i = 0; i < 3; i++) side.RowDefinitions.Add(new() { Height = GridLength.Auto }); for (int i = 0; i < 4; i++) side.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        // No line between the two: the distance and the shared rows say what belongs together.
        side.VerticalAlignment = VerticalAlignment.Center; side.Margin = new(Apart, 0, 0, 0);
        var tools = new Grid(); tools.ColumnDefinitions.Add(new()); tools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        tools.Children.Add(rows); tools.Children.Add(side.At(0, 1));
        band.Child = tools; band.Id("Compose.Tools");
    }
    static MenuItem Folded(string name, IEnumerable<Control> items) { var m = new MenuItem { Header = name }.Signed(); foreach (var i in items) m.Items.Add(i); return m; }
    /// <summary>One letter is a letter of the app's own font. The sign for a text colour in the icon font has a line of its own under the A.</summary>
    internal const string InkSign = "A";
    internal static Grid PenFace(string glyph, Border bar)
    {
        var mark = glyph == InkSign ? LabelText(glyph, "Ink", 14) : Symbol(glyph, "Ink", 14); mark.VerticalAlignment = VerticalAlignment.Top; mark.HorizontalAlignment = HorizontalAlignment.Center; if (glyph == InkSign) mark.Margin = new(0, -3, 0, 0);
        var face = new Grid { Width = Metric.Glyph, Height = 20 }; face.Children.Add(mark); face.Children.Add(bar); return face;
    }
    internal static Border PenBar() => new() { Height = 3, Width = 14, CornerRadius = new(1.5), VerticalAlignment = VerticalAlignment.Bottom, SnapsToDevicePixels = true };
    static Border Dot(string colour, double size) => new() { Width = size, Height = size, CornerRadius = new(size / 4), BorderThickness = new(1), BorderBrush = Res("Line"), Background = colour == "transparent" ? Brushes.Transparent : ColorOf(colour) };
    IEnumerable<Control> Colours((string Colour, string Name)[] list, Action<string> set, bool custom)
    {
        foreach (var (colour, name) in list) yield return Option(name, () => set(colour), icon: Dot(colour, 14));
        if (!custom) yield break;
        yield return new Separator(); yield return Option("More colours…", () => { if (Palette.Pick(window, Colors.Black) is { } c) set(c); });
    }

    /// <summary>The distance between the tools for the text and what is put into the message.</summary>
    const double Apart = Space.X4;
    /// <summary>The least distance between two groups of tools. Each button keeps some room around its picture already.</summary>
    const double Least = Space.X1;
    /// <summary>The box with the name of the font. It takes some of the room its row has to spare, so that a long name can be read.</summary>
    const double FontLeast = 104, FontFull = 160;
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
    void Gauge()
    {
        fonts.Width = FontLeast;
        foreach (var g in groups) { g.View.Visibility = Visibility.Visible; g.View.Margin = new(Least, 0, 0, 0); g.View.Measure(open); g.Width = g.View.DesiredSize.Width; }
        foreach (var b in new[] { attach, link, sign, picture, more }) { Face(b, b == attach, true); b.Margin = new(0); b.Visibility = Visibility.Visible; b.Measure(open); wide[b] = b.DesiredSize.Width; }
        Face(attach, false, true); attach.Measure(open); flat = attach.DesiredSize.Width;
        rowHeight = groups.Max(g => g.View.DesiredSize.Height); gauged = true;
    }
    // The groups by the order they were made in: font, capitals, lists, styles, undo, then bold and its neighbours, pens, small letters, alignment, clipboard.
    /// <summary>What a narrow window keeps first, and the order the groups stand in when they flow from one row into the next.</summary>
    static readonly int[] Wanted = [5, 6, 0, 2, 8, 1, 4, 3, 7, 9], Along = [0, 5, 6, 2, 8, 1, 3, 7, 4, 9];
    /// <summary>The groups that can stand at the end of the other row when their own is too long. Everything else keeps its place then.</summary>
    static readonly int[] Movable = [3, 4];
    /// <summary>The small letters and the clipboard, which most people use by their keys. They alone don't make a third row.</summary>
    static readonly int[] Spare = [7, 9];
    /// <summary>The room the text has beside three rows of tools.</summary>
    const double TextWide = 300;
    /// <summary>How much further apart the groups of a row may stand so that it ends where the others end.</summary>
    const double Loose = 72;
    /// <summary>
    /// Gives the band what fits. The tools for the text fill two rows from the first edge to Attach, which stands at the other edge and is as tall as they are, with its small neighbours before it. In a narrower window they
    /// flow over three rows, where there is height for them. What finds no room goes into More: first the groups that are wanted least, then Signature and Link, then the last groups, and Attach last of all.
    /// More always stays, so nothing is out of reach.
    /// </summary>
    void Fit()
    {
        if (!gauged || band.ActualWidth <= 0) return;
        // Reckoned with the usual air around the files, or a window between the two would never settle.
        double over = head.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Height) + enclosed.ActualHeight + (Standing == Shape.Low ? (Space.X3 - Space.X2) * Airs : 0);
        double Tall(int n) => rowHeight * n + Space.X1 * (n - 1) + band.Padding.Top + band.Padding.Bottom;
        // A window too low for the lines above the tools, two rows of them and the text gets one row.
        bool low = over + Tall(2) + TextRoom > ActualHeight; int most = low ? 1 : over + Tall(3) + TextWide > ActualHeight ? 2 : 3;
        double room = band.ActualWidth - band.Padding.Left - band.Padding.Right, gap = Metric.ButtonGap, small = Metric.IconButton;
        var shape = low ? Shape.Low : Shape.Wide; int rows = low ? 1 : 2; bool named = low && room > 480;
        stowed.Clear();
        // The columns before Attach, from top to bottom. A picture has a button of its own where two rows would leave a hole, and More has it otherwise.
        List<Button[]> Columns() => rows == 2 && !stowed.Contains(sign) ? [[link, sign], [picture, more]] : [.. new[] { link, sign, more }.Where(b => !stowed.Contains(b)).Chunk(rows)];
        double Side()
        {
            var parts = Columns().Select(c => shape == Shape.Wide ? c.Max(b => wide[b]) : small).ToList(); double before = Apart + parts.Sum() + gap * (parts.Count - 1);
            return stowed.Contains(attach) ? before : before + Space.X2 + (!low ? wide[attach] : named ? flat : small);
        }
        // Every group keeps the space before it, and a row takes the first of them back.
        double Used(int r, IEnumerable<int> some) => some.Where(i => groups[i].At == r).Sum(i => groups[i].Width) - Least;
        // Two rows hold every group in its own place, or with one of them moved. Only where that isn't enough do they flow freely.
        bool Flow(List<int> some, bool freely = true)
        {
            double free = room - Side();
            if (rows == 2)
            {
                bool Fits() => Math.Max(Used(0, some), Used(1, some)) <= free;
                foreach (int i in some) groups[i].At = groups[i].Row; if (Fits()) return true;
                foreach (int i in Movable.Where(some.Contains)) { groups[i].At = 1 - groups[i].Row; if (Fits()) return true; groups[i].At = groups[i].Row; }
                if (!freely) return false;
            }
            var used = new double[rows];
            foreach (int i in Along.Where(some.Contains)) { int r = Array.FindIndex(used, u => u + groups[i].Width <= free + Least); if (r < 0) return false; used[r] += groups[i].Width; groups[i].At = r; }
            return true;
        }
        List<int> kept = [.. Wanted]; bool whole = false;
        if (!low)
        {
            // Everything with its words, then without the words, then without the tools that can be spared. Only after that comes a third row.
            whole = Flow(kept, false); if (!whole) { shape = Shape.Slim; whole = Flow(kept, false); }
            for (int n = 2; n <= most && !whole; n++) { rows = n; kept = [.. Wanted.Except(Spare)]; whole = Flow(kept, n > 2); }
        }
        if (!whole)
        {
            kept = [.. Wanted.Take(low ? 2 : 3)];
            if (!Flow(kept)) stowed.Add(sign); if (!Flow(kept)) stowed.Add(link);
            while (kept.Count > 0 && !Flow(kept)) kept.RemoveAt(kept.Count - 1);
            if (Side() > room || kept.Count == 0) stowed.Add(attach);
        }
        foreach (int i in Wanted) if (!kept.Contains(i) && Flow([.. kept, i], !whole || rows > 2)) kept.Add(i);
        Flow(kept, !whole || rows > 2); bool placed = rows == 2 && kept.Count(i => groups[i].At != groups[i].Row) <= 1;
        for (int i = 0; i < groups.Count; i++) groups[i].Shed = !kept.Contains(i);
        // The rows end at one edge, as far from what comes after them as their groups are from each other. In a very wide window the groups don't drift apart for that.
        double free = room - Side(), widen = low || !kept.Contains(0) ? 0 : Math.Clamp((free - Used(groups[0].At, kept)) / 2, 0, FontFull - FontLeast); fonts.Width = FontLeast + Math.Floor(widen);
        double Taken(int r) => Used(r, kept) + (kept.Contains(0) && groups[0].At == r ? Math.Floor(widen) : 0);
        var inRow = Enumerable.Range(0, rows).Select(r => (Used: Taken(r), Count: kept.Count(i => groups[i].At == r))).Where(r => r.Count > 1).ToList();
        double end = inRow.Count == 0 ? 0 : Math.Max(inRow.Max(r => r.Used), free - Math.Max(0, inRow.Min(r => (free - r.Used) / r.Count))); if (rows == 2 && inRow.Count > 0) end = Math.Min(end, Math.Max(inRow.Max(r => r.Used), inRow.Min(r => r.Used + Loose * (r.Count - 1))));
        for (int r = 0; r < lines.Length; r++)
        {
            var now = Along.Where(i => !groups[i].Shed && groups[i].At == r).OrderBy(i => !placed ? 0 : groups[i].At != groups[i].Row ? groups.Count : i).Select(i => groups[i].View).ToList();
            // The ones in More wait at the end of their row, out of sight.
            var held = now.Concat(groups.Where(g => g.Shed && g.Row == r).Select(g => g.View)).ToList();
            if (!held.SequenceEqual(lines[r].Children.Cast<FrameworkElement>()))
            {
                lines[r].Children.Clear(); foreach (var view in held) { (view.Parent as Panel)?.Children.Remove(view); lines[r].Children.Add(view); }
            }
            double further = low || now.Count < 2 ? 0 : Math.Floor(Math.Clamp((end - Taken(r)) / (now.Count - 1), 0, Loose));
            for (int i = 0; i < now.Count; i++) now[i].Margin = new(Least + (i > 0 ? further : 0), 0, 0, 0);
            lines[r].Show(now.Count > 0); lines[r].Margin = new(-Least, r > 0 ? Space.X1 : 0, 0, 0);
        }
        foreach (var g in groups) g.View.Show(!g.Shed);
        int column = 0; var columns = Columns(); foreach (var b in new[] { attach, link, sign, picture, more }) b.Show(b == attach ? !stowed.Contains(b) : columns.Any(c => c.Contains(b)));
        void Stand(Button b, int row, int span, bool tall, bool word, double before) { Face(b, tall, word); b.Margin = new(before, row > 0 ? Space.X1 : 0, 0, 0); Grid.SetColumn(b, column); Grid.SetRow(b, row); Grid.SetRowSpan(b, span); }
        foreach (var c in columns) { for (int r = 0; r < c.Length; r++) Stand(c[r], r, 1, false, shape == Shape.Wide, column > 0 ? gap : 0); column++; }
        Stand(attach, 0, rows, !low, named, column > 0 ? Space.X2 : 0);
        bool other = low != (Standing == Shape.Low); Standing = shape; if (other) Air();
    }
    int Airs => (files.IsVisible ? 2 : 0) + (arriving.Children.Count == 0 ? 0 : files.IsVisible ? 1 : 2);
    /// <summary>The files keep the same distance to the tools above them and to the text below. In a low window it is smaller, because the text needs its three lines.</summary>
    void Air()
    {
        double air = Standing == Shape.Low ? Space.X2 : Space.X3; files.Margin = new(Side, air, Side, air);
        foreach (FrameworkElement bar in arriving.Children) bar.Margin = new(Side, bar != arriving.Children[0] ? Space.X2 : files.IsVisible ? 0 : air, Side, bar == arriving.Children[^1] ? air : 0);
    }

    /// <summary>A tool shown by the letters it works on, with a small one below or above the line where the tool puts it.</summary>
    static FrameworkElement Letters(string text, double size, string? small = null, bool raised = false)
    {
        var word = LabelText(text, "Ink", size, small == null); word.VerticalAlignment = VerticalAlignment.Center; if (small == null) return word;
        var mark = LabelText(small, "Ink", 9, true); mark.VerticalAlignment = raised ? VerticalAlignment.Top : VerticalAlignment.Bottom; mark.Margin = new(1, 0, 0, 0);
        var line = Line(word, mark); line.Height = 20; line.VerticalAlignment = VerticalAlignment.Center; return line;
    }
    /// <summary>A letter and the pen that dresses it.</summary>
    static FrameworkElement StyleIcon()
    {
        var g = new Grid { Width = Metric.Glyph + 2, Height = Metric.Glyph + 2, VerticalAlignment = VerticalAlignment.Center };
        var letter = LabelText("A", "Ink", 14); letter.HorizontalAlignment = HorizontalAlignment.Left; letter.VerticalAlignment = VerticalAlignment.Center; letter.Margin = new(0, -2, 0, 0);
        var pen = Symbol(Icons.Painter, "Accent", 10); pen.HorizontalAlignment = HorizontalAlignment.Right; pen.VerticalAlignment = VerticalAlignment.Bottom;
        g.Children.Add(letter); g.Children.Add(pen); return g;
    }
    static FrameworkElement ListIcon()
    {
        var g = new Grid { Width = Metric.Glyph, Height = Metric.Glyph, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            g.RowDefinitions.Add(new());
            var n = LabelText((i + 1).ToString(), "Ink", 6.5, true); g.Children.Add(n.At(i));
            var l = new Border { Height = 1.2, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Tint("Ink"); g.Children.Add(l.At(i));
        }
        return g;
    }
    /// <summary>The picture of a paragraph's direction, the same wherever a text can be given one.</summary>
    internal static FrameworkElement DirectionIcon(bool rightToLeft) => rightToLeft
        ? Drawn("M5.5,2.5 V13.5 M8,2.5 V13.5 M9,2.5 H4.4 C2.6,2.5 1.4,3.7 1.4,5.3 C1.4,6.9 2.6,8.1 4.4,8.1 H5.5", "M14.5,5.2 L11,8 L14.5,10.8 Z")
        : Drawn("M10.5,2.5 V13.5 M13,2.5 V13.5 M14,2.5 H9.4 C7.6,2.5 6.4,3.7 6.4,5.3 C6.4,6.9 7.6,8.1 9.4,8.1 H10.5", "M1.5,5.2 L5,8 L1.5,10.8 Z");
    /// <summary>An icon the font has no glyph for, drawn on its 16 px square: thin strokes, and one solid shape for an arrowhead.</summary>
    static FrameworkElement Drawn(string strokes, string? solid = null)
    {
        var canvas = new Canvas { Width = 16, Height = 16 };
        var line = new System.Windows.Shapes.Path { Data = Geometry.Parse(strokes), StrokeThickness = 1.1, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Ink"); canvas.Children.Add(line);
        if (solid != null) { var shape = new System.Windows.Shapes.Path { Data = Geometry.Parse(solid) }; shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Ink"); canvas.Children.Add(shape); }
        return new Viewbox { Width = Metric.Glyph, Height = Metric.Glyph, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }
    Popup? palette;
    void Swatches(Button at, (string Colour, string Name)[] colours, Action<string> set)
    {
        var grid = new UniformGrid { Columns = 5, Margin = new(Space.X2) };
        var popup = palette = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = Space.X1 };
        foreach (var (colour, name) in colours)
        {
            bool none = colour == "transparent"; var dot = Dot(colour, 20); if (none) { var x = Symbol(Icons.Close, "Sub", 9); x.HorizontalAlignment = HorizontalAlignment.Center; dot.Child = x; }
            var cell = Btn(name, dot, () => { popup.IsOpen = false; set(colour); }); cell.Padding = new(Space.X1); grid.Children.Add(cell);
        }
        var custom = Btn("More colours…", LabelText("More colours…", "Ink", Type.Secondary), () => { popup.IsOpen = false; if (Palette.Pick(window, Colors.Black) is { } c) set(c); }); custom.Margin = new(Space.X2, 0, Space.X2, Space.X2);
        var stack = new StackPanel(); stack.Children.Add(grid); stack.Children.Add(custom);
        var frame = new Border { Child = stack, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        popup.Child = frame; popup.IsOpen = true;
    }
    IEnumerable<Control> TableItems() => TextMenus.Table(editor.State, (command, value) => { Exec(command, value); if (editor.Ready) _ = editor.FocusAsync(false); }, window);
    void TableGrid(FrameworkElement at)
    {
        const int columns = 8, rows = 6; var grid = new UniformGrid { Columns = columns, Rows = rows, Margin = new(Space.X2, Space.X2, Space.X2, Space.X1) }; var label = LabelText("Insert table", "Sub", Type.Caption); label.Margin = new(Space.X3, 0, Space.X3, Space.X2);
        var popup = palette = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = Space.X1 };
        for (int r = 0; r < rows; r++) for (int c = 0; c < columns; c++)
            {
                int rr = r + 1, cc = c + 1;
                var cell = new Border { Width = 20, Height = 20, Margin = new(1.5), CornerRadius = new(3), BorderThickness = new(1), BorderBrush = Res("Line") }.Tint("Field").Named($"{cc} by {rr} table");
                cell.MouseEnter += (_, _) => { label.Text = $"{cc} × {rr} table"; for (int i = 0; i < grid.Children.Count; i++) { bool on = i / columns < rr && i % columns < cc; ((Border)grid.Children[i]).Tint(on ? "Pick" : "Field").SetResourceReference(Border.BorderBrushProperty, on ? "AccentMark" : "Line"); } };
                cell.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; Exec(EditorCommand.InsertTable, $"{rr}x{cc}"); };
                grid.Children.Add(cell);
            }
        var stack = new StackPanel(); stack.Children.Add(grid); stack.Children.Add(label);
        var frame = new Border { Child = stack, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        popup.Child = frame; popup.IsOpen = true;
    }
    void AskLink()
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
    void PickPicture()
    {
        if (FilePick.Open(window, "Insert picture", "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp") is not [var file]) return;
        _ = desk.Guard(async () =>
        {
            var type = Path.GetExtension(file).ToLowerInvariant() switch { ".png" => "image/png", ".gif" => "image/gif", ".bmp" => "image/bmp", ".webp" => "image/webp", _ => "image/jpeg" };
            var cid = await InlineAsync(new(Path.GetFileName(file), type, await File.ReadAllBytesAsync(file)));
            await editor.InsertHtmlAsync($"<img src=\"cid:{cid}\" alt=\"\">"); Touch();
        }, "Could not insert the picture.");
    }
    void Reflect(EditorState s)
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
        if (!form.IsKeyboardFocusWithin) wrote = null; Ways(); cut.IsEnabled = copy.IsEnabled = s.HasSelection;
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

    readonly RecipientHistory names = new();
    /// <summary>The address line or the subject that was used last. Null while that is the text.</summary>
    Control? wroteIn; RecipientBox? wroteTo;
    object? wrote { get => (object?)wroteTo ?? wroteIn; set { wroteTo = value as RecipientBox; wroteIn = value as TextBox; } }
    void Took(object? field) { wrote = field; Ways(); }
    void Ways()
    {
        var (back, again) = wrote switch { RecipientBox => (names.CanUndo, names.CanRedo), TextBox t => (t.CanUndo, t.CanRedo), _ => (editor.State.CanUndo, editor.State.CanRedo) };
        undo.IsEnabled = back; redo.IsEnabled = again;
    }
    void Turn(bool back)
    {
        if (wrote is RecipientBox) { if (back) names.Undo(); else names.Redo(); }
        else if (wrote is TextBox t) { if (back) t.Undo(); else t.Redo(); t.Focus(); }
        else { Exec(back ? EditorCommand.Undo : EditorCommand.Redo); if (editor.Ready) _ = editor.FocusAsync(false); }
        Ways();
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    /// <summary>Handles the chords that belong to composing. Returns false for everything else.</summary>
    public bool Press(Key key, ModifierKeys mods)
    {
        // An open list closes first. The key is left to the control that owns it.
        if (key == Key.Escape && (to.IsOpen || cc.IsOpen || bcc.IsOpen || fonts.IsDropDownOpen || sizes.IsDropDownOpen)) return false;
        // The keyboard stays in the text while colours or the table grid are open, so this is the only place that hears it.
        if (key == Key.Escape && palette is { IsOpen: true } shown) { Dispatcher.InvokeAsync(() => shown.IsOpen = false); return true; }
        // The format painter is put down first, too.
        if (key == Key.Escape && editor.State.Painting) { Exec(EditorCommand.PaintFormat, "stop"); return true; }
        switch (key, mods)
        {
            case (Key.Enter, ModifierKeys.Control): Dispatcher.InvokeAsync(CtrlEnter); return true;
            // A draft that was just thrown away comes back, although the next one is open and has the keyboard. As soon as something is written here, the key belongs to this text.
            case (Key.Z, ModifierKeys.Control) when desk.UndoesDraft && Untouched: Dispatcher.InvokeAsync(desk.UndoAsync); return true;
            case (Key.S, ModifierKeys.Control): dirty = true; Dispatcher.InvokeAsync(SaveAsync); return true;
            case (Key.K, ModifierKeys.Control) when Keyboard.FocusedElement is not TextBox: Dispatcher.InvokeAsync(AskLink); return true;
            // The address book opens for the line the keyboard is in, and for To from anywhere else.
            case (Key.B, ModifierKeys.Control | ModifierKeys.Shift): { var (box, line) = cc.IsKeyboardFocusWithin ? (cc, "Cc") : bcc.IsKeyboardFocusWithin ? (bcc, "Bcc") : (to, "To"); Dispatcher.InvokeAsync(() => Choose(box, line)); return true; }
            // Highlighting belongs to the text. In an address or the subject the chord does nothing, and nothing else may take it.
            case (Key.H, ModifierKeys.Control) when Keyboard.FocusedElement is TextBox: return true;
            // An address or the subject holds text only, so there the plain paste is the ordinary one. Windows gives a text field no key for this chord.
            case (Key.V, ModifierKeys.Control | ModifierKeys.Shift) when Keyboard.FocusedElement is TextBox field: field.Paste(); return true;
            case (Key.F7, 0): desk.Say("Spelling is checked as you type. Right-click a marked word for suggestions."); return true;
            case (Key.Escape, 0): Dispatcher.InvokeAsync(() => CloseRequested?.Invoke()); return true;
            default: return false;
        }
    }
    /// <summary>There is nothing to take back where the keyboard is.</summary>
    bool Untouched => Keyboard.FocusedElement is TextBox t ? (Ancestor<RecipientBox>(t) != null ? !names.CanUndo : !t.CanUndo) : !editor.State.CanUndo;
    async Task CtrlEnter()
    {
        if (desk.Pref.CtrlEnterSends == null)
        {
            desk.Pref.CtrlEnterSends = Dialog.Ask(window, "Send with Ctrl+Enter?", "Ctrl+Enter sends the message straight away. Do you want to use it from now on?", "Yes", "No") == 0;
            desk.SavePreferences();
        }
        if (desk.Pref.CtrlEnterSends == true) await SendAsync();
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; desk.DraftTold -= Hear; autosave.Stop(); StopFiles(); editor.Dispose(); desk.Writes(Id, false);
    }
}