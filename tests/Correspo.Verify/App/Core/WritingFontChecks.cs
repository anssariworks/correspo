using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Correspo.Surface;
using Correspo.Shell;
using Microsoft.Win32;

namespace Correspo.Verify;

/// <summary>A font that is offered is there, and is what the text is really drawn in. One that is missing says so.</summary>
sealed class WritingFontChecks : IChecks
{
    public string Area => "Fonts for writing";
    public int Minimum => 18;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        try { await FontsAsync(suite); await JourneyAsync(suite); } finally { WritingFonts.Pretend.Clear(); }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors with fonts");
    }
    /// <summary>
    /// One email from the first word to the answer: typed, pasted from other programs, sent, received, read, and quoted. Text that is pasted without a font looks right where it is written,
    /// because the editor lends it the user's own. In the email there is nobody to lend it, so each paragraph has to say it.
    /// </summary>
    static async Task JourneyAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "font-journey", prefs: p => { p.Theme = "Light"; p.Font = "Segoe UI"; p.FontSize = 12; p.Paste = PasteMode.Merge; }); var main = w.Main; await w.IndexedAsync(); const string subject = "The same font everywhere";
        var v = await main.WriteAsync(subject); await v.Editor.TypeAsync(" Harbour typed");
        foreach (var (what, html) in new[]
        {
            ("Word", "<html xmlns:o='urn:schemas-microsoft-com:office:office'><head><style>p.MsoNormal{font-size:11.0pt;font-family:'Aptos',sans-serif}</style></head><body><!--StartFragment--><p class=MsoNormal>Harbour from Word</p><p class=MsoNormal><b>Harbour in bold</b></p><!--EndFragment--></body></html>"),
            ("a web page", "<div>Harbour from a page</div><ul><li>Harbour in a list</li></ul><table><tr><td>Harbour in a cell</td></tr></table>"),
            ("an email", "<div style='font-family:\"Times New Roman\";font-size:10pt'><div>Harbour from an email</div></div><blockquote>Harbour quoted</blockquote>")
        })
        {
            await v.Editor.CoreWebView2!.ExecuteScriptAsync($$"""(() => { const d = new DataTransfer(); d.setData('text/html', {{JsonSerializer.Serialize(html)}}); document.querySelector('[contenteditable]').dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()""");
            await World.SettleAsync(150); await World.UntilAsync(() => !v.Editor.Pasting, "the paste from " + what);
        }
        async Task<string> Seen(Microsoft.Web.WebView2.Core.CoreWebView2? page) => JsonSerializer.Deserialize<string>(await page!.ExecuteScriptAsync("""
            (() => { const phrases = ['Harbour typed', 'Harbour from Word', 'Harbour in bold', 'Harbour from a page', 'Harbour in a list', 'Harbour in a cell', 'Harbour from an email', 'Harbour quoted']; const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT), all = []; for (let n; n = w.nextNode();) for (const p of phrases) if (n.data.includes(p)) { const s = getComputedStyle(n.parentElement); all.push(p + ' = ' + s.fontFamily.split(',')[0].replace(/["']/g, '') + ' ' + Math.round(parseFloat(s.fontSize) * .75 * 10) / 10); } return all.join('; '); })()
            """))!;
        string written = await Seen(v.Editor.CoreWebView2); var each = written.Split("; "); suite.Check(each.Length == 8 && each.All(t => t.EndsWith(" = Segoe UI 12", StringComparison.Ordinal)), "typed or pasted from three programs, everything is in the user's font", written);
        World.Click(v.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count == 1, "the delivery", 20); string sent = w.Received(Mail.Dana, subject).Single().Mime.HtmlBody ?? "";
        // What another program shows that lends nothing: the email alone in an empty page.
        main.ShowLatest(); await main.NavigateAsync(main.Place with { Filter = BoxFilter.Sent }); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == subject && !r.Key.IsLocalDraft), "the sent email", 20); await main.OpenAsync(main.Rows.First(r => r.Header.Subject == subject)); await World.SettleAsync(400);
        string bare = JsonSerializer.Deserialize<string>(await main.Reader.Body.CoreWebView2!.ExecuteScriptAsync($$"""
            (() => { const page = new DOMParser().parseFromString({{JsonSerializer.Serialize(sent)}}, 'text/html'), w = page.createTreeWalker(page.body, NodeFilter.SHOW_TEXT), all = []; const phrases = ['Harbour typed', 'Harbour from Word', 'Harbour in bold', 'Harbour from a page', 'Harbour in a list', 'Harbour in a cell', 'Harbour from an email', 'Harbour quoted']; for (let n; n = w.nextNode();) for (const p of phrases) if (n.data.includes(p)) { let font = '', size = ''; for (let e = n.parentElement; e; e = e.parentElement) { font ||= e.style.fontFamily; size ||= e.style.fontSize; } all.push(p + ' = ' + font.split(',')[0].replace(/["']/g, '') + ' ' + parseFloat(size)); } return all.join('; '); })()
            """))!;
        suite.Equal(written, bare, "the email itself says it for every line, so other programs show it too"); suite.Equal(written, await Seen(main.Reader.Body.CoreWebView2), "it is read as it was written"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "font-read.png"));
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); v = await main.ComposerAsync(); await World.SettleAsync(400); suite.Equal(written, await Seen(v.Editor.CoreWebView2), "and quoted in an answer as it was written"); await main.CloseDraftAsync(main.Drafts.Single());
    }
    static async Task FontsAsync(Suite suite)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew(); var offered = WritingFonts.Offered; suite.Metric("asking Windows for all fonts of the list", $"{watch.Elapsed.TotalMilliseconds:0.0} ms"); suite.Check(watch.ElapsedMilliseconds < 60, "asking for the fonts takes no time worth mentioning");
        suite.Check(offered.Length >= 6 && offered.All(WritingFonts.Has) && !WritingFonts.Has("No Such Letters") && !WritingFonts.Has("") && WritingFonts.Has("sans-serif"), "only fonts that are there are offered", string.Join(", ", offered));
        suite.Metric("fonts offered on this PC", $"{offered.Length}: {string.Join(", ", offered)}"); suite.Equal("Georgia, Times New Roman, serif | Consolas, Courier New, monospace | Aptos, Calibri, Segoe UI, sans-serif | Calibri, Segoe UI, sans-serif", string.Join(" | ", new[] { "Georgia", "Consolas", "Aptos", "Calibri" }.Select(WritingFonts.With)), "each font goes with something that stands in for it, of its own kind");

        await using var w = await World.OpenAsync(suite, "fonts", prefs: p => { p.Theme = "Light"; p.Font = "Segoe UI"; }); var main = w.Main; await w.IndexedAsync();
        World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(); await World.SettleAsync(300); var box = World.ById<ComboBox>(v, "Format.Font");
        suite.Check(box.Items.Cast<string>().SequenceEqual(offered), "the list above a message has those fonts", string.Join(", ", box.Items.Cast<string>()));
        async Task<bool> Drawn(string font) => JsonSerializer.Deserialize<bool>(await v.Editor.CoreWebView2!.ExecuteScriptAsync($$"""
            (() => { const c = document.createElement('canvas').getContext('2d'), wide = f => { c.font = '72px ' + f; return c.measureText('Harbour plan, 1928 أهلاً').width; }; return ['monospace', 'serif', 'cursive'].some(kind => wide({{JsonSerializer.Serialize("\"" + font + "\", ")}} + kind) !== wide(kind)); })()
            """));
        foreach (var font in offered) suite.Check(await Drawn(font), $"{font} is really drawn where the message is written"); suite.Check(!await Drawn("No Such Letters"), "and a font that isn't there is noticed");

        // Chosen from the list, it is written with its substitutes, and the email that leaves says the same.
        await v.Editor.InsertHtmlAsync("<p>Written in Georgia</p>"); await v.Editor.ExecAsync(Correspo.Surface.EditorCommand.SelectAll); box.SelectedItem = "Georgia"; await World.SettleAsync(300); string html = await v.Editor.HtmlAsync();
        suite.Check(html.Contains("Georgia", StringComparison.Ordinal) && html.Contains("Times New Roman", StringComparison.Ordinal) && html.Contains("serif", StringComparison.Ordinal), "a font from the list is written with what stands in for it", html); suite.Check(box.Text == "Georgia" && box.ToolTip == null, "and the box shows its own name", box.Text);

        // A font of somebody else's PC.
        await v.Editor.InsertHtmlAsync("<p style=\"font-family:'No Such Letters',Calibri\">From another PC</p>"); await v.Editor.ExecAsync(Correspo.Surface.EditorCommand.SelectAll); v.Editor.Focus(); await World.SoonAsync(() => box.Text == "No Such Letters");
        suite.Check(box.Text == "No Such Letters" && box.ToolTip as string == ComposeView.Missing("No Such Letters") && AutomationProperties.GetHelpText(box).Contains("isn’t on this PC", StringComparison.Ordinal), "a font this PC lacks keeps its name, and the box says that another is shown", $"{box.Text} {box.ToolTip}"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "font-missing.png"));
        await v.Editor.ExecAsync(Correspo.Surface.EditorCommand.SelectAll); box.SelectedItem = "Arial"; await World.SoonAsync(() => box.ToolTip == null); suite.Check(box.ToolTip == null && box.Text == "Arial", "with another font the note is gone", box.Text); await main.CloseDraftAsync(main.Drafts.Single());

        // One that was installed for this person alone, as Aptos would be. Windows keeps those elsewhere, and not every program looks there.
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Fonts"))
        {
            var own = (key?.GetValueNames() ?? []).Select(n => n.Split(" (")[0]).FirstOrDefault(n => WritingFonts.Has(n) && !new Typeface("Calibri").FontFamily.Source.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (own == null) suite.Untested("a font installed for one person is drawn everywhere", "nobody installed one on this PC");
            else
            {
                World.Click(main.CommandButton(MailCommand.New)); v = await main.ComposerAsync(); await World.SettleAsync(300); suite.Check(await Drawn(own), "a font installed for one person is drawn where the message is written"); await main.CloseDraftAsync(main.Drafts.Single());
                double Wide(string family) => new FormattedText("Harbour plan, 1928", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family), 72, Brushes.Black, 1).Width;
                suite.Check(Math.Abs(Wide(own + ", Calibri") - Wide("Calibri")) > 0.5, "and in the sample of the preferences");
            }
        }

        // The preferences, on a PC without Aptos and after it was installed.
        WritingFonts.Pretend[WritingFonts.Aptos] = false; suite.Check(!WritingFonts.Offered.Contains(WritingFonts.Aptos) && WritingFonts.Usual == "Calibri" && new Settings().Font == "Calibri", "without Aptos it isn't offered, and a new Correspo writes in Calibri"); w.Desk.Pref.Font = WritingFonts.Aptos;
        var p = await w.OpenPreferencesAsync("Writing"); var list = World.ById<ComboBox>(p, "Writing.Font"); var get = World.ById<Button>(p, "Writing.Aptos"); string Now() => (string)((ComboBoxItem)list.SelectedItem).Content;
        suite.Check(Now() == "Aptos (not on this PC)" && get.IsVisible, "a font chosen on another PC is named as missing, with the way to get it", Now()); await World.ShotAsync(p, Path.Combine(suite.Evidence, "font-preferences.png"));
        WritingFonts.Pretend[WritingFonts.Aptos] = true; typeof(Window).GetMethod("OnActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(p, [EventArgs.Empty]); await World.SettleAsync(100);
        suite.Check(Now() == "Aptos" && !get.IsVisible && list.Items.Count == WritingFonts.Offered.Length && p.Draft.Font == WritingFonts.Aptos, "once it is installed, coming back is enough", $"{Now()} {list.Items.Count}"); suite.Equal("Aptos", WritingFonts.Usual, "and a new Correspo would write in it"); p.Close();
    }
}
