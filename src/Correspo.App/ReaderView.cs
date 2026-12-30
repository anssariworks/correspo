using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// Shows one exact message. Header, attachments, actions and body always belong to <see cref="Row"/>:
/// the old body is hidden before a new header appears, and late results for another message are dropped.
/// </summary>
public sealed partial class ReaderView : Grid, IDisposable
{
    readonly Desk desk; readonly FrameWindow window;
    readonly MailReaderView body;
    readonly DockPanel page = new(), top = new(), line = new();
    // The subject is one text: all but its end in a run, and its end in a piece that never breaks apart, so the folder and the number stay on the title's last line.
    readonly TextBlock subject = Wrapped("", "Ink", Type.Subject), ending = LabelText("", "Ink", Type.Subject, true), total = LabelText("", "Sub", Type.Secondary), arrow = Symbol(Icons.ChevronRight, "Sub", 10), folder = Symbol(Icons.Folder, "Accent", Metric.Glyph);
    readonly Run start = new();
    readonly StackPanel tail = Line();
    readonly Border title = new(), face;
    readonly Button link;
    /// <summary>The buttons that leave the header for More when the sender's name would otherwise have no room.</summary>
    readonly Button[] stowed;
    readonly TextBlock initials, from = LabelText("", "Ink", Type.Body, true), address = LabelText("", "Sub", Type.Secondary), date = LabelText("", "Sub", Type.Caption);
    readonly Grid people = new();
    readonly (TextBlock Label, ReadText Value)[] lists = [.. new[] { "To", "Cc", "Bcc" }.Select(name => (LabelText(name, "Sub", Type.Secondary), new ReadText("Ink", Type.Secondary)))];
    readonly TextBlock nobody = LabelText("Recipients are not shown in this message", "Sub", Type.Secondary);
    /// <summary>The lines the open details add under To and Cc, each a label and a value in the same two columns.</summary>
    readonly List<UIElement> details = [];
    readonly HeadLine sender = new(); readonly FittedText when; readonly StackPanel who = new();
    readonly Border room = new() { Height = 0 };
    readonly ToggleButton expand;
    readonly Action<ReadText> readable;
    readonly StackPanel bars = new(), actions = Line();
    readonly Dictionary<string, (string Id, int Count)> subjects = [];
    /// <summary>What the text of an email keeps for itself when it has very many files.</summary>
    const double LeastText = 72;
    readonly AttachmentStrip files;
    readonly Border failure = new() { Visibility = Visibility.Collapsed };
    readonly WaitView wait;
    readonly Border find = new() { Visibility = Visibility.Collapsed };
    readonly TextBox findBox = new();
    readonly TextBlock findResult = LabelText("", "Sub", 12);
    CancellationTokenSource loading = new();
    MessageContent? content;
    /// <summary>Pictures that stand in no text are listed among the files, because somebody asked for them in this email.</summary>
    bool spare;
    RenderedMessage? rendered;
    MessagePictures? pictures;
    bool remote, plain, wide, disposed, flipped, linked, hot, narrow, folded;
    int version, drawing;
    string whole = "";

    /// <summary>The message this pane belongs to right now. Reader buttons act on this row and nothing else.</summary>
    public MessageRow? Row { get; private set; }
    public MessageContent? Content => content?.Key == Row?.Key ? content : null;
    public MailReaderView Body => body;
    public AttachmentStrip Files => files;
    internal WaitView Waiting => wait;
    /// <summary>Raised when the body of a row is really on screen.</summary>
    public event Action<MessageRow>? Displayed;
    public event Action<MessageRow>? WholeSubject;
    /// <summary>The user wants to see the reply they sent to the open email.</summary>
    public event Action<MessageRow>? OpenAnswer;
    public event EventHandler<SurfaceKeyEventArgs>? SurfaceKey;
    internal string HeaderSubject => (start.Text + ending.Text).Trim();
    internal string HeaderFrom => from.Text;
    /// <summary>The subject as a link to the whole correspondence. It is on screen only while <see cref="Linked"/>.</summary>
    internal Button Count => link;
    internal bool Linked => linked;
    internal bool Underlined => start.TextDecorations is { Count: > 0 } && ending.TextDecorations is { Count: > 0 };
    internal StackPanel Bars => bars;
    internal StackPanel Actions => actions;
    internal ToggleButton Expand => expand;
    internal bool ShownDark => Dark;
    /// <summary>What the header says under the sender, line by line.</summary>
    internal IReadOnlyList<string> Recipients => [.. lists.Where(l => l.Value.IsVisible).Select(l => l.Label.Text + " " + l.Value.Text)];

    /// <summary>The subject the list beside this reader shows. An email of that subject needs no way to it.</summary>
    public string? Listed { get; set { if (field == value) return; field = value; if (Row != null) Title(); } }

    public ReaderView(Desk desk, FrameWindow window)
    {
        this.desk = desk; this.window = window;
        body = new MailReaderView(desk.Surface).Named("Message body").Id("Reader.Body");
        files = new AttachmentStrip(desk, window);

        subject.FontWeight = FontWeights.SemiBold; subject.LineHeight = Lead; subject.Id("Reader.Subject");
        subject.Inlines.Add(start); subject.Inlines.Add(new InlineUIContainer(tail) { BaselineAlignment = BaselineAlignment.Baseline });
        folder.Margin = new(Space.X2, 0, Space.X1 + 2, 0); arrow.Margin = new(Space.X1, 1, 0, 0);
        // The title sets its own line height, which the pieces inside it would otherwise inherit.
        foreach (var piece in new[] { ending, folder, total, arrow }) { piece.LineHeight = double.NaN; tail.Children.Add(piece); }
        link = new Button { Style = (Style)Application.Current.FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Left }.Id("Reader.Whole");
        link.Click += (_, _) => { if (Row != null) WholeSubject?.Invoke(Row); };
        link.MouseEnter += (_, _) => { hot = true; Underline(); }; link.MouseLeave += (_, _) => { hot = false; Underline(); }; link.IsKeyboardFocusedChanged += (_, _) => Underline();
        title.Child = subject; title.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(); };

        actions.VerticalAlignment = VerticalAlignment.Top;
        // The answers are what an open email is most often left by, so they are the widest targets of the header. Everything else about the email is in More.
        Button Add(string hint, UIElement icon, MailCommand command) { var b = IconButton(hint, icon, () => Run(command)).Id("Reader." + command); actions.Children.Add(b); return b; }
        Add("Reply  Ctrl+R", MailIcons.Reply(Sign), MailCommand.Reply);
        stowed = [Add("Reply All  Ctrl+Shift+R", MailIcons.ReplyAll(Sign), MailCommand.ReplyAll), Add("Forward  Ctrl+Shift+F", MailIcons.Forward(Sign), MailCommand.Forward)];
        Button more = null!;
        more = IconButton("More actions", Icons.More, () => { if (Row != null) Pop(more, Menu(Row)); }, size: Sign - 2).Id("Reader.More");
        actions.Children.Add(more);
        DockPanel.SetDock(actions, Dock.Right); top.DockIn(title);

        face = PeopleWindow.Face(Metric.Command + Space.X1, Type.Body, out initials); face.VerticalAlignment = VerticalAlignment.Top; face.Margin = new(0, 0, Space.X3, 0);
        date.Id("Reader.Date"); from.Id("Reader.From"); address.Id("Reader.Address"); address.Margin = new(Space.X2, 0, 0, 0); when = new(date);
        sender.Who = from; sender.Aside = address; sender.Children.Add(from); sender.Children.Add(address); sender.Id("Reader.Sender");

        // To, Cc and Bcc each on a line of their own, under one label column. Pressing them shows everyone with their address, and pressing them again closes them.
        people.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); people.ColumnDefinitions.Add(new());
        for (int i = 0; i < 10; i++) people.RowDefinitions.Add(new() { Height = GridLength.Auto });
        people.Id("Reader.People");
        foreach (var (label, value) in lists) { label.VerticalAlignment = value.VerticalAlignment = VerticalAlignment.Top; value.Id("Reader." + label.Text).Named(label.Text); Readable(value); people.Children.Add(label); people.Children.Add(value.At(0, 1)); }
        people.Children.Add(room.At(0, 1)); people.Children.Add(nobody.At(0, 0, 2));
        expand = new ToggleButton { Style = (Style)Application.Current.FindResource("Reveal"), Content = people, Margin = new(0, Space.X1, 0, 0) }.Id("Reader.Expand"); KeyboardNavigation.SetAcceptsReturn(expand, true);
        void Open(bool open) { wide = open; if (Row != null) People(); }
        void Readable(ReadText text) { text.Clicked += () => { expand!.IsChecked = !wide; expand.Focus(); }; text.Whole = Addresses; }
        readable = Readable;
        expand.Checked += (_, _) => Open(true); expand.Unchecked += (_, _) => Open(false);
        room.SizeChanged += (_, e) => { if (e.WidthChanged) FitPeople(); };
        who.Children.Add(sender); who.Children.Add(expand);
        line.DockIn(face); line.DockIn(who);
        Seat(); page.SizeChanged += (_, e) => { if (e.WidthChanged) Shape(); };
        // The files have all the height that is left once the header stands and a few lines of the text can be read.
        void Files() { if (page.ActualHeight > 0) files.Most = page.ActualHeight - new FrameworkElement[] { top, line, bars, find }.Where(p => p.IsVisible).Sum(p => p.ActualHeight + p.Margin.Top + p.Margin.Bottom) - files.Margin.Top - files.Margin.Bottom - 1 - LeastText; }
        foreach (var part in new FrameworkElement[] { page, top, line, bars, find }) part.SizeChanged += (_, _) => Files();

        BuildFind();
        page.DockIn(top, Dock.Top); page.DockIn(line, Dock.Top); page.DockIn(bars, Dock.Top); page.DockIn(find, Dock.Top); page.DockIn(Rule(), Dock.Top); page.DockIn(files, Dock.Top);
        var stage = new Grid(); stage.Children.Add(body); stage.Children.Add(wait = new(() => Pref.Waiting)); stage.Children.Add(failure);
        page.DockIn(stage);
        page.Visibility = Visibility.Hidden;
        Children.Add(page);

        body.SurfaceKey += (s, e) => { Ring.Keys = true; if (e.Key == Key.F4 && e.Modifiers == 0 || e.Key == Key.F && e.Modifiers == ModifierKeys.Control) { e.Handled = true; Dispatcher.InvokeAsync(OpenFind); } else SurfaceKey?.Invoke(s, e); };
        body.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(window, uri));
        body.ContextRequested += at => { _ = BodyMenuAsync(); };
        body.FileOpened += async (quote, file) => { if (await QuotedAsync(quote, file) is { } item) await files.OpenAsync(item); };
        body.FileMenuRequested += async (quote, file, place) =>
        {
            if (await QuotedAsync(quote, file) is not { } item) return;
            if (place is { } under) Pop(body, files.Options(item, alone: true), under); else Pop(body, files.Options(item, alone: true), System.Windows.Controls.Primitives.PlacementMode.MousePoint);
        };
        body.FilePressed += async (quote, file) =>
        {
            // On its way before anybody knows whether it will be opened or dragged. If that fails, it is said when the file is really asked for.
            try { if (Quoted(quote, file) is { } asked) files.Ready(await asked); }
            catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { }
        };
        body.FileDragged += async (quote, file) => { if (await QuotedAsync(quote, file) is { } item) await files.DragAsync(body, item); };
        Restyle();
    }
    void Run(MailCommand command) { if (Row != null) _ = Commands.RunAsync(window, command, [Row]); }

    /// <summary>The picture on an answer button, and how tall and how wide the button is.</summary>
    const double Sign = 20;
    static double Tall => Metric.Compact ? 32 : 38;
    static double Wide => Metric.Compact ? 42 : 56;
    /// <summary>How wide it is on the sender's line of a narrow pane, where three of them still leave room for the name.</summary>
    static double Snug => Metric.Compact ? 34 : 40;
    /// <summary>The height of one line of the subject.</summary>
    const double Lead = 28;
    /// <summary>The page of a message keeps this much beside its text by itself.</summary>
    const double PageSide = RenderedMessage.Side;

    public void Restyle()
    {
        // Every edge of the header comes from the same few measures, so a change of density moves all of it together.
        double side = Metric.ReaderSide, text = Metric.ReaderText - PageSide;
        line.Margin = new(side, 0, side, Space.X4);
        // The files belong to what was sent, so they stand under the line, at the top of the message. The page scrolls away under them, so the air between the two is theirs.
        find.Margin = new(side, 0, side, Space.X2); files.Margin = new(side, Space.X3, side, Space.X3); Inset(bars);
        face.Width = face.Height = Metric.Command + Space.X1; face.CornerRadius = new(face.Width / 2);
        Edges(); Shape();
        body.Margin = new(text, 0, text, Pref.Rounded ? Space.X3 : 0);
        body.Zoom = Pref.ReaderZoom * window.TextScale;
        Lay();
        if (Row != null) Faces.Show(face, initials, desk.Connected ? desk.Work : null, Row.Header.Key.Account, Row.Header.From);
        // The choice to load pictures counts for the open email as well. The other way round it keeps what it already shows.
        if (Row != null && rendered is { BlockedImages: > 0 } && Welcome(desk, Row.Header)) remote = true;
        if (Row != null && rendered != null && restyled != Look) Redraw();
    }
    /// <summary>Beside the title the buttons must leave it this much room, and on the sender's line they must leave the name this much.</summary>
    const double TitleRoom = 420, NameRoom = 112;
    /// <summary>
    /// A wide pane has the buttons beside the title and the date at the end of the sender's line. A narrow one gives the title the whole width: the buttons go to
    /// the sender's line and the date under the name. Narrower still, Reply All and Forward are in More, so the name is never given up for them.
    /// </summary>
    void Shape()
    {
        double width = page.ActualWidth; if (width <= 0) return;
        double sides = 2 * Metric.ReaderSide, buttons = 3 * Wide + Tall, close = 3 * Snug + Tall;
        bool tight = width - sides - buttons - Space.X3 < TitleRoom, fold = tight && width - sides - face.Width - face.Margin.Right - close - Space.X2 < NameRoom;
        if (tight != narrow) { narrow = tight; Seat(); }
        if (fold != folded) { folded = fold; foreach (var b in stowed) b.Show(!folded); Edges(); }
    }
    void Seat()
    {
        top.Children.Remove(actions); sender.Children.Remove(actions); sender.Children.Remove(when); who.Children.Remove(when);
        if (narrow) { sender.Children.Add(actions); sender.Tail = actions; who.Children.Insert(1, when); }
        else { top.Children.Insert(0, actions); sender.Children.Add(when); sender.Tail = when; }
        Edges();
    }
    void Edges()
    {
        double side = Metric.ReaderSide, inset = (Tall - Sign) / 2, lift = (Tall - 20) / 2;
        foreach (var b in actions.Children.OfType<Button>()) { b.Height = Tall; b.Width = b == actions.Children[^1] ? Tall : narrow ? Snug : Wide; }
        top.Margin = new(side, Metric.ReaderTop, narrow ? side : side - inset, Space.X3); title.Margin = new(0, (Tall - Lead) / 2, narrow ? 0 : Space.X3, 0);
        // On the sender's line the buttons are taller than the name. They reach over the line's edges, and their last glyph ends where the text ends.
        actions.Margin = narrow ? new(Space.X2, -lift, -inset, -lift) : new(0); actions.VerticalAlignment = narrow ? VerticalAlignment.Center : VerticalAlignment.Top;
        when.Margin = narrow ? new(0, 2, 0, 0) : new(Space.X3, 0, 0, 0); when.HorizontalAlignment = HorizontalAlignment.Left;
    }
    internal bool Narrow => narrow;
    internal bool Folded => folded;
    /// <summary>Every line above the message starts and ends with the header, whoever built it.</summary>
    static void Inset(StackPanel bars) { foreach (FrameworkElement bar in bars.Children) bar.Margin = new(Metric.ReaderSide, 0, Metric.ReaderSide, Space.X2); }
    Settings Pref => desk.Pref;
    string restyled = "";
    /// <summary>A dark theme shows a dark email unless the preference says otherwise. The sun and moon in the menu turn that round for the open email only.</summary>
    bool Dark => Palette.IsDark && Pref.DarkMessages != flipped;
    string Look => $"{Dark}|{(Dark ? Palette.Hex("Paper") + Palette.Hex("Ink") : "")}|{plain}|{remote}";
    (string Back, string Text) Colors() => Dark ? (Palette.Hex("Paper"), Palette.Hex("Ink")) : (White, "#1B1B1B");
    const string White = "#FFFFFF";
    /// <summary>The shade of the pane this reader lies on, by its name in the palette.</summary>
    public string Ground { get; set { if (field == value) return; field = value; Lay(); } } = "Paper";
    /// <summary>An email whose page has the pane's own colour follows the pane. One on white paper in a pane of another colour, or in its original colours, stays as it is.</summary>
    void Lay() { string page = Colors().Back; body.Ground(ColorOf(page).Color, ColorOf(page == Palette.Hex("Paper") ? Palette.Hex(Ground) : page).Color); }
    /// <summary>How a message is drawn on screen. Printing, saving, replying and forwarding never come here: they take the message as it was sent.</summary>
    internal static RenderOptions Shown(bool dark, bool remote = false, bool plain = false) => new()
    {
        AllowRemoteImages = remote, DarkSurface = dark, PlainText = plain, Background = dark ? Palette.Hex("Paper") : White, Hardest = dark ? Palette.Hex("ColumnHover") : "", Foreground = dark ? Palette.Hex("Ink") : "#1B1B1B", Link = dark ? Palette.Hex("ForwardBlue") : "#0B63B6"
    };
    string ColoursHint => Dark ? "Show original colours" : "Show with a dark background";
    void Redraw() => _ = desk.Guard(() => RenderAsync(null), "Could not show the email again.");
    void Flip() { flipped = !flipped; if (Row != null && Content != null) Redraw(); }

    /// <summary>Clears the pane, for example when a filter leaves no message.</summary>
    public void Clear()
    {
        version++; loading.Cancel(); wait.End(); Row = null; coming = null; content = null; rendered = null; pictures = null; flipped = false;
        Lay(); body.Clear(); files.Show([]); page.Visibility = Visibility.Hidden; CloseFind();
    }

    /// <summary>Asked for, while the email before it is still on screen for a moment.</summary>
    MessageRow? coming;
    /// <summary>This email is on its way already. Asking for it once more would only make it begin anew.</summary>
    internal bool Coming(MessageKey key) => coming?.Key == key;
    /// <summary>Opens exactly this row. Returns true once its own body is visible, false when a newer request replaced it.</summary>
    public async Task<bool> ShowAsync(MessageRow row, double offset = 0)
    {
        if (disposed) return false;
        int mine = ++version; var watch = System.Diagnostics.Stopwatch.StartNew(); long read = 0;
        loading.Cancel(); loading = new(); var token = loading.Token; coming = row;
        var load = desk.Work.Mailbox.ContentAsync(row.Key, token); _ = WatchAsync(row, token);
        bool swapped = false;
        void Swap()
        {
            // Order matters: no frame may show the new header above the old body.
            // The next email starts in the theme's colours again, and the empty pane behind it has them before the old page goes, so nothing flashes white.
            flipped = false; Lay();
            body.Clear(); Row = coming ?? row; coming = null; content = null; rendered = null; pictures = null; remote = false; plain = false; wide = false; spare = false; expand.IsChecked = false;
            failure.Visibility = Visibility.Collapsed; if (find.IsVisible && sought.Length > 0 && findBox.Text == sought && sought == Wanted()) findResult.Text = ""; else CloseFind(); Header(); bars.Children.Clear(); files.Show([]); page.Visibility = Visibility.Visible; swapped = true; wait.Begin();
        }
        try
        {
            // Fast messages swap once. Slow ones show their own header while the body loads.
            if (await Task.WhenAny(load, Task.Delay(80, CancellationToken.None)) != load) { if (mine != version) return false; Swap(); }
            var next = await load; read = watch.ElapsedMilliseconds;
            if (mine != version) return false;
            if (next.Key != row.Key) { coming = null; return false; }
            if (!swapped) Swap();
            content = next; remote = Welcome(desk, row.Header);
            files.Show(ItemsOf(row, next));
            bool there = await RenderAsync(offset);
            if (there && !InJunk(row.Header)) _ = FilesAheadAsync(row.Key, token);
            if (there) desk.Timings.Note($"opened from {next.Origin.ToString().ToLowerInvariant()} in {watch.ElapsedMilliseconds} ms: text {read} ms, page {watch.ElapsedMilliseconds - read} ms, {next.Html.Length / 1024} KB, {next.Attachments.Count(a => a.Inline)} pictures, {next.Attachments.Count(a => a.Listed)} files");
            return there;
        }
        catch (OperationCanceledException) { if (mine == version) coming = null; return false; }
        catch (Exception ex)
        {
            if (mine != version) return false;
            if (ex is not MailException) desk.Record(ex);
            if (!swapped) Swap();
            Fail(row, Desk.Explain(ex));
            return false;
        }
    }
    /// <summary>Somebody who goes through a list with the arrow keys fetches nothing. Who stays with an email has its files at hand.</summary>
    async Task FilesAheadAsync(MessageKey key, CancellationToken token)
    {
        try { await Task.Delay(700, token); await desk.Work.Mailbox.PrepareFilesAsync(key, token); }
        catch (Exception ex) when (ex is OperationCanceledException or MailException or ObjectDisposedException) { }
    }
    bool Trusted(MessageHeader h) => Trusted(desk, h);
    bool InJunk(MessageHeader h) => InJunk(desk, h);
    static bool Trusted(Desk desk, MessageHeader h) => !string.IsNullOrWhiteSpace(h.From.Address) && desk.Pref.TrustedImages.Contains(h.From.Address, StringComparer.OrdinalIgnoreCase);
    /// <summary>Anyone can write a trusted address into junk mail, so nothing there happens without a question.</summary>
    static bool InJunk(Desk desk, MessageHeader h) => desk.Work.Folder(h.Key.Account, FolderKind.Junk)?.Id == h.FolderId;
    /// <summary>Whether the pictures a message has on the internet are loaded without a question: on screen, in an email attached to it, and on paper.</summary>
    internal static bool Welcome(Desk desk, MessageHeader h) => (desk.Pref.AutoPictures || Trusted(desk, h)) && !InJunk(desk, h);
    /// <summary>Takes newer flags, categories or read state for the same message without touching its body or scroll position.</summary>
    public void Update(MessageRow row)
    {
        if (Coming(row.Key)) { coming = row; return; }
        if (Row?.Key != row.Key) return;
        Row = row; Header(); if (Content != null) ShowBars();
    }
    async Task<bool> RenderAsync(double? offset)
    {
        int mine = version, turn = ++drawing; var row = Row; var source = Content;
        if (row == null || source == null) return false;
        var token = loading.Token;
        bool again = body.Shown == row.Key; if (offset == null && again) offset = await body.ScrollOffsetAsync();
        bool dark = Dark; var back = ColorOf(Colors().Back).Color; restyled = Look;
        var options = Shown(dark, remote, plain);
        var next = await Task.Run(() => desk.Work.Formats.Render(source, options), token);
        // A long message takes a while to prepare. A choice made meanwhile, such as plain text, must not be drawn over by an older one.
        if (mine != version || turn != drawing || Row?.Key != row.Key) return false;
        if (next.RemoteImages.Count > 0 && pictures == null)
        {
            var own = pictures = new(desk.Work.Pictures, token);
            own.Failed += () => Dispatcher.InvokeAsync(() => { if (pictures == own && Content != null) ShowBars(); });
        }
        var chain = await ChainAsync(row.Key, next.Quotes, token);
        if (mine != version || turn != drawing || Row?.Key != row.Key) return false;
        rendered = next; quoted = chain; asked.Clear(); Lay(); ShowBars();
        var loader = pictures;
        var watch = System.Diagnostics.Stopwatch.StartNew(); int open = 0, came = 0;
        bool shown = await body.ShowAsync(next, async (id, cancel) =>
        {
            Interlocked.Increment(ref open);
            (byte[] Bytes, string Type)? part;
            try { part = loader != null && next.RemoteImages.TryGetValue(id, out var address) ? await loader.GetAsync(address) : await PartAsync(row.Key, source, id, cancel); Interlocked.Increment(ref came); }
            finally { if (Interlocked.Decrement(ref open) == 0) desk.Timings.Note($"  {came} pictures there after {watch.ElapsedMilliseconds} ms"); }
            // A dark drawing without paper of its own would vanish on the dark page. The reader lays a light plate behind it and leaves the picture alone.
            if (dark && part is { } picture && MessagePictures.Sinks(picture.Bytes, back)) _ = Dispatcher.InvokeAsync(() => { if (mine == version && turn == drawing) _ = body.PlateAsync(id); });
            return part;
        }, token, [.. chain.Select(c => (IReadOnlyList<QuotedFile>)[.. c.Names.Select(PlateOf)])]);
        if (!shown || mine != version) return false;
        wait.End();
        if (offset is > 0) await body.ScrollToAsync(offset.Value);
        if (mine != version) return false;
        // The same email drawn anew, in other colours for one, keeps the search that is open over it.
        if (find.IsVisible && findBox.Text.Length > 0 && findBox.Text != sought) _ = FindAsync(false); else await SeekAsync(offset is null or 0 && !again);
        if (mine != version) return false;
        Displayed?.Invoke(Row!);
        return true;
    }
    // ---- Files of the emails quoted below ----

    /// <summary>The emails quoted in the open one, as far as this mailbox has them, with the names of their files. In the order of the quotes.</summary>
    IReadOnlyList<(MessageHeader? Email, IReadOnlyList<string> Names)> quoted = [];
    internal IReadOnlyList<(MessageHeader? Email, IReadOnlyList<string> Names)> QuotedFiles => quoted;
    async Task<IReadOnlyList<(MessageHeader? Email, IReadOnlyList<string> Names)>> ChainAsync(MessageKey key, IReadOnlyList<QuotedHead> heads, CancellationToken token)
    {
        if (heads.Count == 0) return [];
        try { return [.. (await desk.Work.Mailbox.QuotedAsync(key, heads, token)).Select(h => (h, (IReadOnlyList<string>)[.. h?.AttachmentNames.Where(n => !Drawing().IsMatch(n)) ?? []]))]; }
        catch (Exception ex) when (ex is MailException or ObjectDisposedException) { return []; } // the email itself is there all the same
    }
    /// <summary>The name a mail program gives the logo in a signature. Nobody looks for that among the files of an email.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:image\d{3}|Outlook-[\w-]{4,12}|~WRD\d+)\.(?:png|jpe?g|gif|bmp|emz|wmz)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Drawing();
    static QuotedFile PlateOf(string name)
    {
        var (glyph, colour) = MailIcons.ForFile(name, AttachmentKind.File);
        return new(AttachmentStrip.Shown(name), glyph, colour, name + (Correspo.Shell.Files.Blocked(name) ? "\nThis type can run code, so it can't be opened here." : "\nDouble-click to open"));
    }
    /// <summary>One such file with the way to its bytes. The email it belongs to is read only now that somebody asks for it.</summary>
    async Task<AttachmentItem?> QuotedAsync(int quote, int file)
    {
        if (Quoted(quote, file) is not { } way) return null;
        AttachmentItem? item = null; await desk.Guard(async () => item = await way, $"Could not open {quoted[quote].Names[file]}."); return item;
    }
    /// <summary>The files asked for so far, so that pressing, opening and dragging one of them is about the same file and fetches it once.</summary>
    readonly Dictionary<(int Quote, int File), Task<AttachmentItem>> asked = [];
    Task<AttachmentItem>? Quoted(int quote, int file)
    {
        if (quote >= quoted.Count || quoted[quote] is not ({ } email, var names) || file >= names.Count) return null;
        if (asked.TryGetValue((quote, file), out var way) && !way.IsFaulted && !way.IsCanceled) return way;
        return asked[(quote, file)] = Read(email, names[file], names.Take(file).Count(n => n == names[file]), loading.Token);
        async Task<AttachmentItem> Read(MessageHeader email, string name, int same, CancellationToken token)
        {
            var content = await desk.Work.Mailbox.ContentAsync(email.Key, token);
            return ItemsOf(new MessageRow(email, "", email.Subject), content).Where(i => i.Name == name).Skip(same).FirstOrDefault() ?? throw new MailException(MailError.NotFound, "The file is no longer with that email.");
        }
    }

    async Task<(byte[] Bytes, string Type)?> PartAsync(MessageKey key, MessageContent source, string id, CancellationToken cancel)
    {
        var part = source.Attachments.FirstOrDefault(a => a.Id == id);
        return part == null ? null : (await desk.Work.Mailbox.AttachmentAsync(key, id, cancel), part.ContentType);
    }
    IReadOnlyList<AttachmentItem> ItemsOf(MessageRow row, MessageContent source, bool all = false) => source.Attachments.Where(a => a.Listed || all && a.Leftover).Select(a => new AttachmentItem(a.Name, a.ContentType, a.Size, a.Kind,
        cancel => desk.Work.Mailbox.AttachmentAsync(row.Key, a.Id, cancel), a.Url,
        Open: AttachedMessage.Readable(a) ? () => new AttachedMessage(desk, window).OpenAsync(row, a) : null) { From = row.Header }).ToList();
    public Task<double> OffsetAsync() => Row != null && body.Shown == Row.Key ? body.ScrollOffsetAsync() : Task.FromResult(0d);

    void Fail(MessageRow row, string why)
    {
        var text = Wrapped(why, "Ink", 14); text.TextAlignment = TextAlignment.Center;
        var retry = Btn("Try again", "Try again", () => _ = ShowAsync(row)).Tint("Field"); retry.HorizontalAlignment = HorizontalAlignment.Center; retry.Margin = new(0, 14, 0, 0);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 440, Margin = new(24) };
        var title = LabelText("This message could not be loaded", "Ink", 16, true); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new(0, 0, 0, 8);
        stack.Children.Add(title); stack.Children.Add(text); stack.Children.Add(retry);
        wait.End(); failure.Child = stack; failure.Visibility = Visibility.Visible;
    }

    // ---- Header ------------------------------------------------------------------------------------------------------

    void Header()
    {
        var h = Row!.Header;
        Title();
        from.Bidi(h.Sender != null && !h.Sender.Same(h.From.Address) ? $"{h.Sender.Display} on behalf of {h.From.Display}" : h.From.Display);
        address.Text = h.From.Name.Length > 0 ? h.From.Address : ""; from.ToolTip = h.From.Name.Length > 0 ? h.From.ToString() : null;
        initials.Text = Initials(h.From.Display); Faces.Show(face, initials, desk.Connected ? desk.Work : null, h.Key.Account, h.From);
        when.Forms = When.Forms(h.Date); date.ToolTip = h.Date.ToLocalTime().ToString("F");
        People();
        _ = SubjectAsync(Row);
    }

    // ---- The subject, and the way from it to the whole correspondence ---------------------------------------------------

    /// <summary>
    /// Writes the subject. While the open email has a subject folder that the list isn't showing, the title is a link to it and carries the folder, the number of
    /// its emails and a chevron on its last line. Otherwise it is plain text.
    /// </summary>
    void Title()
    {
        var row = Row!; string text = SubjectText.Display(row.Header.Subject); if (text.Length == 0) text = "(No subject)";
        bool rtl = Direction.IsRightToLeft(text); int emails = 0;
        linked = subjects.TryGetValue(row.SubjectId, out var known) && known.Count > 0 && known.Id != Listed && row.SubjectId != Listed; if (linked) emails = known.Count;
        (whole, ending.Text) = Split(text, rtl);
        subject.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; arrow.Text = rtl ? Icons.ChevronLeft : Icons.ChevronRight;
        folder.Show(linked); total.Show(linked); arrow.Show(linked); total.Text = emails.ToString("N0");
        string name = emails == 1 ? "Show the only email in this subject" : $"Show all {emails:N0} emails in this subject";
        link.Named(name); link.ToolTip = name; subject.ToolTip = linked ? null : text;
        if (linked != (title.Child == link))
        {
            // The same text block is the plain title and the content of the link, so the words never move when one becomes the other.
            title.Child = null; link.Content = null;
            if (linked) { link.Content = subject; title.Child = link; } else title.Child = subject;
        }
        if (!linked) hot = false;
        Underline(); Fit();
    }
    /// <summary>Nothing is underlined at rest. The title is, while the pointer is over the link or the keyboard is on it.</summary>
    void Underline() { var lines = linked && (hot || link.IsKeyboardFocused) ? TextDecorations.Underline : null; start.TextDecorations = lines; ending.TextDecorations = lines; }

    /// <summary>
    /// The end of the title that stays in one piece with the folder and the number: its last word. Where the title ends in words of the other writing direction,
    /// all of them, because cutting such a run in two would show its words in the wrong order.
    /// </summary>
    static (string Start, string End) Split(string text, bool rtl)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries); if (words.Length == 0) return ("", text);
        static bool? Strong(string word)
        {
            foreach (char c in word) { if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF') return true; if (char.IsLetter(c)) return false; }
            return null;
        }
        int own = words.Length - 1; while (own >= 0 && Strong(words[own]) != rtl) own--;
        int first = own == words.Length - 1 ? own : own + 1;
        // A long run of that kind would no longer fit beside anything. Then only the last word stays, as everywhere else.
        if (words.Length - first > 4 || words.Skip(first).Sum(w => w.Length + 1) > 40) first = words.Length - 1;
        return (first == 0 ? "" : string.Join(' ', words.Take(first)) + " ", string.Join(' ', words.Skip(first)));
    }

    /// <summary>Keeps the title within three lines and its last piece within the width there is, so the folder and the number are never pushed out or cut off.</summary>
    void Fit()
    {
        double width = title.ActualWidth; if (width <= 0 || Row == null) { start.Text = whole; return; }
        total.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); ending.MaxWidth = double.PositiveInfinity; ending.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // The pieces sit on the title's own baseline, as if they were written in it.
        TextBlock.SetBaselineOffset(tail, ending.BaselineOffset);
        ending.MaxWidth = Math.Max(Space.X8, width - (linked ? folder.Margin.Left + Metric.Glyph + folder.Margin.Right + total.DesiredSize.Width + arrow.Margin.Left + 12 : 0));
        double Lines() { subject.Measure(new(width, double.PositiveInfinity)); return Math.Round(subject.DesiredSize.Height / Lead); }
        start.Text = whole; if (Lines() <= 3) return;
        // The title is cut after a whole word. Only a word that is longer than everything the three lines hold is cut inside.
        var ends = new List<int>(); for (int i = 1; i < whole.Length; i++) if (whole[i] == ' ' && whole[i - 1] != ' ') ends.Add(i);
        int fits = -1, over = ends.Count;
        while (over - fits > 1) { int middle = (fits + over) / 2; start.Text = whole[..ends[middle]] + "\u2026 "; if (Lines() > 3) over = middle; else fits = middle; }
        if (fits >= 0) { start.Text = whole[..ends[fits]] + "\u2026 "; return; }
        int low = 0, high = whole.Length;
        while (high - low > 1) { int middle = (low + high) / 2; start.Text = whole[..middle].TrimEnd() + "\u2026 "; if (Lines() > 3) high = middle; else low = middle; }
        start.Text = whole[..low].TrimEnd() + "\u2026 ";
    }

    /// <summary>Looks up the subject folder of the open email. An email without one, or with the folder of all emails that have no subject, gets a plain title.</summary>
    async Task SubjectAsync(MessageRow row)
    {
        try
        {
            var mailbox = desk.Work.Mailbox; var token = loading.Token;
            string? id = await mailbox.SubjectOfAsync(row.Key, token) ?? (row.SubjectId.Length > 0 ? row.SubjectId : null);
            var found = id == null ? null : await mailbox.SubjectAsync(id, token);
            if (subjects.Count > 400) subjects.Clear();
            var next = found is not null ? (found.Id, found.Count) : ("", 0);
            bool same = subjects.TryGetValue(row.SubjectId, out var before) && before == next; subjects[row.SubjectId] = next;
            if (Row?.Key == row.Key && !same) Title();
        }
        catch (Exception ex) when (ex is OperationCanceledException or MailException or ObjectDisposedException) { }
    }

    // ---- Sender and recipients -------------------------------------------------------------------------------------------

    /// <summary>To, Cc and Bcc, each on its own line. Closed, a line shows the names that fit and how many more there are. Open, it shows everyone with their address.</summary>
    void People()
    {
        var h = Row!.Header; int at = 0; var all = new[] { h.To, h.Cc, h.Bcc };
        for (int i = 0; i < lists.Length; i++)
        {
            var (label, value) = lists[i]; bool any = all[i].Count > 0; label.Show(any); value.Show(any); if (!any) continue;
            double above = at == 0 ? 0 : Space.X1; label.Margin = new(0, above, Space.X3, 0); value.Place(above);
            value.TextWrapping = wide ? TextWrapping.Wrap : TextWrapping.NoWrap; value.Cursor = wide ? Cursors.IBeam : Cursors.Hand;
            Grid.SetRow(label, at); Grid.SetRow(value, at); at++;
        }
        nobody.Show(at == 0);
        string hint = wide ? "Show fewer details" : "Show all recipients"; expand.ToolTip = hint; expand.Named(hint);
        foreach (var old in details) people.Children.Remove(old); details.Clear();
        if (wide)
        {
            // Each detail is a line like To and Cc: its label in their label column, its value where their values start.
            void Add(string label, string value)
            {
                if (value.Length == 0) return;
                var name = LabelText(label, "Sub", Type.Secondary); var said = new ReadText("Ink", Type.Secondary) { Text = value, TextWrapping = TextWrapping.Wrap }.Named(label); readable(said); int row = lists.Length + details.Count / 2;
                double above = details.Count == 0 && at > 0 ? Space.X2 : at + details.Count == 0 ? 0 : Space.X1;
                name.VerticalAlignment = said.VerticalAlignment = VerticalAlignment.Top; name.Margin = new(0, above, Space.X3, 0); said.Place(above);
                people.Children.Add(name.At(row)); people.Children.Add(said.At(row, 1)); details.Add(name); details.Add(said);
            }
            if (h.From.Name.Length > 0) Add("From", h.From.ToString());
            if (h.Sender != null) Add("Sent by", h.Sender.ToString());
            if (h.ReplyTo.Any(r => !r.Same(h.From.Address))) Add("Reply to", string.Join("; ", h.ReplyTo));
            Add("Sent", When.Long(h.Sent)); if (!h.Outgoing) Add("Received", When.Long(h.Received));
            if (desk.Work.Mailbox.Folders.FirstOrDefault(f => f.Account == h.Key.Account && f.Id == h.FolderId) is { } box) Add("Folder", box.Name);
        }
        FitPeople();
    }
    (string, string)? Addresses() => Row?.Header is { } h && h.To.Concat(h.Cc).Concat(h.Bcc).ToList() is { Count: > 1 } all ? ($"Copy all {all.Count} recipients", string.Join("; ", all)) : null;
    void FitPeople()
    {
        if (Row == null) return;
        var h = Row.Header; var account = desk.Work.AccountOf(h.Key.Account); var all = new[] { h.To, h.Cc, h.Bcc }; double width = room.ActualWidth, dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < lists.Length; i++)
        {
            var value = lists[i].Value; var list = all[i]; if (list.Count == 0) continue;
            if (wide) { value.Text = string.Join("; ", list); value.ToolTip = null; continue; }
            var names = list.Select(a => account?.IsSelf(a.Address) == true ? "You" : a.Display).ToList();
            string Some(int n) => string.Join(", ", names.Take(n)) + (n < names.Count ? $" +{names.Count - n}" : "");
            double Wide(string text) => new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(value.FontFamily, value.FontStyle, value.FontWeight, value.FontStretch), value.FontSize, Brushes.Black, dip).WidthIncludingTrailingWhitespace;
            // Before the first layout nothing is known about the width. Three names are a fair start, and the real fit follows at once.
            int n = Math.Min(names.Count, width > 0 ? 12 : 3); while (n > 1 && width > 0 && Wide(Some(n)) > width) n--;
            value.Text = Some(n); value.ToolTip = n < names.Count ? string.Join(", ", names) : null;
        }
    }
    internal static string Initials(string name)
    {
        // Of a bare address only the part before the @ says who it is: the letters of a domain belong to everybody there.
        if (!name.Contains(' ') && name.IndexOf('@') is > 0 and var at) name = name[..at];
        var words = name.Split([' ', '.', '@', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToArray();
        if (words.Length == 0) return "?";
        // Two Arabic letters would join into one shape, so Arabic names use a single letter. The joiner after it keeps the shape the letter has at the start
        // of the name: alone, a heh is a small ring that reads like a five.
        if (Direction.IsRightToLeft(name)) return words[0][..1] + "\u200D";
        return (words[0][..1] + (words.Length > 1 ? words[^1][..1] : "")).ToUpperInvariant();
    }

    // ---- Information bars --------------------------------------------------------------------------------------------

    /// <summary>One quiet line above the message, with up to three buttons. They are real buttons of normal size, each with its own surface.</summary>
    public static Border Bar(string glyph, string text, bool warn, params (string Label, Action Run)[] buttons) => Bar(glyph, warn ? "Warn" : "Accent", text, warn, buttons);
    /// <param name="colour">The brush of the glyph, for a sign that has a colour of its own everywhere, such as the flag.</param>
    public static Border Bar(string glyph, string colour, string text, bool warn, params (string Label, Action Run)[] buttons) => Bar(Symbol(glyph, colour, Metric.Glyph), text, warn, buttons);
    public static Border Bar(FrameworkElement icon, string text, bool warn, params (string Label, Action Run)[] buttons)
    {
        icon.VerticalAlignment = VerticalAlignment.Center; icon.Margin = new(0, 0, Metric.IconLabel, 0);
        var label = Wrapped(text, "Ink", Type.Secondary);
        var row = new DockPanel(); row.DockIn(icon);
        var right = Line(); right.VerticalAlignment = VerticalAlignment.Center; right.Margin = new(Space.X2, 0, 0, 0);
        foreach (var (name, run) in buttons)
        {
            var b = Btn(name, LabelText(name, "Ink", Type.Secondary), run).Id("Bar." + name); b.ToolTip = null; b.Tint("Paper"); b.MinHeight = Metric.IconButton; b.Margin = new(Space.X2, 0, 0, 0); right.Children.Add(b);
        }
        row.DockIn(right, Dock.Right); row.DockIn(label);
        var bar = new Border { Child = row, Padding = new(Space.X4, Space.X2, Space.X2, Space.X2), Margin = new(Metric.ReaderSide, 0, Metric.ReaderSide, Space.X2), MinHeight = Metric.IconButton + 2 * Space.X2 }.Tint(warn ? "NoticeWarn" : "Notice");
        bar.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        return bar;
    }
    /// <summary>Something worth knowing that asks for nothing: a small quiet line without a ground of its own, and a word to press after it.</summary>
    static FrameworkElement Aside(string text, string label, Action run)
    {
        var word = LabelText(label, "Accent", Type.Caption);
        var press = new Button { Style = (Style)Application.Current.FindResource("Link"), Content = word, Margin = new(Space.X2, 0, 0, 0) }.Named(label).Id("Bar." + label);
        press.Click += (_, _) => run(); press.MouseEnter += (_, _) => word.TextDecorations = TextDecorations.Underline; press.MouseLeave += (_, _) => word.TextDecorations = null;
        var line = Line(LabelText(text, "Sub", Type.Caption), press); line.HorizontalAlignment = HorizontalAlignment.Left; return line;
    }
    void ShowBars()
    {
        // The lines are built anew each time. Someone working with the keyboard keeps the same button, or goes on to the message.
        string? held = bars.IsKeyboardFocusWithin && Keyboard.FocusedElement is DependencyObject at ? System.Windows.Automation.AutomationProperties.GetAutomationId(at) : null;
        FillBars(); Inset(bars);
        if (held == null) return;
        bars.UpdateLayout();
        if (held.Length == 0 || Buttons(bars).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == held)?.Focus() != true) body.Focus();
        static IEnumerable<Button> Buttons(DependencyObject o) => LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().SelectMany(c => c is Button b ? [b] : Buttons(c));
    }
    void FillBars()
    {
        bars.Children.Clear();
        var row = Row!; var h = row.Header; var c = Content;
        void Add(string glyph, string text, bool warn, params (string, Action)[] buttons) => bars.Children.Add(Bar(glyph, text, warn, buttons));
        if (taken is { } someone && takenOf == row.Key) AddWatched(row, someone);
        if (desk.Writable(row)) Add("\uE70F", "This is a draft.", false, ("Continue writing", () => _ = desk.WriteOnAsync(row)));
        if (h.Sensitivity != Sensitivity.Normal) Add("\uE72E", $"Please treat this message as {h.Sensitivity.ToString().ToLowerInvariant()}.", true);
        if (h.Importance == Importance.High) Add("\uE8C9", "This message was sent with high importance.", false);
        if (h.Flag.State == FlagState.Flagged)
            // The flag is red wherever it stands: in the rows, in the command bar and here.
            bars.Children.Add(Bar(FlagOf(FlagShape.Filled), h.Flag.Due is { } due ? $"Follow up by {due.ToLocalTime():dddd d MMMM}.{(h.Flag.Overdue(desk.Work.Now) ? " This is overdue." : "")}" : "Flagged for follow-up.", h.Flag.Overdue(desk.Work.Now), ("Mark complete", () => _ = desk.SetFlagAsync([Row!], new(FlagState.Complete)))));
        if (h.Replied || h.Forwarded) AddAnswered(row);
        if (c == null) return;
        if (Meetings.BarFor(desk, window, row, c) is { } meeting) bars.Children.Add(meeting);
        if (h.Outgoing && Recall.BarFor(desk, row) is { } recall) bars.Children.Add(recall);
        if (h is { ReadReceiptRequested: true, Outgoing: false, Draft: false } && Pref.ReadReceipts == ReadReceipts.Ask && !InJunk(h))
            if (desk.Work.Can(Capability.ChangeState))
                Add("\uE8C3", "The sender asked to know when you read this.", false, ("Send receipt", () => _ = desk.AnswerReceiptAsync(Row!, true)), ("Don't send", () => _ = desk.AnswerReceiptAsync(Row!, false)));
            else Add("\uE8C3", "The sender asked to know when you read this. This mailbox is read-only here, so Correspo sends no receipt.", false);
        if (c.Problem != null) Add("\uE7BA", c.Problem, true, ("View details", () => MessageSource.Show(desk, window, row)));
        if (rendered is { BlockedImages: > 0 } r && !remote)
        {
            void Show() { remote = true; Redraw(); }
            (string, Action)[] choices = [("Show pictures", Show)];
            // A sender Outlook can't name has no address to remember, and an empty one would stand for everybody like that.
            // Junk mail always asks, so there the promise would be empty.
            if (!string.IsNullOrWhiteSpace(h.From.Address) && !Trusted(h) && !InJunk(h)) choices = [.. choices, ("Always from this sender", () => { if (!Trusted(h)) Pref.TrustedImages.Add(h.From.Address); desk.SavePreferences(); Show(); })];
            Add("\uE91B", $"{Plural(r.BlockedImages, "remote picture")} from {(r.RemoteHosts.Count == 1 ? r.RemoteHosts[0] : Plural(r.RemoteHosts.Count, "server"))} blocked. {(InJunk(h) ? "In junk mail, pictures load only when you ask." : "Loading them tells the sender you opened this.")}", false, choices);
        }
        if (remote && !plain && pictures?.Missing is > 0 and var missing)
            bars.Children.Add(Aside($"{Plural(missing, "picture")} could not be loaded.", "Try again", () => { pictures = null; Redraw(); }));
        AddLeave(row, c);
        if (rendered?.Notice != null) Add("\uE946", rendered.Notice, false);
        if (plain) Add("\uE8A4", "Showing plain text.", false, ("Show original", () => { plain = false; Redraw(); }));
    }

#if CHECKS
    /// <summary>Shown as if the sender had been taken for somebody, for a picture.</summary>
    internal Unfamiliar? Taken;
#endif
    Unfamiliar? taken; MessageKey? takenOf; Unsubscribe.Way? leave; MessageKey? leaveOf; readonly HashSet<MessageKey> left = [];
    /// <summary>Asked while the text is being read, so the line is there with it and nothing moves.</summary>
    async Task WatchAsync(MessageRow row, CancellationToken token)
    {
        taken = null; takenOf = null; if (!Pref.WatchSenders || row.Header.Outgoing || row.Header.Draft || Pref.KnownSenders.Contains(row.Header.From.Address, StringComparer.OrdinalIgnoreCase)) return;
        try
        {
            var found = await desk.Work.Mailbox.UnfamiliarAsync(row.Header, token);
#if CHECKS
            found ??= Taken;
#endif
            if (token.IsCancellationRequested || found == null) return;
            taken = found; takenOf = row.Key; if (Row?.Key == row.Key && Content != null) ShowBars();
        }
        catch (Exception ex) when (ex is OperationCanceledException or MailException or ObjectDisposedException) { }
    }
    void AddWatched(MessageRow row, Unfamiliar u)
    {
        string address = row.Header.From.Address;
        bars.Children.Add(Bar("\uE7BA", u.Alike ? $"Look closely: this came from {address}. You know {u.Known.Address}, which is almost the same." : $"You know {u.Known.Name} as {u.Known.Address}. This came from {address}, which is new here.", true,
            ("I know this address", () => { if (!Pref.KnownSenders.Contains(address, StringComparer.OrdinalIgnoreCase)) Pref.KnownSenders.Add(address); desk.SavePreferences(); taken = null; ShowBars(); })));
    }
    /// <summary>Only for a list that names a way out, and never in junk mail.</summary>
    void AddLeave(MessageRow row, MessageContent c)
    {
        if (row.Header.Outgoing || row.Header.Draft || InJunk(row.Header)) return; if (leaveOf != row.Key) { leaveOf = row.Key; leave = Unsubscribe.Of(c.InternetHeaders); } if (leave is not { } way) return;
        if (left.Contains(row.Key)) bars.Children.Add(Inset(LabelText($"You asked {row.Header.From.Display} to stop.", "Sub", Type.Caption)));
        else bars.Children.Add(Aside("This is from a mailing list.", "Unsubscribe", async () => { if (await Unsubscribe.RunAsync(window, row, way) == true) { left.Add(row.Key); if (Row?.Key == row.Key && Content != null) ShowBars(); } }));
        static FrameworkElement Inset(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Left; return t; }
    }

    MessageRow? answer; MessageKey? answerOf;
    /// <summary>Says that this email was answered and leads to the very reply. The line is there at once and its date follows, so nothing below it moves.</summary>
    void AddAnswered(MessageRow row)
    {
        var h = row.Header; var known = answerOf == row.Key ? answer : null;
        string text = !h.Replied ? "You forwarded this message." : (known != null ? $"You replied to this message on {When.Long(known.Header.Date)}." : "You replied to this message.") + (h.Forwarded ? " You also forwarded it." : "");
        bars.Children.Add(Bar(h.Replied ? "\uE8CA" : "\uE89C", text, false, known == null ? [] : [("Open reply", () => OpenAnswer?.Invoke(known))]));
        if (h.Replied) _ = FindAnswerAsync(row);
    }
    /// <summary>Follows the reply's own reference to this message. A matching subject or a later date proves nothing.</summary>
    async Task FindAnswerAsync(MessageRow row)
    {
        string id = Bare(row.Header.InternetMessageId); if (id.Length == 0) return;
        var token = loading.Token; var mailbox = desk.Work.Mailbox;
        MessageRow? Latest(MessageList l) => l.Rows.Where(r => r.Header is { Outgoing: true, Draft: false } && Bare(r.Header.InReplyTo) == id).MaxBy(r => r.Header.Date);
        try
        {
            // A reply whose subject was changed lives in another subject folder.
            var found = Latest(await mailbox.ListAsync(ListScope.Subject(row.SubjectId), BoxFilter.Sent, token)) ?? Latest(await mailbox.ListAsync(new(ScopeKind.Sent), BoxFilter.All, token));
            if (Row?.Key != row.Key || token.IsCancellationRequested) return;
            // Showing the line again looks for the reply again, so an unchanged answer ends it here. One that is gone leaves no button behind.
            var known = answerOf == row.Key ? answer : null;
            if (known?.Key == found?.Key && known?.Header.Date == found?.Header.Date) return;
            answer = found; answerOf = row.Key; ShowBars();
        }
        catch (Exception ex) when (ex is OperationCanceledException or MailException or ObjectDisposedException) { }
    }
    static string Bare(string? id) => (id ?? "").Trim().TrimStart((char)60).TrimEnd((char)62);

    // ---- Menus and find ----------------------------------------------------------------------------------------------

    internal IEnumerable<Control> Menu(MessageRow row)
    {
        foreach (var item in Commands.Menu(window, [row])) yield return item;
        yield return new Separator();
        if (Palette.IsDark) yield return Option(ColoursHint, Flip, icon: Symbol(Dark ? Icons.Sun : Icons.Moon)).Id("Reader.Menu.Colours");
        yield return Option("Plain text", () => { plain = !plain; Redraw(); }, check: plain);
        if (Row?.Key == row.Key && Content is { } source && source.Attachments.Count(a => a.Leftover) is > 0 and var unused)
            yield return Option($"Show {(unused == 1 ? "1 picture" : unused + " pictures")} the text doesn't use", () => { if (Row?.Key != row.Key) return; spare = !spare; files.Show(ItemsOf(row, source, spare)); }, check: spare).Id("Reader.Menu.Unused");
        var zoom = new MenuItem { Header = "Zoom" }.Signed();
        foreach (var z in new[] { .75, .9, 1, 1.1, 1.25, 1.5, 2 }) zoom.Items.Add(Option($"{z:P0}", () => SetZoom(z), check: Math.Abs(Pref.ReaderZoom - z) < .01));
        yield return zoom;
        yield return Option("Find in this email", OpenFind, "Ctrl+F");
    }
    public void SetZoom(double value) { Pref.ReaderZoom = Math.Clamp(value, .5, 3); body.Zoom = Pref.ReaderZoom * window.TextScale; desk.SavePreferences(); }
    async Task BodyMenuAsync()
    {
        var row = Row; if (row == null) return;
        var text = await body.SelectedTextAsync();
        await Dispatcher.InvokeAsync(() =>
        {
            if (Row?.Key != row.Key) return;
            var items = new List<Control>();
            if (text.Length > 0) { items.Add(Option("Copy text", () => Pasteboard.Set(desk, text), "Ctrl+C")); items.Add(new Separator()); }
            items.AddRange(Commands.Menu(window, [row]));
            Pop(body, items, System.Windows.Controls.Primitives.PlacementMode.MousePoint);
        });
    }
    void BuildFind()
    {
        // One box: the field with its count inside, the two arrows and the cross. The body is a window of its own that nothing can lie over, so the box stands just above it.
        findBox.Bare(); findBox.MinWidth = 150; findBox.Named("Find in this email").Id("Reader.Find"); findBox.FontSize = Type.Body;
        findBox.SetResourceReference(Control.ForegroundProperty, "Ink"); findBox.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Ink");
        findResult.Margin = new(Space.X2, 0, Space.X3, 0); findResult.Id("Reader.FindResult");
        var hint = LabelText("Find in this email", "Sub", Type.Body); hint.IsHitTestVisible = false; hint.Margin = new(2, 0, 0, 0); findBox.VerticalAlignment = VerticalAlignment.Center;
        var words = new Grid { Margin = new(Space.X3, 0, 0, 0) }; words.Children.Add(hint); words.Children.Add(findBox);
        var inside = new DockPanel { LastChildFill = true }; inside.DockIn(findResult, Dock.Right); inside.DockIn(words);
        var field = new Border { Child = inside, Width = 268, Height = 30, BorderThickness = new(1.5), Cursor = Cursors.IBeam }.Tint("Paper"); field.SetResourceReference(Border.CornerRadiusProperty, "SegmentRadius"); field.MouseLeftButtonDown += (_, _) => findBox.Focus();
        void Edge() => field.SetResourceReference(Border.BorderBrushProperty, findBox.IsKeyboardFocused ? "Accent" : "Line"); findBox.GotKeyboardFocus += (_, _) => Edge(); findBox.LostKeyboardFocus += (_, _) => Edge(); Edge();
        Button Go(string name, string glyph, Action run, string id) { var b = IconButton(name, glyph, run, "Ink", 12).Id(id); b.Width = b.Height = 30; b.Margin = new(Space.X1, 0, 0, 0); return b; }
        find.Child = Line(field, Go("Previous match  Shift+Enter", Icons.ChevronUp, () => _ = FindAsync(true, true), "Reader.FindPrevious"), Go("Next match  Enter", Icons.ChevronDown, () => _ = FindAsync(true), "Reader.FindNext"), Go("Close  Esc", Icons.Close, Leave, "Reader.FindClose"));
        find.Padding = new(Space.X1 + 1); find.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); find.HorizontalAlignment = HorizontalAlignment.Right; find.Tint("Field");
        body.Found += (at, of) => { if (find.IsVisible && findBox.Text.Length > 0) Tell(at, of); };
        findBox.TextChanged += (_, _) => { hint.Show(findBox.Text.Length == 0); if (!filling) _ = FindAsync(false); };
        findBox.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.F3 or Key.Down or Key.Up) { e.Handled = true; _ = FindAsync(true, e.Key == Key.Up || Keyboard.Modifiers == ModifierKeys.Shift); } else if (e.Key == Key.Escape) { e.Handled = true; Leave(); } };
        // Closed by hand, it stays closed for the other results of the same search.
        void Leave() { waived = sought; CloseFind(); body.Focus(); }
    }
    public void OpenFind()
    {
        if (Row == null) return; waived = "";
        if (find.Visibility != Visibility.Visible && Wanted() is { Length: > 0 }) _ = SeekAsync(true, true);
        find.Visibility = Visibility.Visible; findBox.Focus(); findBox.SelectAll();
    }

    // ---- The words of a search of all mail, in the email that was opened from it ----

    /// <summary>What the list was searched for when this email was opened from it. Words side by side are one entry, and one in quotation marks is meant as it stands.</summary>
    public Func<IReadOnlyList<string>>? Searched { get; set; }
    /// <summary>What the search put into the box, and the same words after somebody closed the box on them.</summary>
    string sought = "", waived = ""; bool filling;
    string Wanted() => string.Join(' ', Searched?.Invoke() ?? []);
    /// <summary>Marks the words and says in the find box where they are. The box only opens when the email has them: a result can also be about its subject or a file. The keyboard stays where it is, so that the arrow keys go on to the next result.</summary>
    async Task SeekAsync(bool jump, bool asked = false)
    {
        var words = Searched?.Invoke() ?? []; string text = string.Join(' ', words); var key = Row?.Key;
        if (text.Length == 0 || text == waived || key == null || body.Shown != key) { if (find.IsVisible && sought.Length > 0 && findBox.Text == sought) CloseFind(); if (text.Length == 0) sought = waived = ""; return; }
        if (find.IsVisible && findBox.Text.Length > 0 && findBox.Text != sought) return;
        waived = ""; filling = true; findBox.Text = sought = text; filling = false; if (asked) findBox.SelectAll();
        var (at, of) = await body.SeekAsync([.. words.Select(SearchWords.Pattern)], jump); if (Row?.Key != key || findBox.Text != text) return;
        if (of > 0) find.Visibility = Visibility.Visible;
        Tell(at, of);
    }
    /// <summary>The list is searched for something else now, or no longer.</summary>
    internal void Reconsider() { if (Wanted() != (sought.Length > 0 ? sought : waived)) _ = SeekAsync(true); }

    void CloseFind() { if (find.Visibility != Visibility.Visible) return; find.Visibility = Visibility.Collapsed; if (findBox.Text.Length > 0) findBox.Text = ""; findResult.Text = ""; body.EndFind(); }
    internal bool Finding => find.IsVisible;
    bool held;
    /// <summary>Takes the email's text out of sight for a moment. It is a window of its own, and nothing in Correspo can be drawn over it. It keeps its place, and the keyboard comes back to it.</summary>
    internal void Veil(bool on)
    {
        if (on) { held = body.IsKeyboardFocusWithin; body.Visibility = Visibility.Hidden; return; }
        body.Visibility = Visibility.Visible; if (held && Keyboard.FocusedElement is null or Window) body.Focus(); held = false;
    }
    void Tell(int at, int of) => findResult.Text = of <= 0 ? "None" : at > 0 ? $"{at:N0} of {of:N0}" : of.ToString("N0");
    async Task FindAsync(bool next, bool back = false)
    {
        var key = Row?.Key; string text = findBox.Text;
        if (key == null || body.Shown != key) return;
        if (text.Length > 0 && text == sought) { var (at, of) = next ? await body.SeekOnAsync(back) : await body.SeekAsync([.. (Searched?.Invoke() ?? []).Select(SearchWords.Pattern)], true); if (Row?.Key == key && findBox.Text == text) Tell(at, of); return; }
        int n = await body.FindAsync(text, next, back);
        if (Row?.Key == key && findBox.Text == text && (n == 0 || text.Length == 0)) findResult.Text = text.Length == 0 ? "" : "None";
    }
    public void Dispose() { if (disposed) return; disposed = true; version++; loading.Cancel(); body.Dispose(); }
}

/// <summary>A text that says the same thing in fewer words when room is short: the first of its forms that fits whole is the one shown.</summary>
sealed class FittedText : Decorator
{
    readonly TextBlock text; string[] forms = [""];
    public FittedText(TextBlock text) { this.text = text; Child = text; }
    public string[] Forms { get => forms; set { forms = value.Length == 0 ? [""] : value; text.Text = forms[0]; InvalidateMeasure(); } }
    double Wide(string form) => Math.Ceiling(new FormattedText(form, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace) + 1;
    /// <summary>The room the shortest form needs.</summary>
    public double Least => Wide(forms[^1]);
    protected override Size MeasureOverride(Size room)
    {
        string fits = forms.FirstOrDefault(f => Wide(f) <= room.Width) ?? forms[^1];
        if (text.Text != fits) text.Text = fits;
        return base.MeasureOverride(room);
    }
}

/// <summary>
/// The line that says who wrote. The name comes first and is never given up for anything beside it. What stands at the end of the line comes second: buttons
/// keep their size, a date takes the longest of its forms that the name leaves room for. The address gets the rest, and is left out when the rest would
/// show too little of it to tell anything. The tool tip of the name and the open details still say it.
/// </summary>
sealed class HeadLine : Panel
{
    public FrameworkElement? Who { get; set; }
    public FrameworkElement? Aside { get; set; }
    public FrameworkElement? Tail { get; set { field = value; InvalidateMeasure(); } }
    /// <summary>About eight characters of an address with its ellipsis. Less than that is a fragment.</summary>
    internal const double LeastAside = 72;
    /// <summary>Whether the address is on screen at this width.</summary>
    internal bool AsideShown { get; private set; }
    double name, aside, tail;

    protected override Size MeasureOverride(Size room)
    {
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity); double width = room.Width, high = 0;
        if (Who == null || Aside == null) return default;
        if (double.IsInfinity(width))
        {
            foreach (UIElement child in Children) { child.Measure(free); high = Math.Max(high, child.DesiredSize.Height); }
            (name, aside, tail) = (Who.DesiredSize.Width, Aside.DesiredSize.Width, Tail?.DesiredSize.Width ?? 0); AsideShown = aside > 0;
            return new(name + aside + tail, high);
        }
        var date = Tail as FittedText; tail = 0;
        if (date != null) tail = date.Least + date.Margin.Left + date.Margin.Right; else if (Tail != null) { Tail.Measure(free); tail = Tail.DesiredSize.Width; }
        // A text that is given exactly the width it asked for can lose its last letters to rounding. Each gets one unit more, where there is one.
        Who.Measure(new(Math.Max(0, width - tail), room.Height)); name = Math.Min(Who.DesiredSize.Width + 1, Math.Max(0, width - tail));
        if (date != null) { date.Measure(new(Math.Max(0, width - name), room.Height)); tail = date.DesiredSize.Width; }
        double left = Math.Max(0, width - name - tail);
        Aside.Measure(free); double wanted = Aside.DesiredSize.Width;
        AsideShown = wanted > 0 && (wanted <= left || left >= LeastAside); aside = AsideShown ? Math.Min(wanted + 1, left) : 0;
        Aside.Measure(new(aside, room.Height));
        foreach (var child in new[] { Who, Aside, Tail }) if (child != null) high = Math.Max(high, child.DesiredSize.Height);
        return new(Math.Min(width, name + aside + tail), high);
    }
    protected override Size ArrangeOverride(Size size)
    {
        if (Who == null || Aside == null) return size;
        Rect Middle(FrameworkElement e, double x, double w) => new(x, Math.Max(0, (size.Height - e.DesiredSize.Height) / 2), w, Math.Min(size.Height, e.DesiredSize.Height));
        Who.Arrange(Middle(Who, 0, name));
        Aside.Visibility = AsideShown ? Visibility.Visible : Visibility.Hidden; Aside.Arrange(Middle(Aside, name, aside));
        Tail?.Arrange(Middle(Tail, Math.Max(name + aside, size.Width - tail), tail));
        return size;
    }
}
