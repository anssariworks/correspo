using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>
/// The message being written: one header in the colour of the page, with Send beside every line from the sender to the subject, and under them the tools in two
/// rows with Attach, Link, Signature and More to the right. Every tool is proved on the message its recipient receives.
/// </summary>
sealed class ComposerChecks : ComposerSteps, IChecks
{
    public string Area => "Composer";
    public int Minimum => 63 - skipped;
    public int Order => 21;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "composer", prefs: p => { p.Theme = "Light"; p.AccountsHidden = true; }); await w.IndexedAsync();
        await ToolsAsync(suite, w);
    }
}
/// <summary>The same composer in windows of every size, with large text, and under a reviewer's hands.</summary>
sealed class ComposerRoomChecks : ComposerSteps, IChecks
{
    public string Area => "Composer in every size";
    public int Minimum => 23 + Low - skipped;
    public int Order => 21;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "composer-room", prefs: p => p.Theme = "Light"); await w.IndexedAsync();
        await SizesAsync(suite, w);
    }
}
/// <summary>The composer under a reviewer's hands.</summary>
sealed class ComposerReviewChecks : ComposerSteps, IChecks
{
    public string Area => "Composer under review";
    public int Minimum => Review + 1 - skipped;
    public int Order => 21;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "composer-review", prefs: p => p.Theme = "Light"); await w.IndexedAsync();
        await ReviewAsync(suite, w);
    }
}
abstract class ComposerSteps
{
    protected int skipped; // checks this run reported as untested instead

    /// <summary>Every tool of the band, and where More offers it when the band has no room.</summary>
    /// <summary>What the text has at the least in the smallest window there is, with Bcc and a file in sight as well.</summary>
    const double ThreeLines = 76;
    static readonly (string Id, string Offer)[] tools =
    [
        ("Format.Font", "Text/Font"), ("Format.Size", "Text/Size"), ("Format.ChangeCase", "Text/Change case"), ("Format.ClearFormatting", "Text/Clear formatting"),
        ("Format.Bullets", "Paragraph/Bullets"), ("Format.Numbering", "Paragraph/Numbering"), ("Format.Outdent", "Paragraph/Decrease indent"), ("Format.Indent", "Paragraph/Increase indent"), ("Format.Styles", "Paragraph/Styles"), ("Format.Quote", "Paragraph/Quote"),
        ("Format.Undo", "Clipboard/Undo"), ("Format.Redo", "Clipboard/Redo"),
        ("Format.Bold", "Text/Bold"), ("Format.Italic", "Text/Italic"), ("Format.Underline", "Text/Underline"), ("Format.Strike", "Text/Strikethrough"), ("Format.HighlightPen", "Text/Highlight"), ("Format.Highlight", "Text/Highlight"),
        ("Format.ColorPen", "Text/Text colour"), ("Format.Color", "Text/Text colour"), ("Format.Subscript", "Text/Subscript"), ("Format.Superscript", "Text/Superscript"),
        ("Format.Alignment", "Paragraph/Alignment"), ("Format.LineSpacing", "Paragraph/Line spacing"), ("Format.Direction", "Paragraph/Text direction"),
        ("Format.Paste", "Clipboard/Paste"), ("Format.PasteMenu", "Clipboard/Paste"), ("Format.Cut", "Clipboard/Cut"), ("Format.Copy", "Clipboard/Copy"), ("Format.Painter", "Clipboard/Format painter"),
        ("Compose.Attach", "Attach files…"), ("Format.Link", "Link…"), ("Format.Picture", "Picture…"), ("Compose.Signature", "Signature…")
    ];

    static Rect At(FrameworkElement e, FrameworkElement within) => e.TransformToAncestor(within).TransformBounds(new(0, 0, e.ActualWidth, e.ActualHeight));
    static Button B(DependencyObject root, string id) => World.ById<Button>(root, id);
    static string Who(RecipientBox box) => string.Join(",", box.People.Select(p => p.Address).Order());
    /// <summary>The page tells of its state a moment after the click. What never comes true fails the check that follows.</summary>
    static async Task ReportedAsync(Func<bool> told) { for (int i = 0; i < 150 && !told(); i++) await Task.Delay(20); }
    static bool On(ComposeView v, string id) => AutomationProperties.GetItemStatus(B(v, id)) == "On";
    /// <summary>HTML without the spaces a serialiser may or may not write, so a style can be looked for.</summary>
    static string Squash(string? html) => Regex.Replace(html ?? "", "\\s+", "").ToLowerInvariant().Replace(";\"", "\"");
    static IEnumerable<ContextMenu> Menus() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).Where(m => m.IsOpen);
    static IEnumerable<FrameworkElement> Popups() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().Where(r => r.IsVisible && r is not Window);
    static async Task Send(World w, MainWindow main, ComposeView view)
    {
        var id = view.Id; World.Click(view.SendButton);
        await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the draft to leave", 20);
        await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.All(p => p.Draft != id), "the outbox", 20);
    }
    /// <summary>Selects the first paragraph, the one these checks write. A signature below it is left alone.</summary>
    static async Task Line(ComposeView v) { await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const p=document.querySelector('[contenteditable]').firstElementChild;getSelection().selectAllChildren(p)})()"); await World.SettleAsync(160); }
    static async Task<string> FirstAsync(ComposeView v) => Squash(await v.Editor.ScriptAsync("document.querySelector('[contenteditable]').firstElementChild.outerHTML"));
    static async Task Tool(ComposeView v, params string[] ids) { foreach (var id in ids) { World.Click(B(v, id)); await World.SettleAsync(140); } }
    /// <summary>A key pressed in the text itself, through the browser's own input.</summary>
    static async Task KeyAsync(MailEditorView editor, int code, int modifiers)
    {
        var core = editor.CoreWebView2!;
        await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
        foreach (var type in new[] { "rawKeyDown", "keyUp" }) await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type, modifiers, windowsVirtualKeyCode = code, key = ((char)code).ToString().ToLowerInvariant() }));
        await World.SettleAsync(140);
    }
    /// <summary>Types text one key at a time, as a keyboard does, so the editor works out its direction.</summary>
    static async Task KeysAsync(MailEditorView editor, string text)
    {
        var core = editor.CoreWebView2!; await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
        var relaxed = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var rune in text.EnumerateRunes()) { string c = rune.ToString(); await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = c, text = c, unmodifiedText = c }, relaxed)); await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = c }, relaxed)); }
        await World.SettleAsync(120);
    }
    /// <summary>Opens the address book for a line, as Ctrl+Shift+B does from that line.</summary>
    static void Pick(ComposeView v, RecipientBox box) => v.Choose(box, ReferenceEquals(box, v.To) ? "To" : ReferenceEquals(box, v.Cc) ? "Cc" : "Bcc");
    static TextBlock Word(ComposeView v, string text) => World.All<TextBlock>(World.ById<Border>(v, "Compose.Header")).First(x => x.Text == text && x.IsVisible && UI.Ancestor<Button>(x) == null);
    /// <summary>Visible buttons of the composer that reach outside it.</summary>
    static List<string> Cut(ComposeView v) => World.All<System.Windows.Controls.Primitives.ButtonBase>(v).Where(b => b.IsVisible && UI.Ancestor<System.Windows.Controls.Primitives.ScrollBar>(b) == null).Where(b => At(b, v) is var at && (b.ActualWidth < 4 || at.Left < -1 || at.Right > v.ActualWidth + 1 || at.Top < -1 || at.Bottom > v.ActualHeight + 1)).Select(AutomationProperties.GetName).ToList();
    /// <summary>Where the drawn part of a sign lies in its box.</summary>
    static Rect Ink(TextBlock t) => World.Ink(t);
    /// <summary>
    /// What is out of line in the tools of the text. In a row every sign and every arrow stands on one line, in the middle of its place. In a column whatever two rows have there begins on one line. The owner saw it by eye, so this measures what is drawn and not what was asked for.
    /// </summary>
    static List<string> Askew(ComposeView v)
    {
        var band = World.ById<Border>(v, "Compose.Tools"); var wrong = new List<string>(); double tool = (double)band.FindResource("IconButtonSize"), edge = band.Padding.Left;
        FrameworkElement? E(string id) => World.ById<FrameworkElement>(v, id) is { IsVisible: true } e ? e : null;
        var buttons = World.All<Button>(band).Where(b => b.IsVisible && AutomationProperties.GetAutomationId(b) is var id && id.StartsWith("Format.") && id is not ("Format.Link" or "Format.Picture")).ToList();
        double Middle(FrameworkElement e) => At(e, v) is var r ? (r.Top + r.Bottom) / 2 : 0;
        foreach (var row in buttons.GroupBy(b => Math.Round(Middle(b) / 16)))
        {
            var middles = row.Select(Middle).ToList(); if (middles.Max() - middles.Min() > 0.6) wrong.Add($"a row stands at {middles.Min():0.#} to {middles.Max():0.#}");
            foreach (var b in row)
            {
                string id = AutomationProperties.GetAutomationId(b)[7..]; var at = At(b, v); double rest = Math.Abs(at.Width - 16) < 0.6 ? 0 : Math.Abs(at.Width - tool) < 0.6 ? tool : Math.Abs(at.Width - tool - 16) < 0.6 ? tool + 16 : -1;
                if (rest < 0) { wrong.Add($"{id} is {at.Width:0.#} wide"); continue; }
                foreach (var sign in World.All<FrameworkElement>(b).Where(e => e.IsVisible && e is TextBlock or Viewbox && UI.Ancestor<Viewbox>(e) == null))
                {
                    if (sign is TextBlock { Text: var text } && text.Length == 1 && char.IsDigit(text[0]) || id == "Styles" && sign is not TextBlock { Text: Icons.ChevronDown }) continue; // Parts of a sign of several pieces.
                    var s = At(sign, v); bool arrow = sign is TextBlock { Text: Icons.ChevronDown }; double middle = arrow ? at.Right - 8 : at.Left + tool / 2, off = (s.Left + s.Right) / 2 - middle, high = (s.Top + s.Bottom) / 2 - (at.Top + at.Bottom) / 2;
                    // The marks of Quote hang high in their box and are drawn lower for it. What counts is where the marks are.
                    if (sign is TextBlock { Text: Icons.Quote } marks) high = Ink(marks) is var ink ? sign.TranslatePoint(new(0, (ink.Top + ink.Bottom) / 2), v).Y - (at.Top + at.Bottom) / 2 : 0;
                    if (Math.Abs(off) > (id is "Subscript" or "Superscript" ? 5 : 1)) wrong.Add($"{id}{(arrow ? "'s arrow" : "")} is {off:0.#} beside its place"); if (Math.Abs(high) > 1) wrong.Add($"{id}{(arrow ? "'s arrow" : "")} is {high:0.#} from the line of its row");
                }
            }
        }
        // The two pens are a pair: the A and the tip of the highlighter begin and end on the same lines.
        if (E("Format.HighlightPen") is { } marker && E("Format.ColorPen") is { } pen && World.All<System.Windows.Shapes.Path>(marker).FirstOrDefault() is { } tip && World.All<TextBlock>(pen).FirstOrDefault(t => t.Text == "A") is { } letter)
        {
            var left = letter.TransformToAncestor(v).TransformBounds(Ink(letter)); var right = tip.TransformToAncestor(v).TransformBounds(tip.Data.GetRenderBounds(new Pen(Brushes.Black, tip.StrokeThickness)));
            if (Math.Abs(left.Top - right.Top) > 1 || Math.Abs(left.Bottom - right.Bottom) > 1 || Math.Abs(left.Width - right.Width) > 1.5) wrong.Add($"the highlighter {right} is no pair with the A {left}");
        }
        void Same(string one, string other) { if (E(one) is { } a && E(other) is { } b && Math.Abs(At(a, v).Left - At(b, v).Left) > 0.6) wrong.Add($"{one[7..]} begins at {At(a, v).Left:0.#} and {other[7..]} at {At(b, v).Left:0.#}"); }
        if (v.Standing == ToolBand.Shape.Low) return wrong;
        if (E("Format.Font") is { } first && Math.Abs(At(first, v).Left - edge) > 0.6) wrong.Add($"the first row begins at {At(first, v).Left:0.#}"); Same("Format.Font", "Format.Bold");
        if (E("Format.ChangeCase") != null) Same("Format.ChangeCase", "Format.HighlightPen"); Same("Format.Size", "Format.Subscript"); Same("Format.Bullets", E("Format.Alignment") is { } a && E("Format.Bullets") is { } l && Middle(a) - Middle(l) > 1 ? "Format.Alignment" : "Format.Bullets");
        if (E("Format.Paste") != null && E("Format.Styles") != null) foreach (var (one, other) in new[] { ("Clear", "ColorPen"), ("Styles", "Paste"), ("Quote", "Cut"), ("Undo", "Copy"), ("Redo", "Painter") }) Same("Format." + (one == "Clear" ? "ClearFormatting" : one), "Format." + other);
        return wrong;
    }
    /// <summary>Tools that are neither in the band nor offered by More, and tools that are in both.</summary>
    static async Task<(List<string> Missing, List<string> Twice, int Shed)> ReachAsync(ComposeView v)
    {
        var band = World.ById<Border>(v, "Compose.Tools"); await World.SettleAsync(60);
        // A tool with nothing to do at the moment, such as Undo in a new draft, is offered in grey and counts as offered.
        static string Name(MenuItem i) => i.Header?.ToString() ?? ""; var top = v.MoreMenu().OfType<MenuItem>().ToList(); var offered = new HashSet<string>(top.Select(Name));
        foreach (var kind in top.Where(i => Name(i) is "Text" or "Paragraph" or "Clipboard")) foreach (var item in kind.Items.OfType<MenuItem>()) offered.Add(Name(kind) + "/" + Name(item));
        List<string> missing = [], twice = []; int shed = 0;
        foreach (var (id, offer) in tools)
        {
            var e = World.ById<FrameworkElement>(v, id); bool shown = e.IsVisible && e.ActualWidth >= 16 && At(e, band) is var at && at.Left >= -1 && at.Right <= band.ActualWidth + 1 && at.Top >= -1 && at.Bottom <= band.ActualHeight + 1;
            if (!shown) shed++;
            if (!shown && !offered.Contains(offer)) missing.Add(id); else if (shown && offered.Contains(offer)) twice.Add(id);
        }
        return (missing, twice, shed);
    }
    /// <summary>The window with a menu open, as the screen would show the two together.</summary>
    static async Task MenuShotAsync(FrameWindow window, Button from, string file)
    {
        World.Click(from); await World.UntilAsync(() => Menus().Any(m => m.PlacementTarget == from), "the menu"); var menu = Menus().First(m => m.PlacementTarget == from); await World.SettleAsync(200);
        string under = file + ".window.png"; await World.ShotAsync(window, under);
        var back = new BitmapImage(); back.BeginInit(); back.CacheOption = BitmapCacheOption.OnLoad; back.UriSource = new Uri(under); back.EndInit();
        const double scale = 1.5; var content = (FrameworkElement)window.Content; var below = from.TransformToAncestor(content).Transform(new Point(0, from.ActualHeight + 2));
        var picture = new RenderTargetBitmap((int)(menu.ActualWidth * scale), (int)(menu.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); picture.Render(menu);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(back, new Rect(0, 0, back.PixelWidth, back.PixelHeight));
            double x = Math.Max(0, Math.Min(below.X * scale, back.PixelWidth - picture.PixelWidth - 12)), y = Math.Max(0, Math.Min(below.Y * scale, back.PixelHeight - picture.PixelHeight - 12));
            dc.DrawImage(picture, new Rect(x, y, picture.PixelWidth, picture.PixelHeight));
        }
        var all = new RenderTargetBitmap(back.PixelWidth, back.PixelHeight, 96, 96, PixelFormats.Pbgra32); all.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(all));
        await using (var stream = File.Create(file)) encoder.Save(stream);
        File.Delete(under); menu.IsOpen = false; await World.SettleAsync(80);
    }

    protected async Task ToolsAsync(Suite suite, World w)
    {
        var main = w.Main;
        try
        {
            await HeaderAsync(suite, w, main);
            await PeopleAsync(suite, w, main);
            await ToolsAsync(suite, w, main);
            await EnterAsync(suite, w, main);
            await OutlookToolsAsync(suite, w, main);
            await KeysAsync(suite, w, main);
            await DarkAsync(suite, w, main);
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while using the tools");
        }
        finally { ComposeView.Picked = null; FrameWindow.ForcedTextScale = null; }
    }
    protected async Task SizesAsync(Suite suite, World w)
    {
        var main = w.Main;
        try
        {
            await RoomAsync(suite, w, main);
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while writing with the new layout");
            await LowWindowsAsync(suite, w, main);
        }
        finally { ComposeView.Picked = null; FrameWindow.ForcedTextScale = null; }
    }
    protected async Task ReviewAsync(Suite suite, World w)
    {
        try { await BreakWritingReviewAsync(suite, w, w.Main); suite.Equal(0, World.Unhandled.Count, "no unhandled errors under a reviewer's hands"); }
        finally { ComposeView.Picked = null; FrameWindow.ForcedTextScale = null; }
    }

    // ---- The lines above the text ------------------------------------------------------------------------------------

    static async Task HeaderAsync(Suite suite, World w, MainWindow main)
    {
        var v = await main.WriteAsync("Header"); await v.SaveAsync(); await World.UntilAsync(() => v.SavedText.StartsWith("Saved", StringComparison.Ordinal), "the saved state");
        Button send = v.SendButton, link = B(v, "Compose.ShowBcc"), from = B(v, "Compose.From");
        var header = World.ById<Border>(v, "Compose.Header"); var band = World.ById<Border>(v, "Compose.Tools"); var saved = World.ById<TextBlock>(v, "Compose.Saved");
        Rect s = At(v.SendPiece, v), t = At(v.To, v), c = At(v.Cc, v), f = At(from, v), topic = At(v.SubjectBox, v), whole = At(header, v);
        double slot = t.Height; var line = UI.Ancestor<Border>(v.SubjectBox)!; var bottom = At(line, v);
        suite.Check(Math.Abs(s.Height - 3 * slot) <= 1 && Math.Abs(s.Top + s.Bottom - f.Top - bottom.Bottom) <= 2 && World.All<TextBlock>(send).Any(x => x.Text == "Send"), "Send is as tall as three lines and stands in the middle of all of them", $"Send {s.Top:0.#}-{s.Bottom:0.#}, From from {f.Top:0.#}, Subject to {bottom.Bottom:0.#}");
        suite.Check(slot is >= 40 and <= 44 && Math.Abs(c.Height - slot) <= 1 && Math.Abs(bottom.Height - slot) <= 1 && Math.Abs(c.Top - t.Bottom) <= 0.7 && Math.Abs(bottom.Top - c.Bottom) <= 0.7 && Math.Abs(t.Top - f.Top - slot) <= 1 && Math.Abs(bottom.Bottom - f.Top - 4 * slot) <= 1.5, "The four lines have one roomy height, about 42 px, with no gap between them", $"{f} {t} {c} {bottom}");
        var words = new[] { "To", "Cc", "Subject" }.Select(x => Word(v, x)).ToList(); var fromWord = World.All<TextBlock>(v).First(x => x.IsVisible && x.Text == "From");
        suite.Check(words.Select(x => At(x, v).Left).Append(At(fromWord, v).Left).Max() - words.Select(x => At(x, v).Left).Append(At(fromWord, v).Left).Min() <= 0.5 && Math.Abs(t.Left - c.Left) <= 0.5 && Math.Abs(topic.Left - t.Left) <= 1 && words.All(x => At(x, v).Right <= t.Left),
            "From, To, Cc and Subject begin at one edge, and so do the fields beside them", string.Join(" ", words.Select(x => $"{x.Text} {At(x, v).Left:0.#}")) + $" From {At(fromWord, v).Left:0.#}; fields {t.Left:0.#} {c.Left:0.#} {topic.Left:0.#}");
        suite.Check(words.All(x => UI.Ancestor<Button>(x) == null) && !World.All<Button>(header).Any(b => (b.ToolTip?.ToString() ?? "").Contains("Choose people", StringComparison.Ordinal)), "To, Cc and Subject are plain labels: nothing in the header but the fields themselves asks for people");
        suite.Check(whole.Left <= 0.5 && whole.Top <= 0.5 && Math.Abs(whole.Right - v.ActualWidth) <= 0.5 && World.All<Button>(header).Contains(send) && World.All<Border>(header).Contains(band) && band.Background == null && Math.Abs(At(v.Editor, v).Top - whole.Bottom) <= 0.5 && header.Background is SolidColorBrush shade && shade.Color == Palette.Of(v.Ground) && v.Editor.Surround == shade.Color,
            "Addresses and tools share one area across the whole width of the pane, in the colour of the page under it, with no box of its own for the tools", $"{whole} in {v.ActualWidth:0}");
        suite.Check(from.IsVisible && v.FromMenu().OfType<MenuItem>().Count() > 1, "From stands above To, because this mailbox has more than one sender to write as");
        var one = new Identity(new("Sam Haddad", Mail.Sam), true); var alone = new Account("a", "Work", one.Address, [one]);
        suite.Check(!AddressLines.Senders([alone], one) && !AddressLines.Senders([alone with { Identities = [] }], one) && AddressLines.Senders([alone with { Identities = [one, new(new("", Mail.Reports))] }], one) && AddressLines.Senders([alone, alone with { Id = "b" }], one) && AddressLines.Senders([alone], one with { SharedMailbox = Mail.Reports }),
            "and stays away where there is one sender only, unless that one is a shared mailbox");
        var ways = new[] { "Discard", "PopOut", "Close" }.Select(id => B(v, "Compose." + id)).ToList(); var places = ways.Select(b => At(b, v)).ToList();
        suite.Check(ways.All(b => b.IsVisible && b.ActualWidth >= 38 && b.ActualHeight >= 38 && b.ActualWidth == b.ActualHeight) && places.All(p => p.Top >= f.Top - 0.5 && p.Bottom <= t.Top + 0.5) && places[0].Right <= places[1].Left + 0.5 && places[1].Right <= places[2].Left + 0.5 && places[2].Right > v.ActualWidth - 2 * Metric.IconButton,
            "Discard, Open in a window and Close stand at the right end of the From line, larger than an ordinary tool", string.Join(" ", places));
        suite.Check(v.SavedText.StartsWith("Saved", StringComparison.Ordinal) && saved.IsVisible && At(saved, v).Left >= topic.Right && Math.Abs(At(saved, v).Top + At(saved, v).Bottom - topic.Top - topic.Bottom) <= 3, "with the saved state at the end of the subject's line, where nothing has to make way for it", $"{v.SavedText}, {At(saved, v)} beside {topic}");
        var inBand = World.All<Button>(band).ToList();
        suite.Check(inBand.Contains(B(v, "Compose.Signature")) && inBand.Contains(B(v, "Compose.Attach")) && !inBand.Contains(send) && At(band, v).Top >= bottom.Bottom, "The tools stand under the subject, with Attach and Signature among them");

        suite.Check(!v.Bcc.IsVisible && link.IsVisible && Math.Abs(At(link, v).Right - c.Right) <= 1 && At(link, v).Top >= c.Top - 2 && At(link, v).Bottom <= c.Bottom + 2, "Bcc waits as a link at the end of the Cc line", $"{At(link, v)} {c}");
        World.Click(link); await World.SettleAsync(150); var hidden = At(v.Bcc, v);
        suite.Check(v.Bcc.IsVisible && !link.IsVisible && Word(v, "Bcc").IsVisible && hidden.Top >= At(v.Cc, v).Bottom - 0.5 && At(v.SubjectBox, v).Top >= hidden.Bottom - 0.5 && Math.Abs(hidden.Left - t.Left) < 1 && ReferenceEquals(FocusManager.GetFocusedElement(main), v.Bcc.Input),
            "The link adds the Bcc line between Cc and Subject, and the caret goes into it", $"{hidden} focus {FocusManager.GetFocusedElement(main)} keyboard {Keyboard.FocusedElement}");
        s = At(v.SendPiece, v); suite.Check(Math.Abs(s.Height - 3 * slot) <= 1 && Math.Abs(s.Top + s.Bottom - f.Top - At(line, v).Bottom) <= 2, "Send keeps its height and goes to the middle of the five lines", $"{s}");
        // Many people: only the first row leaves room for what stands at its end, and Send stays as it is.
        var other = await main.WriteAsync("Many"); var bccLink = B(other, "Compose.ShowBcc"); other.Cc.Add(Enumerable.Range(11, 9).Select(i => new MailAddress($"Colleague Rooms {i}", $"colleague{i}@cove.example"))); await World.SettleAsync(250);
        var chips = World.All<Button>(other.Cc).Where(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "Recipient").Select(x => At(x, other)).ToList(); var end = At(bccLink, other); Rect all = At(other.Cc, other), firm = At(other.SendPiece, other);
        suite.Check(chips.Select(r => Math.Round(r.Top)).Distinct().Count() > 1 && chips.Where(r => Math.Abs(r.Top - chips[0].Top) < 2).All(r => r.Right <= end.Left + 0.5) && chips.Where(r => r.Top > chips[0].Top + 2).Max(r => r.Right) > end.Left && chips.All(r => r.Right <= all.Right + 0.5),
            "many people use the whole width from their second row on, and the first row ends before the Bcc link", $"link {end}; {string.Join(" ", chips)}");
        suite.Check(Math.Abs(firm.Height - 3 * slot) <= 1 && Math.Abs(firm.Top + firm.Bottom - At(B(other, "Compose.From"), other).Top - At(UI.Ancestor<Border>(other.SubjectBox)!, other).Bottom) <= 2, "Send doesn't grow with them and stays in the middle", $"{firm}");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "composer-many-people-light.png")); await w.Desk.DiscardAsync(other.Id); main.ShowDraft(v.Id, false); await World.SettleAsync(400);
        v.Bcc.Add([new("Leen Qasim", Mail.Leen)]); await Send(w, main, v);
        var seen = w.Received(Mail.Dana, "Header").Single().Mime;
        suite.Check(w.Received(Mail.Leen, "Header").Count == 1 && seen.Bcc.Count == 0 && !seen.ToString().Contains(Mail.Leen, StringComparison.OrdinalIgnoreCase), "Someone added on that line receives the message, and the others can't see that they did");
    }

    // ---- The address book --------------------------------------------------------------------------------------------

    async Task PeopleAsync(Suite suite, World w, MainWindow main)
    {
        var v = await main.WriteAsync("People");
        Dialog book = null!; ListBox list = null!; TextBox query = null!; TextBlock note = null!; int everyone = int.MaxValue;
        async Task Open(Action how, string line)
        {
            _ = main.Dispatcher.InvokeAsync(how);
            Dialog? Find() => main.OwnedWindows.OfType<Dialog>().FirstOrDefault(d => d.Title == "Choose people for " + line && d.IsLoaded);
            await World.UntilAsync(() => Find() != null, "the address book for " + line); book = Find()!;
            list = World.ById<ListBox>(book, "Book.List"); query = World.ById<TextBox>(book, "Book.Query"); note = World.ById<TextBlock>(book, "Book.Note");
            await World.UntilAsync(() => list.Items.Count > 0, "the people"); await World.SettleAsync(80);
        }
        async Task Close(string button) { var was = book; World.Click(B(was, "Dialog." + button)); await World.UntilAsync(() => !was.IsVisible, "the address book to close"); await World.SettleAsync(120); }
        List<ListBoxItem> Rows() => list.Items.OfType<ListBoxItem>().ToList();
        static string Of(ListBoxItem row) => ((Person)row.Tag).Address.Address;
        async Task Search(string text, string expect) { query.Text = text; await World.UntilAsync(() => Rows().Count < everyone && Rows().Any(r => Of(r) == expect), "the search for " + text); await World.SettleAsync(60); }

        await Open(() => Pick(v, v.To), "To"); everyone = Rows().Count;
        var known = w.Desk.Work.Mailbox.RecentRecipients("", 500).Select(p => p.Address).ToList();
        suite.Check(everyone > 5 && known.Count > 0 && known.All(k => Rows().Any(r => string.Equals(Of(r), k, StringComparison.OrdinalIgnoreCase))) && Rows().Select(Of).Distinct(StringComparer.OrdinalIgnoreCase).Count() == everyone,
            "The address book for To lists the people this mailbox knows, each of them once", $"{everyone} listed, {known.Count} written to before");
        var there = Rows().Single(r => Of(r) == Mail.Dana);
        suite.Check(!there.IsEnabled && AutomationProperties.GetName(there).Contains("Already in To", StringComparison.Ordinal), "Someone already on the line is shown as that, and can't be added a second time", AutomationProperties.GetName(there));
        World.Click(B(book, "Dialog.Add")); await World.SettleAsync(150);
        suite.Check(book.IsVisible && note.Text == "Tick the people to add.", "Add does nothing until somebody is ticked", note.Text);
        await Search("leen", Mail.Leen);
        suite.Check(Rows().Count < everyone, "Searching narrows the list to the people who match", $"{Rows().Count} of {everyone}");
        Rows().First(r => Of(r) == Mail.Leen).IsSelected = true; await Search("marcus", Mail.Marcus); Rows().First(r => Of(r) == Mail.Marcus).IsSelected = true;
        suite.Check(note.Text.Contains("Leen", StringComparison.Ordinal) && note.Text.Contains("Marcus", StringComparison.Ordinal), "People ticked in one search stay chosen through the next", note.Text);
        await World.ShotAsync(book, Path.Combine(suite.Evidence, "composer-people-light.png"));
        await Close("Add");
        suite.Equal($"{Mail.Dana},{Mail.Leen},{Mail.Marcus}|", $"{Who(v.To)}|{Who(v.Cc)}", "Add puts them on the line the book was opened for, and on no other");

        await Open(() => Pick(v, v.Cc), "Cc"); Rows().First(r => Of(r) == Mail.Tom).IsSelected = true; await Close("Cancel");
        suite.Equal($"{Mail.Dana},{Mail.Leen},{Mail.Marcus}|", $"{Who(v.To)}|{Who(v.Cc)}", "Cancel adds nobody, whoever was ticked");

        // By keyboard: the chord opens the book for the line the caret is in. Enter ticks, arrows walk, and walking past a name adds nobody.
        v.Cc.Focus(true); await World.SettleAsync(80);
        if (!v.Cc.IsKeyboardFocusWithin) { skipped++; suite.Untested("Ctrl+Shift+B opens the address book for the line the caret is in", "This window can't take the keyboard now, as happens while Windows is locked"); await Open(() => Pick(v, v.Cc), "Cc"); }
        else { await Open(() => v.Press(Key.B, ModifierKeys.Control | ModifierKeys.Shift), "Cc"); suite.Check(book.Title == "Choose people for Cc", "Ctrl+Shift+B opens the address book for the line the caret is in"); }
        // The book leaves a key alone while Ctrl, Shift or Alt is really held, so these wait until nobody at this PC holds one.
        var free = Rows().Where(r => r.IsEnabled).ToList(); await World.UntilAsync(() => Keyboard.Modifiers == ModifierKeys.None, "the keyboard to be free of held keys");
        World.Key(query, Key.Enter); World.Key(query, Key.Down); World.Key(query, Key.Down); World.Key(query, Key.Enter); World.Key(query, Key.Down); World.Key(query, Key.Down); await World.SettleAsync(80);
        suite.Equal($"{Of(free[0])},{Of(free[2])}", string.Join(",", Rows().Where(r => r.IsSelected).Select(Of)), "Enter ticks the name the arrow keys are on, and walking past a name ticks nothing");
        await Close("Add");
        suite.Equal(string.Join(",", new[] { Of(free[0]), Of(free[2]) }.Order()), Who(v.Cc), "and those two go to Cc");

        // What was typed on the line is not lost when the book opens.
        v.To.Input.Text = Mail.Priya; await Open(() => Pick(v, v.To), "To");
        suite.Check(Who(v.To).Contains(Mail.Priya, StringComparison.Ordinal) && !Rows().Single(r => Of(r) == Mail.Priya).IsEnabled, "An address typed on the line becomes a name before the book opens, and the book knows it is there");
        // A double click takes one person straight away.
        var quick = Rows().First(r => r.IsEnabled); string taken = Of(quick); var closing = book;
        list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent, Source = World.All<TextBlock>(quick).First() });
        await World.UntilAsync(() => !closing.IsVisible, "the address book to close"); await World.SettleAsync(120);
        suite.Check(Who(v.To).Contains(taken, StringComparison.OrdinalIgnoreCase), "A double click adds that person and closes the book", Who(v.To));

        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(200);
        await Open(() => Pick(v, v.Cc), "Cc"); var some = Rows().Where(r => r.IsEnabled).Take(2).ToList(); foreach (var r in some) r.IsSelected = true; await World.SettleAsync(80);
        await World.ShotAsync(book, Path.Combine(suite.Evidence, "composer-people-dark.png")); await Close("Cancel");
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200);
        await w.Desk.DiscardAsync(v.Id);
    }

    // ---- The tools, on the message that arrives ----------------------------------------------------------------------

    static async Task ToolsAsync(Suite suite, World w, MainWindow main)
    {
        var v = await main.WriteAsync("Tools as sent"); await Line(v);
        await v.Editor.ExecAsync(EditorCommand.Grow); await Choose(v, "Format.Alignment", "Centre"); await Tool(v, "Format.Indent", "Format.HighlightPen", "Format.ColorPen", "Format.Bold", "Format.Italic", "Format.Underline");
        World.ById<ComboBox>(v, "Format.Font").SelectedItem = "Georgia"; await World.SettleAsync(200); await Line(v);
        var now = v.Editor.State;
        suite.Equal("Georgia 14 center True True True #FFF59D #C00000", FormattableString.Invariant($"{now.Font} {now.Size} {now.Align} {now.Bold} {now.Italic} {now.Underline} {now.Highlight} {now.Color}"), "Grow, centre, the two pens, bold, italic, underline and the font list all act on the selected text");
        suite.Check(On(v, "Format.Bold") && On(v, "Format.Italic") && On(v, "Format.Underline") && !On(v, "Format.Strike") && !On(v, "Format.Bullets") && await TickedAsync(v, "Format.Alignment") == "Centre", "The buttons that are on say so and the others don't, and the list of alignments ticks the one in use", await TickedAsync(v, "Format.Alignment"));
        await Send(w, main, v); string sent = Squash(w.Received(Mail.Dana, "Tools as sent").Single().Mime.HtmlBody);
        suite.Check(sent.Contains("font-size:14pt") && sent.Contains("text-align:center") && sent.Contains("margin-left:36pt") && sent.Contains("georgia") && (sent.Contains("background-color:rgb(255,245,157)") || sent.Contains("background-color:#fff59d")) && (sent.Contains("color:rgb(192,0,0)") || sent.Contains("color:#c00000")),
            "and all of it is in the message the recipient receives: size, centring, indent, font, highlight and colour", sent);

        // Each of them undone again, which must leave nothing behind.
        v = await main.WriteAsync("Tools undone"); await Line(v);
        foreach (var c in new[] { EditorCommand.Grow, EditorCommand.Grow, EditorCommand.Shrink }) await v.Editor.ExecAsync(c);
        await Choose(v, "Format.Alignment", "Align right"); await Tool(v, "Format.Indent", "Format.Indent", "Format.Outdent", "Format.Outdent", "Format.HighlightPen", "Format.HighlightPen", "Format.ColorPen", "Format.Bold", "Format.ClearFormatting");
        await SoonAsync(() => v.Editor.State is { Size: 12, Bold: false }); now = v.Editor.State;
        suite.Equal("12 right False ", FormattableString.Invariant($"{now.Size} {now.Align} {now.Bold} {now.Highlight}"), "Shrink, align right, decrease indent, the pen a second time and Clear formatting take back what was done");
        string line = await FirstAsync(v); await Send(w, main, v); sent = Squash(w.Received(Mail.Dana, "Tools undone").Single().Mime.HtmlBody);
        suite.Check(sent.Contains(line) && line.Contains("text-align:right") && line.Contains(">bodyoftoolsundone<") && !line.Contains("margin-left") && !line.Contains("background-color") && !line.Contains("14pt") && !line.Contains("16pt") && !line.Contains("c00000") && !line.Contains("192,0,0") && !line.Contains("<b>") && !line.Contains("transparent") && !line.Contains("<span"),
            "and the recipient gets that line as plain text, aligned right: cleared formatting keeps the alignment and nothing else", line + " in " + sent);

        // Lists, direction, the link, a table and the rest of More.
        v = await main.WriteAsync("Lists and more"); Button more = B(v, "Compose.Options"), link = B(v, "Format.Link");
        double was = main.Width; main.Width = 1920; await World.SettleAsync(300); var offered = await Writing.MenuAsync(more, "*"); main.Width = was; await World.SettleAsync(300);
        suite.Check(new[] { "Table…", "Attach an email…", "Importance", "Sensitivity", "Format", "Ask for a delivery receipt", "Ask for a read receipt", "Schedule send…", "Save now" }.All(offered.Contains) && !offered.Contains("Picture…") && !offered.Contains("Text") && !offered.Contains("Paragraph") && !offered.Contains("Clipboard"),
            "More holds the table, attaching an email and the message options, and repeats no tool that the band is showing", string.Join(" | ", offered));
        await Writing.MenuAsync(more, "Table…"); await World.UntilAsync(() => Popups().Any(p => World.All<TextBlock>(p).Any(x => x.Text == "Insert table")), "the table grid");
        var cell = Popups().SelectMany(World.All<Border>).First(x => AutomationProperties.GetName(x) == "3 by 2 table"); cell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        await World.UntilAsync(() => v.Editor.State.InTable, "the table"); await Writing.MenuAsync(more, "Table/Insert/Row below"); await World.SettleAsync(250); await Line(v);
        await Tool(v, "Format.Bullets"); bool bullets = await SoonAsync(() => v.Editor.State.Bullets && On(v, "Format.Bullets"));
        await Tool(v, "Format.Numbering"); bool numbers = await SoonAsync(() => v.Editor.State.Numbering && !v.Editor.State.Bullets && On(v, "Format.Numbering") && !On(v, "Format.Bullets"));
        await Choose(v, "Format.Direction", "Right-to-left"); bool right = await SoonAsync(() => v.Editor.State.RightToLeft) && await TickedAsync(v, "Format.Direction") == "Right-to-left";
        suite.Check(bullets && numbers && right, "Bullets, numbering and right-to-left act on the paragraph and show that they are on", $"{bullets} {numbers} {right}");
        await Choose(v, "Format.Direction", "Left-to-right"); suite.Check(!v.Editor.State.RightToLeft && await TickedAsync(v, "Format.Direction") == "Left-to-right", "and left-to-right turns it back");
        await Line(v);
        _ = main.Dispatcher.InvokeAsync(() => World.Click(link)); Dialog? Asking() => main.OwnedWindows.OfType<Dialog>().FirstOrDefault(d => d.Title == "Insert link" && d.IsLoaded);
        await World.UntilAsync(() => Asking() != null, "the link question"); var ask = Asking()!; World.ById<TextBox>(ask, "Dialog.Input").Text = "proofs.example/3"; World.Click(B(ask, "Dialog.Apply")); await World.UntilAsync(() => !ask.IsVisible, "the link"); await World.SettleAsync(200);
        suite.Equal("https://proofs.example/3", v.Editor.State.Link, "The Link button asks for an address and puts the link on the selected words");
        var signatures = await Writing.MenuAsync(World.ById<Button>(v, "Compose.Signature"), "*");
        suite.Check(signatures.Contains("No signature") && signatures.Contains("Edit signatures…"), "The Signature button offers the signatures", string.Join(" | ", signatures));
        await Send(w, main, v); var arrived = w.Received(Mail.Dana, "Lists and more").Single().Mime.HtmlBody ?? ""; sent = Squash(arrived);
        suite.Check(sent.Contains("<ol") && sent.Contains("href=\"https://proofs.example/3\"") && Regex.Matches(arrived, "<tr").Count == 3 && Regex.Matches(arrived, "<td").Count == 9, "The numbered list, the link and a table of three columns with a row added from More all arrive", sent);
    }

    static async Task Choose(ComposeView v, string button, string entry) { await Writing.MenuAsync(B(v, button), entry); await World.SettleAsync(200); }
    /// <summary>The page reports its state a moment after a command, later on a busy PC. What is asked for has to come, and stay.</summary>
    static Task<bool> SoonAsync(Func<bool> so) => World.SoonAsync(so);
    static async Task<string> TickedAsync(ComposeView v, string button)
    {
        World.Click(B(v, button)); await World.UntilAsync(() => Menus().Any(m => m.PlacementTarget == B(v, button)), "the list"); var menu = Menus().First(m => m.PlacementTarget == B(v, button));
        string all = string.Join(", ", menu.Items.OfType<MenuItem>().Where(i => i.IsChecked).Select(i => i.Header)); menu.IsOpen = false; await World.SettleAsync(60); return all;
    }
    /// <summary>Selects words of the first paragraph that holds them.</summary>
    static async Task WordsAsync(ComposeView v, string words) { await v.Editor.CoreWebView2!.ExecuteScriptAsync($"(()=>{{const w=document.createTreeWalker(document.querySelector('[contenteditable]'),4);for(let n;n=w.nextNode();){{const at=n.data.indexOf({JsonSerializer.Serialize(words)});if(at>=0){{getSelection().setBaseAndExtent(n,at,n,at+{words.Length});return}}}}}})()"); await World.SettleAsync(160); }

    /// <summary>Enter goes to the next line and twice leaves an empty one, as Outlook writes. An email used to begin with a paragraph that had space of its own, which no tool showed.</summary>
    static async Task EnterAsync(Suite suite, World w, MainWindow main)
    {
        async Task Enter(ComposeView v) { foreach (var type in new[] { "rawKeyDown", "char", "keyUp" }) await v.Editor.CoreWebView2!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", System.Text.Json.JsonSerializer.Serialize(new { type, windowsVirtualKeyCode = 13, key = "Enter", code = "Enter", text = type == "char" ? "\r" : "" })); await World.SettleAsync(60); }
        async Task<double[]> Write(ComposeView v)
        {
            await Line(v); await v.Editor.TypeAsync("Alpha", false); await Enter(v); await v.Editor.TypeAsync("Bravo", true); await Enter(v); await Enter(v); await v.Editor.TypeAsync("Charlie", true); await World.SettleAsync(200);
            return System.Text.Json.JsonSerializer.Deserialize<double[]>(await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const at=x=>{const w=document.createTreeWalker(document.querySelector('[contenteditable]'),4);for(let n;n=w.nextNode();)if(n.data.includes(x)){const r=document.createRange();r.selectNodeContents(n);const b=r.getBoundingClientRect();return [b.top,b.height]}return [0,0]};const a=at('Alpha'),b=at('Bravo'),c=at('Charlie');return [a[1],b[0]-a[0],c[0]-b[0]]})()"))!;
        }
        var v = await main.WriteAsync("Enter"); var lines = await Write(v); double line = lines[1];
        suite.Check(line > 0 && line < lines[0] * 1.35 && Math.Abs(lines[2] - 2 * line) < 1.5 && v.Editor.State is { Spacing: 1, SpaceBefore: false, SpaceAfter: false }, "Enter goes to the very next line, and twice leaves one empty line, with single spacing and no space around paragraphs", $"letters {lines[0]:0.0}, next line {lines[1]:0.0}, after an empty one {lines[2]:0.0}");
        await v.SaveAsync(); string kept = v.Draft!.Html, plain = w.Desk.Work.Formats.PlainText(kept); suite.Check(!kept.Contains("<p", StringComparison.Ordinal) && plain.StartsWith("Alpha\nBravo\n\nCharlie", StringComparison.Ordinal), "the email that leaves says the same, as text too", plain.Replace('\n', '/'));
        // A paragraph that came with space of its own: the tool says so and takes it away.
        await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const e=document.querySelector('[contenteditable]'),p=document.createElement('p');p.textContent='Pasted words';e.prepend(p)})()"); await WordsAsync(v, "Pasted words"); bool told = await SoonAsync(() => v.Editor.State is { SpaceAfter: true, SpaceBefore: true });
        await Choose(v, "Format.LineSpacing", "Space after paragraph"); await Choose(v, "Format.LineSpacing", "Space before paragraph"); bool gone = await SoonAsync(() => v.Editor.State is { SpaceAfter: false, SpaceBefore: false });
        suite.Check(told && gone, "a paragraph that brought space of its own shows it in the tool, which takes it away", $"{told} {gone} {await FirstAsync(v)}");
        w.Desk.Pref.ParagraphGap = true;
        try
        {
            v = await main.WriteAsync("Enter with a space"); lines = await Write(v); suite.Check(lines[1] > line + 8 && lines[1] < line + 14 && v.Editor.State is { SpaceAfter: true, SpaceBefore: false }, "whoever prefers it gets a small space after every Enter, and the tool shows it", $"{lines[1]:0.0} against {line:0.0}");
            await v.Editor.CoreWebView2!.ExecuteScriptAsync("getSelection().selectAllChildren(document.querySelector('[contenteditable]'))"); await World.SettleAsync(150); await Choose(v, "Format.LineSpacing", "Space after paragraph"); suite.Check(await SoonAsync(() => !v.Editor.State.SpaceAfter), "and can take it away in one email");
        }
        finally { w.Desk.Pref.ParagraphGap = false; }
    }

    /// <summary>The tools the new Outlook has and this editor had not, each proved on the message that arrives.</summary>
    static async Task OutlookToolsAsync(Suite suite, World w, MainWindow main)
    {
        var v = await main.WriteAsync("Outlook tools"); await Line(v); await v.Editor.TypeAsync("water is H2O and x2 is a square. second sentence here", false); await World.SettleAsync(150);
        await WordsAsync(v, "2O"); await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const s=getSelection();s.setBaseAndExtent(s.anchorNode,s.anchorOffset,s.anchorNode,s.anchorOffset+1)})()"); await World.SettleAsync(120);
        await Tool(v, "Format.Subscript"); bool sub = await SoonAsync(() => v.Editor.State.Subscript && On(v, "Format.Subscript"));
        await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const w=document.createTreeWalker(document.querySelector('[contenteditable]'),4);for(let n;n=w.nextNode();){const at=n.data.indexOf('x2');if(at>=0){getSelection().setBaseAndExtent(n,at+1,n,at+2);return}}})()"); await World.SettleAsync(150);
        await Tool(v, "Format.Superscript"); bool sup = await SoonAsync(() => v.Editor.State.Superscript && !v.Editor.State.Subscript && On(v, "Format.Superscript"));
        await WordsAsync(v, "square"); await Tool(v, "Format.Strike"); bool strike = await SoonAsync(() => v.Editor.State.Strike && On(v, "Format.Strike"));
        suite.Check(sub && sup && strike, "Subscript, superscript and strikethrough act on the selected letters and light their buttons", $"{sub} {sup} {strike}");
        await WordsAsync(v, "second sentence"); await Choose(v, "Format.ChangeCase", "UPPERCASE"); string upper = await TextAsync(v);
        await Choose(v, "Format.ChangeCase", "Capitalize Each Word"); string each = await TextAsync(v); await Choose(v, "Format.ChangeCase", "lowercase"); await Line(v); await Choose(v, "Format.ChangeCase", "Sentence case."); string sentence = await TextAsync(v);
        suite.Check(upper.Contains("SECOND SENTENCE here", StringComparison.Ordinal) && each.Contains("Second Sentence here", StringComparison.Ordinal) && sentence.StartsWith("Water is h2o and x2 is a square. Second sentence here", StringComparison.Ordinal), "Change case writes the words anew: each word, small letters and sentences", each + " | " + sentence);
        await Tool(v, "Format.Undo"); string back = await TextAsync(v); await Tool(v, "Format.Redo"); suite.Check(back.StartsWith("water is H2O", StringComparison.Ordinal) && await TextAsync(v) == sentence, "The Undo and Redo buttons take that back and bring it again", back);
        await Choose(v, "Format.LineSpacing", "1.5"); bool ticked = await TickedAsync(v, "Format.LineSpacing") == 1.5.ToString("0.0#"); await Choose(v, "Format.LineSpacing", "Space after paragraph");
        suite.Check(ticked && v.Editor.State is { Spacing: 1.5, SpaceAfter: true, SpaceBefore: false }, "Line spacing sets the lines and the space after a paragraph, and ticks what is in use", $"{v.Editor.State.Spacing} {v.Editor.State.SpaceBefore} {v.Editor.State.SpaceAfter}");
        await v.Editor.CoreWebView2!.ExecuteScriptAsync("(()=>{const e=document.querySelector('[contenteditable]'),p=e.firstElementChild;const q=p.cloneNode(false);q.removeAttribute('style');q.textContent='A title';e.prepend(q);const r=p.cloneNode(false);r.removeAttribute('style');r.textContent='Quoted words';p.after(r)})()");
        await WordsAsync(v, "A title"); await Choose(v, "Format.Styles", "Heading 1"); await ReportedAsync(() => v.Editor.State.Style == "heading1" && On(v, "Format.Styles")); bool heading = v.Editor.State.Style == "heading1" && On(v, "Format.Styles") && await TickedAsync(v, "Format.Styles") == "Heading 1";
        await WordsAsync(v, "Quoted words"); await Tool(v, "Format.Quote"); await ReportedAsync(() => v.Editor.State.Quote && On(v, "Format.Quote")); bool quote = v.Editor.State.Quote && On(v, "Format.Quote");
        suite.Check(heading && quote, "Styles makes a heading and Quote sets a paragraph apart, and both show that they are on", $"{heading} {quote}");
        // The painter: the look of one word on another, once, and after a double click for as long as it is wanted.
        await WordsAsync(v, "square"); await Tool(v, "Format.ColorPen", "Format.Bold"); if (B(v, "Format.Painter").IsVisible) await Tool(v, "Format.Painter"); else { await KeyAsync(v.Editor, 'C', 2 | 8); await World.SettleAsync(200); } bool holding = v.Editor.State.Painting && On(v, "Format.Painter");
        async Task Paint(string word) { await WordsAsync(v, word); await v.Editor.CoreWebView2!.ExecuteScriptAsync("document.querySelector('[contenteditable]').dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))"); await World.SettleAsync(250); }
        await Paint("Quoted"); var painted = v.Editor.State; bool once = painted is { Bold: true, Strike: true, Color: "#C00000", Painting: false };
        suite.Check(holding && once, "The format painter puts the look of one word on the next one selected, and then rests", $"{holding}; {painted.Bold} {painted.Strike} {painted.Color} {painted.Painting}");
        await v.Editor.ExecAsync(EditorCommand.PaintFormat); await v.Editor.ExecAsync(EditorCommand.PaintFormat, "keep"); await Paint("title"); await Paint("here"); bool still = v.Editor.State is { Painting: true, Bold: true }; v.Press(Key.Escape, 0); await World.SettleAsync(200);
        suite.Check(still && !v.Editor.State.Painting && main.Compose == v, "Double-clicked it goes on painting until Escape puts it down, and that Escape closes nothing", $"{still} {v.Editor.State.Painting}");
        await Send(w, main, v); string html = w.Received(Mail.Dana, "Outlook tools").Single().Mime.HtmlBody ?? "", sent = Squash(html);
        suite.Check(sent.Contains("<sub>2</sub>") && sent.Contains("<sup>2</sup>") && Regex.IsMatch(sent, "<(strike|s)\\b|line-through") && sent.Contains("line-height:180%") && sent.Contains("margin-bottom:8pt") && sent.Contains("<h1") && sent.Contains("font-size:20pt") && sent.Contains("<blockquote") && sent.Contains("border-left:3pxsolid") && Regex.Matches(sent, "192,0,0|c00000").Count >= 3,
            "All of it is in the message that arrives, in the forms Outlook reads: line spacing in per cent, a real heading and a real quote", html);
        static async Task<string> TextAsync(ComposeView v) => JsonSerializer.Deserialize<string>(await v.Editor.CoreWebView2!.ExecuteScriptAsync("[...document.querySelector('[contenteditable]').children].find(p=>/square/i.test(p.textContent))?.textContent??''")) ?? "";
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    async Task KeysAsync(Suite suite, World w, MainWindow main)
    {
        const int ctrl = 2;
        var v = await main.WriteAsync("Keys"); await Line(v); string plain = await FirstAsync(v);
        await KeyAsync(v.Editor, 'H', ctrl); string on = v.Editor.State.Highlight, line = await FirstAsync(v); await v.SaveAsync(); string held = Squash(v.Draft!.Html);
        suite.Check(on == "#FFF59D" && held.Contains(line) && (line.Contains("background-color:rgb(255,245,157)") || line.Contains("background-color:#fff59d")), "Ctrl+H highlights the selected text, and the saved draft has the highlight", on + " " + line);
        await KeyAsync(v.Editor, 'H', ctrl); string off = v.Editor.State.Highlight; line = await FirstAsync(v); await v.SaveAsync(); held = Squash(v.Draft!.Html);
        suite.Check(off == "" && line == plain && held.Contains(plain), "Ctrl+H again takes it off, and the saved draft is as it was before", off + " " + line);
        await v.Editor.FocusAsync(false);
        suite.Check(!v.Press(Key.H, ModifierKeys.Control) && !main.Press(Key.H, ModifierKeys.Control, MainWindow.PressFrom.Editor), "From the text, nothing in the application takes Ctrl+H for itself");
        // The pen keeps the colour chosen last.
        World.Click(B(v, "Format.Highlight")); await World.UntilAsync(() => Popups().Any(p => World.All<Button>(p).Any(b => AutomationProperties.GetName(b) == "Green")), "the highlight colours");
        var swatches = Popups().SelectMany(World.All<Button>).Select(AutomationProperties.GetName).ToList(); World.Click(Popups().SelectMany(World.All<Button>).First(b => AutomationProperties.GetName(b) == "Green")); await World.SettleAsync(200);
        string green = v.Editor.State.Highlight; await KeyAsync(v.Editor, 'H', ctrl); string none = v.Editor.State.Highlight; await KeyAsync(v.Editor, 'H', ctrl);
        suite.Equal("#C8E6C9||#C8E6C9", $"{green}|{none}|{v.Editor.State.Highlight}", "A colour chosen from the arrow beside the pen becomes the colour Ctrl+H uses");
        suite.Check(swatches.Contains("No highlight") && swatches.Contains("Yellow") && swatches.All(n => !string.IsNullOrWhiteSpace(n)), "and every colour in that list has a name", string.Join(" | ", swatches));
        v.SubjectBox.Focus(); await World.SettleAsync(80);
        if (!ReferenceEquals(Keyboard.FocusedElement, v.SubjectBox)) { skipped++; suite.Untested("In the subject Ctrl+H does nothing at all", "This window can't take the keyboard now, as happens while Windows is locked"); }
        else suite.Check(v.Press(Key.H, ModifierKeys.Control) && v.SubjectBox.Text == "Keys", "In the subject Ctrl+H does nothing at all");
        // A text field pastes from the Windows clipboard itself. That is used only while it holds nothing, so nothing of the person at this PC is read or lost.
        const string scrap = " and scrap"; bool wrote = false;
        try
        {
            if (!ReferenceEquals(Keyboard.FocusedElement, v.SubjectBox) || Clipboard.GetDataObject()?.GetFormats(false).Length > 0) { skipped++; suite.Untested("In the subject Ctrl+Shift+V pastes the text", "The Windows clipboard holds something, or this window can't take the keyboard now"); }
            else
            {
                Clipboard.SetText(scrap); wrote = true; v.SubjectBox.CaretIndex = v.SubjectBox.Text.Length;
                bool taken = v.Press(Key.V, ModifierKeys.Control | ModifierKeys.Shift); await World.SettleAsync(60);
                suite.Check(taken && v.SubjectBox.Text == "Keys" + scrap, "In the subject Ctrl+Shift+V pastes the text", v.SubjectBox.Text);
            }
        }
        catch (System.Runtime.InteropServices.ExternalException ex) { skipped++; suite.Untested("In the subject Ctrl+Shift+V pastes the text", "The Windows clipboard could not be opened: " + ex.Message); }
        finally { try { if (wrote && Clipboard.ContainsText() && Clipboard.GetText() == scrap) Clipboard.Clear(); } catch (System.Runtime.InteropServices.ExternalException) { } v.SubjectBox.Text = "Keys"; }

        // Paste as text. What a clipboard would hold is handed to the editor, so the Windows clipboard is not touched.
        await Line(v); await KeyAsync(v.Editor, 'H', ctrl); await v.Editor.TypeAsync("Start ", false);
        await v.Editor.FocusAsync(false);
        await v.Editor.PasteAsync(new MailEditorView.Pasted("<b style=\"color:#C00000;font-size:20pt\">Loud words</b><p>second line</p>", "Loud words\r\nsecond line"), textOnly: true);
        for (int i = 0; i < 200 && !(await v.Editor.HtmlAsync()).Contains("second line", StringComparison.Ordinal); i++) await Task.Delay(20);
        await Send(w, main, v); var arrived = w.Received(Mail.Dana, "Keys").Single().Mime; string sent = Squash(arrived.HtmlBody);
        suite.Check(sent.Contains("loudwords") && sent.Contains("secondline") && !sent.Contains("c00000") && !sent.Contains("192,0,0") && !sent.Contains("20pt") && !sent.Contains("<b>") && !sent.Contains("<bstyle") && !Regex.IsMatch(sent, "loudwords(<br>)?secondline"),
            "Text pasted as plain text arrives without the colour, the size or the bold it was copied with, and with its line break", sent);
    }

    // ---- A dark page shows the draft and never changes it ------------------------------------------------------------

    static async Task DarkAsync(Suite suite, World w, MainWindow main)
    {
        const string subject = "Colours kept", original = "<p style=\"margin:0;color:#C00000;background:#FFFFFF\">Red on white, as it was sent</p><p style=\"margin:0\"><span style=\"color:#0B63B6\">Blue</span> and <span style=\"background-color:#FFF59D\">marked</span></p>";
        await w.DeliverAsync(Mail.Dana, Mail.Sam, subject, original); await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == subject), "the coloured email", 20);
        var logo = await w.Desk.Work.Drafts.AttachBytesAsync("mark.png", "image/png", SurfaceStage.Png(48, 48, Color.FromRgb(0x6A, 0x3F, 0xA0)), true, "mark@brand.example", default);
        var signature = new Signature("pictured", "Pictured", "<p style=\"margin:0;color:#595959\">Sam Haddad</p><img src=\"cid:mark@brand.example\" width=\"48\" height=\"48\" alt=\"\">", [logo]);
        await w.Desk.Work.Drafts.SaveSignatureAsync(signature, default);
        string[] screen = [];
        string Foreign(string? html) => string.Join(", ", screen.Where(c => (html ?? "").Contains(c, StringComparison.OrdinalIgnoreCase)));
        static string Rgb(string hex) { var c = UI.ColorOf(hex).Color; return $"rgb({c.R}, {c.G}, {c.B})"; }

        async Task<(string Sent, string Saved, bool Dark, MimeMessage Mime)> Reply(string theme)
        {
            w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(250);
            if (theme == "Dark") screen = [Palette.Hex("Paper"), Palette.Hex("Ink"), Rgb(Palette.Hex("Paper")), Rgb(Palette.Hex("Ink")), "color-scheme", "filter", "invert("];
            await main.OpenAsync(main.Row(h => h.Subject == subject, subject)); var before = main.Compose; World.Click(B(main.Reader, "Reader.Reply")); var v = await main.ComposerAsync(before);
            bool dark = await v.Editor.ScriptAsync("document.documentElement.classList.contains('dark')") == "true";
            if (dark) screen = [.. screen, await v.Editor.ScriptAsync("getComputedStyle(document.querySelector('[contenteditable]')).color")];
            await v.Editor.TypeAsync("Thank you, Dana."); await v.Editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('insertParagraph')"); await v.Editor.TypeAsync("We go ahead", true);
            await v.Editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('delete')"); await v.Editor.TypeAsync("d", true);
            await v.Editor.PasteAsync("<p style=\"margin:0;color:#107C41\">Green words</p><table><tbody><tr><td style=\"background:#FFFFFF;color:#333333\">White cell</td></tr></tbody></table>", "Green words White cell", "White cell");
            await v.Editor.PasteAsync(new MailEditorView.Pasted("<b style=\"color:#C00000\">Loud</b>", "Quiet words"), textOnly: true);
            for (int i = 0; i < 200 && !(await v.Editor.HtmlAsync()).Contains("Quiet words", StringComparison.Ordinal); i++) await Task.Delay(20);
            await v.SignAsync(signature); await World.SettleAsync(200); await v.SaveAsync(); string saved = v.Draft!.Html;
            await Send(w, main, v); var mime = w.Received(Mail.Dana, "RE: " + subject).Last().Mime;
            return (mime.HtmlBody ?? "", saved, dark, mime);
        }
        // The ids of a message and of its pictures are new each time. Everything else has to match.
        static string Same(string html) => Regex.Replace(html, "[0-9a-fA-F]{32}", "#");

        var light = await Reply("Light"); var dark = await Reply("Dark");
        suite.Check(!light.Dark && dark.Dark, "In the dark theme the draft is written on a dark page, in the light theme on a white one");
        suite.Equal(Same(light.Sent), Same(dark.Sent), "A reply typed, pasted into and signed on a dark page is delivered exactly as the same reply written on a white one");
        suite.Equal("", Foreign(dark.Sent), "The delivered reply holds none of the dark page's colours");
        suite.Equal("", Foreign(dark.Saved), "nor does the draft as it was saved");
        string sent = Squash(dark.Sent);
        suite.Check(sent.Contains("c00000") && sent.Contains("0b63b6") && sent.Contains("fff59d") && sent.Contains("background:#ffffff"), "The quoted original keeps the colours it was sent with, its white background too", sent);
        var pictures = dark.Mime.BodyParts.OfType<MimePart>().Where(p => p.ContentType.MediaType == "image").ToList();
        suite.Check(pictures.Count == 1 && pictures[0].Bytes().SequenceEqual(SurfaceStage.Png(48, 48, Color.FromRgb(0x6A, 0x3F, 0xA0))) && dark.Sent.Contains("cid:" + pictures[0].ContentId, StringComparison.Ordinal), "The picture in the signature travels as the file it was, byte for byte");

        // The theme changes under an open draft.
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200);
        await main.OpenAsync(main.Row(h => h.Subject == subject, subject)); var last = main.Compose; World.Click(B(main.Reader, "Reader.Reply")); var open = await main.ComposerAsync(last); await open.Editor.TypeAsync("Open while the theme changes");
        string was = await open.Editor.HtmlAsync(); async Task<bool> Page() => await open.Editor.ScriptAsync("document.documentElement.classList.contains('dark')") == "true";
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(350); bool turned = await Page();
        using (var png = new MemoryStream())
        {
            await open.Editor.CaptureAsync(png); png.Position = 0; var frame = new FormatConvertedBitmap(BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4]; frame.CopyPixels(new Int32Rect(frame.PixelWidth - 30, frame.PixelHeight - 8, 1, 1), pixel, 4, 0); var paper = UI.ColorOf(Palette.Hex("Paper")).Color;
            suite.Check(turned && Math.Abs(pixel[2] - paper.R) <= 4 && Math.Abs(pixel[1] - paper.G) <= 4 && Math.Abs(pixel[0] - paper.B) <= 4, "Changing to the dark theme turns the page of an open draft dark at once, in the theme's own paper colour", $"{pixel[2]},{pixel[1]},{pixel[0]} for {paper}");
        }
        w.Desk.Pref.DarkMessages = false; w.Desk.Restyle(); await World.SettleAsync(350); bool plain = !await Page();
        suite.Check(plain, "With dark messages switched off the page stays white in the dark theme");
        w.Desk.Pref.DarkMessages = true; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(350);
        suite.Check(!await Page() && await open.Editor.HtmlAsync() == was, "and none of these changes alters a character of the draft");
        await w.Desk.DiscardAsync(open.Id);
    }

    // ---- Room: narrow panes, large text, a window of its own ---------------------------------------------------------

    static async Task RoomAsync(Suite suite, World w, MainWindow main)
    {
        await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"));
        var before = main.Compose; World.Click(B(main.Reader, "Reader.ReplyAll")); var v = await main.ComposerAsync(before); await v.Editor.TypeAsync("Thank you. Version 5 it is.");
        Button attach = B(v, "Compose.Attach"), more = B(v, "Compose.Options"), sign = B(v, "Compose.Signature");
        var sheds = new List<int>(); var kinds = new List<string>(); var askew = new List<string>();
        foreach (var width in new[] { 1920d, 1180, 960, 720 })
        {
            main.Width = width; await World.SettleAsync(260); var (missing, twice, shed) = await ReachAsync(v); sheds.Add(shed);
            // Attach alone is large. Its neighbours have the height of a tool and are of one kind: all with their word or none.
            var mates = new[] { B(v, "Format.Link"), B(v, "Format.Picture"), sign, more }.Where(b => b.IsVisible).ToList(); var words = mates.Select(b => World.All<TextBlock>(b).Count(x => x.IsVisible) == 2).ToList(); var band = World.ById<Border>(v, "Compose.Tools");
            Rect lead = At(attach, v), font = At(World.ById<ComboBox>(v, "Format.Font"), v), send = At(v.SendPiece, v); bool tall = v.Standing != ToolBand.Shape.Low; double rows = band.ActualHeight - band.Padding.Top - band.Padding.Bottom;
            if (words.Distinct().Count() > 1) kinds.Add($"{width:0}: {string.Join(" ", words.Select(l => l ? "word" : "none"))}");
            if (mates.Any(b => At(b, v).Right > lead.Left || Math.Abs(b.ActualHeight - Metric.IconButton) > 0.6)) kinds.Add($"{width:0}: a neighbour stands behind Attach or is larger than a tool");
            if (Math.Abs(v.ActualWidth - lead.Right - send.Left) > 0.6 || tall && (lead.Height < rows - 1 || lead.Height < 2 * Metric.IconButton)) kinds.Add($"{width:0}: Attach {lead}, the rows {rows:0}");
            // The rows end together, so nothing is left empty at the end of one of them.
            var ends = tools.Select(t => World.ById<FrameworkElement>(v, t.Id)).Where(e => e.IsVisible && At(e, v).Right <= mates.Min(b => At(b, v).Left)).GroupBy(e => Math.Round((At(e, v).Top + At(e, v).Bottom) / 2 / 8)).Select(g => g.Max(e => At(e, v).Right)).ToList();
            if (ends.Count == 2 && Math.Abs(ends[0] - ends[1]) > 16.6) kinds.Add($"{width:0}: the rows end at {string.Join(" and ", ends.Select(e => e.ToString("0")))}");
            askew.AddRange(Askew(v).Select(a => $"{width:0}: {a}"));
            suite.Check(missing.Count == 0 && twice.Count == 0, $"reply at {width:0}: every tool is either in the band or in More", $"missing: {string.Join(", ", missing)}; twice: {string.Join(", ", twice)}");
            suite.Check(attach.IsVisible && more.IsVisible && v.SendButton.IsVisible && World.All<TextBlock>(attach).Any(x => x.Text == "Attach" && x.IsVisible) && v.Editor.ActualHeight > 120 && Cut(v).Count == 0, $"reply at {width:0}: the large Attach button, More and Send are there, no button is cut off, and the text has room", $"text {v.Editor.ActualHeight:0}; cut: {string.Join(", ", Cut(v))}");
            await Writing.BothAsync(suite, w, main, $"composer-{width:0}");
        }
        suite.Check(sheds[0] == 0 && sheds[^1] > sheds[0] && sheds.Zip(sheds.Skip(1)).All(p => p.Second >= p.First), "A wide pane shows every tool, and a narrower one never shows more of them", string.Join(" ", sheds));
        suite.Check(kinds.Count == 0, "At every width Attach is the large button at the edge, as tall as the rows and as far from the edge as Send. The small ones before it are of one kind, and two rows of tools end at one edge", string.Join("; ", kinds));
        // Every width in between, in both densities: the tools stand in line in all of them, not only where a picture is taken.
        foreach (bool compact in new[] { true, false })
        {
            w.Desk.Pref.Compact = compact; w.Desk.Restyle(); await World.SettleAsync(200);
            for (double width = 2100; width >= 720; width -= 60) { main.Width = width; await World.SettleAsync(40); askew.AddRange(Askew(v).Concat(Cut(v).Select(c => c + " is cut off")).Select(a => $"{(compact ? "compact " : "")}{width:0}: {a}")); }
        }
        // The owner knows two rows from 1.3.0, down to a draft of 679. A tool that is hidden behind Link doesn't count as there.
        var lost = new List<string>(); double narrow = main.Width, high = main.Height; main.Height = 900;
        foreach (var (draft, least) in new[] { (800, 32), (760, 32), (688, 27), (679, 25), (675, 25) })
        {
            for (int i = 0; i < 4 && Math.Abs(v.ActualWidth - draft) > 0.6; i++) { main.Width += draft - v.ActualWidth; await World.SettleAsync(60); }
            double end = At(B(v, "Format.Link"), v).Left; var shown = World.All<Button>(World.ById<Border>(v, "Compose.Tools")).Where(b => b.IsVisible && AutomationProperties.GetAutomationId(b) is var id && id.StartsWith("Format.") && (id is "Format.Link" or "Format.Picture" || At(b, v).Right <= end + 0.6)).ToList();
            int rows = shown.Select(b => Math.Round((At(b, v).Top + At(b, v).Bottom) / 2 / 8)).Distinct().Count(); if (rows != 2 || shown.Count < least) lost.Add($"{v.ActualWidth:0}: {rows} rows with {shown.Count} tools");
        }
        // The other density while the tools stand close, and back. Refreshed once, because a second time would hide what the first got wrong.
        foreach (bool compact in new[] { true, false }) { w.Desk.Pref.Compact = compact; Palette.Apply(w.Desk.Pref); v.Restyle(); await World.SettleAsync(200); askew.AddRange(Askew(v).Select(a => $"{(compact ? "to compact" : "and back")} with a draft of {v.ActualWidth:0}: {a}")); }
        w.Desk.Restyle(); (main.Width, main.Height) = (narrow, high); suite.Check(lost.Count == 0, "The tools keep their two rows as in 1.3.0, with no fewer of them", string.Join("; ", lost));
        await World.SettleAsync(200); suite.Check(askew.Count == 0, "At every width and in both densities each sign and each arrow stands in the middle of its place, and what two rows have in a column begins on one line", string.Join("; ", askew.Take(12)));
        // More, at the narrowest: three parts, and no part mixes rows that have an icon with rows that have none.
        {
            World.Click(more); await World.UntilAsync(() => Menus().Any(m => m.PlacementTarget == more), "More"); var menu = Menus().First(m => m.PlacementTarget == more);
            var parts = new List<List<MenuItem>> { new() }; foreach (var item in menu.Items) { if (item is Separator) parts.Add([]); else if (item is MenuItem row) parts[^1].Add(row); }
            string Name(MenuItem i) => i.Header?.ToString() ?? ""; var put = parts[0].Select(Name).ToList();
            // A row with a tick has that for its sign.
            var mixed = parts.Where(p => p.Where(i => !i.IsCheckable).Select(i => i.Icon != null).Distinct().Count() > 1).Select(p => string.Join("/", p.Select(Name))).ToList();
            string shape = string.Join(" | ", parts.Select(p => string.Join(", ", p.Select(i => (i.Icon != null ? "*" : "") + Name(i)))));
            var signs = menu.Items.OfType<MenuItem>().Where(i => i.Icon is FrameworkElement { IsVisible: true }).Select(i => At((FrameworkElement)i.Icon, menu)).Select(r => Math.Round((r.Left + r.Right) / 2)).Distinct().ToList();
            suite.Check(signs.Count > 0 && signs.Max() - signs.Min() <= 3, "In a menu that has ticks the signs of all rows stand under each other, also those of rows that open another menu", string.Join(" ", signs));
            menu.IsOpen = false; await World.SettleAsync(80);
            suite.Check(parts.Count == 3 && parts.All(p => p.Count > 0) && mixed.Count == 0 && parts[0].All(i => i.Icon != null) && new[] { "Table…", "Attach an email…" }.All(put.Contains) && put.Contains("Signature…") != sign.IsVisible && put.Contains("Picture…") != B(v, "Format.Picture").IsVisible,
                "The draft's More menu has three parts: what is put into the message, each row with its icon and the buttons the band had no room for among them, then the text, then how the message is sent. No part mixes rows with and without an icon", shape);
        }
        // At the narrowest, a tool taken from More works like its button.
        await Writing.MenuAsync(more, "Paragraph/Alignment/Centre"); await World.UntilAsync(() => v.Editor.State.Align == "center", "the centring from More");
        suite.Check(!B(v, "Format.Alignment").IsVisible, "A tool that went into More still works from there", v.Editor.State.Align);
        if (!sign.IsVisible)
        {
            await Writing.MenuAsync(more, "Signature…"); await World.UntilAsync(() => Menus().Any(m => m.Items.OfType<MenuItem>().Any(i => i.Header as string == "No signature")), "the signatures from More");
            suite.Check(attach.IsVisible, "Signature moves into More before Attach gives way, and opens the same list from there"); foreach (var m in Menus().ToList()) m.IsOpen = false; await World.SettleAsync(80);
        }
        else suite.Check(attach.IsVisible, "Signature moves into More before Attach gives way, and opens the same list from there", "both are in the band at 720");
        string file = Path.Combine(suite.Folder("attach"), "Route 03 notes.txt"); await File.WriteAllTextAsync(file, "Notes"); ComposeView.Picked = () => [file];
        World.Click(attach); await World.UntilAsync(() => v.Files.Items.Count == 1, "the attached file"); ComposeView.Picked = null;
        suite.Check(v.Files.IsVisible && At(v.Files, v).Top >= At(World.ById<Border>(v, "Compose.Tools"), v).Bottom - 1, "Attach still attaches, and the files stand under the tools, at the top of what is written");
        foreach (var theme in new[] { "Dark", "Light" }) { w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(200); await MenuShotAsync(main, more, Path.Combine(suite.Evidence, $"composer-more-{theme.ToLowerInvariant()}.png")); }

        // Bcc shown, at an ordinary width.
        main.Width = 1440; await World.SettleAsync(260);
        {
            // The strip has no row of its own where From's line holds both.
            Rect from = At(B(v, "Compose.From"), v), close = At(B(v, "Compose.Close"), v), kept = At(World.ById<TextBlock>(v, "Compose.Saved"), v), top = At(v.To, v), topic = At(v.SubjectBox, v);
            suite.Check(close.Top >= from.Top - 1 && close.Bottom <= from.Bottom + 1.5 && Math.Abs(kept.Top + kept.Bottom - topic.Top - topic.Bottom) <= 3 && kept.Left >= topic.Right && Math.Abs(kept.Right - close.Right) <= 12 && from.Top < Metric.Pane + Space.X2 && top.Top - from.Bottom <= 2,
                "At an ordinary size the ways out of the draft stand at the end of From's line and the saved state at the end of the subject's, and no row is spent on them alone", $"From {from.Top:0}-{from.Bottom:0}, Close {close.Top:0}-{close.Bottom:0}, Saved {kept.Top:0}-{kept.Bottom:0}, To from {top.Top:0}");
        }
        World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Priya Raman", Mail.Priya)]); await World.SettleAsync(150);
        {
            Rect send = At(v.SendPiece, v), end = At(B(v, "Compose.Attach"), v), font = At(World.ById<ComboBox>(v, "Format.Font"), v), text = At(v.Editor, v), chips = At(v.Files, v);
            suite.Check(Math.Abs(chips.Left - send.Left) <= 0.5 && Math.Abs(font.Left - send.Left) <= 0.5 && Math.Abs(font.Left - (text.Left + 24)) <= 0.5 && Math.Abs(v.ActualWidth - end.Right - send.Left) <= 0.5,
                "Send, the files, the first tool and the first letter of the text begin at one edge, and the last tool ends as far from the other side", $"Send {send.Left:0.#}, files {chips.Left:0.#}, Attach ends {v.ActualWidth - end.Right:0.#} from the right, font box {font.Left:0.#}, text {text.Left + 24:0.#}");
        }
        await Writing.BothAsync(suite, w, main, "composer-bcc");
        // "move the saved: 3:28 pm field somewhere that does not move the recepients up and down (and the whole pane with them) as it appears and disappears while i type..."
        {
            var held = v.To.People.ToArray(); var moved = new List<string>(); int looked = 0; v.To.Set([.. Enumerable.Range(1, 5).Select(i => new MailAddress("Colleague Number " + i, $"colleague{i}@northline.example"))], "");
            for (double broad = 900; broad <= 1500; broad += 23)
            {
                main.Width = broad; await World.SettleAsync(40); string first = "";
                foreach (string told in new[] { "", "Saved " + CalendarTime.Clock(new(2026, 12, 29, 15, 28, 0)), "Not saved yet", "" })
                {
                    v.Lines.Tell(told); v.UpdateLayout(); looked++; string at = $"{At(v.To, v)} {At(v.Cc, v)} {At(v.SubjectBox, v)} {At(v.Editor, v)}"; if (first == "") first = at; else if (at != first) moved.Add($"{broad:0} wide, “{told}”: {first} became {at}");
                }
            }
            suite.Check(moved.Count == 0, $"Nothing in a draft moves when the saved state comes and goes, in all {looked} layouts", string.Join("; ", moved.Take(3))); v.To.Set(held, ""); main.Width = 1440; await v.SaveAsync(); await World.SettleAsync(260);
        }

        // Large text.
        FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(400);
        var big = await ReachAsync(v);
        suite.Check(big.Missing.Count == 0 && big.Twice.Count == 0 && attach.IsVisible && more.IsVisible && At(more, v).Right <= v.ActualWidth + 1, "at 150% text size every tool is still in the band or in More", $"missing: {string.Join(", ", big.Missing)}; twice: {string.Join(", ", big.Twice)}");
        await Writing.BothAsync(suite, w, main, "composer-text-150");
        FrameWindow.ForcedTextScale = null; main.Rescale(); await World.SettleAsync(300);

        // A window of its own, down to the smallest it can be.
        var id = v.Id; World.Click(B(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == id && d.Compose.Ready), "the window", 20);
        var window = w.Desk.Windows.OfType<DraftWindow>().Single(); v = window.Compose; await World.SettleAsync(300);
        var wide = await ReachAsync(v);
        suite.Check(wide.Missing.Count == 0 && wide.Shed == 0 && !B(v, "Compose.PopOut").IsVisible && v.Standing == ToolBand.Shape.Wide && v.Bcc.IsVisible && Who(v.Bcc) == Mail.Priya, "In its own window the draft has the same lines and every tool, and no button to open a window", $"{wide.Shed} shed, {v.Standing}");
        suite.Check(!B(v, "Compose.Close").IsVisible && B(v, "Compose.Discard").IsVisible && World.ById<TextBlock>(v, "Compose.Saved").IsVisible, "In its own window the draft is closed by the window's own button alone: the strip keeps Discard, the subject's line the saved state, and the draft shows no second close button");
        await Writing.BothAsync(suite, w, window, "composer-window");
        window.Width = window.MinWidth; window.Height = window.MinHeight; await World.SettleAsync(350);
        var small = await ReachAsync(v);
        suite.Check(small.Missing.Count == 0 && small.Twice.Count == 0 && v.Standing == ToolBand.Shape.Low && v.Editor.ActualHeight > ThreeLines && Cut(v).Count == 0 && B(v, "Compose.Options").IsVisible, "At the smallest size the band keeps to one row, so the text keeps some room, and More has the rest", $"{v.Standing}, text {v.Editor.ActualHeight:0}, missing: {string.Join(", ", small.Missing)}; twice: {string.Join(", ", small.Twice)}; cut: {string.Join(", ", Cut(v))}");
        await World.ShotAsync(window, Path.Combine(suite.Evidence, "composer-window-small.png"));
        window.Width = 940; window.Height = 760; await World.SettleAsync(250);
        string subject = v.SubjectBox.Text; await v.Editor.TypeAsync(" Sent from the window.", true); World.Click(v.SendButton);
        await World.UntilAsync(() => w.Received(Mail.Jonas, subject).Any(m => (m.Mime.HtmlBody ?? "").Contains("Sent from the window.", StringComparison.Ordinal)), "the delivery from the window", 25);
        var got = w.Received(Mail.Jonas, subject).Last(m => (m.Mime.HtmlBody ?? "").Contains("Sent from the window.", StringComparison.Ordinal)).Mime;
        suite.Check(got.Attachments.Count() == 1 && Squash(got.HtmlBody).Contains("text-align:center") && w.Received(Mail.Priya, subject).Any(m => (m.Mime.HtmlBody ?? "").Contains("Sent from the window.", StringComparison.Ordinal)), "and it sends from there with its file, its centred line and its Bcc");

        // A right-to-left draft.
        var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); v = await main.ComposerAsync(last);
        v.To.Add([new("ليلى القاسم", Mail.Leen)]); v.SubjectBox.Text = "مراجعة النسخة العربية"; await v.Editor.FocusAsync(true); await KeysAsync(v.Editor, "مرحباً ليلى،"); await v.Editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('insertParagraph')"); await KeysAsync(v.Editor, "تمت مراجعة الفصل الرابع من AR26 وهو جاهز."); await World.SettleAsync(250);
        suite.Check(v.Editor.State.RightToLeft && await TickedAsync(v, "Format.Direction") == "Right-to-left" && v.SubjectBox.FlowDirection == FlowDirection.RightToLeft, "An Arabic draft runs right to left, and the direction tool shows it", $"{v.Editor.State.RightToLeft} {v.SubjectBox.FlowDirection}");
        await Writing.BothAsync(suite, w, main, "composer-rtl");
        await w.Desk.DiscardAsync(v.Id);
    }

    // ---- The BreakWriting review -------------------------------------------------------------------------------------
    // Attacks on writing and sending, from the review of that name. Each one stands alone: it opens its own draft, reports exactly once and
    // tidies up after itself, so one that fails or throws cannot hide the next. The ones the application withstood stay as its guard.
    // They are kept apart from the checks above on purpose. A fix belongs in the application, never in an expectation written here.

    /// <summary>How many outcomes the review reports. Minimum counts on them.</summary>
    protected const int Review = 25;

    static string Form(IEnumerable<MailAddress> to, string toText, IEnumerable<MailAddress> cc, string ccText, IEnumerable<MailAddress> bcc, string bccText)
    {
        static string Of(IEnumerable<MailAddress> people) => string.Join(",", people.Select(p => p.Address).Order());
        return $"To {Of(to)}[{toText}] Cc {Of(cc)}[{ccText}] Bcc {Of(bcc)}[{bccText}]";
    }
    /// <summary>The three lines as the composer shows them, half-typed text in brackets.</summary>
    static string Lines(ComposeView v) => Form(v.To.People, v.To.Unresolved, v.Cc.People, v.Cc.Unresolved, v.Bcc.People, v.Bcc.Unresolved);
    /// <summary>The same three lines as the store holds them, which is what a restart or a kill would bring back.</summary>
    static string Stored(Draft? d) => d == null ? "no draft" : Form(d.To, d.UnresolvedTo, d.Cc, d.UnresolvedCc, d.Bcc, d.UnresolvedBcc);
    static string Expect(string to, string cc = "", string bcc = "")
    {
        static string O(string s) => string.Join(",", s.Split(',', StringSplitOptions.RemoveEmptyEntries).Order());
        return $"To {O(to)}[] Cc {O(cc)}[] Bcc {O(bcc)}[]";
    }
    static string Called(object? e) => e is DependencyObject d ? $"{e.GetType().Name} {AutomationProperties.GetAutomationId(d)} {AutomationProperties.GetName(d)}".Trim() : "nothing";
    static bool Inside(DependencyObject? d, DependencyObject root)
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) if (ReferenceEquals(d, root)) return true;
        return false;
    }
    /// <summary>True when this control can be clicked at its top edge and at its bottom edge, so nothing has cut it off or pushed it out of sight.</summary>
    static bool Whole(FrameworkElement e, ComposeView v)
    {
        if (!e.IsVisible || e.ActualHeight < 8) return false;
        var at = At(e, v); double x = at.Left + at.Width / 2;
        return new[] { at.Top + 3, at.Bottom - 3 }.All(y => x >= 0 && x <= v.ActualWidth && y >= 0 && y <= v.ActualHeight && v.InputHitTest(new Point(x, y)) is DependencyObject hit && Inside(hit, e));
    }
    static string Room(ComposeView v)
    {
        var head = World.All<ScrollViewer>(v).FirstOrDefault(s => World.All<Button>(s).Contains(v.SendButton));
        return head == null ? "" : $"; the lines above the text need {head.ExtentHeight:0} px and are given {head.ViewportHeight:0}";
    }
    /// <summary>
    /// Pastes the way WPF's own Paste command does, raising DataObject.Pasting first, with the content given here in place of the Windows clipboard,
    /// which belongs to the person at this PC. Null when this .NET has no such door, false when nothing was pasted.
    /// </summary>
    static bool? PasteInto(TextBox box, string text)
    {
        var editor = typeof(System.Windows.Controls.Primitives.TextBoxBase).GetProperty("TextEditor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(box);
        var paste = typeof(System.Windows.Documents.TextRange).Assembly.GetType("System.Windows.Documents.TextEditorCopyPaste")?.GetMethod("_DoPaste", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        if (editor == null || paste == null || paste.GetParameters().Length != 3) return null;
        var data = new DataObject(); data.SetData(DataFormats.UnicodeText, text); data.SetData(DataFormats.Text, text);
        return (bool)paste.Invoke(null, [editor, data, false])!;
    }

    async Task BreakWritingReviewAsync(Suite suite, World w, MainWindow main)
    {
        const ModifierKeys chord = ModifierKeys.Control | ModifierKeys.Shift;
        const string locked = "This window can't take the keyboard now, as happens while Windows is locked";
        var drafts = w.Desk.Work.Drafts; var asked = new List<string>(); int choose = 0, errors = World.Unhandled.Count;

        async Task Tidy()
        {
            foreach (var d in Application.Current.Windows.OfType<Dialog>().Where(d => d.IsVisible).ToList()) d.Close();
            foreach (var m in Menus().ToList()) m.IsOpen = false;
            if (FrameWindow.ForcedTextScale != null) { FrameWindow.ForcedTextScale = null; main.Rescale(); }
            if (main.Width != 1440 || main.Height != 900) { main.Width = 1440; main.Height = 900; }
            foreach (var id in w.Desk.Windows.OfType<DraftWindow>().Select(x => x.Draft).Concat(main.Drafts.Select(d => d.Id)).ToList()) await w.Desk.DiscardAsync(id);
            await World.SettleAsync(200);
        }
        // One attack, one outcome: held, broken, or untested when this PC can't lend what it needs.
        async Task Attack(string id, Func<Task<(bool? Held, string Detail)>> run)
        {
            id = "Review: " + id; asked.Clear(); choose = 0;
            Dialog.Answer = (title, options) => { asked.Add(title); return Math.Min(choose, options.Length - 1); };
            try
            {
                var (held, detail) = await run().WaitAsync(TimeSpan.FromSeconds(90));
                if (held is bool result) suite.Check(result, id, detail); else { skipped++; suite.Untested(id, detail); }
            }
            catch (Exception e) { suite.Check(false, id, $"{e.GetType().Name}: {e.Message}"); }
            finally { Dialog.Answer = null; }
            try { await Tidy().WaitAsync(TimeSpan.FromSeconds(30)); } catch (Exception e) { Console.WriteLine("Review, tidying up: " + e.Message); }
        }
        async Task<ComposeView> Fresh(string subject) { var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(last); v.SubjectBox.Text = subject; return v; }
        // Opens the address book the given way, ticks these people, and presses Add or Cancel. Returns the line the book said it was for.
        async Task<string> Book(Window owner, Action open, bool add, params string[] people)
        {
            const string title = "Choose people for ";
            _ = owner.Dispatcher.InvokeAsync(open);
            Dialog? Find() => owner.OwnedWindows.OfType<Dialog>().FirstOrDefault(d => d.Title.StartsWith(title, StringComparison.Ordinal) && d.IsLoaded);
            await World.UntilAsync(() => Find() != null, "the address book", 8); var book = Find()!; var list = World.ById<ListBox>(book, "Book.List");
            await World.UntilAsync(() => list.Items.Count > 0, "the people"); await World.SettleAsync(80);
            foreach (string address in people) list.Items.OfType<ListBoxItem>().First(r => ((Person)r.Tag).Address.Address == address && r.IsEnabled).IsSelected = true;
            await World.SettleAsync(60); World.Click(B(book, add ? "Dialog.Add" : "Dialog.Cancel")); await World.UntilAsync(() => !book.IsVisible, "the address book to close"); await World.SettleAsync(120);
            return book.Title[title.Length..];
        }
        async Task<DraftWindow> Out(ComposeView v)
        {
            var id = v.Id; World.Click(B(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == id && d.Compose.Ready), "the window", 20);
            await World.SettleAsync(250); return w.Desk.Windows.OfType<DraftWindow>().Single(d => d.Draft == id);
        }
        async Task Shut(DraftWindow window) { window.Close(); await World.UntilAsync(() => !w.Desk.Windows.Contains(window), "the window to close"); await World.SettleAsync(300); }
        MessageItem Sent(string subject) => main.Row(h => h.Outgoing && h.Subject == subject, "the sent copy of " + subject);

        await Tidy();

        // ---- The right people on the right line ----

        await Attack("The address book, opened for each line and with Ctrl+Shift+B from each line, adds the picked people to that line and no other, a group included, and the mail arrives so", async () =>
        {
            const string team = "team@northline.example", subject = "Review lines";
            var v = await main.WriteAsync(subject); World.Click(B(v, "Compose.ShowBcc")); await World.SettleAsync(100); var books = new List<string>();
            books.Add(await Book(main, () => Pick(v, v.Bcc), true, Mail.Leen));
            books.Add(await Book(main, () => Pick(v, v.Cc), true, Mail.Tom));
            books.Add(await Book(main, () => Pick(v, v.To), true, Mail.Marcus));
            string before = Lines(v); bool keyboard = true;
            foreach (var (box, person) in new[] { (v.Bcc, Mail.Jonas), (v.Cc, team), (v.To, Mail.Priya) })
            {
                box.Focus(true); await World.SettleAsync(80);
                // Without the keyboard the chord can't know the line. The command stands in then, and the lines are still compared.
                if (box.IsKeyboardFocusWithin) books.Add(await Book(main, () => main.Press(Key.B, chord, MainWindow.PressFrom.Editor), true, person));
                else { keyboard = false; books.Add(await Book(main, () => Pick(v, box), true, person)); }
            }
            string all = Lines(v), want = Expect($"{Mail.Dana},{Mail.Marcus},{Mail.Priya}", $"{Mail.Tom},{team}", $"{Mail.Leen},{Mail.Jonas}");
            await Send(w, main, v); await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count > 0 && w.Received(Mail.Leen, subject).Count > 0 && w.Received(Mail.Jonas, subject).Count > 0, "the deliveries", 20);
            var seen = w.Received(Mail.Dana, subject).Single().Mime; string text = seen.ToString();
            string to = string.Join(",", seen.To.Mailboxes.Select(m => m.Address).Order()), cc = string.Join(",", seen.Cc.Mailboxes.Select(m => m.Address).Order());
            bool arrived = $"To {to}[] Cc {cc}[] Bcc []" == Expect($"{Mail.Dana},{Mail.Marcus},{Mail.Priya}", $"{Mail.Tom},{team}") && seen.Bcc.Count == 0 && !text.Contains(Mail.Leen, StringComparison.OrdinalIgnoreCase) && !text.Contains(Mail.Jonas, StringComparison.OrdinalIgnoreCase)
                && w.Received(Mail.Leen, subject).Count == 1 && w.Received(Mail.Jonas, subject).Count == 1;
            return (string.Join(",", books) == "Bcc,Cc,To,Bcc,Cc,To" && before == Expect($"{Mail.Dana},{Mail.Marcus}", Mail.Tom, Mail.Leen) && all == want && arrived,
                $"books for {string.Join(",", books)}{(keyboard ? "" : " (no keyboard)")}; after the first three {before}; after the chords {all}; arrived To {to} Cc {cc}, blind copies {w.Received(Mail.Leen, subject).Count}+{w.Received(Mail.Jonas, subject).Count}, Priya, on To and in the group, got {w.Received(Mail.Priya, subject).Count}");
        });

        await Attack("In a reply, and in the window it is opened in, the address book adds to its own line, Cancel adds nobody, and the stored draft says the same", async () =>
        {
            await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"));
            var before = main.Compose; World.Click(B(main.Reader, "Reader.Reply")); var v = await main.ComposerAsync(before); await v.Editor.TypeAsync("Review reply"); var id = v.Id;
            string first = Lines(v); await Book(main, () => Pick(v, v.Cc), false, Mail.Priya); string cancelled = Lines(v);
            var window = await Out(v); var o = window.Compose;
            await Book(window, () => Pick(o, o.Cc), true, Mail.Tom);
            World.Click(B(o, "Compose.ShowBcc")); await World.SettleAsync(120);
            string line = o.Bcc.IsKeyboardFocusWithin ? await Book(window, () => o.Press(Key.B, chord), true, Mail.Leen) : await Book(window, () => Pick(o, o.Bcc), true, Mail.Leen);
            await Book(window, () => Pick(o, o.To), true, Mail.Dana);
            string shown = Lines(o); await Shut(window); string kept = Stored(await drafts.GetAsync(id, default)), want = Expect($"{Mail.Dana},{Mail.Jonas}", Mail.Tom, Mail.Leen);
            return (first == Expect(Mail.Jonas) && cancelled == first && line == "Bcc" && shown == want && kept == want, $"the reply {first}; after Cancel {cancelled}; the book from the Bcc line was for {line}; in the window {shown}; stored {kept}");
        });

        await Attack("Reply and Reply all started while another draft is open, and Forward pressed with a draft's tab in front, take the message chosen in the list, and each draft keeps its own people through tab changes", async () =>
        {
            await main.SubjectAsync("route 03", Mail.Route);
            MessageItem Jonas() => main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"); MessageItem Dana() => main.Row(h => !h.Outgoing && h.From.Address == Mail.Dana, "Dana");
            var jonas = Jonas().Key; var dana = Dana().Key; var head = Dana().Header;
            string others = string.Join(",", head.To.Concat(head.Cc).Select(p => p.Address).Where(a => !string.Equals(a, Mail.Sam, StringComparison.OrdinalIgnoreCase)));
            await main.OpenAsync(Jonas()); var before = main.Compose; World.Click(B(main.Reader, "Reader.Reply")); var a = await main.ComposerAsync(before); await a.Editor.TypeAsync("To Jonas alone");
            World.Click(B(main, "Tab.Mail")); await World.SettleAsync(250); await main.OpenAsync(Dana());
            World.Click(B(main.Reader, "Reader.ReplyAll")); var b = await main.ComposerAsync(a); await b.Editor.TypeAsync("To everyone on Dana's");
            World.Click(main.Drafts.First(d => d.Id == a.Id).Tab); await World.UntilAsync(() => main.Compose?.Id == a.Id, "the first tab"); await World.SettleAsync(200);
            var chosen = main.Chosen.Select(r => r.Key).ToList();
            World.Click(main.CommandButton(MailCommand.Forward)); await World.UntilAsync(() => main.Compose is { Ready: true } x && x.Id != a.Id && x.Id != b.Id, "the forward", 20); var c = main.Compose!;
            World.Click(main.Drafts.First(d => d.Id == b.Id).Tab); await World.UntilAsync(() => main.Compose?.Id == b.Id && main.Compose.Ready, "the second tab"); string second = Lines(main.Compose!);
            World.Click(main.Drafts.First(d => d.Id == a.Id).Tab); await World.UntilAsync(() => main.Compose?.Id == a.Id && main.Compose.Ready, "the first tab again"); string again = Lines(main.Compose!);
            bool right = a.Draft?.Source == jonas && b.Draft?.Source == dana && chosen.Count == 1 && c.Draft?.Source == chosen[0] && c.Draft?.Mode == ComposeMode.Forward && Lines(c) == Expect("")
                && again == Expect(Mail.Jonas) && second == Expect(Mail.Dana, others);
            return (right, $"reply {again} from {(a.Draft?.Source == jonas ? "Jonas's message" : "another message")}; reply all {second} from {(b.Draft?.Source == dana ? "Dana's message" : "another message")}; "
                + $"forward of {(c.Draft?.Source == dana ? "Dana's message" : c.Draft?.Source == jonas ? "Jonas's message" : "another message")}, the list had {(chosen.Count == 1 && chosen[0] == dana ? "Dana's" : chosen.Count == 1 && chosen[0] == jonas ? "Jonas's" : chosen.Count + " messages")} chosen, {Lines(c)}");
        });

        await Attack("Reply all and Forward on my own sent mail never bring its Bcc back, on a line or in the quoted header", async () =>
        {
            const string subject = "Review blind copy"; var v = await main.WriteAsync(subject); v.Cc.Add([new("Tom Ellery", Mail.Tom)]); World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Leen Qasim", Mail.Leen)]);
            await Send(w, main, v); await World.UntilAsync(() => w.Received(Mail.Leen, subject).Count > 0, "the blind copy", 20); await w.Desk.Work.Mailbox.SyncAsync(CancellationToken.None);
            await main.SubjectAsync(subject, subject); await main.OpenAsync(Sent(subject));
            var before = main.Compose; World.Click(B(main.Reader, "Reader.ReplyAll")); var r = await main.ComposerAsync(before); string lines = Lines(r), quote = await r.Editor.HtmlAsync();
            World.Click(B(main, "Tab.Mail")); await World.SettleAsync(250); await main.OpenAsync(Sent(subject));
            World.Click(B(main.Reader, "Reader.Forward")); var f = await main.ComposerAsync(r); string forward = await f.Editor.HtmlAsync();
            static bool Names(string html) => html.Contains("leen@", StringComparison.OrdinalIgnoreCase) || html.Contains("Leen Qasim", StringComparison.OrdinalIgnoreCase) || html.Contains("Bcc", StringComparison.Ordinal);
            return (lines == Expect(Mail.Dana, Mail.Tom) && quote.Contains("Body of " + subject, StringComparison.Ordinal) && !Names(quote) && forward.Contains("Body of " + subject, StringComparison.Ordinal) && !Names(forward) && Lines(f) == Expect(""),
                $"reply all {lines}, its quote names the Bcc: {Names(quote)}; forward {Lines(f)}, its quote names the Bcc: {Names(forward)}");
        });

        await Attack("A message with nobody on To and Cc goes to its Bcc people, and what arrives names none of them", async () =>
        {
            const string subject = "Review only blind"; var v = await Fresh(subject); await v.Editor.TypeAsync("A list nobody sees"); World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Leen Qasim", Mail.Leen), new("Tom Ellery", Mail.Tom)]);
            await Send(w, main, v); await World.UntilAsync(() => w.Received(Mail.Leen, subject).Count > 0 && w.Received(Mail.Tom, subject).Count > 0, "the blind copies", 20);
            var copies = w.Received(Mail.Leen, subject).Concat(w.Received(Mail.Tom, subject)).Select(m => m.Mime).ToList();
            bool silent = copies.All(m => m.To.Count == 0 && m.Cc.Count == 0 && m.Bcc.Count == 0 && !m.ToString().Contains(Mail.Leen, StringComparison.OrdinalIgnoreCase) && !m.ToString().Contains(Mail.Tom, StringComparison.OrdinalIgnoreCase));
            return (copies.Count == 2 && silent, $"{copies.Count} copies arrived; none names a recipient: {silent}");
        });

        await Attack("The sender chosen under From is the sender the mail arrives from, and a reply to mail that came to another of my addresses answers from that address", async () =>
        {
            var wrong = new List<string>();
            static string From(MimeMessage m) => string.Join(",", m.From.Mailboxes.Select(x => x.Address));
            foreach (string address in new[] { Mail.Reports, Mail.Freelance })
            {
                string subject = "Review sent as " + address; var v = await main.WriteAsync(subject);
                World.Click(v.FromMenu().OfType<MenuItem>().First(i => (i.Header?.ToString() ?? "").Contains($"<{address}>", StringComparison.OrdinalIgnoreCase))); await World.SettleAsync(200);
                await Send(w, main, v); await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count > 0, "the delivery", 20);
                string from = From(w.Received(Mail.Dana, subject).Single().Mime); if (from != address) wrong.Add($"chose {address}, arrived from {from}");
            }
            foreach (string address in new[] { Mail.Reports, Mail.Freelance })
            {
                string subject = "Review asked of " + address; await w.DeliverAsync(Mail.Dana, address, subject, "<p>A question</p>");
                await main.SubjectAsync(subject, subject); await main.OpenAsync(main.Row(h => h.Subject == subject, subject));
                var before = main.Compose; World.Click(B(main.Reader, "Reader.Reply")); var r = await main.ComposerAsync(before); await r.Editor.TypeAsync("An answer");
                await Send(w, main, r); await World.UntilAsync(() => w.Received(Mail.Dana, "RE: " + subject).Count > 0, "the answer", 20);
                string from = From(w.Received(Mail.Dana, "RE: " + subject).Single().Mime); if (from != address) wrong.Add($"asked at {address}, answered from {from}");
            }
            return (wrong.Count == 0, string.Join("; ", wrong));
        });

        // ---- Sending ----

        await Attack("Send clicked twice, called six times more and Ctrl+Enter pressed twice on top delivers one copy", async () =>
        {
            const string subject = "Review mashed"; var v = await main.WriteAsync(subject); var id = v.Id;
            World.Click(v.SendButton); bool again = v.SendButton.IsEnabled; if (again) World.Click(v.SendButton); // a button that is switched off can't be clicked, by a person or by a check
            for (int i = 0; i < 6; i++) _ = v.SendAsync(); v.Press(Key.Enter, ModifierKeys.Control); v.Press(Key.Enter, ModifierKeys.Control);
            await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count > 0, "the delivery", 20); await World.SettleAsync(1500);
            return (w.Received(Mail.Dana, subject).Count == 1 && w.Desk.Work.Outbox.Pending.All(p => p.Draft != id) && main.Drafts.All(d => d.Id != id), $"{w.Received(Mail.Dana, subject).Count} copies arrived; after the first click the button {(again ? "could be clicked again" : "was switched off")}");
        });

        await Attack("Send refuses half an address or an unknown name on any line, and without a subject it asks first, where Keep writing keeps the draft", async () =>
        {
            // The pause lets the text report its change first. A change that arrives after a refusal clears the reason from the screen, as any change does.
            var v = await Fresh(""); await v.Editor.TypeAsync("Review half typed"); await World.SettleAsync(500); var id = v.Id; var let = new List<string>();
            bool Here() => main.Drafts.Any(d => d.Id == id) && w.Desk.Work.Outbox.Pending.All(p => p.Draft != id);
            async Task Refuses(string what)
            {
                // Send is switched off while it works. When it is back and the draft is still here with a reason shown, it refused.
                World.Click(v.SendButton); await World.SettleAsync(150); for (int i = 0; i < 50 && Here() && (!v.SendButton.IsEnabled || Writing.Words(v.Bars).Length == 0); i++) await World.SettleAsync(100);
                string said = Writing.Words(v.Bars); if (!Here() || said.Length == 0) let.Add($"{what} (draft here {Here()}, Send enabled {v.SendButton.IsEnabled}, said «{said}», lines {Lines(v)})");
            }
            v.To.Input.Text = "dana@cove"; await Refuses("half an address on To");
            v.To.Input.Text = ""; v.To.Add([new("Dana Whitfield", Mail.Dana)]); v.Cc.Input.Text = "zz.nobody@"; await Refuses("half an address on Cc");
            v.Cc.Input.Text = ""; World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Input.Text = "Nobody Of That Name"; await Refuses("an unknown name on Bcc");
            v.Bcc.Input.Text = ""; choose = 1; asked.Clear(); World.Click(v.SendButton); for (int i = 0; i < 50 && Here() && asked.Count == 0; i++) await World.SettleAsync(100);
            await World.SettleAsync(600); bool asks = asked.Contains("Send this message?") && Here();
            return (let.Count == 0 && asks, $"sent in spite of: {string.Join(", ", let)}; without a subject it asked: {string.Join(", ", asked)}; the draft is still here: {Here()}");
        });

        await Attack("Send adds nobody the writer has not seen: a word that fits two people the mailbox knows stays unresolved, also when one of them is already on the line", async () =>
        {
            const string subject = "Review two of a name", mats = "mats.lindgren@solaria.example"; var bea = new MailAddress("Bea Lindqvist", "bea@oakquill.example");
            w.Desk.Work.Mailbox.RememberRecipients([bea, new("Mats Lindgren", mats)]); // two people of the practice world, both written to before
            var v = await Fresh(subject); await v.Editor.TypeAsync("For Bea only"); var id = v.Id;
            v.To.Input.Text = "lind"; World.Click(v.SendButton); await World.SettleAsync(1200);
            if (main.Drafts.All(d => d.Id != id) || v.To.People.Count > 0) return (false, "With nobody on the line the word “lind” was expected to stay unresolved, as it fits Bea Lindqvist and Mats Lindgren. " + Lines(v));
            v.To.Input.Text = ""; v.To.Add([bea]); await World.SettleAsync(100); v.To.Input.Text = "lind"; World.Click(v.SendButton);
            for (int i = 0; i < 30 && main.Drafts.Any(d => d.Id == id); i++) await World.SettleAsync(100);
            bool left = main.Drafts.All(d => d.Id != id);
            if (left) try { await World.UntilAsync(() => w.Received(mats, subject).Count > 0, "the delivery", 8); } catch (Exception) { /* counted below */ }
            int got = w.Received(mats, subject).Count;
            return (!left && got == 0, $"With Bea Lindqvist on To and “lind” typed after her, Send {(left ? "sent the message" : "kept the draft")}. Mats Lindgren, who was never shown on the line, received {got}. The line read {Lines(v)}");
        });

        await Attack("Enter and Tab never take a suggestion that was listed for fewer letters than are typed now", async () =>
        {
            const string mats = "mats.lindgren@solaria.example"; var v = await main.WriteAsync("Review stale suggestion"); await World.SettleAsync(300); v.Cc.Focus(true); await World.SettleAsync(120);
            if (!v.Cc.Input.IsKeyboardFocused) return (null, locked);
            async Task<string> Listed() { v.Cc.Input.Text = "ma"; await World.UntilAsync(() => v.Cc.IsOpen && v.Cc.Suggestions.Items.Count > 1, "the suggestions for ma", 6); await World.SettleAsync(150); return AutomationProperties.GetName((ListBoxItem)v.Cc.Suggestions.SelectedItem); }
            // The rest of the name arrives and the key is pressed inside the 90 ms the list waits before it looks again. A slow directory makes that gap longer.
            string first = await Listed(); v.Cc.Input.Text = "mazzzz"; World.Key(v.Cc.Input, Key.Tab); await World.SettleAsync(400); string tab = $"Cc {Who(v.Cc)}[{v.Cc.Unresolved}]";
            foreach (var p in v.Cc.People.ToList()) v.Cc.Remove(p); v.Cc.Input.Text = ""; v.Cc.Focus(true); await World.SettleAsync(250);
            // Mats Lindgren and Marcus Oyelaran both begin with these two letters. The one who is not at the top of the list is typed in full.
            first = await Listed(); string name = first.StartsWith("Mats", StringComparison.OrdinalIgnoreCase) ? "marcus" : "mats", wanted = name == "mats" ? mats : Mail.Marcus;
            v.Cc.Input.Text = name; World.Key(v.Cc.Input, Key.Enter); await World.SettleAsync(400); string enter = Who(v.Cc);
            return (tab == "Cc [mazzzz]" && (enter.Length == 0 || enter == wanted), $"“ma” listed {first} first. “mazzzz” and Tab gave {tab}; “{name}” and Enter put {(enter.Length == 0 ? "nobody" : enter)} on Cc");
        });

        await Attack("A column of addresses pasted on a line becomes all of those people", async () =>
        {
            var v = await Fresh("Review pasted column"); v.Cc.Focus(true); await World.SettleAsync(80);
            bool? pasted = PasteInto(v.Cc.Input, $"{Mail.Priya}\r\n{Mail.Tom}\r\n{Mail.Leen}"); await World.SettleAsync(300);
            if (pasted != true) return (null, pasted == null ? "This .NET does not let a check paste the way WPF does, and the Windows clipboard belongs to the person at this PC" : locked);
            return (Who(v.Cc) == string.Join(",", new[] { Mail.Priya, Mail.Tom, Mail.Leen }.Order()) && v.Cc.Unresolved.Length == 0, $"three addresses pasted, one to a line as a spreadsheet column copies them. The line read {Lines(v)}");
        });

        await Attack("Two lines of text pasted into the Subject keep the words of both", async () =>
        {
            var v = await Fresh(""); v.SubjectBox.Focus(); await World.SettleAsync(80);
            bool? pasted = PasteInto(v.SubjectBox, "Design route 03\r\nfinal proof for Friday"); await World.SettleAsync(200); string text = v.SubjectBox.Text;
            if (pasted != true) return (null, pasted == null ? "This .NET does not let a check paste the way WPF does, and the Windows clipboard belongs to the person at this PC" : locked);
            return (text.Contains("Design route 03", StringComparison.Ordinal) && text.Contains("final proof for Friday", StringComparison.Ordinal) && !text.AsSpan().ContainsAny("\r\n"), $"the subject read “{text}”");
        });

        // ---- The keyboard among the lines ----

        await Attack("Shift+Tab at the start of the text goes back to the Subject", async () =>
        {
            var v = await main.WriteAsync("Review back to the subject"); await v.Editor.FocusAsync(true); await World.SettleAsync(200);
            var core = v.Editor.CoreWebView2!; await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
            foreach (var type in new[] { "rawKeyDown", "keyUp" }) await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type, modifiers = 8, windowsVirtualKeyCode = 9, key = "Tab", code = "Tab" }));
            await World.SettleAsync(350); var at = FocusManager.GetFocusedElement(main);
            return (ReferenceEquals(at, v.SubjectBox), $"the focus is on {Called(at)}, and the text reads {await v.Editor.ScriptAsync("document.querySelector('[contenteditable]').innerText")}");
        });

        await Attack("Tab goes from To to Cc, as the lines stand, not to the Bcc link first", async () =>
        {
            var v = await main.WriteAsync("Review tab order"); v.To.Focus(true); await World.SettleAsync(80);
            if (!v.To.Input.IsKeyboardFocused) return (null, locked);
            var stops = new List<DependencyObject?>();
            for (int i = 0; i < 6 && Keyboard.FocusedElement is UIElement at && !ReferenceEquals(at, v.SubjectBox); i++) { at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); await World.SettleAsync(40); stops.Add(Keyboard.FocusedElement as DependencyObject); }
            return (stops.Count > 0 && Inside(stops[0], v.Cc), "To, then " + string.Join(", then ", stops.Select(Called)));
        });

        await Attack("Taking the last person off Bcc in a reopened draft leaves the caret among the lines above the text", async () =>
        {
            var v = await main.WriteAsync("Review last blind copy"); var id = v.Id; World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Leen Qasim", Mail.Leen)]); await v.SaveAsync();
            await main.CloseDraftAsync(main.Drafts.First(d => d.Id == id)); await World.SettleAsync(250);
            await w.Desk.OpenDraftAsync(id); await World.UntilAsync(() => main.Compose is { Ready: true } x && x.Id == id && !ReferenceEquals(x, v), "the reopened draft", 20); var again = main.Compose!; await World.SettleAsync(150);
            var chip = World.All<Button>(again.Bcc).First(b => AutomationProperties.GetAutomationId(b) == "Recipient"); chip.Focus(); await World.SettleAsync(80);
            if (!chip.IsKeyboardFocused) return (null, locked);
            World.Key(chip, Key.Back); await World.SettleAsync(250); var at = Keyboard.FocusedElement as DependencyObject;
            return (at is UIElement { IsVisible: true } && Inside(at, again), $"after Backspace on the name the keyboard is on {Called(at)}; the Bcc line is {(again.Bcc.IsVisible ? "still shown" : "gone")}, and the next keys typed go to that place");
        });

        // ---- Nothing lost ----

        await Attack("People and half-typed names stay on their own lines when the draft is opened in a window, closed and opened again", async () =>
        {
            var v = await main.WriteAsync("Review survival"); var id = v.Id; World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Leen Qasim", Mail.Leen)]); v.Cc.Add([new("Tom Ellery", Mail.Tom)]);
            v.To.Input.Text = "half to"; v.Cc.Input.Text = "half cc"; v.Bcc.Input.Text = "half bcc"; await World.SettleAsync(120); string typed = Lines(v);
            var window = await Out(v); string outside = $"{Lines(window.Compose)} {window.Compose.Bcc.IsVisible}"; await Shut(window);
            string kept = Stored(await drafts.GetAsync(id, default));
            await w.Desk.OpenDraftAsync(id); await World.UntilAsync(() => main.Compose is { Ready: true } x && x.Id == id, "the reopened draft", 20); string again = $"{Lines(main.Compose!)} {main.Compose!.Bcc.IsVisible}";
            string want = $"To {Mail.Dana}[half to] Cc {Mail.Tom}[half cc] Bcc {Mail.Leen}[half bcc]";
            return (typed == want && outside == want + " True" && kept == want && again == want + " True", $"typed {typed}; in the window {outside}; stored {kept}; reopened {again}");
        });

        await Attack("Without Save, every kind of change above the text is in the store two seconds later, where a kill would find it", async () =>
        {
            var v = await Fresh(""); var id = v.Id; var late = new List<string>();
            string Shown() => $"{Lines(v)} Subject {v.SubjectBox.Text} From {v.FromMenu().OfType<MenuItem>().First(i => i.IsChecked).Header}";
            async Task Step(string what, Action change)
            {
                change(); await World.SettleAsync(1600); var d = await drafts.GetAsync(id, default);
                string kept = $"{Stored(d)} Subject {d?.Subject} From {d?.From}"; if (kept != Shown()) late.Add($"{what}: stored «{kept}», shown «{Shown()}»");
            }
            await Step("a subject", () => v.SubjectBox.Text = "Review autosave");
            await Step("a person on To", () => v.To.Add([new("Dana Whitfield", Mail.Dana)]));
            await Step("a person on Cc", () => v.Cc.Add([new("Tom Ellery", Mail.Tom)]));
            await Step("a person on Bcc", () => { World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Leen Qasim", Mail.Leen)]); });
            await Step("half a name on To", () => v.To.Input.Text = "half to");
            await Step("half a name on Cc", () => v.Cc.Input.Text = "half cc");
            await Step("half a name on Bcc", () => v.Bcc.Input.Text = "half bcc");
            await Step("a person taken off To", () => v.To.Remove(v.To.People[0]));
            await Step("another sender", () => World.Click(v.FromMenu().OfType<MenuItem>().First(i => (i.Header?.ToString() ?? "").Contains($"<{Mail.Reports}>", StringComparison.OrdinalIgnoreCase))));
            return (late.Count == 0, late.Count == 0 ? Shown() : string.Join("; ", late));
        });

        // ---- Room ----

        await Attack("Forty-five people on To and as many on Cc leave Send, Subject, More and the text where they can be used, and all of them are saved", async () =>
        {
            var v = await main.WriteAsync("Review many people"); var many = Enumerable.Range(1, 45).Select(i => new MailAddress($"Person Number {i}", $"person{i}@many.example")).ToArray();
            v.To.Add(many); v.Cc.Add(many); await World.SettleAsync(350); await v.SaveAsync();
            bool send = Whole(v.SendButton, v), subject = Whole(v.SubjectBox, v), more = Whole(B(v, "Compose.Options"), v);
            return (send && subject && more && v.Editor.ActualHeight >= 120 && v.Draft!.To.Count == 46 && v.Draft.Cc.Count == 45, $"Send whole {send}, Subject whole {subject}, More whole {more}, text {v.Editor.ActualHeight:0} px high, saved {v.Draft!.To.Count}+{v.Draft.Cc.Count}{Room(v)}");
        });

        await Attack("At an ordinary size Send, Subject and More can be clicked from their top edge to their bottom edge, which is the measure of the five checks that follow", async () =>
        {
            var v = await main.WriteAsync("Review ordinary size"); await World.SettleAsync(250);
            bool send = Whole(v.SendButton, v), subject = Whole(v.SubjectBox, v), more = Whole(B(v, "Compose.Options"), v);
            return (send && subject && more, $"window {main.ActualWidth:0}x{main.ActualHeight:0}: Send whole {send}, Subject whole {subject}, More whole {more}{Room(v)}");
        });

        foreach (var (scale, where) in new (double? Scale, string Where)[] { (null, "At the smallest size of the main window"), (1.5, "At 150% text in the smallest main window"), (2.0, "At 200% text in the smallest main window") })
            await Attack($"{where}, Send and More are whole and the text has room", async () =>
            {
                FrameWindow.ForcedTextScale = scale; main.Rescale(); await World.SettleAsync(100); main.Width = main.MinWidth; main.Height = main.MinHeight; await World.SettleAsync(400);
                var v = await main.WriteAsync("Review small"); await World.SettleAsync(350);
                bool send = Whole(v.SendButton, v), more = Whole(B(v, "Compose.Options"), v), subject = Whole(v.SubjectBox, v); double text = v.Editor.ActualHeight;
                return (send && more && text >= 60, $"window {main.ActualWidth:0}x{main.ActualHeight:0}, composer {v.ActualWidth:0}x{v.ActualHeight:0}: Send whole {send}, More whole {more}, Subject whole {subject}, text {text:0} px high{Room(v)}");
            });

        foreach (bool blind in new[] { false, true })
            await Attack(blind ? "A draft window at its smallest size shows Send, the Bcc line and the whole Subject line" : "A draft window at its smallest size shows Send and the whole Subject line", async () =>
            {
                var v = await main.WriteAsync("Review small window"); var window = await Out(v); var o = window.Compose; window.Width = window.MinWidth; window.Height = window.MinHeight; await World.SettleAsync(400);
                if (blind) { World.Click(B(o, "Compose.ShowBcc")); await World.SettleAsync(300); }
                bool send = Whole(o.SendButton, o), subject = Whole(o.SubjectBox, o), line = !blind || Whole(o.Bcc.Input, o);
                return (send && subject && line, $"window {window.ActualWidth:0}x{window.ActualHeight:0}: Send whole {send}, Subject whole {subject}{(blind ? $", Bcc whole {line}" : "")}, text {o.Editor.ActualHeight:0} px high{Room(o)}");
            });

        suite.Equal(errors, World.Unhandled.Count, "Review: no unhandled errors during the attacks");
    }

    // ---- Low windows -------------------------------------------------------------------------------------------------
    // What the fixes after that review have to hold: in a low window the lines above the text close up, the text gives way to them, and when
    // that is not enough they scroll a whole line at a time. No control of theirs is ever in sight by half.

    /// <summary>How many outcomes the low windows report. Minimum counts on them.</summary>
    protected const int Low = 5;

    static ScrollViewer LinesOf(ComposeView v) => World.All<ScrollViewer>(v).First(s => World.All<Button>(s).Contains(v.SendButton));
    /// <summary>The controls above the text that are in sight by half: one of their two edges can be clicked and the other can't.</summary>
    static List<string> Halves(ComposeView v)
    {
        bool Hit(FrameworkElement e, double y) { var at = At(e, v); double x = at.Left + at.Width / 2; return x >= 0 && x <= v.ActualWidth && y >= 0 && y <= v.ActualHeight && v.InputHitTest(new Point(x, y)) is DependencyObject hit && Inside(hit, e); }
        FrameworkElement[] all = [B(v, "Compose.Discard"), B(v, "Compose.Close"), B(v, "Compose.From"), v.SendButton, v.To.Input, v.Cc.Input, v.Bcc.Input, v.SubjectBox, .. World.All<Button>(v.Files)];
        return all.Where(e => e.IsVisible && e.ActualHeight >= 8).Where(e => { var at = At(e, v); return Hit(e, at.Top + 3) != Hit(e, at.Bottom - 3); }).Select(e => AutomationProperties.GetAutomationId(e) is { Length: > 0 } id ? id : AutomationProperties.GetName(e)).ToList();
    }
    static async Task WheelAsync(ScrollViewer lines, bool down)
    {
        lines.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, down ? -120 : 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = lines });
        await World.SettleAsync(150);
    }

    async Task LowWindowsAsync(Suite suite, World w, MainWindow main)
    {
        async Task Tidy()
        {
            if (FrameWindow.ForcedTextScale != null) { FrameWindow.ForcedTextScale = null; main.Rescale(); }
            foreach (var id in w.Desk.Windows.OfType<DraftWindow>().Select(x => x.Draft).Concat(main.Drafts.Select(d => d.Id)).ToList()) await w.Desk.DiscardAsync(id);
            main.Width = 1440; main.Height = 900; await World.SettleAsync(250);
        }
        async Task Smallest(double? scale) { FrameWindow.ForcedTextScale = scale; main.Rescale(); await World.SettleAsync(100); main.Width = main.MinWidth; main.Height = main.MinHeight; await World.SettleAsync(400); }
        try
        {
            // The smallest main window: nothing scrolls, because the lines close up and the text gives way.
            await Tidy(); await Smallest(null);
            var v = await main.WriteAsync("Low window"); await World.SettleAsync(350); var lines = LinesOf(v);
            bool whole = new FrameworkElement[] { B(v, "Compose.From"), B(v, "Compose.Close"), v.SendButton, v.SubjectBox, B(v, "Compose.Options") }.All(e => Whole(e, v));
            suite.Check(whole && lines.ScrollableHeight < 1 && v.Editor.ActualHeight >= 60 && Halves(v).Count == 0, "In the smallest main window every line from the sender to the subject is whole without scrolling, and the text has given way to them",
                $"composer {v.ActualWidth:0}x{v.ActualHeight:0}, whole {whole}, to scroll {lines.ScrollableHeight:0}, text {v.Editor.ActualHeight:0}, by half: {string.Join(", ", Halves(v))}");
            await Writing.BothAsync(suite, w, main, "composer-smallest");

            // With Bcc every line still fits. A file under them is one too many: then they scroll by whole lines.
            World.Click(B(v, "Compose.ShowBcc")); await World.SettleAsync(300);
            var seen = new List<string> { $"at rest: Send {Whole(v.SendButton, v)}, Bcc {Whole(v.Bcc.Input, v)}, by half [{string.Join(", ", Halves(v))}]" };
            bool rest = Whole(v.SendButton, v) && Whole(v.Bcc.Input, v) && Whole(v.SubjectBox, v) && Halves(v).Count == 0 && lines.ScrollableHeight < 1 && v.Editor.ActualHeight >= 60;
            await Writing.BothAsync(suite, w, main, "composer-smallest-bcc");
            string extra = Path.Combine(suite.Folder("attach-smallest"), "Route 03 notes.txt"); await File.WriteAllTextAsync(extra, "Notes"); ComposeView.Picked = () => [extra];
            World.Click(B(v, "Compose.Attach")); ComposeView.Picked = null; await World.UntilAsync(() => v.Files.Items.Count == 1, "the attached file"); await World.SettleAsync(250);
            bool more = lines.ScrollableHeight > 1 && Whole(v.SendButton, v) && Halves(v).Count == 0;
            await WheelAsync(lines, true); bool down = World.All<Button>(v.Files).FirstOrDefault(b => b.IsVisible) is { } held && Whole(held, v) && Halves(v).Count == 0 && lines.VerticalOffset > 1;
            seen.Add($"one step down: offset {lines.VerticalOffset:0} of {lines.ScrollableHeight:0}, Subject {Whole(v.SubjectBox, v)}, by half [{string.Join(", ", Halves(v))}]");
            await WheelAsync(lines, false); bool up = Whole(B(v, "Compose.From"), v) && Whole(B(v, "Compose.Close"), v) && Halves(v).Count == 0 && lines.VerticalOffset < 1;
            seen.Add($"one step up: offset {lines.VerticalOffset:0}, by half [{string.Join(", ", Halves(v))}]");
            suite.Check(rest && more && down && up, "With Bcc as well every line is whole in the smallest main window. A file under them is too many: then they scroll one whole line at a time, and none is ever in sight by half", string.Join("; ", seen));

            // Large text in the same window: Send and the people stay, and the subject comes whole when the caret goes there.
            await Tidy(); await Smallest(1.5);
            v = await main.WriteAsync("Low window, large text"); await World.SettleAsync(350); lines = LinesOf(v);
            bool first = Whole(v.SendButton, v) && Whole(B(v, "Compose.Options"), v) && Halves(v).Count == 0 && v.Editor.ActualHeight >= 60; string at = $"at rest: Send {Whole(v.SendButton, v)}, text {v.Editor.ActualHeight:0}, by half [{string.Join(", ", Halves(v))}]";
            await Writing.BothAsync(suite, w, main, "composer-smallest-150");
            v.SubjectBox.Focus(); await World.SettleAsync(300);
            const string id = "At 150% text in the smallest main window Send and the people are whole, and the caret brings the Subject whole into sight";
            if (!v.SubjectBox.IsKeyboardFocused) { skipped++; suite.Untested(id, "This window can't take the keyboard now, as happens while Windows is locked"); }
            else suite.Check(first && Whole(v.SubjectBox, v) && Whole(v.SendButton, v) && Halves(v).Count == 0, id, $"{at}; Subject {v.SubjectBox.ActualWidth:0} wide beside {World.ById<TextBlock>(v, "Compose.Saved").ActualWidth:0}; with the caret in Subject: offset {lines.VerticalOffset:0} of {lines.ScrollableHeight:0}, Subject {Whole(v.SubjectBox, v)}, by half [{string.Join(", ", Halves(v))}]");

            // The smallest window of its own, with Bcc and a file: the file scrolls before the text loses its room.
            await Tidy();
            v = await main.WriteAsync("Low window of its own"); var draft = v.Id; World.Click(B(v, "Compose.ShowBcc")); v.Bcc.Add([new("Priya Raman", Mail.Priya)]);
            string file = Path.Combine(suite.Folder("attach-low"), "Route 03 notes.txt"); await File.WriteAllTextAsync(file, "Notes"); ComposeView.Picked = () => [file];
            World.Click(B(v, "Compose.Attach")); await World.UntilAsync(() => v.Files.Items.Count == 1, "the attached file"); ComposeView.Picked = null;
            World.Click(B(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == draft && d.Compose.Ready), "the window", 20);
            var window = w.Desk.Windows.OfType<DraftWindow>().Single(d => d.Draft == draft); v = window.Compose; window.Width = window.MinWidth; window.Height = window.MinHeight; await World.SettleAsync(400); lines = LinesOf(v);
            bool form = new FrameworkElement[] { B(v, "Compose.From"), B(v, "Compose.Discard"), v.SendButton, v.Bcc.Input, v.SubjectBox, B(v, "Compose.Options") }.All(e => Whole(e, v));
            string small = $"window {window.ActualWidth:0}x{window.ActualHeight:0}: lines whole {form}, text {v.Editor.ActualHeight:0}, by half [{string.Join(", ", Halves(v))}]"; bool before = form && v.Editor.ActualHeight > ThreeLines && Halves(v).Count == 0;
            foreach (var theme in new[] { "Dark", "Light" }) { w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(200); await World.ShotAsync(window, Path.Combine(suite.Evidence, $"composer-window-smallest-{theme.ToLowerInvariant()}.png")); }
            for (int i = 0; i < 6 && lines.VerticalOffset < lines.ScrollableHeight - 1; i++) await WheelAsync(lines, true);
            var chip = World.All<Button>(v.Files).FirstOrDefault(b => b.IsVisible);
            suite.Check(before && chip != null && Whole(chip, v) && Halves(v).Count == 0, "In the smallest window of its own the lines from the sender to the subject are whole with Bcc shown, the file under the tools is in sight, and the text keeps three lines",
                $"{small}; scrolled to the end: offset {lines.VerticalOffset:0} of {lines.ScrollableHeight:0}, file whole {chip != null && Whole(chip, v)}, by half [{string.Join(", ", Halves(v))}]");

            // 960 wide and low: the strip stands beside From. Made taller, it stays there, and the tools have their two rows again.
            await Tidy(); main.Width = 960; main.Height = 520; await World.SettleAsync(350);
            v = await main.WriteAsync("Low window at 960"); await World.SettleAsync(350);
            Rect from = At(B(v, "Compose.From"), v), close = At(B(v, "Compose.Close"), v), send = At(v.SendButton, v);
            bool beside = close.Top < from.Bottom && close.Bottom > from.Top && close.Bottom <= At(v.To, v).Top + 1 && v.Standing == ToolBand.Shape.Low && Cut(v).Count == 0 && Halves(v).Count == 0 && Whole(v.SubjectBox, v) && v.Editor.ActualHeight > 100;
            string low = $"960x520: From {from.Top:0}-{from.Bottom:0}, Close {close.Top:0}-{close.Bottom:0}, {v.Standing}, text {v.Editor.ActualHeight:0}";
            await Writing.BothAsync(suite, w, main, "composer-960-low");
            main.Height = 700; await World.SettleAsync(400); from = At(B(v, "Compose.From"), v); close = At(B(v, "Compose.Close"), v);
            suite.Check(beside && close.Top < from.Bottom && close.Bottom > from.Top && v.Standing != ToolBand.Shape.Low && Cut(v).Count == 0, "A low window at 960 wide has the ways out of the draft beside From and the text keeps its room, and a taller one keeps them there and gives the tools their two rows again",
                $"{low}; 960x700: From {from.Top:0}-{from.Bottom:0}, Close {close.Top:0}-{close.Bottom:0}, {v.Standing}");
        }
        finally { ComposeView.Picked = null; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await Tidy(); }
    }
}
