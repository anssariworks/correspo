using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace Correspo.Surface;

/// <summary>
/// The rich text editor. Its page is Correspo's own script on a private origin, with no network. Use it from the UI thread.
/// </summary>
public sealed partial class MailEditorView : Grid, IDisposable
{
    const string Origin = "https://editor.correspo.invalid";
    const string Page = Origin + "/";
    const string Headers = "Cache-Control: no-store\nX-Content-Type-Options: nosniff\nReferrer-Policy: no-referrer\nX-DNS-Prefetch-Control: off\nConnection-Allowlist: (response-origin)";
    const string Policy = $"Content-Security-Policy: default-src 'none'; script-src {Origin}/script/; style-src 'unsafe-inline'; img-src {Origin} data:; base-uri 'none'; form-action 'none'; frame-src 'none'; object-src 'none'; frame-ancestors 'none'";
    static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    /// <summary>One loaded document. Its token is part of every image address, so another draft's pictures can't appear in it.</summary>
    sealed record Session(EditorDocument Document, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>> Image)
    {
        public string Token { get; } = Guid.NewGuid().ToString("N");
        public string Images => $"{Origin}/{Token}/cid/";
        public string Html { get; set; } = Document.Html;
        /// <summary>How many changes of this page were told so far.</summary>
        public int Edits { get; set; }
        /// <summary>The page colours now, which follow the theme while the draft is open.</summary>
        public (string Back, string Text) Paper { get; set; } = (Document.Background, Document.Foreground);
    }

    readonly SurfaceHost host;
    readonly Pane pane;
    Session? session;
    Task? page;
    string? dropped;

    public MailEditorView(SurfaceHost host)
    {
        this.host = host;
        pane = new Pane(this, host, editing: true, Configure);
        // Escape first lets go of a picture, of chosen cells or of an open tool, and puts suggested words away. Only when nothing is held does it mean the draft.
        pane.Key += (_, e) => { if (e.Key != Key.Escape || !(State.Held || suggesting)) SurfaceKey?.Invoke(this, e); };
        pane.Lost += Recover;
    }

    public Color Surround { get => pane.Surround; set => pane.Surround = value; }
    public double Zoom { get => pane.Zoom; set => pane.Zoom = value; }
    public EditorState State { get; private set; } = new();
    /// <summary>True while a document is loaded and can be read back.</summary>
    public bool Ready { get; private set; }
    /// <summary>Raw clipboard HTML in, safe HTML out. Runs off the UI thread. Without it, or when it fails, a paste keeps its text only.</summary>
    public Func<string, string>? CleanPaste { get; set; }
    /// <summary>The same for one paste that was asked for in a way of its own: the HTML, then the value given with <see cref="EditorCommand.Paste"/>.</summary>
    public Func<string, string, string>? CleanPasteAs { get; set; }
    /// <summary>Stores a pasted picture and returns the content id the draft will use for it. When it throws, no picture is inserted.</summary>
    public Func<DroppedImage, Task<string>>? ImagePasted { get; set; }
    /// <summary>Supplies a picture that the text names by its web address. The text keeps that address, but the page only ever asks for it here.</summary>
    public Func<string, Task<(byte[] Bytes, string Type)?>>? WebPicture { get; set; }
    const string Web = "web:";

    /// <summary>The words that probably follow a line, for the grey text after the caret, or null. They are part of the text only once they are taken.</summary>
    public Func<string, Task<string?>>? Suggest { get; set; }
    /// <summary>What became of suggested words: the line they followed, the words, and how many of their characters were taken. Zero when something else was written.</summary>
    public event Action<string, string, int>? Suggested;
    bool suggesting;

    /// <summary>What to help with while writing. Asked for whenever a document opens or the look of the page changes.</summary>
    public Func<WritingHelp>? Help { get; set; }
    object? Helping => Help?.Invoke() is { } h ? new { capitals = h.Capitals, mistakes = h.Mistakes, grammar = h.Grammar, foreign = h.Foreign } : null;
    /// <summary>The people whose name begins like the text after an @. Empty text asks for those of this message. Without it an @ is only a letter.</summary>
    public Func<string, Task<IReadOnlyList<Mentioned>>>? People { get; set; }
    /// <summary>Somebody was named in the text with an @.</summary>
    public event Action<Mentioned>? PersonMentioned;
    /// <summary>Draws the menu of the right mouse button. Without it the browser draws a plain one of its own.</summary>
    public Action<EditorMenu>? DrawMenu { get; set; }

    /// <summary>The document changed. Raised within 100 ms of the first change, and again while changes continue.</summary>
    public event Action? Changed;
    public event Action<EditorState>? StateChanged;
    public event Action<IReadOnlyList<string>>? FilesDropped;
    /// <summary>Raised inside the browser's key callback. Set Handled, then queue the work with Dispatcher.BeginInvoke, because calls into other
    /// processes fail here. Shift+Tab arrives here too, when it has nothing to do in the text and should leave the editor.</summary>
    public event EventHandler<SurfaceKeyEventArgs>? SurfaceKey;
    /// <summary>Ctrl+click on a web or mail link.</summary>
    public event Action<Uri>? LinkActivated;

    internal CoreWebView2? CoreWebView2 => pane.Core;

    /// <summary>Replaces the document and its undo history. Throws <see cref="OperationCanceledException"/> when a later load or Dispose overtakes it.</summary>
    public async Task LoadAsync(EditorDocument document, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>> image)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(pane.Disposed, this);
        try { await OpenAsync(new Session(document, image)); }
        // The page ended while it opened. By now it is opening once more with the same text, and that is what counts.
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException && !pane.Disposed && ReferenceEquals(session?.Document, document) && returning is { } again) { await again; }
    }

    async Task OpenAsync(Session next)
    {
        if (session is { } old) host.Unshare(old.Token);
        session = next;
        Ready = suggesting = false; reading = 0; State = new(); // what was marked, and what could be undone, was in the text before
        try { await (page ??= OpenPageAsync()); }
        catch { page = null; throw; }
        Current(next);
        var d = next.Document;
        host.Share(next.Token, next.Image);
        next.Edits = 0;
        await pane.ScriptAsync($"correspo.load({Pane.Literal(new
        {
            html = next.Html, images = next.Images, token = next.Token, rightToLeft = d.RightToLeft, readOnly = d.ReadOnly, fontFamily = d.FontFamily, fontSize = d.FontSize,
            background = next.Paper.Back, foreground = next.Paper.Text, language = d.Language, dark = Dark(next.Paper.Back), tones = SurfaceTones.Current, edge = Math.Round(Edge.Width / pane.Zoom, 1), suggest = Suggest != null, people = People != null, help = Helping
        })})");
        Current(next);
        Ready = true;
    }

    /// <summary>
    /// Changes the page colours of the open document, for a theme change. A dark background gives a dark page for display only: the document keeps
    /// its own colours, so <see cref="HtmlAsync"/> returns the same HTML whatever the page looks like.
    /// </summary>
    public Task PaperAsync(string background, string foreground)
    {
        var now = Open();
        now.Paper = (background, foreground);
        return pane.ScriptAsync($"correspo.help({Pane.Literal(Helping)});correspo.paper({Pane.Literal(background)},{Pane.Literal(foreground)},{(Dark(background) ? "true" : "false")},{Pane.Literal(SurfaceTones.Current)})");
    }

    void Current(Session expected)
    {
        if (pane.Disposed || !ReferenceEquals(session, expected)) throw new OperationCanceledException("The editor moved on to another document.");
    }

    static bool Dark(string colour)
    {
        try { return ColorConverter.ConvertFromString(colour) is Color c && 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128; }
        catch (FormatException) { return false; }
    }

    async Task OpenPageAsync()
    {
        var core = await pane.ReadyAsync();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong ours = 0; // a page that is just being replaced may still report its own end
        void Starting(object? s, CoreWebView2NavigationStartingEventArgs e) { if (e.Uri == Page) ours = e.NavigationId; }
        void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) { if (e.NavigationId == ours) done.TrySetResult(e.IsSuccess); }
        core.NavigationStarting += Starting;
        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(Page);
            if (!await pane.AnswerAsync(done.Task)) throw new InvalidOperationException("The editor page did not load.");
        }
        finally { if (!pane.Disposed) { core.NavigationStarting -= Starting; core.NavigationCompleted -= Completed; } }
    }

    Task Configure(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.ContentLoading += (_, e) => { if (e.IsErrorPage && Ready) Recover(); }; // a blocked address can still take the page away
        core.WebResourceRequested += Serve;
        core.WebMessageReceived += (_, e) => { if (e.Source == Page) Receive(e); };
        core.ContextMenuRequested += async (_, e) =>
        {
            using var wait = e.GetDeferral();
            if (DrawMenu is { } draw) { e.Handled = true; try { await DrawnAsync(e, draw); } catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException or JsonException) { } return; }
            // Spelling and the clipboard. The browser's own commands have no meaning in a draft, and its undo doesn't know this one.
            for (int i = e.MenuItems.Count - 1; i >= 0; i--)
                if (!Offered().IsMatch(e.MenuItems[i].Name) && e.MenuItems[i].Kind != CoreWebView2ContextMenuItemKind.Separator) e.MenuItems.RemoveAt(i);
            for (int i = e.MenuItems.Count - 1; i >= 0; i--)
                if (e.MenuItems[i].Kind == CoreWebView2ContextMenuItemKind.Separator
                    && (i == 0 || i == e.MenuItems.Count - 1 || e.MenuItems[i - 1].Kind == CoreWebView2ContextMenuItemKind.Separator)) e.MenuItems.RemoveAt(i);
            try { await OfferAsync(core, e.MenuItems); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or COMException or JsonException) { }
            if (e.MenuItems.Count == 0) e.Handled = true;
        };
        return Task.CompletedTask;
    }

    /// <summary>What the page says about the place of the caret.</summary>
    sealed record About(bool InTable = false, int Cells = 0, bool Merged = false, string Shade = "", bool Picture = false, string Word = "", string Before = "", string Slip = "", string Put = "", bool Selected = false, bool Bullets = false, int Number = 0, bool ListAbove = false);
    /// <summary>The application draws the menu, in the look of all its others. The browser says that the word is misspelt, and Windows what it could be.</summary>
    async Task DrawnAsync(CoreWebView2ContextMenuRequestedEventArgs e, Action<EditorMenu> draw)
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX; var at = new Point(e.Location.X / scale, e.Location.Y / scale);
        bool misspelt = e.MenuItems.Any(i => i.Name.StartsWith("spell", StringComparison.OrdinalIgnoreCase));
        var about = JsonSerializer.Deserialize<About>(await pane.ScriptAsync("correspo.about()"), json) ?? new();
        var spelling = misspelt ? await Speller.ForAsync(about.Word) : []; if (pane.Disposed) return;
        draw(new(at, misspelt && about.Word.Length > 0, spelling, about.Word, about.Before, about.Slip, about.Put, about.Selected, about.Bullets, about.Number, about.ListAbove, about.InTable, about.Picture));
    }
    /// <summary>Puts another word in the place of the one the menu was opened on.</summary>
    public Task SwapWordAsync(string word) { Open(); return pane.ScriptAsync($"correspo.swapWord({Pane.Literal(word)})"); }
    /// <summary>Adds a word to this person's dictionary in Windows and takes the mark under it away.</summary>
    public async Task<bool> LearnWordAsync(string word) { Open(); if (!await Speller.LearnAsync(word)) return false; await pane.ScriptAsync("correspo.respell()"); return true; }
    /// <summary>Puts right what was marked where the menu was opened, or leaves it as it is and doesn't mark it again in this draft.</summary>
    public Task SettleSlipAsync(bool take) { Open(); return pane.ScriptAsync($"correspo.settleSlip({(take ? "true" : "false")})"); }
    /// <summary>The colours offered behind cells in menus. The page's own palette has these and more.</summary>
    static readonly (string Name, string Colour)[] shades = [("No shading", ""), ("Light grey", "#F2F2F2"), ("Light blue", "#DEEBF7"), ("Light green", "#E2F0D9"), ("Light yellow", "#FFF6CC"), ("Light orange", "#FCE5D4"), ("Light red", "#FADBDB"),
        ("Light purple", "#E9E0F3"), ("Grey", "#BFBFBF"), ("Blue", "#9DC3E6"), ("Green", "#A9D18E"), ("Yellow", "#FFE083"), ("Dark grey", "#595959"), ("Dark blue", "#1F5FA8"), ("Dark green", "#3F7D2A")];
    /// <summary>Everything the handles of a table or a picture do is in this menu too, for the keyboard and for those who look here first.</summary>
    async Task OfferAsync(CoreWebView2 core, IList<CoreWebView2ContextMenuItem> items)
    {
        var about = JsonSerializer.Deserialize<About>(await pane.ScriptAsync("correspo.about()"), json);
        if (about is not ({ InTable: true } or { Picture: true })) return;
        CoreWebView2ContextMenuItem Made(string text, EditorCommand command, string? value = null)
        {
            var item = core.Environment.CreateContextMenuItem(text, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (_, _) => Later(() => Run(() => ExecAsync(command, value))); return item;
        }
        CoreWebView2ContextMenuItem Under(string text, params CoreWebView2ContextMenuItem[] children)
        {
            var item = core.Environment.CreateContextMenuItem(text, null, CoreWebView2ContextMenuItemKind.Submenu);
            foreach (var c in children) item.Children.Add(c); return item;
        }
        CoreWebView2ContextMenuItem Gap() => core.Environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator);
        List<CoreWebView2ContextMenuItem> made = [];
        if (about.Picture)
            made = [Made("Crop", EditorCommand.CropPicture), Under("Place", Made("In line with the text", EditorCommand.PlacePicture, "inline"), Made("On the left", EditorCommand.PlacePicture, "left"), Made("On the right", EditorCommand.PlacePicture, "right"), Made("Centred", EditorCommand.PlacePicture, "center")),
                Under("Size", Made("Original", EditorCommand.SizePicture, "original"), Made("75%", EditorCommand.SizePicture, "75"), Made("50%", EditorCommand.SizePicture, "50"), Made("25%", EditorCommand.SizePicture, "25"))];
        else
        {
            made = [Under("Insert", Made("Row above", EditorCommand.AddRowAbove), Made("Row below", EditorCommand.AddRowBelow), Made("Column before", EditorCommand.AddColumnBefore), Made("Column after", EditorCommand.AddColumnAfter)),
                Under("Delete", Made("Row", EditorCommand.DeleteRow), Made("Column", EditorCommand.DeleteColumn), Made("Table", EditorCommand.DeleteTable)),
                Under("Select", Made("Row", EditorCommand.SelectRow), Made("Column", EditorCommand.SelectColumn), Made("Table", EditorCommand.SelectTable)),
                Under("Cell shading", [.. shades.Select(s => Made(s.Name, EditorCommand.CellShade, s.Colour))])];
            if (about.Cells > 1) made.Add(Made("Merge cells", EditorCommand.MergeCells));
            if (about.Merged) made.Add(Made("Split cell", EditorCommand.SplitCell));
            made.Add(Made("Equal column widths", EditorCommand.EvenColumns));
        }
        if (items.Count > 0) items.Add(Gap());
        foreach (var item in made) items.Add(item);
    }

    [GeneratedRegex("^(cut|copy|paste|pasteAndMatchStyle|selectAll|spell.*|.*[dD]ictionary.*|ignore.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Offered();
    [GeneratedRegex(@"https://(?:message|editor)\.correspo\.invalid/([0-9a-f]{32})/(part|cid)/([\w.~%-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateImage();

    async void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var address = e.Request.Uri;
        if (address == Page) { e.Response = Resource("editor.html", "text/html", Policy, "/*bars*/", Pane.Bars); return; }
        if (address.StartsWith(Origin + "/script/", StringComparison.Ordinal)) { e.Response = Resource(address[(Origin.Length + 8)..], "text/javascript", ""); return; }
        if (session is not { } now || !address.StartsWith(now.Images, StringComparison.Ordinal)) { e.Response = pane.Answer(403); return; }
        var wait = e.GetDeferral();
        try
        {
            var found = await PictureAsync(now, address);
            if (!pane.Disposed) e.Response = pane.AnswerPart(found);
        }
        catch (Exception) when (!pane.Disposed) { e.Response = pane.Answer(404); }
        catch (Exception) { }
        finally { wait.Complete(); }
    }

    /// <summary>The picture behind one of this draft's own addresses.</summary>
    async Task<(byte[] Bytes, string Type)?> PictureAsync(Session now, string address)
    {
        var name = Uri.UnescapeDataString(address[now.Images.Length..]); var fetch = WebPicture;
        // A cid: reference is itself percent-encoded, so it is undone twice. A web address is used exactly as it was written.
        return !name.StartsWith(Web, StringComparison.Ordinal) ? await Task.Run(() => now.Image(Uri.UnescapeDataString(name), pane.Life), pane.Life)
            : fetch == null ? null : await Task.Run(() => fetch(name[Web.Length..]), pane.Life);
    }

    /// <summary>Cuts a picture and puts the result in its place, as a picture of its own. What was cut away is not in the draft's text any more.</summary>
    async Task CropAsync(Session now, Message m)
    {
        string? id = null;
        try
        {
            if (m.Crop is [var x, var y, var width, var height] && m.Href is { } address && address.StartsWith(now.Images, StringComparison.Ordinal) && ImagePasted is { } store
                && await PictureAsync(now, address) is { } whole)
                id = await store(await Task.Run(() => PictureCut.Of(whole.Bytes, whole.Type, x, y, width, height)));
        }
        catch (Exception) when (!pane.Disposed) { } // the picture stays as it was
        if (ReferenceEquals(session, now) && !pane.Disposed) await pane.ScriptAsync($"correspo.cropped({m.Ticket},{Pane.Literal(id)})");
    }

    CoreWebView2WebResourceResponse Resource(string name, string type, string policy, string mark = "", string text = "")
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (source == null) return pane.Answer(404);
        var bytes = new byte[source.Length];
        source.ReadExactly(bytes);
        if (mark.Length > 0) bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(mark, text, StringComparison.Ordinal));
        return pane.Answer(200, bytes, $"Content-Type: {type}; charset=utf-8\n{Headers}{(policy == "" ? "" : "\n" + policy)}");
    }

    /* Messages from the page */

    sealed record Message(string Type, string Token, EditorState? State = null, string? Html = null, string? Text = null, int Ticket = 0, string? Href = null,
        string? Via = null, string? Name = null, string? ContentType = null, string? Data = null, int Width = 0, int Height = 0, double[]? Crop = null, string? Words = null, int Taken = 0);

    void Receive(CoreWebView2WebMessageReceivedEventArgs e)
    {
        Message? m;
        try { m = JsonSerializer.Deserialize<Message>(e.WebMessageAsJson, json); }
        catch (JsonException) { return; }
        if (m == null || session is not { } now || m.Token != now.Token) return;
        switch (m.Type)
        {
            case "state" when m.State != null: State = m.State; StateChanged?.Invoke(m.State); break;
            case "changed": Heard(now, m.Ticket); break;
            case "leave": pane.Raise(new SurfaceKeyEventArgs(Key.Tab, ModifierKeys.Shift)); break;
            case "link" when Pane.Link(m.Href) is { } link: Later(() => LinkActivated?.Invoke(link)); break;
            case "paste": Paste(() => PasteHtmlAsync(now, m.Html ?? "", m.Text ?? "", m.Ticket)); break;
            case "pasteText": Paste(() => PasteClipboardAsync(now, textOnly: true)); break;
            case "files":
                var paths = e.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                if (paths.Length > 0) Later(() => FilesDropped?.Invoke(paths));
                break;
            case "people" when People is { } find: Run(() => PeopleAsync(now, find, m)); break;
            case "sealed": Sealed?.Invoke(); break;
            case "word" when m.Text is { Length: > 1 } asked: Run(() => CorrectAsync(now, asked, m.Ticket)); break;
            case "learn" when m.Text is { Length: > 0 } taught: Run(async () => { if (!await LearnWordAsync(taught)) WordRefused?.Invoke(taught); }); break;
            case "mentioned" when m.Href is { Length: > 0 } address: PersonMentioned?.Invoke(new(m.Name ?? "", address)); break;
            case "suggest" when Suggest is { } ask: Run(() => SuggestAsync(now, ask, m)); break;
            case "ghost": suggesting = true; break;
            case "gone": suggesting = false; if (m.Words is { Length: > 0 } words) Suggested?.Invoke(m.Text ?? "", words, m.Taken); break;
            case "crop": Paste(() => CropAsync(now, m)); break;
            case "coming": reading += m.Taken; break;
            case "file": if (m.Data != null) Paste(() => TakeFileAsync(now, m)); else Later(() => FileLost?.Invoke(m.Name ?? "")); reading = Math.Max(0, reading - 1); break;
        }
    }

    /// <summary>The application may open a dialog, which must not happen while the browser waits for its callback to return.</summary>
    void Later(Action action) => Dispatcher.BeginInvoke(() => { if (!pane.Disposed) action(); });

    /// <summary>Work started by a message has no caller to report to. The page or the draft may be gone by the time it finishes, which is fine.</summary>
    static async void Run(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ObjectDisposedException or IOException or UnauthorizedAccessException
            or ExternalException or NotSupportedException or ArgumentException or OverflowException) { }
    }

    async Task SuggestAsync(Session now, Func<string, Task<string?>> ask, Message m)
    {
        if (await ask(m.Text ?? "") is { Length: > 0 } words && ReferenceEquals(session, now) && !pane.Disposed) await pane.ScriptAsync($"correspo.suggest({m.Ticket},{Pane.Literal(words)})");
    }

    async Task PeopleAsync(Session now, Func<string, Task<IReadOnlyList<Mentioned>>> find, Message m)
    {
        var people = await find(m.Text ?? "");
        if (ReferenceEquals(session, now) && !pane.Disposed) await pane.ScriptAsync($"correspo.people({m.Ticket},{Pane.Literal(people.Select(p => new { name = p.Name, address = p.Address }))})");
    }

    /// <summary>A word was clicked. When it is wrong, what it could be appears under it.</summary>
    async Task CorrectAsync(Session now, string word, int ticket)
    {
        if (!await Speller.WrongAsync(word)) return;
        var found = await Speller.ForAsync(word);
        if (ReferenceEquals(session, now) && !pane.Disposed) await pane.ScriptAsync($"correspo.words({ticket},{Pane.Literal(found)})");
    }
    /// <summary>A company signature in the text was clicked. It is one piece until it is clicked twice.</summary>
    public event Action? Sealed;
    /// <summary>Windows could not add a word to its dictionary.</summary>
    public event Action<string>? WordRefused;

    int pasting, reading;
    /// <summary>True while something pasted or dropped is still being prepared, so it isn't part of <see cref="HtmlAsync"/> yet.</summary>
    public bool Pasting => pasting + reading > 0;
    /// <summary>A file without a path of its own, such as a copied picture, couldn't be read. Its name, or nothing.</summary>
    public event Action<string>? FileLost;
    void Paste(Func<Task> work) => Run(async () => { pasting++; try { await work(); } finally { pasting--; } });

    async Task TakeFileAsync(Session now, Message m)
    {
        var bytes = await Task.Run(() => Convert.FromBase64String(m.Data!));
        if (m.Via == "paste" && m.ContentType?.StartsWith("image/", StringComparison.Ordinal) == true)
        {
            await InsertImageAsync(now, new DroppedImage(m.Name is { Length: > 0 } n ? n : "image.png", m.ContentType, bytes), m.Width, m.Height);
            return;
        }
        // A file dragged out of another program has no path. It gets one of its own until this editor closes.
        dropped ??= Path.Combine(host.DataFolder, "Dropped", Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(dropped, Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, SafeName(m.Name));
        await Task.Run(async () => { Directory.CreateDirectory(folder); await File.WriteAllBytesAsync(path, bytes); });
        if (ReferenceEquals(session, now)) FilesDropped?.Invoke([path]);
    }

    static string SafeName(string? name)
    {
        var safe = string.Concat((name ?? "").Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        if (safe.Length > 120) safe = safe[..80] + safe[^40..];
        return safe.Length == 0 ? "File" : safe;
    }

    async Task InsertImageAsync(Session now, DroppedImage image, int width, int height)
    {
        if (ImagePasted is not { } store) return;
        string? id;
        try { id = await store(image); }
        catch (Exception) { return; } // the application reports its own trouble; the draft just has no picture
        if (ReferenceEquals(session, now) && !string.IsNullOrEmpty(id)) await pane.ScriptAsync($"correspo.insertImage({Pane.Literal(id)},{width},{height})");
    }

    async Task PasteHtmlAsync(Session now, string html, string text, int ticket, string? way = null)
    {
        string? clean = null;
        try
        {
            var portable = await ImportImagesAsync(now, html);
            if (way != null && CleanPasteAs is { } special) clean = await Task.Run(() => special(portable, way));
            else if (CleanPaste is { } cleaner) clean = await Task.Run(() => cleaner(portable));
        }
        catch (Exception) { } // whatever the cleaner stumbled over, the words still arrive
        if (!ReferenceEquals(session, now) || pane.Disposed) return;
        await pane.ScriptAsync(clean != null ? $"correspo.insertHtml({Pane.Literal(clean)},{ticket})" : $"correspo.insertText({Pane.Literal(text)},{ticket})");
    }

    /// <summary>A picture copied from a message or another draft arrives as that page's private address. The draft needs its own copy.</summary>
    async Task<string> ImportImagesAsync(Session now, string html)
    {
        html = await ImportOfficeAsync(html); Dictionary<string, string> local = [];
        foreach (var address in PrivateImage().Matches(html).DistinctBy(m => m.Value))
        {
            var id = Uri.UnescapeDataString(address.Groups[3].Value);
            if (address.Groups[2].Value == "cid" && id.StartsWith(Web, StringComparison.Ordinal)) { local[address.Value] = id[Web.Length..]; continue; }
            if (address.Groups[1].Value == now.Token) { local[address.Value] = "cid:" + id; continue; }
            if (host.Shared(address.Groups[1].Value) is not { } source || ImagePasted is not { } store) continue;
            try
            {
                if (await Task.Run(() => source(address.Groups[2].Value == "cid" ? Uri.UnescapeDataString(id) : id, pane.Life)) is not { } part) continue;
                var own = await store(new DroppedImage("image." + (part.Type.Split('/', '+', ';').ElementAtOrDefault(1) ?? "png"), part.Type, part.Bytes));
                if (!string.IsNullOrEmpty(own)) local[address.Value] = "cid:" + own;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // that one picture is lost, not the paste
        }
        return local.Count == 0 ? html : PrivateImage().Replace(html, m => local.TryGetValue(m.Value, out var own) ? System.Net.WebUtility.HtmlEncode(own) : m.Value);
    }

    /// <summary>Word, Outlook and OneNote put the pictures of a copied text into a folder of their own and only name them.</summary>
    async Task<string> ImportOfficeAsync(string html)
    {
        if (ImagePasted is not { } store || !html.Contains("file:///", StringComparison.OrdinalIgnoreCase)) return html;
        Dictionary<string, string> own = [];
        foreach (var address in OfficePicture().Matches(html).Select(m => m.Groups[2].Value).Distinct())
        {
            if (OfficeFile(address) is not { } file) continue;
            try { if (await store(new DroppedImage(Path.GetFileName(file), pictures[Path.GetExtension(file)], await Task.Run(() => File.ReadAllBytesAsync(file)))) is { Length: > 0 } id) own[address] = "cid:" + id; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // that one picture is lost, not the paste
        }
        return own.Count == 0 ? html : OfficePicture().Replace(html, m => own.TryGetValue(m.Groups[2].Value, out var id) ? m.Groups[1].Value + id : m.Value);
    }
    static readonly Dictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase) { [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif" };
    /// <summary>Only what Office itself put there for this copy. A web page could name any file of this PC in a text it has you copy, and none of those is read.</summary>
    static string? OfficeFile(string address)
    {
        if (!Uri.TryCreate(System.Net.WebUtility.HtmlDecode(address), UriKind.Absolute, out var u) || !u.IsFile || u.IsUnc) return null;
        string path; try { path = Path.GetFullPath(u.LocalPath); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        var places = new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp") }.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar + "msohtmlclip");
        return places.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && pictures.ContainsKey(Path.GetExtension(path)) && File.Exists(path) ? path : null;
    }
    [GeneratedRegex("""(<img\b[^>]*?\ssrc\s*=\s*["']?)(file:///[^"'>\s]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OfficePicture();

    /// <summary>What the clipboard holds, in the forms a draft can take.</summary>
    internal sealed record Pasted(string Html = "", string Text = "", string[]? Paths = null, BitmapSource? Picture = null);

    /// <summary>Stands in for the clipboard while Correspo is checked, because that one belongs to the person at the PC. Null in every other case.</summary>
    internal static Pasted? Copied;
    /// <summary>The Paste commands. A page may not read the clipboard, so the host does.</summary>
    Task PasteClipboardAsync(Session now, bool textOnly, string? way = null)
    {
        string html = "", text = "";
        string[] paths = [];
        BitmapSource? picture = null;
        if (Copied is { } held) return PasteAsync(now, held, textOnly, way);
        try
        {
            if (Clipboard.ContainsText()) text = Clipboard.GetText();
            if (!textOnly)
            {
                if (Clipboard.ContainsText(TextDataFormat.Html)) html = Fragment(Clipboard.GetText(TextDataFormat.Html));
                if (html == "" && Clipboard.ContainsFileDropList()) paths = [.. Clipboard.GetFileDropList().Cast<string>()];
                if (html == "" && paths.Length == 0 && text == "" && Clipboard.ContainsImage()) picture = Clipboard.GetImage();
            }
        }
        catch (ExternalException) { return Task.CompletedTask; } // another program is holding the clipboard
        return PasteAsync(now, new Pasted(html, text, paths, picture), textOnly, way);
    }

    /// <summary>Puts copied content into the open draft. As plain text only its words arrive, one paragraph for each line, in the look of the text they land in.</summary>
    internal Task PasteAsync(Pasted clip, bool textOnly, string? way = null) => PasteAsync(Open(), clip, textOnly, way);
    async Task PasteAsync(Session now, Pasted clip, bool textOnly, string? way)
    {
        string html = textOnly ? "" : clip.Html, text = clip.Text;
        string[] paths = textOnly || html != "" ? [] : clip.Paths ?? [];
        var picture = textOnly || html != "" || paths.Length > 0 || text != "" ? null : clip.Picture;
        if (paths.Length > 0) { FilesDropped?.Invoke(paths); return; }
        if (picture != null)
        {
            var still = picture is { CanFreeze: true } ? (BitmapSource)picture.GetAsFrozen() : picture;
            var png = await Task.Run(() =>
            {
                var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(still) } };
                using var stream = new MemoryStream();
                encoder.Save(stream);
                return stream.ToArray();
            });
            await InsertImageAsync(now, new DroppedImage("image.png", "image/png", png), still.PixelWidth, still.PixelHeight);
            return;
        }
        if (html == "" && text == "") return;
        int ticket = int.Parse(await pane.ScriptAsync("correspo.hold()"), CultureInfo.InvariantCulture);
        if (html != "") await PasteHtmlAsync(now, html, text, ticket, way);
        else await pane.ScriptAsync($"correspo.insertText({Pane.Literal(text)},{ticket})");
    }

    /// <summary>The document inside clipboard HTML. Its offsets count UTF-8 bytes, so Arabic text is cut wrongly if they are used on characters.</summary>
    internal static string Fragment(string clipboard)
    {
        var bytes = Encoding.UTF8.GetBytes(clipboard);
        int At(string key) => Regex.Match(clipboard.Length > 1024 ? clipboard[..1024] : clipboard, key + @":\s*(-?\d{1,10})") is { Success: true } m
            && int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out int v) ? v : -1;
        foreach (var (from, to) in new[] { (At("StartHTML"), At("EndHTML")), (At("StartFragment"), At("EndFragment")) })
            if (from >= 0 && to > from && from < bytes.Length) return Encoding.UTF8.GetString(bytes, from, Math.Min(to, bytes.Length) - from);
        return clipboard.IndexOf('<') is >= 0 and var tag ? clipboard[tag..] : "";
    }

    /* Commands */

    /// <summary>The body fragment, with inline images as cid: references. Throws rather than return an empty body when there is no document to read.</summary>
    public async Task<string> HtmlAsync()
    {
        var now = Open();
        var html = JsonSerializer.Deserialize<string>(await pane.ScriptAsync("correspo.html()")) ?? throw new InvalidOperationException("The editor returned no document.");
        Current(now);
        return now.Html = html;
    }

    /// <summary>The page reports typing a moment after it happens. Whoever saves asks here first, so the last words before a click are known as a change as well.</summary>
    public async Task CatchUpAsync()
    {
        if (!Ready || pane.Disposed || session is not { } now) return;
        int edits;
        // A page that hangs may not keep a window open for ever. The page ended or doesn't answer, and whoever saves hears of that when they ask for the text.
        try { edits = JsonSerializer.Deserialize<int>(await pane.ScriptAsync("correspo.edits()").LetGo().WaitAsync(Answers)); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException) { return; }
        if (ReferenceEquals(session, now)) Heard(now, edits);
    }
    static readonly TimeSpan Answers = TimeSpan.FromSeconds(2);
    void Heard(Session now, int edits) { if (edits <= now.Edits) return; now.Edits = edits; Changed?.Invoke(); }

    Session Open() => Ready && !pane.Disposed && session is { } now ? now : throw new InvalidOperationException("The editor has no document yet.");

    /// <summary>
    /// Values: Font takes a CSS family list, Size points, Color and Highlight a CSS colour (an empty Highlight removes it), Link an address,
    /// InsertTable "rows x columns" such as "3x4". Other commands ignore the value.
    /// </summary>
    public async Task ExecAsync(EditorCommand command, string? value = null)
    {
        var now = Open();
        switch (command)
        {
            case EditorCommand.Paste or EditorCommand.PasteText: await PasteClipboardAsync(now, command == EditorCommand.PasteText, value); break;
            // Only a user gesture may write the clipboard, and a toolbar click in the application isn't one the page can see.
            case EditorCommand.Cut or EditorCommand.Copy:
                await pane.Core!.CallDevToolsProtocolMethodAsync("Runtime.evaluate", Pane.Literal(new { expression = $"correspo.exec({Verb(command)})", userGesture = true })).LetGo().WaitAsync(pane.Life);
                break;
            default: await pane.ScriptAsync($"correspo.exec({Verb(command)},{Pane.Literal(value)})"); break;
        }
    }
    static string Verb(EditorCommand command) => Pane.Literal(JsonNamingPolicy.CamelCase.ConvertName(command.ToString()));

    /// <summary>Inserts trusted HTML at the caret as one undo step. Clipboard content goes through <see cref="CleanPaste"/> instead.</summary>
    public Task InsertHtmlAsync(string html) { Open(); return pane.ScriptAsync($"correspo.insertHtml({Pane.Literal(html)})"); }

    /// <summary>
    /// Swaps the signature, which is kept in an element with the class correspo-signature and its id in data-signature. Without one, the new signature goes above the quoted
    /// original, or at the end. Empty HTML removes it.
    /// </summary>
    /// <param name="above">A line of text that belongs right above this signature, or nothing.</param>
    /// <param name="usual">The line as it is put in everywhere. While it still reads so, it goes with the signature. Once its writer has changed it, it stays.</param>
    public Task ReplaceSignatureAsync(string signatureId, string html, string above = "", string usual = "")
    {
        Open();
        return pane.ScriptAsync($"correspo.replaceSignature({Pane.Literal(signatureId)},{Pane.Literal(html)},{Pane.Literal(above)},{Pane.Literal(usual)})");
    }

    /// <summary>Whether what is typed now goes into this text.</summary>
    public bool HasKeyboard => pane.HasKeyboard;
    /// <summary>Whether a key was pressed in a text. Every window hears of it before the text does, and has to leave it alone: the text passes on what it has no use for as <see cref="SurfaceKey"/>.</summary>
    public static bool Wrote(KeyEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is Visual; at = VisualTreeHelper.GetParent(at)) if (at is MailEditorView) return true;
        return false;
    }

    /// <summary>Gives the editor the keyboard, at the very start or wherever the caret last was.</summary>
    public async Task FocusAsync(bool atStart)
    {
        Open();
        pane.View.Focus();
        await pane.ScriptAsync($"correspo.focus({(atStart ? "true" : "false")})");
    }

    public Task CaptureAsync(Stream png) => pane.CaptureAsync(png);

    /// <summary>The page crashed. Everything up to the last <see cref="HtmlAsync"/> comes back; <see cref="Ready"/> is false until it has.</summary>
    void Recover()
    {
        page = null; reading = 0;
        Ready = false;
        if (session is not { } lost) return;
        Ended?.Invoke();
        var again = returning = OpenAsync(new Session(lost.Document, lost.Image) { Html = lost.Html, Paper = lost.Paper });
        Run(async () =>
        {
            bool back = false;
            try { await again; back = true; }
            // It ended once more, or another text was opened meanwhile. Whoever did that says how it went.
            catch (Exception) when (pane.Disposed || !ReferenceEquals(returning, again)) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ExternalException) { }
            Returned?.Invoke(back);
        });
    }
    Task? returning;
    /// <summary>The page is gone. What was typed since the last <see cref="HtmlAsync"/> is gone with it.</summary>
    public event Action? Ended;
    /// <summary>The page is there again with the text of the last <see cref="HtmlAsync"/>, or it couldn't be opened.</summary>
    public event Action<bool>? Returned;
    /// <summary>Another try after <see cref="Returned"/> said that it couldn't be opened.</summary>
    public void Reopen() { if (!Ready && !pane.Disposed) Recover(); }
    /// <summary>Waits for a page that ended, and tries once more when it couldn't be opened. False when there still is none.</summary>
    public async Task<bool> BackAsync()
    {
        if (!Ready && returning is { IsCompleted: true }) Reopen();
        if (!Ready && returning is { } again) try { await again; } catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ExternalException) { }
        return Ready;
    }
    /// <summary>What a writer is told when the page came back without the last words.</summary>
    public const string Torn = "The page you write on had to be opened again. Please look at your last sentence, some words may be missing.", Stuck = "The page you write on had to be closed and could not be opened again. Try once more in a moment.";

    public void Dispose()
    {
        if (pane.Disposed) return;
        Ready = false;
        if (session is { } now) host.Unshare(now.Token);
        session = null;
        pane.Dispose();
        if (dropped == null) return;
        try { Directory.Delete(dropped, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still open elsewhere; the folder holds only copies
    }
}
