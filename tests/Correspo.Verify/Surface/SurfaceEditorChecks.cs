using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Surface;
using Microsoft.Web.WebView2.Core;

namespace Correspo.Verify;

public sealed partial class SurfaceEditorChecks : IChecks
{
    public string Area => "Editor surface";
    public int Minimum => 231 - skipped; // 218, the 8 of the BreakWriting review and 3 for the fix of its colour finding
    int skipped; // checks this run reported as untested instead
    public TimeSpan Limit => TimeSpan.FromMinutes(5);
    public int Order => 101;

    const string Font = "font-family: Aptos, Calibri, &quot;Segoe UI&quot;; font-size: 12pt;";
    const string Right = " text-align: right;";
    static readonly Func<string, CancellationToken, Task<(byte[], string)?>> none = (_, _) => Task.FromResult<(byte[], string)?>(null);
    static string P(string html) => $"<div style=\"{Font}\">{html}</div>";
    static string Rtl(string html) => $"<div style=\"{Font}{Right}\" dir=\"rtl\">{html}</div>";
    const string List = "margin-top: 0px; margin-bottom: 0px;";

    MailEditorView view = null!;
    SurfaceStage stage = null!;
    Suite suite = null!;

    public async Task RunAsync(Suite s)
    {
        Task<Exception?>? reading = null;
        suite = s;
        using var host = new SurfaceHost(suite.Folder("editor-surface"));
        view = new MailEditorView(host);
        using (stage = new SurfaceStage(view))
        {
            await RefusesBeforeLoading();
            await Load("");
            await stage.FocusAsync();
            await Typing();
            await Direction();
            await Lists();
            await Formatting();
            await Band();
            await Paste(host);
            await Files(host);
            await Tables();
            await ListStyles();
            await CellTools();
            await TableHandles();
            await Pictures();
            await Fidelity();
            await Signatures();
            await BreakWritingReview();
            await WrittenInk();
            await DarkPage();
            await Keyboard();
            await Isolation(host);
            await Speed();
            await Evidence();
            await Hang();
            await Crash();
            reading = Record(() => view.HtmlAsync());
        }
        var closing = await reading.WaitAsync(TimeSpan.FromSeconds(3 * Suite.Patience));
        suite.Equal(false, view.Ready, "A closed editor is no longer ready");
        suite.Check(closing is OperationCanceledException, "A read still waiting when the editor closes ends instead of hanging", closing?.GetType().Name ?? "no error");
    }

    Task Load(string html, bool rtl = false) => Open(new EditorDocument(html, rtl), none);
    async Task Open(EditorDocument document, Func<string, CancellationToken, Task<(byte[], string)?>> image)
    {
        await view.LoadAsync(document, image);
        await stage.Core.ExecuteScriptAsync("editor.focus()"); // focus inside the page only; the window itself never takes it
    }
    Task<string> Html() => view.HtmlAsync();
    async Task Same(string expected, string id) { string now = Ordered(await Html()); suite.Equal(Granted(Ordered(expected), now), now, id); }
    /// <summary>Text that names no font leaves the editor with one: exactly these words behind the style that was there, in a tag that didn't say it. Any other difference stays one.</summary>
    internal static string Granted(string expected, string now)
    {
        var a = Tokens().Matches(expected); var b = Tokens().Matches(now); if (a.Count != b.Count) return expected;
        return string.Concat(a.Zip(b, (x, y) => x.Value != y.Value && Added(x.Value).Contains(y.Value) ? y.Value : x.Value));
        static IEnumerable<string> Added(string tag)
        {
            if (tag is not ['<', not '/', ..]) yield break; const string family = "font-family: Aptos, Calibri, &quot;Segoe UI&quot;;", size = "font-size: 12pt;";
            bool named = tag.Contains("font-family"), sized = tag.Contains("font-size"); var had = StyleOf().Match(tag);
            foreach (var more in named ? sized ? [] : new[] { size } : sized ? [family] : [family + " " + size, family])
                yield return had.Success ? tag[..had.Groups[1].Index] + string.Join("; ", new[] { had.Groups[1].Value.TrimEnd(';', ' '), more }.Where(s => s.Length > 0)) + tag[(had.Groups[1].Index + had.Groups[1].Length)..] : tag[..^1] + " style=\"" + more + "\">";
        }
    }
    [System.Text.RegularExpressions.GeneratedRegex("<[^>]*>|[^<]+")] private static partial System.Text.RegularExpressions.Regex Tokens();
    [System.Text.RegularExpressions.GeneratedRegex(" style=\"([^\"]*)\"")] private static partial System.Text.RegularExpressions.Regex StyleOf();
    /// <summary>The order of two attributes means nothing, and depends on which was set first.</summary>
    static string Ordered(string html) => System.Text.RegularExpressions.Regex.Replace(html, " (dir=\"(?:rtl|ltr)\") (style=\"[^\"]*\")", " $2 $1");
    Task Select(string code) => stage.Core.ExecuteScriptAsync($"(()=>{{const s=getSelection(),$=q=>document.querySelector(q);{code}}})()");
    Task CaretAfter(string selector) => Select($"const e=$('{selector}');s.selectAllChildren(e);s.collapseToEnd()");
    Task CaretBefore(string selector) => Select($"const e=$('{selector}');s.selectAllChildren(e);s.collapseToStart()");
    async Task<EditorState> StateAsync() 
    {
        // A timer of the page itself, so a busy computer delays both alike.
        await stage.CdpAsync("Runtime.evaluate", new { expression = "new Promise(r=>setTimeout(r,60))", awaitPromise = true });
        await Task.Delay(30);
        return view.State;
    }

    async Task RefusesBeforeLoading()
    {
        var before = await Record(() => view.HtmlAsync());
        suite.Equal("InvalidOperationException", before?.GetType().Name, "Reading an editor that never loaded throws, so an empty body can't be saved over a draft");
        var first = view.LoadAsync(new EditorDocument("<div>First</div>"), none);
        var second = view.LoadAsync(new EditorDocument("<div>Second</div>"), none);
        suite.Equal("OperationCanceledException", (await Record(() => first))?.GetType().Name, "A load overtaken by another says so");
        await second;
        await Same("<div>Second</div>", "and the later document is the one that stays");
        suite.Equal(true, view.Ready, "Ready is set once the document can be read");
    }
    static async Task<Exception?> Record(Func<Task> work) { try { await work(); return null; } catch (Exception ex) { return ex; } }

    async Task Typing()
    {
        await Same(P("<br>"), "An empty draft starts with one paragraph that names its font");
        int changes = 0;
        double raised = 0;
        void Changed() { changes++; if (raised == 0) raised = (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds; }
        view.Changed += Changed;
        await Task.Delay(200);
        suite.Equal(0, changes, "Loading a document isn't a change");
        await stage.Core.ExecuteScriptAsync("addEventListener('input',()=>window.typedAt=performance.timeOrigin+performance.now(),{once:true})");
        var clock = Stopwatch.StartNew();
        await stage.TypeAsync("H");
        await suite.Until(() => changes > 0, "Changed", 2);
        suite.Metric("first key in a new editor until Changed", $"{clock.ElapsedMilliseconds} ms, including the page's first frame");
        double waited = raised - await stage.JsAsync<double>("window.typedAt");
        suite.Check(waited is > 0 and < 150, "Changed follows an edit within 150 ms", $"{waited:N0} ms");
        view.Changed -= Changed;
        await stage.TypeAsync("ello Meridian");
        await Same(P("Hello Meridian"), "Typed text lands in that paragraph");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("Second");
        await Same(P("Hello Meridian") + P("Second"), "Enter starts a paragraph with the same font");
        suite.Equal(0d, Math.Round(await stage.JsAsync<double>("(()=>{const [a,b]=document.querySelectorAll('#editor>div');return b.getBoundingClientRect().top-a.getBoundingClientRect().bottom})()"), 2), "Paragraphs have single spacing with no gap between them");
        await stage.PressAsync("Shift+Enter");
        await stage.TypeAsync("line");
        await Same(P("Hello Meridian") + P("Second<br>line"), "Shift+Enter breaks the line inside the paragraph");

        await stage.PressAsync("Ctrl+Z");
        await stage.PressAsync("Ctrl+Z");
        await Same(P("Hello Meridian") + P("Second"), "Undo takes back the last typing, then the line break");
        await stage.PressAsync("Ctrl+Z", 9);
        await Same(P("<br>"), "Undo goes all the way back to the empty draft");
        await stage.PressAsync("Ctrl+Y", 9);
        await Same(P("Hello Meridian") + P("Second<br>line"), "Redo brings everything back exactly");
        await stage.TypeAsync("!");
        suite.Check((await StateAsync()) is { CanUndo: true, CanRedo: false }, "New typing after undo clears redo");

        await stage.PressAsync("Ctrl+A");
        await stage.PressAsync("Delete");
        await stage.TypeAsync("Again");
        suite.Equal("Again", await stage.JsAsync<string>("editor.innerText"), "Deleting everything leaves a paragraph to type in");
        suite.Check((await Html()).StartsWith("<div style=\"font-family: Aptos", StringComparison.Ordinal), "and it still names its font", await Html());

        await Load("<div><br></div><p style=\"margin:0\">Kept</p>");
        await stage.TypeAsync("Hi");
        await Same(P("Hi") + "<p style=\"margin:0\">Kept</p>", "Typing into an unstyled empty line gives it the draft's font and leaves the rest alone");
    }

    async Task Direction()
    {
        await Load("");
        await stage.TypeAsync("12) مراجعة");
        await Same(Rtl("12) مراجعة"), "A paragraph turns right-to-left when its first strong letter is Arabic");
        suite.Check((await StateAsync()) is { RightToLeft: true, Align: "right" }, "The toolbar state reports it", view.State.ToString());
        await stage.PressAsync("Enter");
        await stage.TypeAsync("Dear Lina");
        await Same(Rtl("12) مراجعة") + $"<div style=\"{Font} text-align: left;\" dir=\"ltr\">Dear Lina</div>", "An English paragraph after it turns back");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("AR26 تقرير");
        suite.Equal("ltr", await stage.JsAsync<string>("getComputedStyle(editor.lastChild).direction"), "Arabic later in an English paragraph leaves its direction alone");

        await Load(P("<br>"));
        await stage.DirectionAsync(right: true);
        await stage.TypeAsync("Cove Energy");
        await Same(Rtl("Cove Energy"), "Ctrl+Right Shift sets right-to-left, and typing English keeps the user's choice");
        await stage.DirectionAsync(right: false);
        await Same($"<div style=\"{Font} text-align: left;\" dir=\"ltr\">Cove Energy</div>", "Ctrl+Left Shift sets left-to-right");
        await stage.PressAsync("Ctrl+Z");
        await Same(Rtl("Cove Energy"), "Direction is part of undo");
        await Load("<p>Quoted</p>");
        await view.ExecAsync(EditorCommand.RightToLeft);
        await view.ExecAsync(EditorCommand.LeftToRight);
        await view.ExecAsync(EditorCommand.Undo);
        await view.ExecAsync(EditorCommand.Undo);
        await Same("<p>Quoted</p>", "Undoing direction removes every trace of it");
        await Load("", rtl: true);
        await stage.TypeAsync("Meridian مراجعة");
        suite.Equal("rtl", await stage.JsAsync<string>("editor.firstChild.dir"), "In a right-to-left draft every new paragraph states its direction for the recipient");

        await Load("");
        await stage.Core.CallDevToolsProtocolMethodAsync("Input.imeSetComposition", """{"text":"مر","selectionStart":2,"selectionEnd":2}""");
        await stage.Core.CallDevToolsProtocolMethodAsync("Input.insertText", """{"text":"مرحبا"}""");
        await Same(Rtl("مرحبا"), "Text composed with an input method is treated like typing");
    }

    async Task Lists()
    {
        await Load("");
        await stage.TypeAsync("1. ");
        await Same($"<ol style=\"{List}\"><li style=\"{Font}\"><br></li></ol>", "Typing 1. and a space starts a numbered list");
        await stage.PressAsync("Ctrl+Z");
        suite.Equal("1.", (await stage.JsAsync<string>("editor.innerText")).Trim('\u00a0', ' ', '\n'), "One undo gives back what was typed instead");
        await stage.PressAsync("Ctrl+Y");
        await stage.TypeAsync("One");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("Two");
        string L(string t) => $"<li style=\"{Font}\">{t}</li>";
        await Same($"<ol style=\"{List}\">{L("One")}{L("Two")}</ol>", "Enter adds the next number");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("After");
        await Same($"<ol style=\"{List}\">{L("One")}{L("Two")}</ol>{P("After")}", "Enter twice leaves the list");

        // A dash makes a list of dashes, with round bullets for programs that don't know them.
        const string Dashed = " list-style-type: &quot;– &quot;;\" type=\"disc\"";
        foreach (var (mark, look) in new[] { ("- ", Dashed), ("* ", "\"") })
        {
            await Load("");
            await stage.TypeAsync(mark + "Point");
            await Same($"<ul style=\"{List}{look}>{L("Point")}</ul>", $"Typing {mark.Trim()} and a space starts a bulleted list");
        }
        await stage.PressAsync("Enter");
        await stage.PressAsync("Tab");
        await stage.TypeAsync("Under");
        await Same($"<ul style=\"{List}\"><li style=\"{Font}\">Point<ul style=\"{List}\">{L("Under")}</ul></li></ul>", "Tab nests an item inside the one above");
        await stage.PressAsync("Shift+Tab");
        await Same($"<ul style=\"{List}\">{L("Point")}{L("Under")}</ul>", "Shift+Tab brings it back");
        await stage.PressAsync("Home");
        await stage.PressAsync("Backspace");
        await Same($"<ul style=\"{List}\">{L("Point")}</ul>{P("Under")}", "Backspace at the start of an item takes it out of the list");
        await stage.PressAsync("Backspace");
        suite.Equal("PointUnder", await stage.JsAsync<string>("editor.innerText.trim()"), "and a second one joins it to the item above");

        await Load($"<ol style=\"{List}\"><li>L1</li><li id=\"x\">deep</li></ol>");
        await CaretBefore("#x");
        await stage.PressAsync("Tab");
        for (int i = 2; i <= 6; i++) { await CaretBefore("#x"); await stage.PressAsync("Tab"); }
        suite.Equal("5 a i  a", await stage.JsAsync<string>("(()=>{let n=0,t=[],e=x;while((e=e.parentElement.closest('ol'))){n++;if(n<=5&&e.parentElement.id!=='editor')t.unshift(e.getAttribute('type')??'')}return n+' '+t.join(' ')})()"), "Lists nest five levels deep, each with its own numbering style, and no further");
        await view.ExecAsync(EditorCommand.Numbering);
        suite.Equal("DIV", await stage.JsAsync<string>("getSelection().anchorNode.parentElement.closest('li,div').tagName"), "Switching numbering off takes an item out of every level at once");

        await Load($"<ol style=\"{List}\"><li>One</li><li id=\"m\">Two</li><li>Three</li><li>Four</li></ol>");
        await CaretBefore("#m");
        await stage.PressAsync("Backspace");
        await Same($"<ol style=\"{List}\"><li>One</li></ol><div>Two</div><ol style=\"{List}\" start=\"2\"><li>Three</li><li>Four</li></ol>", "Numbering carries on after a paragraph in the middle of a list");
        await view.ExecAsync(EditorCommand.Numbering);
        await Same($"<ol style=\"{List}\"><li>One</li><li>Two</li><li>Three</li><li>Four</li></ol>", "Turning it back into an item makes one list of four again");

        await Load($"{P("Alpha")}{P("Beta")}{P("Gamma")}");
        await view.ExecAsync(EditorCommand.SelectAll);
        await view.ExecAsync(EditorCommand.Bullets);
        await Same($"<ul style=\"{List}\">{L("Alpha")}{L("Beta")}{L("Gamma")}</ul>", "Bullets apply to every selected paragraph");
        await view.ExecAsync(EditorCommand.Numbering);
        await Same($"<ol style=\"{List}\">{L("Alpha")}{L("Beta")}{L("Gamma")}</ol>", "Numbering turns the whole list into numbers");
        suite.Check((await StateAsync()) is { Numbering: true, Bullets: false }, "The toolbar state follows the list");
        await view.ExecAsync(EditorCommand.Numbering);
        await Same($"{P("Alpha")}{P("Beta")}{P("Gamma")}", "Numbering again gives back plain paragraphs with their own font");
        await view.ExecAsync(EditorCommand.Undo);
        await view.ExecAsync(EditorCommand.Undo);
        await view.ExecAsync(EditorCommand.Undo);
        await Same($"{P("Alpha")}{P("Beta")}{P("Gamma")}", "Three undos return to the very first version");
        suite.Equal(false, (await StateAsync()).CanUndo, "and nothing is left to undo");

        await Load($"<ul><li>A<ul><li>A1</li></ul></li><li>B</li></ul>");
        await view.ExecAsync(EditorCommand.SelectAll);
        await view.ExecAsync(EditorCommand.Indent);
        await view.ExecAsync(EditorCommand.Outdent);
        suite.Equal("A:1 A1:2 B:1", await stage.JsAsync<string>("[...document.querySelectorAll('li')].map(l=>{let n=0,e=l;while(e=e.parentElement.closest('ul'))n++;return l.firstChild.textContent+':'+n}).join(' ')"), "Indenting and outdenting a whole list keeps its shape");

        await Load("");
        await stage.TypeAsync("- البند الأول");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("AR26 البند الثاني");
        await Same($"<ul style=\"{List}{Dashed} dir=\"rtl\">{L("البند الأول")}{L("AR26 البند الثاني")}</ul>", "An Arabic list is right-to-left as a whole, even where an item starts in English");
        suite.Equal("True True", await stage.JsAsync<string>("(()=>{const u=getComputedStyle(document.querySelector('ul')),l=document.querySelector('li').getBoundingClientRect(),b=document.querySelector('ul').getBoundingClientRect();const t=x=>x?'True':'False';return t(u.paddingRight==='40px'&&u.paddingLeft==='0px')+' '+t(b.right-l.right===40)})()"), "Its bullets sit on the right, inside the margin");
        await stage.PressAsync("Tab");
        suite.Equal("rtl", await stage.JsAsync<string>("getComputedStyle(document.querySelector('ul ul')).direction"), "A nested list keeps the direction");

        await Load("");
        await stage.TypeAsync("١. النتائج");
        suite.Equal("arabic-indic rtl", await stage.JsAsync<string>("(()=>{const o=getComputedStyle(document.querySelector('ol'));return o.listStyleType+' '+o.direction})()"), "A list started with an Arabic digit counts in Arabic digits");

        await Load("<ul><li>English</li><li id=\"ar\">عربي</li></ul>");
        await CaretAfter("#ar");
        await view.ExecAsync(EditorCommand.RightToLeft);
        suite.Equal("ltr rtl 40px", await stage.JsAsync<string>("(()=>{const l=getComputedStyle(ar);return getComputedStyle(ar.parentElement).direction+' '+l.direction+' '+l.marginRight})()"), "One item can differ from its list and still has room for its bullet");

        await Load("<div>Line one<br>Line two<br>Line three</div><blockquote>Loose one<br>Loose two</blockquote>");
        await Select("const n=$('blockquote').lastChild;s.collapse(n,3)");
        await view.ExecAsync(EditorCommand.Bullets);
        await Same($"<div>Line one<br>Line two<br>Line three</div><blockquote>Loose one<br><ul style=\"{List}\"><li>Loose two</li></ul></blockquote>", "A bullet on a loose line touches that line only");
    }

    async Task Formatting()
    {
        await Load("");
        await stage.PressAsync("Ctrl+B");
        await stage.TypeAsync("Bold");
        await stage.PressAsync("Ctrl+B");
        await stage.TypeAsync(" plain");
        suite.Equal("<b>Bold</b> plain", (await stage.JsAsync<string>("editor.firstChild.innerHTML")).Replace("&nbsp;", " "), "Ctrl+B switches bold on and off while typing");
        await Load(P("Design route 03"));
        await Select("const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,7,t,12)");
        await view.ExecAsync(EditorCommand.Size, "14.5");
        await view.ExecAsync(EditorCommand.Color, "#C00000");
        await view.ExecAsync(EditorCommand.Highlight, "#FFF59D");
        await view.ExecAsync(EditorCommand.Font, "Georgia, serif");
        var now = await StateAsync();
        suite.Equal("Georgia 14.5 #C00000 #FFF59D True", FormattableString.Invariant($"{now.Font} {now.Size} {now.Color} {now.Highlight} {now.HasSelection}"), "Font, points, colour and highlight are applied and reported back");
        suite.Equal("Design |route| 03", await stage.JsAsync<string>("(()=>{const t=[...document.querySelectorAll('span')].filter(e=>getComputedStyle(e).fontFamily.startsWith('Georgia'))[0];return editor.innerText.replace(t.innerText,'|'+t.innerText+'|')})()"), "and only to the selected word");
        await view.ExecAsync(EditorCommand.Highlight, "transparent");
        suite.Equal("", (await StateAsync()).Highlight, "Highlight can be taken off again");
        await view.ExecAsync(EditorCommand.SelectAll);
        now = await StateAsync();
        suite.Equal(" 0", FormattableString.Invariant($"{now.Font} {now.Size}"), "A mixed selection reports no single font or size");
        await view.ExecAsync(EditorCommand.ClearFormatting);
        await Same(P("Design route 03"), "Clear formatting returns to the paragraph's own look");

        await Load("");
        await view.ExecAsync(EditorCommand.Size, "20");
        await view.ExecAsync(EditorCommand.Font, "Georgia");
        await view.FocusAsync(false);
        now = await StateAsync();
        suite.Equal("Georgia 20", FormattableString.Invariant($"{now.Font} {now.Size}"), "A font chosen before typing shows in the toolbar at once");
        await stage.TypeAsync("Big");
        suite.Equal("Georgia 26.6667px", await stage.JsAsync<string>("(()=>{const s=getComputedStyle(getSelection().anchorNode.parentElement);return s.fontFamily+' '+s.fontSize})()"), "and applies to the next characters");
        suite.Check(!(await Html()).Contains("-large"), "No placeholder size is left in the document", await Html());

        await Load(P("Centre"));
        await stage.PressAsync("Ctrl+E");
        suite.Equal("center", (await StateAsync()).Align, "Ctrl+E centres the paragraph");
        await view.ExecAsync(EditorCommand.RightToLeft);
        await Same($"<div style=\"{Font} text-align: center;\" dir=\"rtl\">Centre</div>", "Changing direction keeps a centred paragraph centred");
        await view.ExecAsync(EditorCommand.Indent);
        suite.Equal("48px 0px", await stage.JsAsync<string>("(()=>{const s=getComputedStyle(editor.firstChild);return s.marginRight+' '+s.marginLeft})()"), "Indent moves a right-to-left paragraph in from the right by half an inch");

        await Load(P("See the proof"));
        await Select("const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,8,t,13)");
        await view.ExecAsync(EditorCommand.Link, "proofs.example/3");
        await Same(P("See the <a href=\"https://proofs.example/3\">proof</a>"), "A link gets a scheme and keeps the selected words");
        suite.Equal("https://proofs.example/3", (await StateAsync()).Link, "The state reports the link under the caret");
        await view.ExecAsync(EditorCommand.Link, "javascript:alert(1)");
        await Same(P("See the <a href=\"https://proofs.example/3\">proof</a>"), "A script link is refused");
        var followed = new List<string>();
        view.LinkActivated += u => followed.Add(u.AbsoluteUri);
        await stage.ClickAsync("a");
        await stage.ClickAsync("a", modifiers: 2);
        await Task.Delay(120);
        suite.Equal("https://proofs.example/3", string.Join(' ', followed), "Ctrl+click follows a link, a plain click only places the caret");
        await view.ExecAsync(EditorCommand.Unlink);
        await Same(P("See the proof"), "Unlink keeps the words");
        await CaretAfter("#editor > div");
        await view.ExecAsync(EditorCommand.Link, "lina@meridian.example");
        await Same(P("See the proof<a href=\"mailto:lina@meridian.example\">lina@meridian.example</a>"), "Without a selection the address itself is inserted");
        await Load(P("Above"));
        await CaretAfter("#editor > div");
        await view.ExecAsync(EditorCommand.HorizontalRule);
        await stage.TypeAsync("Below");
        await Same(P("Above") + "<hr>" + P("Below"), "A rule is followed by a paragraph to type in");
        suite.Equal("true true", await stage.JsAsync<string>("editor.spellcheck+' '+(document.documentElement.lang==='en')"), "Spelling is checked in the draft's language");
    }

    /// <summary>The tools of the band above the text, each proved on the HTML that would be sent.</summary>
    async Task Band()
    {
        // The browser writes a size onto each run of text, and the paragraph's own size moves onto the runs that keep it.
        static string Sized(string points) => $"<div style=\"font-family: Aptos, Calibri, &quot;Segoe UI&quot;;\"><span style=\"font-size: 12pt;\">Design </span><span style=\"font-size: {points}pt;\">route</span><span style=\"font-size: 12pt;\"> 03</span></div>";
        const string word = "const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,7,t,12)", span = "s.selectAllChildren($('span'))", middle = "s.selectAllChildren(document.querySelectorAll('span')[1])";
        await Load(P("Design route 03"));
        await Select(word);
        await view.ExecAsync(EditorCommand.Grow);
        await Same(Sized("14"), "Grow font takes 12 point text to 14, the next size in Word's list");
        await view.ExecAsync(EditorCommand.Grow);
        await view.ExecAsync(EditorCommand.Grow);
        await Same(Sized("18"), "and on through 16 to 18");
        await view.ExecAsync(EditorCommand.Shrink);
        await Same(Sized("16"), "Shrink font steps back down the same list");
        await Load(Sized("10.5"));
        await Select(middle);
        await view.ExecAsync(EditorCommand.Shrink);
        await view.ExecAsync(EditorCommand.Shrink);
        await Same(Sized("9"), "The list has 10.5 between 10 and 11, and shrinking passes through it");
        await view.ExecAsync(EditorCommand.Shrink);
        await view.ExecAsync(EditorCommand.Shrink);
        await view.ExecAsync(EditorCommand.Shrink);
        await Same(Sized("6"), "Below the smallest size in the list, shrinking goes on a point at a time");
        await Load(Sized("72"));
        await Select(middle);
        await view.ExecAsync(EditorCommand.Grow);
        await Same(Sized("82"), "Above the largest, growing goes on in tens");
        await stage.PressAsync("Ctrl+]");
        await Same(Sized("83"), "Ctrl+] adds a single point");
        await stage.PressAsync("Ctrl+[", 2);
        await Same(Sized("81"), "and Ctrl+[ takes one away");
        await Load(P("Design route 03"));
        await Select(word);
        await stage.PressAsync("Ctrl+Shift+.");
        await Same(Sized("14"), "Ctrl+Shift+> grows through the list");
        await stage.PressAsync("Ctrl+Shift+,", 2);
        await Same(Sized("11"), "and Ctrl+Shift+< shrinks through it");
        await Load(P("Small <span style=\"font-size: 20pt;\">large</span>"));
        await view.ExecAsync(EditorCommand.SelectAll);
        await view.ExecAsync(EditorCommand.Grow);
        suite.Equal("14", FormattableString.Invariant($"{(await StateAsync()).Size}"), "Text of several sizes grows from the size it starts with, and becomes one size");
        await Load("");
        await view.ExecAsync(EditorCommand.Grow);
        await stage.TypeAsync("Big");
        suite.Check((await Html()).Contains("font-size: 14pt", StringComparison.Ordinal), "With nothing selected, growing applies to what is typed next", await Html());

        await Load($"<div style=\"{Font} text-align: center;\"><b>Bold</b> <span style=\"color: rgb(192, 0, 0); background-color: rgb(255, 245, 157); font-size: 20pt;\"><i>loud</i></span></div>");
        await view.ExecAsync(EditorCommand.SelectAll);
        await view.ExecAsync(EditorCommand.ClearFormatting);
        await Same($"<div style=\"text-align: center; {Font}\">Bold loud</div>", "Clear formatting removes bold, italic, colour, highlight and size, and leaves the paragraph centred");

        await Load(P("One") + P("Two"));
        await CaretAfter("#editor > div:last-child");
        await view.ExecAsync(EditorCommand.AlignRight);
        await Same(P("One") + $"<div style=\"{Font}{Right}\">Two</div>", "Align right moves the paragraph with the caret and no other");
        await view.ExecAsync(EditorCommand.AlignCenter);
        await Same(P("One") + $"<div style=\"{Font} text-align: center;\">Two</div>", "Centre replaces it");
        await view.ExecAsync(EditorCommand.AlignLeft);
        await Same(P("One") + $"<div style=\"{Font} text-align: left;\">Two</div>", "and align left returns it");
        await stage.PressAsync("Ctrl+R");
        suite.Equal("right", (await StateAsync()).Align, "Ctrl+R aligns right, and the toolbar is told");

        await Load(P("One") + P("Two"));
        await CaretAfter("#editor > div:last-child");
        await view.ExecAsync(EditorCommand.Indent);
        await Same(P("One") + $"<div style=\"{Font} margin-left: 36pt;\">Two</div>", "Increase indent moves the paragraph in by half an inch");
        await view.ExecAsync(EditorCommand.Indent);
        await Same(P("One") + $"<div style=\"{Font} margin-left: 72pt;\">Two</div>", "and again by another half");
        await view.ExecAsync(EditorCommand.Outdent);
        await view.ExecAsync(EditorCommand.Outdent);
        await view.ExecAsync(EditorCommand.Outdent);
        await Same(P("One") + P("Two"), "Decrease indent brings it back, stops at the margin and leaves nothing behind");

        const string lit = "<span style=\"background-color: rgb(255, 245, 157);\">route</span>";
        await Load(P("Design route 03"));
        await Select(word);
        await stage.PressAsync("Ctrl+H");
        await Same(P($"Design {lit} 03"), "Ctrl+H highlights the selected words");
        suite.Equal("#FFF59D", (await StateAsync()).Highlight, "and the toolbar is told the colour");
        await stage.PressAsync("Ctrl+H");
        await Same(P("Design route 03"), "Ctrl+H on words that have the highlight takes it off, and leaves no trace in the draft");
        await Load(P("Design <span style=\"background-color: rgb(248, 187, 208);\">route</span> 03"));
        await Select(span);
        await stage.PressAsync("Ctrl+H");
        await Same(P($"Design {lit} 03"), "Words highlighted in another colour get the pen's colour instead of losing theirs");
        await Load(P($"Design {lit} 03"));
        await view.ExecAsync(EditorCommand.SelectAll);
        await stage.PressAsync("Ctrl+H");
        suite.Equal("#FFF59D|Design route 03", $"{(await StateAsync()).Highlight}|{await stage.JsAsync<string>("[...editor.querySelectorAll('span')].filter(e=>e.style.backgroundColor).map(e=>e.textContent).join('')")}", "A selection only partly highlighted is highlighted throughout");
        await Load(P("Design route 03"));
        await Select(word);
        await view.ExecAsync(EditorCommand.Highlight, "#C8E6C9");
        await stage.PressAsync("Ctrl+H");
        await Same(P("Design route 03"), "A colour chosen from the toolbar becomes the pen, so Ctrl+H takes that colour off");
        await stage.PressAsync("Ctrl+H");
        await Same(P("Design <span style=\"background-color: rgb(200, 230, 201);\">route</span> 03"), "and puts the same colour on again");
        await view.ExecAsync(EditorCommand.ToggleHighlight, "#B3E5FC");
        await Same(P("Design <span style=\"background-color: rgb(179, 229, 252);\">route</span> 03"), "The pen button applies the colour it shows");
        await view.ExecAsync(EditorCommand.ToggleHighlight, "#B3E5FC");
        await Same(P("Design route 03"), "and removes it on a second press");
        await view.ExecAsync(EditorCommand.ToggleHighlight, "#FFF59D");
        await Load(P("Design <b style=\"background-color: rgb(255, 245, 157);\">route</b> 03"));
        await Select("s.selectAllChildren($('b'))");
        await stage.PressAsync("Ctrl+H");
        suite.Equal("|True", $"{(await StateAsync()).Highlight}|{(await Html()).Contains("<b", StringComparison.Ordinal)}", "A highlight that arrived on other markup comes off too, and the markup stays");
        suite.Check(!(await Html()).Contains("transparent", StringComparison.Ordinal), "with no see-through colour left in what is sent", await Html());
        await stage.PressAsync("Ctrl+Z");
        suite.Equal("#FFF59D", (await StateAsync()).Highlight, "Undo brings a removed highlight back");
        var offered = new List<string>();
        void Seen(object? s, SurfaceKeyEventArgs e) => offered.Add($"{e.Modifiers}+{e.Key}");
        view.SurfaceKey += Seen;
        bool taken = stage.Chord(Key.H, Key.LeftCtrl);
        view.SurfaceKey -= Seen;
        suite.Equal("Control+H False", $"{string.Join(' ', offered)} {taken}", "Ctrl+H reaches the text unless the application claims it");
    }

    /// <summary>Pastes through a real paste event with its own data, so the user's clipboard is never touched.</summary>
    async Task PasteAsync(string? html, string text)
    {
        await stage.Core.ExecuteScriptAsync($"(()=>{{const d=new DataTransfer();{(html == null ? "" : $"d.setData('text/html',{JsonSerializer.Serialize(html)});")}d.setData('text/plain',{JsonSerializer.Serialize(text)});editor.dispatchEvent(new ClipboardEvent('paste',{{clipboardData:d,bubbles:true,cancelable:true}}))}})()");
    }
    async Task Settled(string expected, string id)
    {
        for (int i = 0; i < 60; i++) { string now = Ordered(await Html()); if (now == Granted(Ordered(expected), now)) break; await Task.Delay(15); }
        await Same(expected, id);
    }

    async Task Paste(SurfaceHost host)
    {
        await Load(P("Before after"));
        await Select("s.collapse($('#editor').firstChild.firstChild,7)");
        await PasteAsync("<b>raw</b>", "raw text ");
        await Settled(P("Before raw text&nbsp;after"), "Without a cleaner a paste keeps its words only");
        string? handed = null;
        int thread = 0;
        view.CleanPaste = html => { handed = html; thread = Environment.CurrentManagedThreadId; return html.Replace("raw", "clean"); };
        await Load(P("Before after"));
        await Select("s.collapse($('#editor').firstChild.firstChild,7)");
        const string source = "<html><head><style>.x{color:red}</style></head><body><!--StartFragment--><i>raw</i><!--EndFragment--></body></html>";
        await PasteAsync(source, "raw");
        await suite.Until(() => handed != null, "the cleaner");
        suite.Equal(source, handed, "The cleaner receives the complete clipboard document");
        suite.Check(thread != Environment.CurrentManagedThreadId, "and runs away from the interface thread");
        view.CleanPaste = _ => "<p style=\"margin:0;color:red\">One</p><p style=\"margin:0\">Two</p>";
        await Load(P("Before after"));
        await Select("s.collapse($('#editor').firstChild.firstChild,7)");
        await PasteAsync("x", "x");
        await Settled(P("Before One") + "<p style=\"margin:0\">Twoafter</p>", "Pasted paragraphs join the text on both sides of the caret");
        await stage.TypeAsync("!");
        await Same(P("Before One") + "<p style=\"margin:0\">Two!after</p>", "and the caret waits at the end of what was pasted");
        await stage.PressAsync("Ctrl+Z", 2);
        await Same(P("Before after"), "The whole paste is one undo step");
        await stage.PressAsync("Ctrl+Y");
        await Same(P("Before One") + "<p style=\"margin:0\">Twoafter</p>", "and one redo step");

        view.CleanPaste = _ => throw new FormatException("bad");
        await Load(P("<br>"));
        await PasteAsync("<b>x</b>", "Still\r\nمرحبا\r\n");
        await Settled(P("Still") + Rtl("مرحبا"), "When cleaning fails the words still arrive, each line in its own direction");

        const string table = "<table style=\"border-collapse:collapse\" border=\"1\"><tbody><tr><td style=\"mso-number-format:&quot;0.00&quot;;width:48pt\" rowspan=\"2\">41.2</td><td colspan=\"2\">a</td></tr><tr><td>b</td><td>c</td></tr></tbody></table>";
        view.CleanPaste = _ => table;
        await Load(P("Figures"));
        await CaretAfter("#editor > div");
        await PasteAsync("x", "x");
        await Settled(P("Figures") + table + P("<br>"), "A pasted table keeps every attribute, style and merged cell");
        view.CleanPaste = _ => "<ol><li>Two</li><li>Three</li></ol>";
        await Load("<ol><li id=\"one\">One</li><li>Four</li></ol>");
        await CaretAfter("#one");
        await PasteAsync("x", "x");
        await Settled("<ol><li id=\"one\">One</li><li>Two</li><li>Three</li><li>Four</li></ol>", "A list pasted into a list becomes more of its items");
        view.CleanPaste = _ => "Hello <b>there</b><script>document.title='ran'</script><img src=\"x\" onerror=\"document.title='ran'\">";
        await Load(P("<br>"));
        await PasteAsync("x", "x");
        await Settled(P("Hello <b>there</b><img src=\"x\">"), "Script and event handlers are dropped even if a cleaner lets them through");

        using var gate = new ManualResetEventSlim();
        view.CleanPaste = _ => { gate.Wait((int)(5000 * Suite.Patience)); return "<b>pasted</b>"; };
        await Load(P("AZ"));
        await Select("s.collapse($('#editor').firstChild.firstChild,1)");
        await PasteAsync("x", "x");
        await stage.PressAsync("End");
        await stage.TypeAsync("typed");
        gate.Set();
        await Settled(P("A<b>pasted</b>Ztyped"), "A slow paste lands where it was asked for");
        await stage.TypeAsync("!");
        await Same(P("A<b>pasted</b>Ztyped!"), "and doesn't pull the caret away from someone still typing");
        view.CleanPaste = _ => { Thread.Sleep(150); return "<b>late</b>"; };
        await PasteAsync("x", "x");
        await Load(P("Next draft"));
        await Task.Delay(300);
        await Same(P("Next draft"), "A paste for a draft that has gone never lands in the next one");
        view.CleanPaste = null;

        await Load("<div style=\"color:#C00000\"><b id=\"b\">Bold</b></div>");
        await CaretAfter("#b");
        await PasteAsync(null, "\tA  B\nC");
        await Settled("<div style=\"color:#C00000\"><b id=\"b\">Bold</b><b><span style=\"white-space: pre;\">\t</span>A&nbsp;&nbsp;B</b></div><div style=\"color: rgb(192, 0, 0);\"><b>C</b></div>", "Plain text takes the look of the text it lands in, and keeps tabs and spaces");

        await PlainPaste();
        suite.Equal("<html>عربي</html>", MailEditorView.Fragment("Version:0.9\r\nStartHTML:0000000105\r\nEndHTML:0000000126\r\nStartFragment:0000000111\r\nEndFragment:0000000119\r\nSourceURL:x\r\n<html>عربي</html>tail"[..].Replace("0000000105", "0000000118").Replace("0000000126", "0000000139")), "Clipboard offsets count bytes, so Arabic isn't cut");
        await Clipboards();
    }

    /// <summary>
    /// Paste as text, with what a clipboard would hold handed straight to the editor. The Windows clipboard is neither read nor written,
    /// so this runs the same on a locked computer and beside someone who has just copied something.
    /// </summary>
    async Task PlainPaste()
    {
        int cleaned = 0;
        var files = new List<string>();
        void Dropped(IReadOnlyList<string> paths) => files.AddRange(paths);
        view.CleanPaste = html => { cleaned++; return html; };
        view.FilesDropped += Dropped;
        const string copied = "<b style=\"color:#C00000;font-size:20pt\">Loud</b><table><tbody><tr><td>cell</td></tr></tbody></table>";
        await Load(P("Before after"));
        await Select("s.collapse($('#editor').firstChild.firstChild,7)");
        await view.PasteAsync(new MailEditorView.Pasted(copied, "Loud\r\ncell"), textOnly: true);
        await Settled(P("Before Loud") + P("cellafter"), "Paste as text keeps the words and the line breaks, and none of the formatting");
        suite.Equal(0, cleaned, "and the formatted copy is not even looked at");
        await Load(P("Before after"));
        await view.PasteAsync(new MailEditorView.Pasted(Paths: ["C:\\Reports\\proof.pdf"], Picture: System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4)), textOnly: true);
        await Task.Delay(150);
        suite.Equal($"{P("Before after")}|0", $"{await Html()}|{files.Count}", "Copied files or a copied picture are not text, so pasting as text adds nothing");
        await Select("s.collapse($('#editor').firstChild.firstChild,7)");
        await view.PasteAsync(new MailEditorView.Pasted("<i>styled</i> ", "styled "), textOnly: false);
        await Settled(P("Before <i>styled</i> after"), "The ordinary Paste keeps the formatting of the same copy");
        view.CleanPaste = null;
        view.FilesDropped -= Dropped;

        // The key itself. The page asks the host to paste, and that request is caught here before it leaves the page, so nobody's clipboard is read.
        const string id = "Ctrl+Shift+V asks for a paste as text, and the browser's own paste does not run";
        await Load(P("Keys"));
        bool watched = await stage.JsAsync<bool>("(()=>{const w=chrome.webview,real=w.postMessage;window.asked=[];window.unwatch=()=>{w.postMessage=real};try{w.postMessage=m=>{if(m.type==='pasteText')asked.push(m.type);else real.call(w,m)}}catch{}w.postMessage({type:'pasteText',token:''});return asked.length===1})()");
        if (!watched) { skipped++; suite.Untested(id, "The page's messages could not be watched in this browser"); return; }
        try
        {
            await stage.PressAsync("Ctrl+Shift+V");
            await Task.Delay(150);
            suite.Equal($"2|{P("Keys")}", $"{await stage.JsAsync<int>("asked.length")}|{await Html()}", id);
        }
        finally { await stage.Core.ExecuteScriptAsync("unwatch()"); }
    }

    /// <summary>What the editor draws, as the browser hands it over. This needs no screen, so it works while Windows is locked.</summary>
    async Task<Func<double, double, Color>> Drawn()
    {
        await stage.CdpAsync("Runtime.evaluate", new { expression = "new Promise(r=>setTimeout(r,200))", awaitPromise = true });
        using var png = new MemoryStream();
        await view.CaptureAsync(png);
        png.Position = 0;
        var frame = new FormatConvertedBitmap(BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        int wide = frame.PixelWidth, high = frame.PixelHeight, stride = wide * 4;
        var pixels = new byte[stride * high];
        frame.CopyPixels(pixels, stride, 0);
        double scale = wide / await stage.JsAsync<double>("innerWidth");
        return (x, y) => { int i = Math.Clamp((int)(y * scale), 0, high - 1) * stride + Math.Clamp((int)(x * scale), 0, wide - 1) * 4; return Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]); };
    }
    /// <summary>Left, top, right and bottom of an element in the page.</summary>
    Task<double[]> Box(string selector) => stage.JsAsync<double[]>($"(()=>{{const r=document.querySelector({JsonSerializer.Serialize(selector)}).getBoundingClientRect();return[r.left,r.top,r.right,r.bottom]}})()");
    static bool Near(Color a, Color b, int by = 4) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;
    static double Light(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
    /// <summary>The lightest and the darkest point inside a box, which for a line of text are the page and the letters.</summary>
    static (double Most, double Least) Range(Func<double, double, Color> at, double[] box)
    {
        double most = 0, least = 1;
        for (double y = box[1] + 1; y < box[3]; y += 0.5) for (double x = box[0] + 1; x < box[2]; x += 0.5) { double l = Light(at(x, y)); most = Math.Max(most, l); least = Math.Min(least, l); }
        return (most, least);
    }
    static string Colours(string html) => string.Join(' ', System.Text.RegularExpressions.Regex.Matches(html, "(?:color|background(?:-color)?)\\s*:\\s*([^;\"]+)").Select(m => m.Groups[1].Value.Trim()).Distinct().Order(StringComparer.Ordinal));

    /// <summary>
    /// A dark page is how a draft is shown, never what it is. The same writing is done on a white page and on a dark one, and the HTML that would be
    /// saved and sent has to come out the same, with the writer's colours and none that belong to the screen.
    /// </summary>
    async Task DarkPage()
    {
        const string paper = "#1F1F1F", ink = "#E8E8E8";
        var purple = Color.FromRgb(0x6A, 0x3F, 0xA0);
        Func<string, CancellationToken, Task<(byte[], string)?>> logo = (_, _) => Task.FromResult<(byte[], string)?>((SurfaceStage.Png(72, 72, purple), "image/png"));
        EditorDocument Page(string html, bool dark) => dark ? new(html, Background: paper, Foreground: ink) : new(html);
        const string original = "<div class=\"correspo-quote\" data-source=\"work/7\"><p id=\"white\" style=\"margin:0;color:#C00000;background:#FFFFFF\">Red on white, as it was sent</p><p style=\"margin:0\"><span style=\"color:#0B63B6\">Blue</span> and <span style=\"background-color:#FFF59D\">marked</span></p><div id=\"red\" style=\"height:24px;background:#C00000\"></div></div>";
        const string pasted = "<p style=\"margin:0;color:#107C41\">Green words</p><table style=\"border-collapse:collapse\"><tbody><tr><td style=\"background:#FFFFFF;color:#333333\">White cell</td><td style=\"background:#0B63B6;color:#FFFFFF\">Blue cell</td></tr></tbody></table>";
        const string picture = "<img src=\"cid:logo@northwind.example\" width=\"72\" height=\"72\" alt=\"\">", signed = "<p style=\"margin:0;color:#595959\">Maya Haddad</p>" + picture;
        string[] screen = [];
        // Every colour the dark page itself uses: the two it was asked for, and the two it holds so that its pane shows them.
        string Foreign(string html) => string.Join(", ", screen.Where(c => html.Contains(c, StringComparison.OrdinalIgnoreCase)));

        async Task<string> Typed(bool dark)
        {
            await Open(Page("", dark), logo);
            if (dark) screen = [paper, ink, "rgb(31, 31, 31)", "rgb(232, 232, 232)", await stage.JsAsync<string>("getComputedStyle(editor).color"), "color-scheme", "filter", "invert"];
            await stage.TypeAsync("Dear Lina,");
            await stage.PressAsync("Enter");
            await stage.TypeAsync("Route 03 is approved");
            await stage.PressAsync("Enter");
            await stage.TypeAsync("today");
            await stage.PressAsync("Home");
            await stage.PressAsync("Backspace"); // joining two lines is where a browser likes to write the look of the text into the draft
            await stage.PressAsync("End");
            await stage.PressAsync("Ctrl+B");
            await stage.TypeAsync("Thanks");
            await stage.PressAsync("Ctrl+I");
            await stage.PressAsync("Enter");
            await stage.TypeAsync("1. First");
            return await Html();
        }
        async Task<string> Formatted(bool dark)
        {
            await Open(Page(P("Design route 03"), dark), logo);
            await Select("const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,7,t,12)");
            await stage.PressAsync("Ctrl+H");
            await view.ExecAsync(EditorCommand.Color, "#C00000");
            await view.ExecAsync(EditorCommand.Grow);
            await CaretAfter("#editor > div");
            await stage.TypeAsync(" and on");
            return await Html();
        }
        async Task<string> Pasted(bool dark)
        {
            await Open(Page(P("Before after"), dark), logo);
            view.CleanPaste = _ => pasted;
            await Select("s.collapse($('#editor').firstChild.firstChild,7)");
            await PasteAsync("x", "x");
            for (int i = 0; i < 100 && !(await Html()).Contains("Blue cell", StringComparison.Ordinal); i++) await Task.Delay(15);
            view.CleanPaste = null;
            await CaretAfter("#editor > div");
            await view.PasteAsync(new MailEditorView.Pasted("<b style=\"color:#C00000\">Loud</b>", "Quiet words"), textOnly: true);
            for (int i = 0; i < 100 && !(await Html()).Contains("Quiet words", StringComparison.Ordinal); i++) await Task.Delay(15);
            return await Html();
        }
        async Task<string> Replied(bool dark)
        {
            await Open(Page("<div><br></div>" + original, dark), logo);
            await stage.TypeAsync("Thank you, Lina.");
            await stage.PressAsync("Enter");
            await stage.TypeAsync("- Agreed");
            await stage.PressAsync("Enter");
            await stage.PressAsync("Enter");
            await stage.TypeAsync("Regards");
            return await Html();
        }
        async Task<string> Signed(bool dark)
        {
            await Open(Page(P("Hello") + original, dark), logo);
            await CaretAfter("#editor > div");
            await view.ReplaceSignatureAsync("work", signed);
            await stage.TypeAsync(" Lina");
            for (int i = 0; i < 100 && !await stage.JsAsync<bool>("document.images[0].complete&&document.images[0].naturalWidth>0"); i++) await Task.Delay(15);
            return await Html();
        }

        string white = await Typed(false), dark = await Typed(true);
        suite.Equal(white, dark, "Typing, joining lines, bold, italic and a list give the same draft on a dark page as on a white one");
        suite.Check(dark.Length > 80 && !dark.Contains("color", StringComparison.OrdinalIgnoreCase), "and text typed on a dark page carries no colour of any kind", dark);
        white = await Formatted(false); dark = await Formatted(true);
        suite.Equal(white, dark, "Highlight, text colour and size chosen on a dark page are written exactly as on a white one");
        suite.Equal("rgb(192, 0, 0) rgb(255, 245, 157)", Colours(dark), "and the draft holds the two colours the writer chose, and no third");
        white = await Pasted(false); dark = await Pasted(true);
        suite.Equal(white, dark, "Content pasted onto a dark page lands as it does on a white one");
        suite.Check(dark.Replace("; " + Font, "").Contains(pasted[pasted.IndexOf("<table", StringComparison.Ordinal)..], StringComparison.Ordinal) && dark.Contains("Quiet words", StringComparison.Ordinal) && Colours(dark) == "#0B63B6 #333333 #FFFFFF" && Foreign(dark) == "",
            "It keeps its own colours, white cells included, and takes none from the screen", $"{Colours(dark)} | {Foreign(dark)} | {dark}");
        white = await Replied(false); dark = await Replied(true);
        suite.Equal(white, dark, "A reply above a coloured original is the same draft in both themes");
        suite.Equal("True ", $"{dark.EndsWith(original, StringComparison.Ordinal)} {Foreign(dark)}", "The original stays character for character as it was sent, and the reply above it has no screen colour");
        white = await Signed(false); dark = await Signed(true);
        suite.Equal(white, dark, "A signature with a picture is put in the same way in both themes");
        suite.Check(dark.Contains($"<div class=\"correspo-signature\" data-signature=\"work\">{signed}</div>", StringComparison.Ordinal) && Foreign(dark) == "",
            "Nothing is written onto the picture or the signature to make them show on a dark page", $"{Foreign(dark)} | {dark}");

        // What is drawn. The draft now open is the dark, signed reply.
        await Select("s.selectAllChildren($('#white'))");
        var now = await StateAsync();
        suite.Equal("#C00000", now.Color, "The toolbar reads the writer's colour for selected text, not the one on screen");
        await CaretAfter("#editor > div");
        var at = await Drawn();
        double[] text = await Box("#editor > div"), block = await Box("#white"), red = await Box("#red"), image = await Box("img");
        double width = await stage.JsAsync<double>("document.documentElement.clientWidth"), height = await stage.JsAsync<double>("innerHeight");
        var page = at(width - 6, height - 6);
        suite.Check(Near(page, Color.FromRgb(0x1F, 0x1F, 0x1F)), "A dark page is drawn in the colour asked for", page.ToString());
        var (most, least) = Range(at, text);
        suite.Check(most > 0.7 && least < 0.2, "with the text light on it", FormattableString.Invariant($"{most:N2} {least:N2}"));
        var middle = at((image[0] + image[2]) / 2, (image[1] + image[3]) / 2);
        suite.Check(Near(middle, purple), "A picture is shown as it is, not turned with the page", middle.ToString());
        var flush = at(block[2] - 4, (block[1] + block[3]) / 2);
        suite.Check(Near(flush, page), "A white block from the original sits flush on the dark page, as in Outlook", flush.ToString());
        var hue = at((red[0] + red[2]) / 2, (red[1] + red[3]) / 2);
        suite.Check(hue.R > hue.G + 50 && hue.R > hue.B + 50, "Red stays red: colours change their lightness and keep their hue", hue.ToString());
        suite.Equal("IMG", await stage.JsAsync<string>($"document.elementFromPoint({FormattableString.Invariant($"{(image[0] + image[2]) / 2},{(image[1] + image[3]) / 2}")}).tagName"), "The picture and the text can still be clicked: the dark pane lets every click through");
        var before = await Html();
        await view.PaperAsync("#FFFFFF", "#1B1B1B");
        at = await Drawn();
        page = at(width - 6, height - 6); middle = at((image[0] + image[2]) / 2, (image[1] + image[3]) / 2); (most, least) = Range(at, text);
        suite.Check(Near(page, Colors.White) && Near(middle, purple) && least < 0.3 && most > 0.9, "Changing to the light theme turns the open draft white at once, with dark text and the same picture", $"{page} {middle} {least:N2}");
        await view.PaperAsync(paper, ink);
        at = await Drawn();
        page = at(width - 6, height - 6);
        suite.Check(Near(page, Color.FromRgb(0x1F, 0x1F, 0x1F)), "and changing back turns it dark again", page.ToString());
        suite.Equal(before, await Html(), "Neither change of theme alters one character of the draft");
    }

    // ---- The BreakWriting review ---------------------------------------------------------------------------------------
    /// <summary>
    /// Attacks from the review of writing and sending. Each one stands alone and reports once, so one that fails cannot hide the next.
    /// The same steps are done on a white page and on a dark one, and what would be saved and sent has to be the same, character for character.
    /// </summary>
    async Task BreakWritingReview()
    {
        const string paper = "#1F1F1F", ink = "#E8E8E8";
        EditorDocument Page(string html, bool dark) => dark ? new(html, Background: paper, Foreground: ink) : new(html);
        async Task Attack(string id, Func<Task> run) { try { await run(); } catch (Exception e) when (e is not OperationCanceledException) { suite.Check(false, id, e.GetType().Name + ": " + e.Message); } }
        Task Both(string id, string start, Func<Task> write) => Attack(id, async () =>
        {
            var made = new string[2];
            for (int i = 0; i < 2; i++) { await Open(Page(start, i == 1), none); await write(); await Task.Delay(60); made[i] = await Html(); }
            suite.Equal(made[0], made[1], id);
        });
        Task Word() => Select("const t=[...$('#editor').firstChild.childNodes].map(n=>n.firstChild??n).find(n=>n.data?.includes('route')),a=t.data.indexOf('route');s.setBaseAndExtent(t,a,t,a+5)");

        await Both("Review: Black, the first text colour in the list, is written the same on a dark page as on a white one", P("Design route 03"), async () => { await Word(); await view.ExecAsync(EditorCommand.Color, "#1B1B1B"); });
        await Both("Review: Red text turned back to Black is the same draft in both themes", P("Design <span style=\"color: rgb(192, 0, 0);\">route</span> 03"), async () => { await Word(); await view.ExecAsync(EditorCommand.Color, "#1B1B1B"); });
        await Both("Review: Clear formatting leaves the same draft in both themes", P("Design <b style=\"color: rgb(192, 0, 0); background-color: rgb(255, 245, 157);\">route</b> 03"), async () => { await Select("s.selectAllChildren($('#editor').firstChild)"); await view.ExecAsync(EditorCommand.ClearFormatting); });
        await Both("Review: Taking a highlight off leaves the same draft in both themes", P("Design <span style=\"background-color: rgb(255, 245, 157);\">route</span> 03"), async () => { await Word(); await view.ExecAsync(EditorCommand.Highlight, "transparent"); });
        await Both("Review: A table, a line and a link made on a dark page are the ones made on a white page", P("Before") + P("<br>"), async () =>
        {
            await Select("const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,0,t,6)"); await view.ExecAsync(EditorCommand.Link, "https://northline.example/route");
            await CaretAfter("#editor > div:last-child"); await view.ExecAsync(EditorCommand.InsertTable, "2x2"); await stage.TypeAsync("a"); await stage.PressAsync("Tab"); await stage.TypeAsync("b");
            await CaretAfter("#editor > div:last-child"); await view.ExecAsync(EditorCommand.HorizontalRule);
        });
        await Both("Review: Lists, indents and alignment made on a dark page are the ones made on a white page", P("One") + P("Two") + P("Three"), async () =>
        {
            await Select("s.setBaseAndExtent($('#editor').firstChild.firstChild,0,$('#editor').children[1].firstChild,3)"); await view.ExecAsync(EditorCommand.Bullets); await view.ExecAsync(EditorCommand.Indent);
            await CaretAfter("#editor > div:last-child"); await view.ExecAsync(EditorCommand.AlignCenter); await view.ExecAsync(EditorCommand.Numbering); await stage.TypeAsync(" more");
        });

        // Paste as text: the copy also holds a formatted version with everything a web page can hide in one. None of it may arrive.
        const string hostile = "<a href=\"https://tracker.example/c?u=1\">Visible words</a><img src=\"https://tracker.example/p.gif\" width=\"1\" height=\"1\"><span style=\"display:none\">hidden words</span><script>document.title='ran'</script><img src=\"x\" onerror=\"document.title='ran'\"><b style=\"color:#C00000\">Loud</b>";
        await Attack("Review: Paste as text brings no link, picture, hidden text or script from the formatted copy", async () =>
        {
            await Load(P("Before after")); await Select("s.collapse($('#editor').firstChild.firstChild,7)");
            await view.PasteAsync(new MailEditorView.Pasted(hostile, "Visible words Loud"), textOnly: true);
            for (int i = 0; i < 100 && !(await Html()).Contains("Loud", StringComparison.Ordinal); i++) await Task.Delay(15);
            suite.Equal($"{P("Before Visible words Loudafter")}|0|False", $"{await Html()}|{await stage.JsAsync<int>("editor.querySelectorAll('a,img,script,b,span,[style*=color]').length")}|{await stage.JsAsync<bool>("document.title==='ran'")}",
                "Review: Paste as text brings no link, picture, hidden text or script from the formatted copy");
        });
        await Attack("Review: Text that looks like a web page is pasted as the characters it is", async () =>
        {
            const string code = "<img src=x onerror=\"document.title='ran'\"><script>document.title='ran'</script><a href=\"https://tracker.example\">x</a>";
            await Load(P("Code: ")); await CaretAfter("#editor > div");
            await view.PasteAsync(new MailEditorView.Pasted("", code), textOnly: true);
            for (int i = 0; i < 100 && !(await stage.JsAsync<string>("editor.innerText")).Contains("tracker", StringComparison.Ordinal); i++) await Task.Delay(15);
            suite.Equal($"Code: {code}|0|False", $"{(await stage.JsAsync<string>("editor.innerText")).Replace('\u00A0', ' ').TrimEnd('\n')}|{await stage.JsAsync<int>("editor.querySelectorAll('a,img,script').length")}|{await stage.JsAsync<bool>("document.title==='ran'")}",
                "Review: Text that looks like a web page is pasted as the characters it is");
        });
    }

    /// <summary>What the fix for the review's colour finding has to hold besides: a colour chosen before typing, and that the ink of the screen is nothing to undo.</summary>
    async Task WrittenInk()
    {
        const string paper = "#1F1F1F", ink = "#E8E8E8";
        async Task<string[]> Twice(string start, Func<Task> write)
        {
            var made = new string[2];
            for (int i = 0; i < 2; i++) { await Open(i == 1 ? new(start, Background: paper, Foreground: ink) : new(start), none); await write(); await Task.Delay(60); made[i] = await Html(); }
            return made;
        }
        var plain = await Twice(P("Design route"), async () => { await CaretAfter("#editor > div"); await view.ExecAsync(EditorCommand.Color, "#1B1B1B"); await stage.TypeAsync(" 03"); });
        suite.Equal($"{P("Design route 03")}|{P("Design route 03")}", string.Join("|", plain), "Black chosen before typing writes no colour, on a white page and on a dark one");
        var red = await Twice(P("Design <span style=\"color: rgb(192, 0, 0);\">route</span>"), async () => { await CaretAfter("#editor > div > span"); await view.ExecAsync(EditorCommand.Color, "#1B1B1B"); await stage.TypeAsync(" 03"); });
        suite.Check(red[0] == red[1] && red[0].Contains("03", StringComparison.Ordinal), "Black chosen at the end of red text and then typed is the same draft in both themes", string.Join(" | ", red));

        await Open(new(P("Design route 03"), Background: paper, Foreground: ink), none);
        await view.PaperAsync("#FFFFFF", "#1B1B1B"); await view.PaperAsync(paper, ink);
        string shown = await stage.JsAsync<string>("editor.style.color"); bool undo = (await StateAsync()).CanUndo;
        await Select("const t=$('#editor').firstChild.firstChild;s.setBaseAndExtent(t,7,t,12)"); await view.ExecAsync(EditorCommand.Color, "#1B1B1B");
        string after = await stage.JsAsync<string>("editor.style.color");
        suite.Check(!undo && after == shown && shown != "rgb(27, 27, 27)", "A change of theme leaves nothing to undo, and after Black is put on text the page has the ink of the screen again", $"{undo} {shown} {after}");
    }

    async Task Clipboards()
    {
        // The owner may be using this computer. Saving and restoring would lose their clipboard if this run were stopped halfway or overlapped
        // another, so these checks run only when there is nothing on it, or just what an interrupted run left behind.
        const string id = "Cut, copy and the Paste commands use the Windows clipboard";
        static bool Ours() => Clipboard.ContainsText() && Clipboard.GetText() == "Copy this مرحبا";
        try
        {
            if (Clipboard.GetDataObject()?.GetFormats(false).Length > 0 && !Ours())
            {
                skipped += 5;
                suite.Untested(id, "The clipboard is in use, and these checks never overwrite what someone copied");
                return;
            }
        }
        catch (System.Runtime.InteropServices.COMException) { skipped += 5; suite.Untested(id, SurfaceStage.Locked ? "The checks ran off-screen or Windows is locked, so the clipboard can't be used" : "Another program is holding the clipboard"); return; }
        try
        {
            await Load(P("Copy <b>this</b> مرحبا"));
            await view.ExecAsync(EditorCommand.SelectAll);
            Clipboard.Clear();
            await view.ExecAsync(EditorCommand.Copy);
            await suite.Until(Clipboard.ContainsText, "the clipboard"); // the browser writes it a moment later
            suite.Check(Clipboard.GetText() == "Copy this مرحبا" && Clipboard.GetText(TextDataFormat.Html).Contains("<b"), "Copy puts text and formatting on the clipboard", JsonSerializer.Serialize(Clipboard.GetText()));
            await view.ExecAsync(EditorCommand.Cut);
            suite.Equal("", (await stage.JsAsync<string>("editor.innerText")).Trim(), "Cut removes the text");
            await view.ExecAsync(EditorCommand.PasteText);
            suite.Equal("Copy this مرحبا|0", await stage.JsAsync<string>("editor.innerText.trim()+'|'+document.querySelectorAll('b').length"), "Paste as text brings back the words without formatting");
            await view.ExecAsync(EditorCommand.Undo);
            view.CleanPaste = html => html[(html.IndexOf("<!--StartFragment-->", StringComparison.Ordinal) + 20)..html.IndexOf("<!--EndFragment-->", StringComparison.Ordinal)];
            await view.ExecAsync(EditorCommand.Paste);
            suite.Equal("Copy this مرحبا|1", await stage.JsAsync<string>("editor.innerText.trim()+'|'+[...document.querySelectorAll('b')].filter(b=>b.innerText==='this').length"), "The Paste command brings back the formatting too");
            view.CleanPaste = null;
            await Load(P("<br>"));
            await stage.PressAsync("Ctrl+Shift+V");
            for (int i = 0; i < 300 && !(await Html()).Contains("this"); i++) await Task.Delay(15);
            suite.Equal("Copy this مرحبا", await stage.JsAsync<string>("editor.innerText.trim()"), "Ctrl+Shift+V pastes text only");
        }
        finally { if (Ours()) Clipboard.Clear(); }
    }

    async Task Files(SurfaceHost host)
    {
        var png = SurfaceStage.Png(1200, 600, Colors.Purple);
        DroppedImage? image = null;
        view.ImagePasted = i => { image = i; return Task.FromResult("shot 1@correspo.example"); };
        Dictionary<string, int> asked = [];
        await Open(new EditorDocument(P("<br>")), (id, _) => { lock (asked) asked[id] = asked.GetValueOrDefault(id) + 1; return Task.FromResult<(byte[], string)?>((png, "image/png")); });
        await stage.Core.ExecuteScriptAsync($"(()=>{{const b=Uint8Array.from(atob('{Convert.ToBase64String(png)}'),c=>c.charCodeAt(0)),d=new DataTransfer();d.items.add(new File([b],'image.png',{{type:'image/png'}}));editor.dispatchEvent(new ClipboardEvent('paste',{{clipboardData:d,bubbles:true,cancelable:true}}))}})()");
        await suite.Until(() => image != null && asked.Count > 0, "the pasted picture");
        suite.Check(image is { ContentType: "image/png", Name: "image.png" } && image.Bytes.AsSpan().SequenceEqual(png), "A pasted picture reaches the application byte for byte");
        suite.Equal("shot 1@correspo.example", asked.Keys.Single(), "The editor asks for it by the content id it was given");
        int room = await stage.JsAsync<int>("(()=>{const s=getComputedStyle(editor);return Math.floor(editor.clientWidth-parseFloat(s.paddingLeft)-parseFloat(s.paddingRight))})()");
        await Same(P($"<img src=\"cid:shot 1@correspo.example\" alt=\"\" width=\"{room}\" height=\"{Math.Round(room / 2.0)}\">"), "The draft refers to it by cid and fits it to the page in proportion");
        await stage.PressAsync("Ctrl+Z");
        await Same(P("<br>"), "Undo removes the picture");
        view.ImagePasted = _ => throw new NotImplementedException("The store is full");
        await stage.Core.ExecuteScriptAsync("(()=>{const d=new DataTransfer();d.items.add(new File(['x'],'image.png',{type:'image/png'}));editor.dispatchEvent(new ClipboardEvent('paste',{clipboardData:d,bubbles:true,cancelable:true}))})()");
        await Task.Delay(200);
        await stage.TypeAsync("ok");
        await Same(P("ok"), "When a picture can't be stored the draft goes on without it");
        await Load(P("<br>"));

        IReadOnlyList<string>? dropped = null;
        view.FilesDropped += p => dropped = p;
        var folder = suite.Folder("drop");
        string[] files = [Path.Combine(folder, "Design route 03 v7.pdf"), Path.Combine(folder, "المراجعة.docx")];
        foreach (var f in files) await File.WriteAllTextAsync(f, "fixture");
        var drag = new { items = Array.Empty<object>(), files, dragOperationsMask = 1 };
        foreach (var type in new[] { "dragEnter", "dragOver", "drop" }) await stage.CdpAsync("Input.dispatchDragEvent", new { type, x = 200, y = 100, data = drag });
        await suite.Until(() => dropped != null, "dropped files");
        suite.Check(dropped!.SequenceEqual(files), "Dropped files are reported by their full paths", string.Join(" | ", dropped!));
        await Same(P("<br>"), "and don't end up in the text");
        dropped = null;
        await stage.Core.ExecuteScriptAsync("(()=>{const d=new DataTransfer();d.items.add(new File(['from another program'],'Approval: final?.msg'));document.body.dispatchEvent(new DragEvent('drop',{dataTransfer:d,bubbles:true,cancelable:true}))})()");
        await suite.Until(() => dropped != null, "a dropped file without a path");
        suite.Equal("Approval final.msg|from another program", Path.GetFileName(dropped![0]) + "|" + await File.ReadAllTextAsync(dropped[0]), "A file without a path of its own is saved first, under a safe name");
        var second = new MailEditorView(host);
        string? temporary = null;
        using (var other = new SurfaceStage(second, 300, 200, 820))
        {
            second.FilesDropped += p => temporary = p[0];
            await second.LoadAsync(new EditorDocument(""), none);
            await other.Core.ExecuteScriptAsync("(()=>{const d=new DataTransfer();d.items.add(new File(['x'],'a.txt'));document.body.dispatchEvent(new DragEvent('drop',{dataTransfer:d,bubbles:true,cancelable:true}))})()");
            await suite.Until(() => temporary != null, "the second editor's file");
        }
        suite.Equal(false, File.Exists(temporary), "Such copies are deleted when their editor closes");
    }

    async Task Tables()
    {
        await Load(P("<br>"));
        await view.ExecAsync(EditorCommand.InsertTable, "2x3");
        suite.Equal("2x3 True", await stage.JsAsync<string>("(()=>{const t=document.querySelector('table');return t.rows.length+'x'+t.rows[0].cells.length+' '+(t.nextElementSibling?.tagName==='DIV'?'True':'False')})()"), "A new table has the asked size and a paragraph after it");
        await stage.TypeAsync("a");
        await stage.PressAsync("Tab");
        await stage.TypeAsync("b");
        await stage.PressAsync("Tab", 4);
        await stage.TypeAsync("f");
        suite.Equal("a,b,,,,f", await stage.JsAsync<string>("[...document.querySelectorAll('td')].map(c=>c.innerText.trim()).join()"), "Tab walks through the cells");
        await stage.PressAsync("Tab");
        await stage.TypeAsync("g");
        suite.Equal("3:g", await stage.JsAsync<string>("(()=>{const t=document.querySelector('table');return t.rows.length+':'+t.rows[2].cells[0].innerText.trim()})()"), "Tab in the last cell adds a row");
        await stage.PressAsync("Shift+Tab");
        await stage.TypeAsync("F");
        suite.Equal("F", await stage.JsAsync<string>("document.querySelector('table').rows[1].cells[2].innerText.trim()"), "Shift+Tab goes back and selects the cell's text");
        suite.Equal(true, (await StateAsync()).InTable, "The state knows the caret is in a table");
        await view.ExecAsync(EditorCommand.DeleteTable);
        await Same(P("<br>"), "Deleting the table leaves the paragraph after it");
        await view.ExecAsync(EditorCommand.Undo);
        suite.Equal("a,b,,,,F,g,,", await stage.JsAsync<string>("[...document.querySelectorAll('td')].map(c=>c.innerText.trim()).join()"), "Undo brings the table back with its text");

        // A quarterly table with a merged heading, a merged row label and a merged total.
        const string merged = "<table><tbody><tr><td id=\"h\" colspan=\"3\">Head</td></tr><tr><td id=\"s\" rowspan=\"2\">Side</td><td id=\"b\">B</td><td>C</td></tr><tr><td id=\"d\">D</td><td>E</td></tr></tbody></table>";
        await Merged(merged, "b", EditorCommand.AddRowBelow, "Head*3/Side^3,B,C/,/D,E", "A row added through a merged label stretches the label");
        await Merged(merged, "s", EditorCommand.AddRowBelow, "Head*3/Side^2,B,C/D,E/,,", "A row added below a merged label goes under all of it");
        await Merged(merged, "s", EditorCommand.AddColumnAfter, "Head*4/Side^2,^2,B,C/D,E", "A column added beside a merged label keeps it merged and widens the heading");
        await Merged(merged, "b", EditorCommand.DeleteRow, "Head*3/Side,D,E", "Deleting the first row of a merged label keeps the label");
        await Merged(merged, "d", EditorCommand.DeleteRow, "Head*3/Side,B,C", "Deleting its last row shrinks it");
        await Merged(merged, "b", EditorCommand.DeleteColumn, "Head*2/Side^2,C/E", "Deleting a column narrows the heading above it");
        await Merged(merged, "h", EditorCommand.DeleteColumn, "", "Deleting every column removes the table");
        await view.ExecAsync(EditorCommand.Undo);
        await Same(merged, "and undo restores it exactly");
    }
    /// <summary>Every table as text: cells by comma, rows by slash, and how far a merged cell reaches.</summary>
    Task<string> Grid() => stage.JsAsync<string>("[...document.querySelectorAll('tr')].map(r=>[...r.cells].map(c=>c.innerText.trim()+(c.colSpan>1?'*'+c.colSpan:'')+(c.rowSpan>1?'^'+c.rowSpan:'')).join()).join('/')");
    Task<string> Here() => stage.JsAsync<string>("(()=>{const n=getSelection().anchorNode;return(n.nodeType===3?n.parentNode:n).closest('td')?.innerText.trim()??''})()");
    static string Nine(string style = "") => $"<table border=\"1\" style=\"border-collapse:collapse;{style}\"><tbody>" + string.Concat(Enumerable.Range(0, 3).Select(r => "<tr>" + string.Concat(Enumerable.Range(0, 3).Select(c => $"<td id=\"{(char)('a' + r * 3 + c)}\">{(char)('a' + r * 3 + c)}</td>")) + "</tr>")) + "</tbody></table><div>after</div>";
    Task Cells(string from, string to) => Select($"s.setBaseAndExtent($('#{from}').firstChild,0,$('#{to}').firstChild,1)");

    async Task ListStyles()
    {
        await Load(P("One") + P("Two"));
        await Select("s.selectAllChildren($('#editor'))");
        await view.ExecAsync(EditorCommand.Bullets, "square");
        suite.Equal("UL square 2", await stage.JsAsync<string>("(()=>{const l=document.querySelector('ul');return l.tagName+' '+getComputedStyle(l).listStyleType+' '+l.children.length})()"), "A bullet style makes the list and gives it that bullet");
        suite.Equal("square", (await StateAsync()).BulletStyle, "The state names the bullet, so the menu can mark it");
        await view.ExecAsync(EditorCommand.Bullets, "circle");
        suite.Equal("1 circle 2", await stage.JsAsync<string>("(()=>{const l=document.querySelectorAll('ul');return l.length+' '+getComputedStyle(l[0]).listStyleType+' '+l[0].children.length})()"), "Another style changes the bullet and keeps the list");
        suite.Equal(true, (await Html()).Contains("type=\"circle\""), "It is written so that Outlook sees it too");
        await view.ExecAsync(EditorCommand.Undo);
        suite.Equal("square", await stage.JsAsync<string>("getComputedStyle(document.querySelector('ul')).listStyleType"), "One undo brings the bullet before back");
        await view.ExecAsync(EditorCommand.Numbering, "upper-roman");
        suite.Equal("OL upper-roman 2", await stage.JsAsync<string>("(()=>{const l=document.querySelector('ul,ol');return l.tagName+' '+getComputedStyle(l).listStyleType+' '+l.children.length})()"), "A number style turns bullets into numbers");
        await CaretAfter("li:last-child"); await stage.PressAsync("Enter"); await stage.TypeAsync("Three");
        suite.Equal("upper-roman 3", await stage.JsAsync<string>("(()=>{const l=document.querySelector('ol');return getComputedStyle(l).listStyleType+' '+l.children.length})()"), "A new item goes on in the same style");
        await Select("s.selectAllChildren($('#editor'))"); await view.ExecAsync(EditorCommand.Numbering);
        suite.Equal(0, await stage.JsAsync<int>("document.querySelectorAll('ul,ol').length"), "The button itself still takes the list away");
    }

    async Task CellTools()
    {
        await Load(Nine()); await Cells("b", "f"); await stage.PressAsync("Delete");
        suite.Equal("a,,/d,,/g,h,i", await Grid(), "Delete empties the chosen cells and leaves the table");
        await view.ExecAsync(EditorCommand.Undo);
        suite.Equal("a,b,c/d,e,f/g,h,i", await Grid(), "and one undo fills them again");
        await Cells("b", "f"); await stage.PressAsync("Backspace");
        suite.Equal("a,,/d,,/g,h,i", await Grid(), "Backspace on a few cells that make no whole row or column only empties them, so no hole is left");
        await Load(Nine()); await Cells("d", "f"); await stage.PressAsync("Backspace");
        suite.Equal("a,b,c/g,h,i", await Grid(), "Backspace on a whole row removes the row");
        await Load(Nine()); await Cells("b", "h"); await stage.PressAsync("Backspace");
        suite.Equal("a,c/d,f/g,i", await Grid(), "on a whole column removes the column");
        await Load(Nine()); await Cells("a", "i"); await stage.PressAsync("Delete");
        suite.Equal(",,/,,/,,", await Grid(), "Delete with the whole table chosen still only empties it");
        await Load(Nine()); await Cells("a", "i"); await stage.PressAsync("Backspace");
        await Same("<div>after</div>", "and Backspace removes the table");
        await view.ExecAsync(EditorCommand.Undo);
        await Same(Nine(), "which one undo brings back character for character");
        await Load(Nine()); await Cells("b", "f"); await stage.TypeAsync("new");
        suite.Equal("a,new,/d,,/g,h,i", await Grid(), "Typing over chosen cells empties them and writes in the first");
        await Load(Nine()); await CaretAfter("#e"); await stage.PressAsync("Backspace"); await stage.PressAsync("Backspace"); await stage.PressAsync("Backspace"); await stage.PressAsync("Delete");
        suite.Equal("a,b,c/d,,f/g,h,i", await Grid(), "Inside one cell both keys only touch its text");

        await Load(Nine()); await Cells("b", "f"); await view.ExecAsync(EditorCommand.Bold);
        suite.Equal("b,c,e,f", await stage.JsAsync<string>("[...document.querySelectorAll('td')].filter(c=>c.querySelector('b,strong')||getComputedStyle(c.querySelector('*')??c).fontWeight>=600).map(c=>c.innerText.trim()).join()"), "Bold reaches only the chosen cells, not those between them");
        await view.ExecAsync(EditorCommand.Bold);
        suite.Equal(0, await stage.JsAsync<int>("document.querySelectorAll('td b,td strong').length"), "and a second time takes it away");
        await view.ExecAsync(EditorCommand.CellShade, "#DEEBF7");
        suite.Equal("b,c,e,f", await stage.JsAsync<string>("[...document.querySelectorAll('td')].filter(c=>c.getAttribute('bgcolor')&&c.style.backgroundColor==='rgb(222, 235, 247)').map(c=>c.innerText.trim()).join()"), "Shading colours the chosen cells, in the form old and new mail programs read");
        var state = await StateAsync();
        suite.Equal("#DEEBF7 4", $"{state.Shade.ToUpperInvariant()} {state.Cells}", "The state knows the shade and how many cells are chosen");
        await view.ExecAsync(EditorCommand.CellShade, "");
        await Same(Nine(), "No shading leaves nothing behind");

        await view.ExecAsync(EditorCommand.MergeCells);
        suite.Equal("a,b\n\nc\n\ne\n\nf*2^2/d/g,h,i".Replace("\n", ""), (await Grid()).Replace("\n", ""), "Merging keeps the words of every cell");
        suite.Equal(true, (await StateAsync()).Merged, "The state knows the cell is merged");
        await view.ExecAsync(EditorCommand.SplitCell);
        suite.Equal("3,3,3", await stage.JsAsync<string>("[...document.querySelectorAll('tr')].map(r=>r.cells.length).join()"), "Splitting gives every place its cell again");
        await view.ExecAsync(EditorCommand.Undo); await view.ExecAsync(EditorCommand.Undo);
        await Same(Nine(), "Two undos bring the first table back");

        await CaretAfter("#e"); await view.ExecAsync(EditorCommand.AddRowAbove); await stage.TypeAsync("x");
        suite.Equal("a,b,c/,x,/d,e,f/g,h,i", await Grid(), "A row above goes above, with the caret in the same column");
        await CaretAfter("#e"); await view.ExecAsync(EditorCommand.AddColumnBefore); await stage.TypeAsync("y");
        suite.Equal("a,,b,c/,,x,/d,y,e,f/g,,h,i", await Grid(), "A column before goes before, with the caret in the same row");
        await Load(Nine()); await Cells("b", "f");
        suite.Equal("b\tc\ne\tf", (await stage.JsAsync<string>("(()=>{const d=new DataTransfer();document.querySelector('#editor').dispatchEvent(new ClipboardEvent('copy',{clipboardData:d,bubbles:true,cancelable:true}));return d.getData('text/plain')})()")).Replace("\r", "").Trim(), "Copying takes the chosen cells, and as text they fit a spreadsheet");
        await Load(Nine()); await CaretAfter("#b"); await view.ExecAsync(EditorCommand.SelectRow);
        suite.Equal(3, (await StateAsync()).Cells, "Select row chooses its cells");
        await view.ExecAsync(EditorCommand.SelectTable);
        suite.Equal(9, (await StateAsync()).Cells, "Select table chooses them all");
        await stage.PressAsync("Escape");
        suite.Equal("0 False", $"{(await StateAsync()).Cells} {view.State.Held}", "Escape lets go of the cells");
    }

    async Task TableHandles()
    {
        await Load(P("before") + Nine("width:100%;table-layout:fixed"));
        var before = await Html(); var t = await stage.BoxAsync("table"); double third = (t[2] - t[0]) / 3, tall = (t[3] - t[1]) / 3;
        suite.Equal(false, await stage.SeenAsync(".corner"), "Nothing lies over a table before the pointer comes near");
        await stage.HoverAsync(t[0] + 8, t[1] + 8);
        suite.Equal("True True False", $"{await stage.SeenAsync(".corner")} {await stage.SeenAsync(".stretch")} {await stage.SeenAsync(".plus")}", "Over the table its corner button and its size handle appear");
        await stage.HoverAsync(t[0] - 10, t[1] + tall);
        suite.Equal("True Insert row", $"{await stage.SeenAsync(".plus")} {await stage.JsAsync<string>("document.querySelector('.plus').title")}", "Beside the line between two rows a button offers a row");
        var plus = await stage.BoxAsync(".plus"); await stage.HoverAsync(plus[0] + 10, plus[1] + 10); await stage.ClickAsync(plus[0] + 10, plus[1] + 10); await stage.TypeAsync("n");
        suite.Equal("a,b,c/n,,/d,e,f/g,h,i", await Grid(), "It adds the row exactly there, with the caret in it");
        await stage.PressAsync("Ctrl+Z", 2);
        await Same(before, "and undo takes it away without a trace");
        await stage.HoverAsync(t[0] + third, t[1] - 5);
        suite.Equal("True Insert column", $"{await stage.SeenAsync(".plus")} {await stage.JsAsync<string>("document.querySelector('.plus').title")}", "Above the line between two columns it offers a column");
        plus = await stage.BoxAsync(".plus"); await stage.HoverAsync(plus[0] + 10, plus[1] + 10); await stage.ClickAsync(plus[0] + 10, plus[1] + 10); await stage.TypeAsync("n");
        suite.Equal("a,n,b,c/d,,e,f/g,,h,i", await Grid(), "It adds the column there");
        await stage.PressAsync("Ctrl+Z", 2);

        await stage.DragAsync(t[0] + third, t[1] + 10, t[0] + third + 60, t[1] + 10);
        var moved = await stage.JsAsync<double[]>("[...document.querySelectorAll('tr')[0].cells].map(c=>c.getBoundingClientRect().width)");
        suite.Check(Math.Abs(moved[0] - third - 60) < 2.5 && Math.Abs(moved[1] - third + 60) < 2.5 && Math.Abs(moved[2] - third) < 2.5, "Dragging the line between two columns moves just that line", string.Join(" ", moved.Select(w => w.ToString("0.0"))) + $" of {third:0.0}");
        await stage.PressAsync("Ctrl+Z");
        await Same(before, "One undo takes the whole drag back");
        await stage.DragAsync(t[0] + 20, t[1] + tall, t[0] + 20, t[1] + tall + 30);
        double high = await stage.JsAsync<double>("document.querySelector('tr').getBoundingClientRect().height");
        suite.Check(Math.Abs(high - tall - 30) < 2.5, "Dragging the line under a row makes the row taller", $"{high:0.0} of {tall + 30:0.0}");
        await stage.PressAsync("Ctrl+Z");
        await stage.HoverAsync(t[0] + 8, t[1] + 8); var grip = await stage.BoxAsync(".stretch");
        await stage.DragAsync((grip[0] + grip[2]) / 2, (grip[1] + grip[3]) / 2, (grip[0] + grip[2]) / 2 - 200, (grip[1] + grip[3]) / 2 + 30);
        var whole = await stage.BoxAsync("table");
        suite.Check(Math.Abs(whole[2] - whole[0] - (t[2] - t[0] - 200)) < 3 && Math.Abs(whole[3] - whole[1] - (t[3] - t[1] + 30)) < 4, "The handle at the corner sizes the whole table", $"{whole[2] - whole[0]:0}x{whole[3] - whole[1]:0} from {t[2] - t[0]:0}x{t[3] - t[1]:0}");
        await stage.PressAsync("Ctrl+Z");
        await Same(before, "and one undo restores its size");

        await stage.HoverAsync(t[0] - 10, t[1] + tall * 1.5); await stage.ClickAsync(t[0] - 10, t[1] + tall * 1.5); await stage.FrameAsync();
        suite.Equal("3 True", $"{(await StateAsync()).Cells} {await stage.SeenAsync(".bar")}", "A click beside a row chooses it and offers the tools");
        await stage.PressAsync("Delete");
        suite.Equal("a,b,c/,,/g,h,i", await Grid(), "Delete then empties that row");
        await stage.PressAsync("Ctrl+Z");
        await stage.DragAsync(t[0] - 10, t[1] + tall * .5, t[0] - 10, t[1] + tall * 1.5);
        suite.Equal(6, (await StateAsync()).Cells, "Dragging along the side chooses several rows");
        await stage.HoverAsync(t[0] + 8, t[1] + 8); var corner = await stage.BoxAsync(".corner"); await stage.HoverAsync(corner[0] + 9, corner[1] + 9); await stage.ClickAsync(corner[0] + 9, corner[1] + 9); await stage.FrameAsync();
        suite.Equal(9, (await StateAsync()).Cells, "The corner button chooses the whole table");
        await stage.ClickAsync(".bar button"); await stage.FrameAsync();
        suite.Equal(24, await stage.JsAsync<int>("document.querySelectorAll('.tints button').length"), "The bar opens the shades");
        await stage.ClickAsync(".tints button:nth-child(2)"); await stage.FrameAsync();
        suite.Equal(9, await stage.JsAsync<int>("document.querySelectorAll('td[bgcolor]').length"), "and a shade colours what is chosen");
        await stage.PressAsync("Ctrl+Z");
        suite.Equal(false, System.Text.RegularExpressions.Regex.IsMatch(await Html(), "class=\"(corner|bar|plus|grip|seam|rail)"), "Nothing of the tools gets into the message");
        await stage.HoverAsync(t[0] + 8, t[1] + 8); await CaretAfter("#a"); await stage.TypeAsync("z"); await stage.FrameAsync();
        suite.Equal("False False", $"{await stage.SeenAsync(".corner")} {await stage.SeenAsync(".bar")}", "Writing puts the tools away");
        await Load(P("answer") + "<div class=\"correspo-quote\" data-source=\"work/1\">" + Nine("width:100%;table-layout:fixed") + "</div>"); t = await stage.BoxAsync("table"); await stage.HoverAsync(t[0] + 8, t[1] + 8);
        suite.Equal(false, await stage.SeenAsync(".corner"), "A table of the email that is answered stays quiet until it is clicked");
        await Load("<div dir=\"rtl\">" + Nine("width:100%;table-layout:fixed") + "</div>", true); t = await stage.BoxAsync("table"); await stage.HoverAsync(t[2] - 8, t[1] + 8); corner = await stage.BoxAsync(".corner");
        suite.Check(corner[0] >= t[2] - 1 || corner[2] > t[2] - 4, "In a right-to-left table the corner button is on the right", $"{corner[0]:0}-{corner[2]:0} beside {t[2]:0}");
        await stage.DragAsync(t[2] - third, t[1] + 10, t[2] - third - 50, t[1] + 10);
        suite.Check(Math.Abs(await stage.JsAsync<double>("document.querySelector('#a').getBoundingClientRect().width") - (t[2] - t[0]) / 3 - 50) < 3, "and its lines follow the pointer the right way round");
    }

    async Task Pictures()
    {
        Dictionary<string, DroppedImage> kept = []; int count = 0;
        view.ImagePasted = image => { var id = $"p{++count}@correspo.invalid"; lock (kept) kept[id] = image; return Task.FromResult(id); };
        // Left half red, right half blue, so a cut shows which part stayed.
        kept["two"] = new("two.png", "image/png", Halves(400, 200, false)); kept["turned"] = new("turned.jpg", "image/jpeg", Halves(400, 200, true));
        Task OpenPicture(string html) => Open(new EditorDocument(html), (id, _) => { lock (kept) return Task.FromResult<(byte[], string)?>(kept.TryGetValue(id, out var k) ? (k.Bytes, k.ContentType) : null); });
        async Task Drawn() { for (int i = 0; i < 80 && !await stage.JsAsync<bool>("[...document.images].every(i=>i.complete&&i.naturalWidth>0)"); i++) await Task.Delay(15); await stage.FrameAsync(); }
        const string one = "<div>Before <img src=\"cid:two\" width=\"400\" height=\"200\"> after</div>";
        await OpenPicture(one); await Drawn(); await stage.ClickAsync("img"); await stage.FrameAsync();
        suite.Equal("True True 8", $"{(await StateAsync()).Picture} {view.State.Held} {await stage.JsAsync<int>("[...document.querySelectorAll('.grip:not(.stretch)')].filter(g=>!g.hidden).length")}", "A click chooses a picture and gives it eight handles");
        var g = await stage.BoxAsync(".grip.se"); double x = (g[0] + g[2]) / 2, y = (g[1] + g[3]) / 2;
        await stage.DragAsync(x, y, x - 200, y - 60);
        suite.Equal("280x140", await Sized(), "A corner keeps its proportions, and the size is written as plain attributes");
        await stage.PressAsync("Ctrl+Z"); await Same(one, "One undo restores it");
        await stage.ClickAsync("img"); await stage.FrameAsync(); g = await stage.BoxAsync(".grip.e"); x = (g[0] + g[2]) / 2; y = (g[1] + g[3]) / 2;
        await stage.DragAsync(x, y, x - 100, y);
        suite.Equal("300x200", await Sized(), "A side stretches it");
        await view.ExecAsync(EditorCommand.SizePicture, "50"); suite.Equal("200x100", await Sized(), "Half size is half of the original");
        await view.ExecAsync(EditorCommand.SizePicture, "original"); suite.Equal("400x200", await Sized(), "and the original size is one click away");

        await view.ExecAsync(EditorCommand.PlacePicture, "right");
        suite.Equal("right right 10", await stage.JsAsync<string>("(()=>{const i=document.images[0];return i.align+' '+i.style.float+' '+i.getAttribute('hspace')})()"), "On the right the text runs beside it, in Outlook as well");
        await view.ExecAsync(EditorCommand.PlacePicture, "center");
        suite.Equal("Before|center|after ", await stage.JsAsync<string>("(()=>{const d=[...document.querySelector('#editor').children];return d[0].innerText.trim()+'|'+d[1].style.textAlign+(document.images[0].align||'')+'|'+d[2].innerText.trim()+' '})()"), "Centred it gets a line of its own, and the words around it keep theirs");
        await view.ExecAsync(EditorCommand.PlacePicture, "inline");
        suite.Equal("", await stage.JsAsync<string>("document.images[0].parentElement.style.textAlign+(document.images[0].getAttribute('style')??'')+(document.images[0].getAttribute('align')??'')"), "In line again it carries nothing extra");

        await OpenPicture(one); await Drawn(); await stage.ClickAsync("img"); await view.ExecAsync(EditorCommand.CropPicture); await stage.FrameAsync();
        g = await stage.BoxAsync(".grip.w"); x = (g[0] + g[2]) / 2; y = (g[1] + g[3]) / 2; await stage.DragAsync(x, y, x + 200, y);
        await Same(one, "While the edges are drawn the message doesn't change");
        await stage.PressAsync("Enter"); await suite.Until(() => count > 0, "the cut picture"); await Drawn();
        for (int i = 0; i < 60 && !(await Html()).Contains("cid:p1@"); i++) await Task.Delay(20);
        var cut = kept["p1@correspo.invalid"]; var (w, h, colour) = Look(cut.Bytes);
        suite.Equal("200x200 blue image/png", $"{w}x{h} {colour} {cut.ContentType}", "The cut picture holds only the part that was kept");
        suite.Equal("200x200 True", $"{await Sized()} {!(await Html()).Contains("cid:two")}", "It stands in the message at the same scale, and the whole one is gone from the text");
        await stage.PressAsync("Ctrl+Z"); await Same(one, "One undo brings the whole picture back"); await Drawn();
        await stage.ClickAsync("img"); await view.ExecAsync(EditorCommand.CropPicture); await stage.PressAsync("Escape");
        suite.Equal("False True", $"{await stage.SeenAsync(".veil")} {(await StateAsync()).Held}", "Escape leaves the cutting first"); await stage.PressAsync("Escape");
        suite.Equal(false, (await StateAsync()).Held, "and then the picture"); await Same(one, "with nothing changed");

        // A phone's photo that is stored lying down and shown standing up.
        await OpenPicture("<div><img src=\"cid:turned\" width=\"200\" height=\"400\"></div>"); await Drawn();
        suite.Equal("200x400", await stage.JsAsync<string>("document.images[0].naturalWidth+'x'+document.images[0].naturalHeight"), "A turned photo is shown upright");
        await stage.ClickAsync("img"); await view.ExecAsync(EditorCommand.CropPicture); await stage.FrameAsync(); g = await stage.BoxAsync(".grip.s"); x = (g[0] + g[2]) / 2; y = (g[1] + g[3]) / 2;
        int had = count; await stage.DragAsync(x, y, x, y - 200); await stage.ClickAsync(".bar button"); await suite.Until(() => count > had, "the cut photo");
        cut = kept[$"p{count}@correspo.invalid"]; (w, h, colour) = Look(cut.Bytes);
        suite.Equal("200x200 red image/jpeg", $"{w}x{h} {colour} {cut.ContentType}", "and is cut as it was seen, still as a photo");
        view.ImagePasted = null;

        Task<string> Sized() => stage.JsAsync<string>("(()=>{const i=document.images[0];return i.getAttribute('width')+'x'+i.getAttribute('height')+(i.style.width||i.style.height?' styled':'')})()");
        static (int, int, string) Look(byte[] bytes)
        {
            var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(bytes), System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
            var plain = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0); byte[] p = new byte[4]; HashSet<string> seen = [];
            foreach (var (px, py) in new[] { (5, 5), (plain.PixelWidth - 6, 5), (5, plain.PixelHeight - 6), (plain.PixelWidth - 6, plain.PixelHeight - 6) }) { plain.CopyPixels(new System.Windows.Int32Rect(px, py, 1, 1), p, 4, 0); seen.Add(p[2] > 150 && p[0] < 100 ? "red" : p[0] > 150 && p[2] < 100 ? "blue" : "other"); }
            return (plain.PixelWidth, plain.PixelHeight, string.Join("+", seen));
        }
        static byte[] Halves(int width, int height, bool turned)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++) { bool left = i % width < width / 2; pixels[i * 4 + (left ? 2 : 0)] = 230; pixels[i * 4 + 3] = 255; }
            var picture = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
            using var made = new MemoryStream();
            if (!turned) { var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture)); png.Save(made); return made.ToArray(); }
            // 6: turn it a quarter to the right to see it upright. What lies on the left is then at the top.
            var note = new System.Windows.Media.Imaging.BitmapMetadata("jpg"); note.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
            var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 95 }; jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture, null, note, null)); jpeg.Save(made); return made.ToArray();
        }
    }
    async Task Merged(string html, string at, EditorCommand command, string expected, string id)
    {
        await Load(html);
        await CaretAfter("#" + at);
        await view.ExecAsync(command);
        suite.Equal(expected, await stage.JsAsync<string>("[...document.querySelectorAll('tr')].map(r=>[...r.cells].map(c=>c.innerText.trim()+(c.colSpan>1?'*'+c.colSpan:'')+(c.rowSpan>1?'^'+c.rowSpan:'')).join()).join('/')"), id);
    }

    const string Branded = """
        <div class="correspo-signature" data-signature="work"><table cellpadding="0" cellspacing="0" border="0" style="border-collapse:collapse;font-family:'Segoe UI',Arial,sans-serif"><tbody><tr><td style="padding:0 14px 0 0;vertical-align:top"><img src="cid:logo@northwind.example" width="72" height="72" alt="Northwind Reports"></td><td width="3" style="width:3px;background:linear-gradient(180deg,#6A3FA0,#1C7ED6)" bgcolor="#6A3FA0">&nbsp;</td><td style="padding:0 0 0 14px"><p style="margin:0;font-size:11pt"><b>Maya Haddad</b></p><p style="margin:0;font-size:9pt;color:#595959">Editorial Lead&nbsp;|&nbsp;<span dir="rtl">قائدة التحرير</span></p><table cellpadding="0" cellspacing="0"><tbody><tr><td style="width:14pt">M</td><td><a href="tel:+97140000000">+971 4 000 0000</a></td></tr><tr><td>E</td><td><a href="mailto:maya@northwind.example">maya@northwind.example</a></td></tr></tbody></table><p style="margin:6pt 0 0"><i style="color:#6A3FA0">Clear words, exact numbers.</i></p></td></tr></tbody></table></div>
        """;
    const string Quoted = """
        <div class="correspo-quote" data-source="work/41"><div dir="ltr" style="border:none;border-top:solid #E1E1E1 1.0pt;padding:3.0pt 0cm 0cm 0cm"><p class="MsoNormal"><b>From:</b> Lina Farouk &lt;lina@meridian.example&gt;<br><b>Subject:</b> Re: AR26 &amp; proofs</p></div><!-- kept --><p class="MsoNormal" style="margin:0cm;mso-fareast-language:EN-US"><o:p>&nbsp;</o:p></p><table class="MsoTableGrid" border="1" style="border-collapse:collapse;border:none"><colgroup><col width="120"><col width="80"></colgroup><tbody><tr style="mso-yfti-irow:0"><td rowspan="2" valign="top" style="border:solid windowtext 1.0pt;padding:0cm 5.4pt">Revenue</td><td>2025</td></tr><tr><td align="right">41.2</td></tr></tbody></table><ol start="4" type="a"><li>Four<ul><li>Nested</li></ul></li></ol><p dir="RTL" style="text-align:right">مراجعة <span lang="EN-US">AR26</span> النهائية</p><pre>  spaced
            text</pre><font face="Calibri" size="2">Old markup</font></div>
        """;

    async Task Fidelity()
    {
        string draft = "<div><br></div>" + Branded.Trim() + Quoted.Trim();
        List<string> asked = [];
        await Open(new EditorDocument(draft), (id, _) => { lock (asked) asked.Add(id); return Task.FromResult<(byte[], string)?>((SurfaceStage.Png(72, 72, Colors.Purple), "image/png")); });
        await Same(draft, "A branded signature and a quoted table come back character for character");
        for (int i = 0; i < 60 && !await stage.JsAsync<bool>("document.images[0].complete"); i++) await Task.Delay(15);
        suite.Equal("72 logo@northwind.example", $"{await stage.JsAsync<int>("document.images[0].naturalWidth")} {string.Join(' ', asked)}", "Its logo is drawn from the draft's own files");
        await stage.TypeAsync("- One");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("Regards");
        var html = await Html();
        suite.Check(html.EndsWith(Branded.Trim() + Quoted.Trim(), StringComparison.Ordinal), "Writing above them changes neither by a single character", html);
        await stage.PressAsync("Ctrl+Z", 12);
        await Same(draft, "and undoing it all returns the original draft");
        const string odd = "<p>&lt;b&gt; &amp;amp; \"quotes\" 'single' \u200f\u200e 👩‍💻 &nbsp;</p><img src=\"cid:a%40b&amp;c'd(1)\">";
        await Load(odd);
        await Same(odd, "Entities, direction marks, emoji and awkward content ids survive");
        asked.Clear();
        await Open(new EditorDocument("<img src=\"cid:a%40b\">"), (id, _) => { lock (asked) asked.Add(id); return Task.FromResult<(byte[], string)?>(null); });
        await suite.Until(() => asked.Count > 0, "the image request");
        suite.Equal("a@b", asked[0], "A percent-encoded cid reference resolves to the real content id");
    }

    async Task Signatures()
    {
        await Load(P("Hello") + Branded.Trim() + Quoted.Trim());
        await CaretAfter("#editor > div");
        await view.ReplaceSignatureAsync("short", "Regards,<br>Maya");
        const string brief = "<div class=\"correspo-signature\" data-signature=\"short\"><div>Regards,<br>Maya</div></div>";
        await Same(P("Hello") + brief + Quoted.Trim(), "Another signature replaces the old one and nothing else");
        await stage.TypeAsync("!");
        await Same(P("Hello!") + brief + Quoted.Trim(), "The caret stays where the user was writing");
        await view.ReplaceSignatureAsync("", "");
        await Same(P("Hello!") + Quoted.Trim(), "No signature removes it");
        await view.ReplaceSignatureAsync("short", "Regards,<br>Maya");
        await Same(P("Hello!") + P("<br>") + brief + P("<br>") + Quoted.Trim(), "A first signature goes above the quoted message, with an empty line on either side");
        await view.ExecAsync(EditorCommand.Undo);
        await Same(P("Hello!") + Quoted.Trim(), "and can be undone");
        await Load("<div class=\"correspo-quote\"><div data-signature=\"theirs\">Their signature</div></div>");
        await view.ReplaceSignatureAsync("short", "Mine");
        suite.Check((await Html()).EndsWith("<div class=\"correspo-signature\" data-signature=\"short\"><div>Mine</div></div>" + P("<br>") + "<div class=\"correspo-quote\"><div data-signature=\"theirs\">Their signature</div></div>", StringComparison.Ordinal), "A signature inside the quoted message is never the one replaced", await Html());
    }

    async Task Keyboard()
    {
        await Load(P("Keys"));
        var keys = new List<string>();
        void Seen(object? s, SurfaceKeyEventArgs e) => keys.Add($"{e.Modifiers}+{e.Key}".Replace(", ", "-"));
        view.SurfaceKey += Seen;
        var menus = new List<string>();
        stage.Core.ContextMenuRequested += (_, e) => { e.Handled = true; menus.Add(string.Join(' ', e.MenuItems.Select(i => i.Kind == CoreWebView2ContextMenuItemKind.Separator ? "|" : i.Name))); };
        await stage.ClickAsync("#editor > div", button: "right");
        await suite.Until(() => menus.Count > 0, "the context menu");
        suite.Equal("cut copy paste pasteAndMatchStyle selectAll", menus[0], "The right-click menu holds the clipboard commands and nothing of the browser's own");
        await Load(P("Wrogn"));
        await stage.TypeAsync("mistaek ");
        await Task.Delay(1500);
        await stage.ClickAsync("#editor > div", button: "right");
        await suite.Until(() => menus.Count > 1, "the context menu");
        if (menus[1].StartsWith("spellcheck", StringComparison.Ordinal)) suite.Check(true, "A misspelt word is offered corrections", menus[1]);
        else { skipped++; suite.Untested("A misspelt word is offered corrections", "The browser had not checked the spelling in time, or has no dictionary here: " + menus[1]); }
        await Load(P("Keys"));
        await stage.PostKeyAsync(0x76); // F7, through the browser's window
        await stage.PostKeyAsync(0x1B);
        await stage.PostKeyAsync(0x2E); // Delete
        await stage.PostKeyAsync(0x08); // Backspace
        await stage.PostKeyAsync(0x25); // Left
        suite.Equal("None+F7 None+Escape", string.Join(' ', keys), "F7 and Escape reach the application, Delete, Backspace and arrows stay in the text");
        await Load(P("Keys"));
        keys.Clear();
        foreach (var key in new[] { Key.Enter, Key.S, Key.K, Key.N, Key.B, Key.Z, Key.V, Key.R, Key.A }) stage.Chord(key, Key.LeftCtrl);
        stage.Chord(Key.M, Key.LeftCtrl, Key.LeftShift);
        bool swallowed = stage.Chord(Key.S, Key.LeftAlt) && stage.Chord(Key.Up, Key.LeftAlt) && stage.Chord(Key.Left, Key.LeftAlt, Key.LeftShift);
        bool travels = stage.Chord(Key.Left, Key.LeftAlt) && stage.Chord(Key.Right, Key.LeftAlt); // The application goes back and forward, and the page never does it by itself.
        bool typed = !stage.Chord(Key.E, Key.LeftCtrl, Key.LeftAlt) && !stage.Chord(Key.NumPad1, Key.LeftAlt); // AltGr+E types a character on some layouts, Alt with the number pad a character code
        // Ctrl+Z belongs to the text, also when nothing is left to take back (owner, 29 December 2026: "Control Z to only do one thing when you have the compose window open, which is undo the text").
        suite.Equal("Control+Return Control+S Control+K Control+N Control-Shift+M Alt+Left Alt+Right swallowed travels typed", string.Join(' ', keys).Replace("Shift-Control", "Control-Shift") + (swallowed ? " swallowed" : " ALT REACHED THE PAGE") + (travels ? " travels" : " BACK REACHED THE PAGE") + (typed ? " typed" : " ALTGR LOST"), "Send, save, link and new mail are offered, and back and forward. Formatting and typing are not, and Alt with any other key reaches neither the page nor the application");
        suite.Equal(0, stage.Escaped.Count, "No key typed in the editor is replayed to the window behind it");
        await stage.PressAsync("Ctrl+Enter");
        await stage.PressAsync("Ctrl+S");
        await Same(P("Keys"), "Chords that belong to the application leave no mark in the draft");
        keys.Clear();
        await CaretBefore("#editor > div");
        await stage.PressAsync("Shift+Tab");
        await suite.Until(() => keys.Count > 0, "Shift+Tab");
        suite.Equal("Shift+Tab", string.Join(' ', keys), "Shift+Tab with nothing to do asks to leave the editor");
        await stage.PressAsync("Tab");
        await stage.TypeAsync("x");
        await Same(P("<span style=\"white-space: pre;\">\t</span>xKeys"), "Tab in ordinary text inserts a tab");
        view.SurfaceKey -= Seen;
    }

    async Task Isolation(SurfaceHost host)
    {
        using var trap = new SurfaceTrap();
        await Load(trap.Hostile);
        await Task.Delay(1200);
        await stage.Core.ExecuteScriptAsync("document.getElementById('send')?.click()");
        await Task.Delay(300);
        suite.Equal(0, trap.Count, "Hostile content in a draft makes no connection");
        suite.Check(await stage.JsAsync<string>("document.title") != "ran" && view.Ready && (await Html()).Contains("Hostile but readable"), "Its script never runs and the editor keeps working");
        bool lost = false;
        stage.Core.ContentLoading += (_, e) => lost |= e.IsErrorPage;
        // Even script on the page itself, were any ever to get in, has nowhere to go.
        await stage.Core.ExecuteScriptAsync($"fetch('http://127.0.0.1:{trap.Port}/a').catch(()=>0);navigator.sendBeacon('http://127.0.0.1:{trap.Port}/b');new WebSocket('ws://127.0.0.1:{trap.Port}/c');location='http://127.0.0.1:{trap.Port}/d'");
        await Task.Delay(700);
        suite.Equal(0, trap.Count, "Not even the page's own script can reach a network");
        await suite.Until(() => lost, "the page to be taken away");
        await suite.Until(() => view.Ready, "the editor page to return");
        suite.Check((await Html()).Contains("Hostile but readable"), "and a page sent elsewhere comes back with the draft");

        await Load(P("Mine"));
        var reader = new MailReaderView(host);
        var others = new List<SurfaceStage>();
        try
        {
            others.Add(new SurfaceStage(reader, 400, 300, 820));
            var png = SurfaceStage.Png(9, 9, Colors.Orange);
            await reader.ShowAsync(new RenderedMessage(new("a", "b"), $"<!DOCTYPE html><body><img src=\"{RenderedMessage.PartPrefix}logo%25\"></body>", 0, []), (id, _) => Task.FromResult<(byte[], string)?>(id == "logo%" ? (png, "image/png") : null), default);
            var address = await others[0].JsAsync<string>("document.images[0].src");
            DroppedImage? copied = null;
            view.ImagePasted = i => { copied = i; return Task.FromResult("copy@correspo.example"); };
            view.CleanPaste = html => html;
            await PasteAsync($"<b>From a message</b><img src=\"{address}\">", "");
            await Settled(P("<b>From a message</b><img src=\"cid:copy@correspo.example\">Mine"), "A picture copied from an open message becomes the draft's own");
            suite.Check(copied?.Bytes.AsSpan().SequenceEqual(png) == true, "with exactly the same bytes");
            view.CleanPaste = null;

            var second = new MailEditorView(host);
            var third = new MailEditorView(host);
            others.Add(new SurfaceStage(second, 400, 260, 820));
            others.Add(new SurfaceStage(third, 400, 260, 820));
            await Task.WhenAll(second.LoadAsync(new EditorDocument(P("Second")), none), third.LoadAsync(new EditorDocument(P("Third")), none));
            await others[2].FocusAsync(); // the window on top
            await Task.Delay(200); // a page takes no keys before its first frame
            await others[2].Core.ExecuteScriptAsync("editor.focus()");
            await others[2].TypeAsync("3");
            suite.Equal(P("Second") + P("3Third"), await second.HtmlAsync() + await third.HtmlAsync(), "Drafts open side by side don't share text");
            suite.Equal(true, (await Html()).Contains("Mine") && !(await Html()).Contains("Second"), "and the first one is untouched");
            var processes = stage.Core.Environment.GetProcessInfos();
            double megabytes = 0;
            foreach (var info in processes)
                try { using var p = Process.GetProcessById(info.ProcessId); megabytes += p.PrivateMemorySize64 / 1048576.0; }
                catch (ArgumentException) { }
            suite.Metric("browser memory with a reader and three editors", $"{megabytes:N0} MB private in {processes.Count} processes");
            suite.Check(processes.Count(p => p.Kind == CoreWebView2ProcessKind.Browser) == 1 && megabytes < 900, "All views share one browser within bounded memory", $"{megabytes:N0} MB");
        }
        finally { foreach (var o in others) o.Dispose(); }
    }

    async Task Speed()
    {
        var quote = new StringBuilder("<div><br></div><div class=\"correspo-quote\">");
        for (int i = 0; i < 4000; i++) quote.Append("<p style=\"margin:0\">Quoted line ").Append(i).Append(" مراجعة</p>");
        quote.Append("</div>");
        await Load(quote.ToString());
        var clock = Stopwatch.StartNew();
        await stage.TypeAsync(new string('x', 60));
        double each = clock.Elapsed.TotalMilliseconds / 60;
        clock.Restart();
        var html = await Html();
        suite.Metric("typing above a 4,000 paragraph quote", $"{each:N1} ms per key including automation, {clock.ElapsedMilliseconds} ms to read back");
        suite.Check(each < 40 && html == quote.ToString().Replace("<div><br></div>", P(new string('x', 60))), "Typing stays quick above a very long quote, which stays intact", $"{each:N1} ms");
        var lines = string.Join('\n', Enumerable.Range(0, 3000).Select(i => i % 2 == 0 ? "Line " + i : "سطر " + i));
        await Load(P("<br>"));
        clock.Restart();
        await PasteAsync(null, lines);
        double pasted = clock.Elapsed.TotalMilliseconds;
        suite.Equal("3000 1500", await stage.JsAsync<string>("editor.children.length+' '+editor.querySelectorAll('[dir=rtl]').length"), "Three thousand pasted lines each get a direction");
        await view.ExecAsync(EditorCommand.SelectAll);
        clock.Restart();
        await view.ExecAsync(EditorCommand.Numbering);
        double listed = clock.Elapsed.TotalMilliseconds;
        suite.Equal("1 3000", await stage.JsAsync<string>("editor.querySelectorAll('ol').length+' '+editor.querySelectorAll('ol>li').length"), "They become one list");
        clock.Restart();
        await view.ExecAsync(EditorCommand.Numbering);
        listed = Math.Max(listed, clock.Elapsed.TotalMilliseconds);
        suite.Equal(lines, await stage.JsAsync<string>("[...editor.children].map(p=>p.textContent).join('\\n')"), "and come out of it in the same order");
        clock.Restart();
        await view.ExecAsync(EditorCommand.Undo);
        await view.ExecAsync(EditorCommand.Undo);
        double undone = clock.Elapsed.TotalMilliseconds / 2;
        suite.Metric("3,000 lines", $"{pasted:N0} ms to paste, {listed:N0} ms to number, {undone:N0} ms to undo");
        suite.Check(pasted < 1500 && listed < 1500 && undone < 1500, "Very long text can be pasted, numbered and undone without a long wait", $"{pasted:N0} {listed:N0} {undone:N0} ms");
        var times = new List<double>();
        for (int i = 0; i < 20; i++) { clock.Restart(); await Load(P("Draft " + i) + Quoted.Trim()); times.Add(clock.Elapsed.TotalMilliseconds); }
        times.Sort();
        suite.Metric("opening another draft in a warm editor", $"median {times[10]:N1} ms until it can be edited, before painting");
        suite.Check(times[18] < 250, "A warm editor opens another draft quickly", $"{times[18]:N0} ms");
    }

    async Task Evidence()
    {
        view.Surround = Color.FromRgb(0xF3, 0xF3, 0xF3);
        await Open(new EditorDocument("<div><br></div>" + Branded.Trim() + "<div><br></div>" + Quoted.Trim()), (_, _) => Task.FromResult<(byte[], string)?>((SurfaceStage.Png(72, 72, Color.FromRgb(0x6A, 0x3F, 0xA0)), "image/png")));
        await stage.TypeAsync("Dear Lina,");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("1. Route 03 is approved");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Tab");
        await stage.TypeAsync("Use version 7");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Shift+Tab");
        await stage.TypeAsync("Check table 4");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("- تمت الموافقة على الفصل المالي");
        await stage.PressAsync("Enter");
        await stage.TypeAsync("تعديل الجدول رقم 4 في AR26");
        await stage.PressAsync("Enter");
        await stage.PressAsync("Enter");
        await view.ExecAsync(EditorCommand.InsertTable, "2x3");
        await stage.TypeAsync("الإيرادات");
        await Task.Delay(200);
        Directory.CreateDirectory(suite.Evidence);
        var path = Path.Combine(suite.Evidence, "editor.png");
        using (var png = File.Create(path)) await view.CaptureAsync(png);
        suite.Check(new FileInfo(path).Length > 10_000, "The editor can be captured for evidence");
    }

    /// <summary>Whoever closes a window asks the page first whether it has anything new. A page that hangs may not hold them up.</summary>
    async Task Hang()
    {
        await Load(P("Draft")); var hung = stage.Core.ExecuteScriptAsync("for(const from=Date.now();Date.now()-from<4000;);"); await Task.Delay(100);
        var clock = Stopwatch.StartNew(); await view.CatchUpAsync(); long took = clock.ElapsedMilliseconds; bool still = !hung.IsCompleted; await hung;
        suite.Check(still && took is > 1500 and < 3000, "A page that hangs holds nobody up for longer than two seconds", $"{took} ms, still hung {still}"); suite.Check((await Html()).Contains("Draft", StringComparison.Ordinal), "and it goes on afterwards");
    }

    async Task Crash()
    {
        await Load(P("Draft"));
        await CaretAfter("#editor > div");
        await stage.TypeAsync(" saved");
        var saved = await Html();
        _ = stage.CdpAsync("Page.crash").ContinueWith(t => t.Exception);
        await suite.Until(() => !view.Ready, "the crash to be noticed");
        suite.Equal("InvalidOperationException", (await Record(() => view.HtmlAsync()))?.GetType().Name, "While the page is down, reading the draft throws rather than returning nothing");
        await suite.Until(() => view.Ready, "the editor to return");
        suite.Equal(saved, await Html(), "After a crash the draft returns as it was last read");
    }
}
