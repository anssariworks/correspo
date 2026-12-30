using Correspo.Outgoing;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// Writes one draft. Everything typed is saved within a second and before any pane, window or mailbox change.
/// Sending hands the saved draft to the outbox. The view itself never talks to a mail system.
/// </summary>
public sealed partial class ComposeView : DockPanel, IDisposable
{
    readonly Desk desk; readonly FrameWindow window;
    /// <summary>The mailbox this draft belongs to. It never changes, so a late save can't reach another one.</summary>
    readonly Workspace work;
    readonly MailEditorView editor;
    readonly RecipientBox to, cc, bcc;
    readonly TextBox subject = new();
    readonly StackPanel bars = new();
    readonly AddressLines lines;
    /// <summary>The files of the message, and those that are still on their way into it.</summary>
    readonly Enclosures enclosed;
    readonly DraftSignature signature;
    Draft? draft;
    Importance importance; Sensitivity sensitivity; bool readReceipt, deliveryReceipt; DateTimeOffset? defer; BodyFormat format;
    Identity identity = new(new("", ""));
    string account = "";
    bool filling, dirty, touched, finished, disposed;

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
    internal TextBox SubjectBox => subject; internal Enclosures Enclosed => enclosed; internal AttachmentStrip Files => enclosed.Files; internal Button SendButton => lines.Send; /* Send and the times together. */ internal FrameworkElement SendPiece => lines.SendPiece; internal string FromLabel => lines.From; internal StackPanel Bars => bars;
    internal AddressLines Lines => lines; internal string SavedText => lines.Told; internal bool Dirty => dirty;

    public ComposeView(Desk desk, FrameWindow window, Guid id)
    {
        this.desk = desk; this.window = window; work = desk.Work; Id = id;
        editor = new MailEditorView(desk.Surface).Named("Message text").Id("Compose.Body"); editor.WebPicture = MessagePictures.Written(work, PicturesWelcomeAsync);
        RecipientBox Box(string label) { var b = new RecipientBox(desk, label, slim: true); b.Changed += Touch; b.Group = () => [to!, cc!, bcc!]; b.History = names; return b; }
        to = Box("To"); cc = Box("Cc"); bcc = Box("Bcc");
        editor.Suggest = line => work.Phrases.SuggestAsync(line, to.People, work.Life); editor.Suggested += (line, words, taken) => work.Phrases.Answer(line, words, taken, to.People);
        subject.TextChanged += (_, _) => { subject.FlowDirection = Direction.IsRightToLeft(subject.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; SetTitle(); Touch(); Dispatcher.InvokeAsync(Ways); };
        subject.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Tab && Keyboard.Modifiers == 0) { e.Handled = true; _ = TextAsync(true); } };
        lines = new(desk, work, to, cc, bcc, subject, bars)
        {
            SendNow = () => _ = SendAsync(), SendMenu = SendMenu, FromMenu = FromMenu, PopOut = () => PopOutRequested?.Invoke(), Shut = () => CloseRequested?.Invoke(), Discard = () => _ = desk.DiscardAsync(Id, work),
            Sender = () => identity, Refused = () => !finished && desk.Connected ? work.Online.Refusal(Id) : null
        };

        enclosed = new Enclosures(desk, window, work, editor) { Touch = Touch, Current = () => draft }.Tint(Ground);
        signature = new(desk, window, work, editor, enclosed) { Current = () => draft, Account = () => account, From = () => identity, Finished = () => finished, Touch = Touch };
        band = new(desk, window, editor) { OfferFiles = enclosed.OfferFilesAsync, SignatureMenu = signature.SignatureMenuAsync, MoreMenu = MoreMenu, AttachPicture = enclosed.AttachPictureAsync, PickPicture = enclosed.PickPicture, Turn = Turn };
        var cut = Rule(); // from edge to edge, like the line under the tools
        var parts = new StackPanel(); parts.Children.Add(lines.View); parts.Children.Add(cut); parts.Children.Add(band);
        header.Child = parts; header.Tint(Ground); header.BorderThickness = new(0, 0, 0, 1); header.SetResourceReference(Border.BorderBrushProperty, "Line"); header.Id("Compose.Header");
        // Undo and Redo belong to what was written in last: an address line, the subject or the text.
        lines.Form.GotKeyboardFocus += (_, e) => { if (e.NewFocus is DependencyObject at) Took(Ancestor<RecipientBox>(at) is { } box ? box : at == subject ? subject : wrote); };
        editor.GotFocus += (_, _) => Took(null); names.Changed += Ways;
        this.DockIn(header, Dock.Top); this.DockIn(enclosed, Dock.Top);
        this.DockIn(editor);
        SizeChanged += (_, _) => { lines.Grew(ActualHeight); Fit(); Room(); }; band.SizeChanged += (_, _) => Room(); enclosed.SizeChanged += (_, _) => { Fit(); Room(); }; lines.Head.SizeChanged += (_, _) => { Fit(); Room(); }; Loaded += (_, _) => { band.Gauge(); Fit(); Room(); };

        editor.CleanPaste = html => work.Formats.CleanPaste(html, desk.Pref.Paste);
        editor.CleanPasteAs = (html, way) => work.Formats.CleanPaste(html, Enum.Parse<PasteMode>(way));
        editor.ImagePasted = enclosed.InlineAsync; WritingTools.Equip(editor, desk, window, attach: enclosed.AttachPictureAsync); WritingTools.Mentions(editor, to, cc, bcc);
        editor.Sealed += () => desk.Say("Double-click the signature to change it in this message.");
        editor.Ended += () => { torn = dirty || touched; }; editor.Returned += back => { if (disposed || finished) return; stuck = !back; ShowBars(); if (back && waiting) _ = FocusAsync(true); if (back && dirty) _ = SaveAsync(); };
        editor.Changed += () => { if (!Ready) return; if (bars.Tag is "blockers" && !dirty) _ = LateAsync(); else Touch(); };
        editor.StateChanged += Reflect;
        editor.FilesDropped += paths => _ = enclosed.AttachAsync(paths);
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
        Restyle(); this.Timed(() => { if (lines.Told.StartsWith("Saved ", StringComparison.Ordinal) && draft != null) lines.Tell("Saved " + CalendarTime.Clock(draft.Updated.LocalDateTime)); if (Ready && bars.Tag == null) ShowBars(); });
    }
    /// <summary>Whether what is carried can be attached: files, and emails of the list.</summary>
    internal static bool Takes(IDataObject carried) => carried.GetDataPresent(DataFormats.FileDrop) || carried.GetDataPresent(typeof(MessageRow[]));
    internal void Take(IDataObject carried)
    {
        if (carried.GetData(DataFormats.FileDrop) is string[] paths) _ = enclosed.AttachAsync(paths);
        else if (carried.GetData(typeof(MessageRow[])) is MessageRow[] rows) _ = enclosed.AttachMessagesAsync(rows);
    }
    public Task AttachAsync(IReadOnlyList<string> paths) => enclosed.AttachAsync(paths);
    public Task SignAsync(Signature? s) => signature.SignAsync(s);
    /// <summary>One edge for everything: Send, the files, the first tool and the first letter of the text, whose page keeps this much at its sides as editor.html sets it.</summary>
    internal const double Side = Space.X6;
    readonly Border header = new();

    /// <summary>Shares the height between the lines above the tools, the files under them and the text. All files are in sight, and the text gives way to them down to its last lines.</summary>
    void Room()
    {
        double free = ActualHeight - band.ActualHeight - 2 - editor.Margin.Top - editor.Margin.Bottom;
        if (ActualHeight > 0) enclosed.Room(free - lines.Wanted - AddressLines.TextLeast - 2 * Space.X3);
        lines.Room(free - enclosed.ActualHeight, ActualHeight > 0);
    }
    public void Restyle()
    {
        editor.Zoom = desk.Pref.ReaderZoom * window.TextScale; double corner = ((CornerRadius)Application.Current.Resources["ControlRadius"]).TopLeft;
        var (back, text) = Sheet; editor.Surround = ColorOf(back).Color;
        // The page follows the theme while the draft is open. Its colours are for the screen only and never reach the draft.
        if (editor.Ready) _ = desk.Guard(() => editor.PaperAsync(back, text), "Could not change the colours of the page.");
        bool own = window is DraftWindow; lines.Restyle(corner, own, ActualHeight);
        // The header fills the top of the pane, corners included. The page under it stays clear of the pane's round corners.
        double round = !own && desk.Pref.Rounded ? Metric.PanelRadius - (desk.Pref.PanelOutlines ? 1 : 0) : 0; header.CornerRadius = new(round, round, 0, 0);
        editor.Margin = new(0, 0, 0, desk.Pref.Rounded ? Space.X3 : 0); band.Restyle(corner);
        lines.Fields();
        if (IsLoaded) { band.Gauge(); Fit(); }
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
        finally { enclosed.Opened(false); }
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
        turn = await work.Online.UnreadAsync(Id); goes = turn != null && await work.Online.GoesAsync(Id); if (enclosed.Lost.Count == 0) enclosed.Lost.AddRange(stored.Missing.Select(n => (n, $"{n} was chosen for this email and is not in it.", (Func<CancellationToken, Task>?)null)));
        await FillAsync(stored); if (enclosed.Lost.Count > 0 && !disposed) enclosed.ShowArriving(); await ElsewhereAsync(stored);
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
    async Task FillAsync(Draft d)
    {
        filling = true;
        try
        {
            draft = d; account = d.Account; enclosed.All = d.Attachments.ToList(); importance = d.Importance; sensitivity = d.Sensitivity; readReceipt = d.ReadReceipt; deliveryReceipt = d.DeliveryReceipt; defer = d.DeferUntil; format = d.Format == BodyFormat.PlainText ? BodyFormat.PlainText : BodyFormat.Html;
            var known = work.AccountOf(d.Account)?.Identities.Where(i => i.Address.Same(d.From.Address)).ToList();
            identity = known?.FirstOrDefault(i => i.SharedMailbox == d.SharedMailbox) ?? known?.FirstOrDefault() ?? new(d.From, SharedMailbox: d.SharedMailbox);
            // From can be changed while the text still loads.
            signature.Begin(d.SignatureId, d.Sealed);
            to.Account = cc.Account = bcc.Account = d.Account;
            to.Set(d.To, d.UnresolvedTo); cc.Set(d.Cc, d.UnresolvedCc); bcc.Set(d.Bcc, d.UnresolvedBcc);
            subject.Text = d.Subject; subject.Settled(); lines.ShowFrom(); lines.Fields(); enclosed.ShowFiles(); SetTitle(); ShowBars();
            lines.Tell(d.Updated == default ? "" : "Saved " + CalendarTime.Clock(d.Updated.LocalDateTime));
            // The fields are live from here on, while the body still loads. What is typed into them now counts.
            filling = false;
            var (back, text) = Sheet; string start = d.Html[..Math.Min(400, d.Html.Length)];
            await editor.LoadAsync(new EditorDocument(d.Html, start.Contains("dir=\"rtl\"", StringComparison.OrdinalIgnoreCase), WritingFonts.With(desk.Pref.Font), desk.Pref.FontSize, back, text), enclosed.ImageAsync);
            seen = await editor.HtmlAsync(); signature.Loaded(seen); Ready = true; enclosed.Opened(true);
            signature.Follow();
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
    /// <summary>The quoted email's pictures load when they do in the reader. If that email is gone, nobody can tell whether it was junk, so they don't.</summary>
    async Task<bool> PicturesWelcomeAsync() => draft?.Source is not { } source ? desk.Pref.AutoPictures : await work.Mailbox.HeaderAsync(source, work.Life) is { } h && ReaderView.Welcome(desk, h);
    void SetTitle()
    {
        string s = subject.Text.Trim(), next = s.Length > 0 ? s : draft?.Mode is null or ComposeMode.New ? "New message" : "(No subject)";
        if (TitleText != next) { TitleText = next; TitleChanged?.Invoke(next); }
    }
    /// <summary>The address book for one line. Whatever was typed there stays, and complete addresses in it become names first.</summary>
    internal void Choose(RecipientBox box, string line)
    {
        box.Take(false);
        var chosen = AddressBook.Ask(window, work, account, line, box.People);
        if (chosen.Count > 0) box.Add(chosen);
        box.Focus(true);
    }

#if CHECKS
    internal static Func<string[]>? Picked;
    /// <summary>Stands for a slow disk or a file that is only in the cloud.</summary>
    internal static Func<string, Task>? Slow;
#endif

    // ---- Menus -------------------------------------------------------------------------------------------------------

    internal IEnumerable<Control> FromMenu()
    {
        bool first = true;
        foreach (var a in work.Mailbox.Accounts.Where(a => !a.Part))
        {
            if (!first) yield return new Separator(); first = false;
            foreach (var i in a.Identities.Count > 0 ? a.Identities : [new Identity(a.Address, true)])
                yield return Option(work.Named(i.Address).ToString(), () => { account = a.Id; identity = i; to.Account = cc.Account = bcc.Account = a.Id; lines.ShowFrom(); Touch(); if (Ready) signature.Follow(); }, check: a.Id == account && i.Address.Same(identity.Address.Address));
        }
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
        if (!band.Attach.IsVisible) yield return Option("Attach files…", () => _ = enclosed.OfferFilesAsync(band.More), icon: Symbol(Icons.Attach)).Id("More.Attach");
        if (!band.Link.IsVisible) yield return Option("Link…", band.AskLink, "Ctrl+K", icon: Symbol(Icons.Link)).Id("More.Link");
        if (!band.Sign.IsVisible) yield return Option("Signature…", () => _ = signature.SignatureMenuAsync(band.More), icon: Symbol(Icons.Signature)).Id("More.Signature");
        // Three parts. First everything that is put into the message, each with its icon: the large buttons the band had no room for stand with the others of their kind.
        if (!editor.State.InTable) yield return Option("Table…", () => band.Popups.TableGrid(band.More, size => band.Exec(EditorCommand.InsertTable, size)), icon: Symbol(Icons.Table));
        if (!band.Picture.IsVisible) yield return Option("Picture…", enclosed.PickPicture, icon: Symbol(Icons.Picture)).Id("More.Picture");
        yield return Option("Attach an email…", () => _ = enclosed.AttachMessagesAsync(MailPicker.Ask(window, work)), icon: Symbol(Icons.Mail)).Id("Compose.AttachEmail");
        yield return new Separator();
        // Then the text: the table the caret stands in, and the tools the band had no room for.
        var stowedTools = band.Stowed();
        if (editor.State.InTable) yield return ToolBand.Folded("Table", TableItems());
        foreach (var (kind, items) in stowedTools) yield return ToolBand.Folded(kind, items);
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

    // ---- The tools ---------------------------------------------------------------------------------------------------

    readonly ToolBand band;
    internal ToolBand.Shape Standing => band.Standing;
    /// <summary>Gives the tools what fits, and the files the air that goes with it.</summary>
    void Fit()
    {
        if (band.Fit(lines.Wanted + enclosed.Usual, ActualHeight)) enclosed.Low = Standing == ToolBand.Shape.Low;
    }

    IEnumerable<Control> TableItems() => TextMenus.Table(editor.State, (command, value) => { band.Exec(command, value); if (editor.Ready) _ = editor.FocusAsync(false); }, window);
    void Reflect(EditorState s)
    {
        band.Reflect(s);
        // The text has the last word once somebody is in it. A click beside the draft changes nothing about what was written in last.
        if (editor.HasKeyboard) wrote = null; Ways();
    }

    readonly RecipientHistory names = new();
    /// <summary>The address line or the subject that was used last. Null while that is the text.</summary>
    Control? wroteIn; RecipientBox? wroteTo;
    object? wrote { get => (object?)wroteTo ?? wroteIn; set { wroteTo = value as RecipientBox; wroteIn = value as TextBox; } }
    void Took(object? field) { wrote = field; Ways(); }
    void Ways()
    {
        var (back, again) = wrote switch { RecipientBox => (names.CanUndo, names.CanRedo), TextBox t => (t.CanUndo, t.CanRedo), _ => (editor.State.CanUndo, editor.State.CanRedo) };
        band.Ways(back, again);
    }
    void Turn(bool back)
    {
        if (wrote is RecipientBox) { if (back) names.Undo(); else names.Redo(); }
        else if (wrote is TextBox t) { if (back) t.Undo(); else t.Redo(); t.Focus(); }
        else { band.Exec(back ? EditorCommand.Undo : EditorCommand.Redo); if (editor.Ready) _ = editor.FocusAsync(false); }
        Ways();
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    /// <summary>Handles the chords that belong to composing. Returns false for everything else.</summary>
    public bool Press(Key key, ModifierKeys mods)
    {
        // An open list closes first. The key is left to the control that owns it.
        if (key == Key.Escape && (to.IsOpen || cc.IsOpen || bcc.IsOpen || band.IsOpen)) return false;
        // The keyboard stays in the text while colours or the table grid are open, so this is the only place that hears it.
        if (key == Key.Escape && band.Popups.Last is { IsOpen: true } shown) { Dispatcher.InvokeAsync(() => shown.IsOpen = false); return true; }
        // The format painter is put down first, too.
        if (key == Key.Escape && editor.State.Painting) { band.Exec(EditorCommand.PaintFormat, "stop"); return true; }
        switch (key, mods)
        {
            case (Key.Enter, ModifierKeys.Control): Dispatcher.InvokeAsync(CtrlEnter); return true;
            // A field and the text take back by themselves what was written in them. From anywhere else, a button of the tools or the list beside, the key means what was written in last.
            case (Key.Z, ModifierKeys.Control) when !Typing: Dispatcher.InvokeAsync(() => Turn(true)); return true;
            case (Key.Y, ModifierKeys.Control) or (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) when !Typing: Dispatcher.InvokeAsync(() => Turn(false)); return true;
            case (Key.S, ModifierKeys.Control): dirty = true; Dispatcher.InvokeAsync(SaveAsync); return true;
            case (Key.K, ModifierKeys.Control) when Keyboard.FocusedElement is not TextBox: Dispatcher.InvokeAsync(band.AskLink); return true;
            // The address book opens for the line the keyboard is in, and for To from anywhere else.
            case (Key.B, ModifierKeys.Control | ModifierKeys.Shift): { var (box, line) = cc.IsKeyboardFocusWithin ? (cc, "Cc") : bcc.IsKeyboardFocusWithin ? (bcc, "Bcc") : (to, "To"); Dispatcher.InvokeAsync(() => Choose(box, line)); return true; }
            // Highlighting belongs to the text. In an address or the subject the chord does nothing, and nothing else may take it.
            case (Key.H, ModifierKeys.Control) when Keyboard.FocusedElement is TextBox: return true;
            // An address or the subject holds text only, so there the plain paste is the ordinary one. Windows gives a text field no key for this chord.
            case (Key.V, ModifierKeys.Control | ModifierKeys.Shift) when Keyboard.FocusedElement is TextBox field && Typing: field.Paste(); return true;
            case (Key.V, ModifierKeys.Control | ModifierKeys.Shift) when !Typing: Dispatcher.InvokeAsync(() => { band.Exec(EditorCommand.PasteText); if (editor.Ready) _ = editor.FocusAsync(false); }); return true;
            case (Key.F7, 0): desk.Say("Spelling is checked as you type. Click a marked word for suggestions."); return true;
            case (Key.Escape, 0): Dispatcher.InvokeAsync(() => CloseRequested?.Invoke()); return true;
            default: return false;
        }
    }
    /// <summary>What is typed now goes into this draft: into its text, an address line or the subject. The boxes for the font and its size only choose.</summary>
    bool Typing => editor.HasKeyboard || lines.Form.IsKeyboardFocusWithin && Keyboard.FocusedElement is DependencyObject at && (at is TextBox || Ancestor<RecipientBox>(at) != null);
    /// <summary>There is something in this draft that can be taken back.</summary>
    internal bool Written => names.CanUndo || subject.CanUndo || editor.State.CanUndo;
    /// <summary>The keys that mean what is written, wherever the keyboard is while a draft is on screen.</summary>
    internal static bool Its(Key key, ModifierKeys mods) => (key, mods) is (Key.Z or Key.Y, ModifierKeys.Control) or (Key.Z or Key.V, ModifierKeys.Control | ModifierKeys.Shift);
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
        if (disposed) return; disposed = true; desk.DraftTold -= Hear; autosave.Stop(); enclosed.Dispose(); editor.Dispose(); desk.Writes(Id, false);
    }
}
