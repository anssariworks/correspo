using System.ComponentModel;
using System.Windows.Automation;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>One message in its own window. Keeps showing that message whatever happens in the main list.</summary>
public sealed class MessageWindow : FrameWindow
{
    readonly ReaderView reader; readonly TextBlock caption; readonly StackPanel strip = Line();
    public ReaderView Reader => reader;
    public MessageKey Shown { get; }
    /// <param name="words">What the list was searched for, to be marked in the email.</param>
    public static MessageWindow Open(Desk desk, MessageRow row, IReadOnlyList<string>? words = null)
    {
        if (desk.Windows.OfType<MessageWindow>().FirstOrDefault(w => w.Shown == row.Key) is { } open) { open.Activate(); return open; }
        var window = new MessageWindow(desk, row, words ?? []); window.Show(); return window;
    }
    MessageWindow(Desk desk, MessageRow row, IReadOnlyList<string> words) : base(desk, Heading(row), 960, 760, 480, 360)
    {
        Shown = row.Key; desk.Windows.Add(this);
        caption = Caption(Heading(row));
        reader = new ReaderView(desk, this) { Searched = () => words }; reader.Timed(() => { if (reader.Row is { } open) reader.Update(open); });
        void Add(string hint, string caption, UIElement icon, MailCommand c) { var b = Tool(hint, icon, () => { if (reader.Row != null) _ = RunAsync(c, reader.Row); }, caption); b.MinHeight = Metric.Command; if (c == MailCommand.Delete) b.Red(); strip.Children.Add(b); }
        Add("Delete  Delete", "Delete", Symbol("\uE74D"), MailCommand.Delete); Add("Archive", "Archive", Symbol("\uE7B8", "ArchiveGreen"), MailCommand.Archive); Add("Move  Ctrl+Shift+V", "Move", Symbol("\uE8DE"), MailCommand.Move);
        Add("Flag  Insert", "Flag", FlagOf(FlagShape.Drawn, 16), MailCommand.ToggleFlag); Add("Print  Ctrl+P", "Print", Symbol("\uE749"), MailCommand.Print);
        Root.DockIn(strip, Dock.Top); Root.DockIn(told, Dock.Top);
        Root.DockIn(new Border { Child = reader }.Tint("Paper"));
        Restyle();
        reader.OpenAnswer += r => Open(desk, r);
        reader.WholeSubject += r => _ = Commands.RunAsync(this, MailCommand.WholeSubject, [r]);
        // Drawing it again, for example with its pictures, doesn't undo the user's "Mark as unread".
        bool read = false;
        reader.Displayed += r => { if (!read && r.Header.Unread && Pref.MarkRead != MarkRead.Never) _ = desk.SetUnreadAsync([r], false, true); read = true; };
        reader.SurfaceKey += (_, e) => { if (Press(e.Key, e.Modifiers, e.Repeat)) e.Handled = true; };
        PreviewKeyDown += (_, e) => { if (Keyboard.FocusedElement is TextBox) return; if (Press(e.Key == Key.System ? e.SystemKey : e.Key, With(e), e.IsRepeat)) e.Handled = true; };
        desk.Noticed += OnNotice; desk.Work.Mailbox.Changed += OnChanged;
        Loaded += (_, _) => _ = reader.ShowAsync(row);
        Closed += (_, _) => { desk.Windows.Remove(this); desk.Noticed -= OnNotice; desk.Work.Mailbox.Changed -= OnChanged; reader.Dispose(); };
    }
    static string Heading(MessageRow row) => SubjectText.Display(row.Header.Subject) is { Length: > 0 } s ? s : "(No subject)";
    void OnChanged(MailboxChange change)
    {
        if (!change.Updated.Contains(Shown) && !change.Removed.Contains(Shown)) return;
        Dispatcher.InvokeAsync(async () =>
        {
            if (reader.Row is not { } row) return;
            if (await Desk.Work.Mailbox.HeaderAsync(Shown, CancellationToken.None) is { } h) reader.Update(row with { Header = h });
            else { caption.Text = Heading(row) + " (moved or deleted)"; }
        });
    }
    protected override void Restyle()
    {
        if (reader == null) return;
        // The first icon of the strip stands above the first letter of the subject. A button keeps its padding and a line of outline before its icon.
        strip.Margin = new(Metric.ReaderSide - Metric.ButtonPad - 1, Space.X1, Space.X3, Space.X1);
        foreach (FrameworkElement b in strip.Children) b.MinHeight = Metric.Command;
        reader.Restyle();
    }
    readonly ToldBar told = new(); int acting;
    /// <summary>What went wrong with a command from this window is said here. The main window may be behind it or on another screen.</summary>
    void OnNotice(Notice n) { if (acting > 0) told.Say(n.Problem || n.Run == null ? n : null); }
    async Task RunAsync(MailCommand command, MessageRow row) { acting++; try { await Commands.RunAsync(this, command, [row]); } finally { acting--; } }
    internal bool Press(Key key, ModifierKeys mods, bool again = false)
    {
        if (reader.Row is not { } row) return false;
        if (key == Key.Escape && mods == 0 || key == Key.W && mods == ModifierKeys.Control) { Dispatcher.InvokeAsync(Close); return true; }
        if (key == Key.F && mods == ModifierKeys.Control || key == Key.F4 && mods == 0) { Dispatcher.InvokeAsync(reader.OpenFind); return true; }
        if (Shortcuts.For(key, mods, true) is not { } command) return false;
        if (!again) Dispatcher.InvokeAsync(() => _ = RunAsync(command, row));
        return true;
    }
    /// <summary>Closes when a command from this window really took the message out of its folder. A cancelled question or a refusal leaves it open.</summary>
    internal async Task LeaveAsync(MessageRow before)
    {
        if (before.Key == Shown && IsLoaded && (await Desk.Work.Mailbox.HeaderAsync(Shown, CancellationToken.None))?.FolderId != before.Header.FolderId) Close();
    }
}

/// <summary>Outlook's mail shortcuts. Editors never consult this for plain typing keys.</summary>
public static class Shortcuts
{
    /// <param name="message">True when a message or the message list has focus, so Delete, Backspace and Insert act on mail.</param>
    public static MailCommand? For(Key key, ModifierKeys mods, bool message)
    {
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift, alt = ModifierKeys.Alt;
        return (key, mods) switch
        {
            (Key.N, ctrl) or (Key.M, ctrl | shift) => MailCommand.New,
            (Key.R, ctrl) => MailCommand.Reply,
            (Key.R, ctrl | shift) => MailCommand.ReplyAll,
            (Key.F, ctrl | shift) => MailCommand.Forward,
            (Key.F, ctrl | alt) => MailCommand.ForwardAsAttachment,
            (Key.R, ctrl | alt) => MailCommand.ReplyWithMeeting,
            (Key.Q, ctrl | shift) => MailCommand.NewMeeting,
            (Key.Q, ctrl) => MailCommand.MarkRead,
            (Key.U, ctrl) => MailCommand.MarkUnread,
            (Key.V, ctrl | shift) => MailCommand.Move,
            (Key.Y, ctrl | shift) => MailCommand.Copy,
            (Key.D, ctrl) or (Key.Delete, 0) when message => MailCommand.Delete,
            (Key.Delete, shift) when message => MailCommand.DeletePermanently,
            (Key.Back, 0) when message => MailCommand.Archive,
            (Key.Insert, 0) when message => MailCommand.ToggleFlag,
            (Key.J, ctrl | alt) => MailCommand.Junk,
            (Key.O, ctrl) => MailCommand.Open,
            (Key.P, ctrl) => MailCommand.Print,
            (Key.F12, 0) => MailCommand.SaveAs,
            (Key.Z, ctrl) when message => MailCommand.Undo,
            _ => null
        };
    }
}

/// <summary>Something a window has to say, over what it shows. The main window says such things in its lowest line, where nobody looks who works in another window.</summary>
sealed class ToldBar : StackPanel
{
    public void Say(Notice? n)
    {
        Children.Clear(); if (n == null) return;
        List<(string, Action)> ways = []; if (n is { Run: { } run, Label: { } label }) ways.Add((label, () => { Children.Clear(); run(); })); ways.Add(("Close", Children.Clear));
        var bar = ReaderView.Bar(n.Problem ? "\uE7BA" : "\uE946", n.Text, n.Problem, [.. ways]).Id("Told"); bar.Margin = new(Metric.ReaderSide, Space.X2, Metric.ReaderSide, Space.X2); AutomationProperties.SetLiveSetting(bar, AutomationLiveSetting.Assertive); Children.Add(bar);
    }
}

/// <summary>A draft in its own window. Closing it keeps the draft.</summary>
public sealed class DraftWindow : FrameWindow
{
    readonly ComposeView compose; readonly TextBlock caption; bool closing;
    /// <summary>The draft on screen. It gets a new id when another window saved the same one.</summary>
    public Guid Draft => compose.Id;
    public ComposeView Compose => compose;
    public DraftWindow(Desk desk, Guid draft) : base(desk, "Message", 940, 760, 560, 420)
    {
        desk.Windows.Add(this);
        caption = Caption("Message", "\uE70F");
        compose = new ComposeView(desk, this, draft);
        compose.TitleChanged += t => { caption.Text = t; Title = t; };
        compose.Finished += () => { closing = true; Close(); };
        compose.CloseRequested += Close;
        // What goes wrong while somebody writes here is said here, and stays until it is read.
        var told = new ToldBar(); Root.DockIn(told, Dock.Top); void OnNotice(Notice n) { if (n.Problem && (IsActive || compose.Speaking)) told.Say(n); } desk.Noticed += OnNotice; Closed += (_, _) => desk.Noticed -= OnNotice;
        Root.DockIn(new Border { Child = compose }.Tint("Paper"));
        PreviewKeyDown += (_, e) => { if (MailEditorView.Wrote(e)) return; if (compose.Press(e.Key == Key.System ? e.SystemKey : e.Key, With(e)) || Leaves(e.Key, With(e))) e.Handled = true; };
        compose.SurfaceKey += (_, e) => { if (Leaves(e.Key, e.Modifiers)) e.Handled = true; }; bool Leaves(Key key, ModifierKeys held) { if (key != Key.W || held != ModifierKeys.Control) return false; Dispatcher.InvokeAsync(Close); return true; }
        Loaded += (_, _) => _ = compose.OpenAsync(true);
        Closing += OnClosing;
        Closed += (_, _) => { desk.Windows.Remove(this); compose.Dispose(); };
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        // Windows allows no second Close from inside this event, and the save may be done at once.
        e.Cancel = true; Dispatcher.InvokeAsync(() => CloseAsync());
    }
    Task? leaving;
    /// <summary>Saves the draft, then closes. The window stays when the draft could not be saved.</summary>
    internal async Task CloseAsync(bool settled = false)
    {
        if (leaving is { IsCompleted: false }) { await leaving; if (closing || !settled) return; }
        await (leaving = LeaveAsync());
        async Task LeaveAsync() { if (await compose.LeaveAsync(settled) && !closing) { closing = true; Close(); } }
    }
    protected override void Restyle() => compose?.Restyle();
}

/// <summary>Shows exactly what will be printed: Outlook's memo header, then the message as it looks in the reader.</summary>
public sealed class PrintWindow : FrameWindow
{
    readonly MailReaderView view;
#if CHECKS
    internal MailReaderView View => view;
#endif
    PrintWindow(Desk desk, MessageRow row, Func<RenderedMessage> made, MessageContent content, MessagePictures pictures) : base(desk, "Print", 860, 780, 480, 360)
    {
        Caption("Print", "\uE749"); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Paper is white in every theme, and the message is printed in the colours it was sent in.
        view = new MailReaderView(desk.Surface) { Margin = new(Space.X2, 0, Space.X2, Space.X2), Surround = Colors.White };
        var print = Tool("Print", "\uE749", () => _ = desk.Guard(view.PrintAsync, "Could not print."), "Print");
        var pdf = Tool("Save as PDF", "\uEA90", async () =>
        {
            if (FilePick.Save(this, "Save as PDF", Files.Titled(row.Header.Subject, ".pdf"), "PDF (*.pdf)|*.pdf", Naming.Of(row.Header, desk.Pref)) is { } path) await desk.Guard(async () => { if (await view.SavePdfAsync(path)) FileManager.Saved(desk, this, [path]); else desk.Say("The PDF could not be saved.", problem: true); }, "Could not save the PDF.");
        }, "Save as PDF");
        var strip = Line(print, pdf); strip.Margin = new(Space.X3, Space.X1, Space.X3, Space.X2);
        Root.DockIn(strip, Dock.Top); Root.DockIn(view);
        shown = () => { var page = made(); return view.ShowAsync(page, async (id, cancel) => page.RemoteImages.TryGetValue(id, out var address) ? await pictures.GetAsync(address) : content.Attachments.FirstOrDefault(a => a.Id == id) is { } a ? (await desk.Work.Mailbox.AttachmentAsync(row.Key, id, cancel), a.ContentType) : null, CancellationToken.None); };
        Loaded += (_, _) => { if (!quiet) _ = desk.Guard(shown, "Could not prepare the page."); }; view.Timed(() => { if (!quiet) _ = desk.Guard(shown, "Could not prepare the page."); });
        Closed += (_, _) => view.Dispose();
    }
    readonly Func<Task> shown; bool quiet;
    public static Task OpenAsync(FrameWindow owner, MessageRow row) => owner.Desk.Guard(async () => (await MadeAsync(owner.Desk, row)).By(owner).Show(), "Could not prepare the message for printing.");
    PrintWindow By(FrameWindow owner) { Owner = owner; return this; }
    /// <summary>The page that would be printed, as a file. It needs a window to be laid out in, which stays out of sight.</summary>
    public static async Task PdfAsync(FrameWindow owner, MessageRow row, string path)
    {
        var made = await MadeAsync(owner.Desk, row); made.quiet = true; made.ShowActivated = made.ShowInTaskbar = false; made.WindowStartupLocation = WindowStartupLocation.Manual; made.Left = made.Top = -20000;
        try
        {
            made.Show(); await made.shown();
            if (!await made.view.SavePdfAsync(path)) throw new MailException(MailError.Invalid, "The PDF could not be written there.");
        }
        finally { made.Close(); }
    }
    public static async Task<string> TextAsync(Desk desk, MessageRow row)
    {
        var content = await desk.Work.Mailbox.ContentAsync(row.Key, desk.Work.Life); var h = row.Header; var text = new System.Text.StringBuilder();
        void Row(string label, string value) { if (value.Length > 0) text.Append(label).Append(' ').AppendLine(value); }
        Row("From:", h.From.ToString()); Row("Sent:", When.Long(h.Sent)); Row("To:", string.Join("; ", h.To)); Row("Cc:", string.Join("; ", h.Cc)); Row("Subject:", h.Subject); Row("Attachments:", string.Join("; ", content.Attachments.Where(a => a.Listed).Select(a => a.Name)));
        return text.AppendLine().Append(content.Html is { Length: > 0 } html ? desk.Work.Formats.PlainText(html) : content.Text).AppendLine().ToString();
    }
    static async Task<PrintWindow> MadeAsync(Desk desk, MessageRow row)
    {
            var content = await desk.Work.Mailbox.ContentAsync(row.Key, desk.Work.Life);
            var page = await Task.Run(() => desk.Work.Formats.Render(content, new RenderOptions { AllowRemoteImages = ReaderView.Welcome(desk, row.Header) }));
            string E(string s) => System.Net.WebUtility.HtmlEncode(s);
            var h = row.Header; var files = content.Attachments.Where(a => a.Listed).Select(a => a.Name).ToList();
            string Row(string label, string value) => value.Length == 0 ? "" : $"<tr><td style=\"padding:1pt 14pt 1pt 0;font-weight:bold;white-space:nowrap;vertical-align:top\">{label}</td><td dir=\"auto\">{E(value)}</td></tr>";
            string Head() => $"<div style=\"font:10pt 'Segoe UI';color:#000;border-top:2pt solid #000;padding:8pt 0 12pt\"><table style=\"border-collapse:collapse;font:10pt 'Segoe UI'\">" +
                Row("From:", h.From.ToString()) + Row("Sent:", When.Long(h.Sent)) + Row("To:", string.Join("; ", h.To)) + Row("Cc:", string.Join("; ", h.Cc)) + Row("Subject:", h.Subject) + Row("Attachments:", string.Join("; ", files)) + "</table></div>";
            int body = page.Html.IndexOf("<body", StringComparison.OrdinalIgnoreCase), at = body < 0 ? 0 : page.Html.IndexOf('>', body) + 1;
            return new PrintWindow(desk, row, () => page with { Html = page.Html.Insert(at, Head()) }, content, new MessagePictures(desk.Work.Pictures, desk.Work.Life));
    }
}

/// <summary>Internet headers and format details, for the rare moment they matter.</summary>
public static class MessageSource
{
    public static void Show(Desk desk, FrameWindow owner, MessageRow row) => _ = desk.Guard(async () =>
    {
        var c = await desk.Work.Mailbox.ContentAsync(row.Key, desk.Work.Life); var h = row.Header;
        string Text() => $"Format: {c.Native switch { BodyFormat.RichText => "Rich Text", BodyFormat.PlainText => "Plain text", _ => "HTML" }}\nSize: {FileSize(h.Size)}\nMessage ID: {h.InternetMessageId}\nSent: {h.Sent:F} ({h.Sent:zzz})\nReceived: {h.Received:F} ({h.Received:zzz})\n" +
            (c.Problem != null ? $"Problem: {c.Problem}\n" : "") + $"\nInternet headers\n{(string.IsNullOrWhiteSpace(c.InternetHeaders) ? "Not available for this message." : c.InternetHeaders)}";
        var box = new TextBox { Text = Text(), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Padding = new(18), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Type.Mono, FontSize = 12 }.Named("Message details"); box.Timed(() => box.Text = Text());
        new PreviewWindow(desk, "Message details", box) { Owner = owner }.Show();
    }, "Could not read the message details.");
}

/// <summary>An email that has no place in the mailbox: attached to another one, or saved as a file. Opened read-only from its own bytes.</summary>
public sealed class AttachedMessage(Desk desk, FrameWindow owner)
{
    const long Largest = 200L * 1024 * 1024;
#if CHECKS
    internal static Func<string?>? Chosen;
#endif
    /// <summary>Outlook hands an attached email over in its own .msg format. That one opens like any other file.</summary>
    public static bool Readable(AttachmentInfo a) => a.Kind == AttachmentKind.Message && a.ContentType.StartsWith("message/rfc822", StringComparison.OrdinalIgnoreCase);
    public static bool IsFile(string path) => Path.GetExtension(path).Equals(".eml", StringComparison.OrdinalIgnoreCase);

    public Task OpenAsync(MessageRow parent, AttachmentInfo a) => desk.Guard(async () =>
        await ShowAsync(new(parent.Key.Account, parent.Key.Id + "/" + a.Id), a.Name, await desk.Work.Mailbox.AttachmentAsync(parent.Key, a.Id, desk.Work.Life), false, ReaderView.Welcome(desk, parent.Header)), "Could not open the attached message.");
    public Task OpenAsync(string path) => desk.Guard(async () =>
    {
        if (!desk.Connected) throw new MailException(MailError.Offline, "The mailbox is still opening.");
        if (new FileInfo(path).Length > Largest) throw new MailException(MailError.TooLarge, "The file is too large.");
        await ShowAsync(new("", "file:" + path), Path.GetFileName(path), await File.ReadAllBytesAsync(path, desk.Work.Life), true, desk.Pref.AutoPictures);
    }, "Could not open the message file.");
    public static async Task ChooseAsync(FrameWindow owner)
    {
        string? path;
#if CHECKS
        if (Chosen != null) path = Chosen(); else
#endif
        path = FilePick.Open(owner, "Open message file", "Email message (*.eml)|*.eml").FirstOrDefault();
        if (path != null) await new AttachedMessage(owner.Desk, owner).OpenAsync(path);
    }

    /// <param name="open">Whether its pictures on the internet are loaded, as they are for the email it came with.</param>
    async Task ShowAsync(MessageKey key, string name, byte[] mime, bool file, bool open)
    {
        var formats = desk.Work.Formats; var raw = new RawMessage { Mime = mime };
        // An attached email is read like any other: dark in a dark theme, unless the preference says otherwise, with the same button to turn that round for this one.
        bool flipped = false; bool Dark() => Palette.IsDark && desk.Pref.DarkMessages != flipped;
        bool dark = Dark(); var look = ReaderView.Shown(dark, open); var pictures = new MessagePictures(desk.Work.Pictures, desk.Work.Life);
        var (content, lines, page) = await Task.Run(() => { var c = formats.Read(key, raw); return (c, Correspo.Formats.Heading.Read(c.InternetHeaders), formats.Render(c, look)); });
        if (file && lines.Count == 0) { Dialog.Tell(owner, "This isn't an email", $"{PlainMarks.Strip(name)} has no sender, date or subject, so Correspo can't show it as a message."); return; }

        var panel = new DockPanel();
        var window = new PreviewWindow(desk, PlainMarks.Strip(Path.GetFileNameWithoutExtension(name)), panel) { Owner = owner };
        var top = new StackPanel { Margin = new(Metric.ReaderSide, Space.X3, Metric.ReaderSide, Space.X3) };
        foreach (var (field, value) in lines)
        {
            var line = Wrapped("", field == "Subject" ? "Ink" : "Sub", Type.Secondary); line.Timed(() => line.Text = $"{field}: {(field == "Date" && Correspo.Formats.Heading.Moment(value) is { } at ? When.Long(at) : value)}", true); line.Id("Attached." + field); top.Children.Add(line);
        }
        var view = new MailReaderView(desk.Surface) { Surround = ColorOf(look.Background).Color, Margin = new(Space.X2, 0, Space.X2, Space.X2) };
        var files = new AttachmentStrip(desk, window) { Margin = new(Metric.ReaderSide, 0, Metric.ReaderSide, Space.X2) };
        panel.SizeChanged += (_, _) => files.Most = panel.ActualHeight - top.ActualHeight - 2 * Space.X3 - 96;
        Task<byte[]> Bytes(string id) => Task.Run(() => formats.Attachment(raw, id) ?? throw new MailException(MailError.NotFound, "The file is not in the attached message."));
        files.Show(content.Attachments.Where(a => a.Listed).Select(a => new AttachmentItem(a.Name, a.ContentType, a.Size, a.Kind, _ => Bytes(a.Id), a.Url,
            Open: Readable(a) ? () => desk.Guard(async () => await new AttachedMessage(desk, window).ShowAsync(new(key.Account, key.Id + "/" + a.Id), a.Name, await Bytes(a.Id), false, open), "Could not open the attached message.") : null)).ToList());
        // The sun and moon of the reader, in the reader's place: at the right of the header, its glyph ending where the lines below end.
        int drawing = 0; string drawn = Stamp();
        string Stamp() => $"{Dark()}|{(Dark() ? Palette.Hex("Paper") + Palette.Hex("Ink") : "")}";
        Button colours = null!; colours = IconButton("Show original colours", Icons.Sun, () => { flipped = !flipped; Mark(); _ = DrawAsync(); }).Id("Attached.Colours");
        colours.VerticalAlignment = VerticalAlignment.Top; colours.Margin = new(0, Space.X2, Metric.ReaderSide - (Metric.IconButton - Metric.Glyph) / 2, 0);
        void Mark()
        {
            colours.Show(Palette.IsDark); string hint = Dark() ? "Show original colours" : "Show with a dark background";
            ((TextBlock)colours.Content).Text = Dark() ? Icons.Sun : Icons.Moon; colours.ToolTip = hint; colours.Named(hint);
        }
        Task<bool> PutAsync(RenderedMessage shown, bool onDark, Color back, int turn) => view.ShowAsync(shown, async (id, cancel) =>
        {
            (byte[] Bytes, string Type) part;
            if (shown.RemoteImages.TryGetValue(id, out var address)) part = await pictures.GetAsync(address);
            else if (content.Attachments.FirstOrDefault(a => a.Id == id) is { } a) part = (await Bytes(id), a.ContentType); else return null;
            // A dark drawing without paper of its own gets the reader's light plate here too.
            if (onDark && MessagePictures.Sinks(part.Bytes, back)) _ = window.Dispatcher.InvokeAsync(() => { if (turn == drawing) _ = view.PlateAsync(id); });
            return part;
        }, CancellationToken.None);
        async Task DrawAsync()
        {
            int turn = ++drawing; drawn = Stamp(); bool onDark = Dark(); var next = ReaderView.Shown(onDark, open); var back = ColorOf(next.Background).Color;
            await desk.Guard(async () =>
            {
                double at = view.Shown != null ? await view.ScrollOffsetAsync() : 0;
                var again = await Task.Run(() => formats.Render(content, next));
                if (turn != drawing || !window.IsLoaded) return;
                view.Surround = back;
                if (await PutAsync(again, onDark, back, turn) && at > 0 && turn == drawing) await view.ScrollToAsync(at);
            }, "Could not show the attached message.");
        }
        // A change of theme or of the preference while the window is open shows at once, as it does in the reader.
        void Restyled() { Mark(); if (window.IsLoaded && drawn != Stamp()) _ = DrawAsync(); }
        desk.Restyled += Restyled; Mark();
        var head = new DockPanel(); head.DockIn(colours, Dock.Right); head.DockIn(new ScrollViewer { Content = top, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        panel.DockIn(head, Dock.Top);
        if (content.Problem != null) panel.DockIn(ReaderView.Bar("\uE7BA", content.Problem, true), Dock.Top);
        if (page.BlockedImages > 0) panel.DockIn(ReaderView.Bar("\uE91B", $"{Plural(page.BlockedImages, "remote picture")} blocked.", false), Dock.Top);
        panel.DockIn(files, Dock.Top); panel.DockIn(view);
        view.LinkActivated += uri => window.Dispatcher.InvokeAsync(() => Links.Open(window, uri));
        window.Loaded += (_, _) => { if (drawn != Stamp()) _ = DrawAsync(); else _ = PutAsync(page, dark, ColorOf(look.Background).Color, drawing); };
        window.Closed += (_, _) => { desk.Restyled -= Restyled; drawing++; view.Dispose(); };
        window.Show();
    }
}
