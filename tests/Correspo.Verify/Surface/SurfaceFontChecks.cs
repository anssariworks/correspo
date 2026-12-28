using System.Text;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>Everything the writer wrote says its font and its size when it leaves the editor, however it came in. The email below it and the signature stay as they are.</summary>
public sealed class SurfaceFontChecks : IChecks
{
    public string Area => "Fonts leaving the editor";
    public int Minimum => 30;
    public int Order => 104;

    static readonly Func<string, CancellationToken, Task<(byte[], string)?>> none = (_, _) => Task.FromResult<(byte[], string)?>(null);
    MailEditorView view = null!; SurfaceStage stage = null!; Suite suite = null!;

    /// <summary>Written apart from the editor's own code: every piece of text of the writer that leaves its font or size open. Outside a table nothing counts for what is inside.</summary>
    const string Open = """
        window.leftOpen = html => { const box = document.createElement('template'); box.innerHTML = html; const out = [];
          const go = (n, font, size) => { if (n.nodeType === 3) { if (n.data.trim() && (!font || !size)) out.push(n.data.trim().slice(0, 20) + (font ? '' : ' no font') + (size ? '' : ' no size')); return; }
            if (n.nodeType !== 1 || n.matches('.correspo-signature, .correspo-quote, pre')) return; if (n.tagName === 'TABLE') font = size = false;
            font = font || !!n.style.fontFamily || n.hasAttribute('face'); size = size || !!n.style.fontSize || /^H[1-6]$/.test(n.tagName) || (n.tagName === 'FONT' && n.hasAttribute('size'));
            for (const c of n.childNodes) go(c, font, size); };
          for (const n of box.content.childNodes) go(n, false, false); return out.join(', '); };
        window.plainText = html => { const box = document.createElement('template'); box.innerHTML = html; return box.content.textContent.replace(/\s+/g, ' ').trim(); };
        window.part = (html, what) => { const box = document.createElement('template'); box.innerHTML = html; return [...box.content.querySelectorAll(what)].filter(e => !e.parentElement?.closest(what)).map(e => e.outerHTML).join(''); }; ''
        """;
    Task<string> Js(string code) => stage.JsAsync<string>(code);
    static string Quoted(string text) => System.Text.Json.JsonSerializer.Serialize(text);
    async Task Load(string html, string font = "Segoe UI, Calibri, Segoe UI", double size = 12) { await view.LoadAsync(new EditorDocument(html, FontFamily: font, FontSize: size), none); await stage.Core.ExecuteScriptAsync("editor.focus()"); }
    Task<string> LeftOpen(string html) => Js($"leftOpen({Quoted(html)})");
    /// <summary>Each piece of text with the font and the size it is drawn in.</summary>
    Task<string> Drawn() => Js("(() => { const w = document.createTreeWalker(editor, 4), out = []; for (let n; n = w.nextNode();) if (n.data.trim()) { const s = getComputedStyle(n.parentElement); out.push(n.data.trim() + ' = ' + s.fontFamily.split(',')[0].replace(/\"/g, '') + ' ' + Math.round(parseFloat(s.fontSize) * 7.5) / 10); } return out.join(' | '); })()");
    async Task Paste(string html)
    {
        bool given = false; view.CleanPaste = _ => { given = true; return html; }; string was = await view.HtmlAsync();
        await stage.Core.ExecuteScriptAsync("(()=>{const d=new DataTransfer();d.setData('text/html','x');d.setData('text/plain','x');editor.dispatchEvent(new ClipboardEvent('paste',{clipboardData:d,bubbles:true,cancelable:true}))})()");
        await suite.Until(() => given, "the paste"); for (int i = 0; i < 100 && await view.HtmlAsync() == was; i++) await Task.Delay(10); view.CleanPaste = null;
    }

    public async Task RunAsync(Suite s)
    {
        suite = s; using var host = new SurfaceHost(suite.Folder("fonts")); view = new MailEditorView(host);
        using (stage = new SurfaceStage(view))
        {
            await Load(""); await stage.FocusAsync(); await stage.FrameAsync(); await Js(Open);
            await Pasting(); await Opening(); await Leaving(); await Anything();
        }
    }

    async Task Pasting()
    {
        const string merged = "<div>Kindly find it attached.</div><div><br></div><div><b><u>Please note:</u></b></div><ol><li><div>First point</div></li><li>Second point</li></ol><div>Best wishes,</div>";
        await Load(""); await stage.TypeAsync("Hi Nora,"); await stage.PressAsync("Enter"); await stage.PressAsync("Enter"); await Paste(merged);
        string html = await view.HtmlAsync(); suite.Equal("", await LeftOpen(html), "Paragraphs and a list pasted below typed text say their font and size");
        suite.Equal("Hi Nora, = Segoe UI 12 | Kindly find it attached. = Segoe UI 12 | Please note: = Segoe UI 12 | First point = Segoe UI 12 | Second point = Segoe UI 12 | Best wishes, = Segoe UI 12", await Drawn(), "and look like the typed text");
        suite.Check(!html.Contains("<br></div><ol>") && System.Text.RegularExpressions.Regex.Matches(html, "<div(?![^>]*font-family)[^>]*><br>").Count == 0, "An empty line says them too, because they give it its height", html);
        suite.Equal(html, await view.HtmlAsync(), "Asking for the text again changes nothing");
        await stage.PressAsync("Ctrl+Z"); suite.Equal("Hi Nora, = Segoe UI 12", await Drawn(), "The paste and its font are one undo step");
        await stage.PressAsync("Ctrl+Y"); suite.Equal(html, await view.HtmlAsync(), "and one redo step");

        await Load("<div style=\"font-family: Georgia; font-size: 14pt;\">Written in Georgia. </div>"); await Js("(() => { getSelection().selectAllChildren(editor.firstChild); getSelection().collapseToEnd(); return ''; })()"); await Paste("<div>One</div><div>Two</div>");
        suite.Equal("", await LeftOpen(await view.HtmlAsync()), "Text pasted into a paragraph in another font says its font"); suite.Check((await Drawn()).EndsWith("One = Georgia 14 | Two = Georgia 14") || (await Drawn()).EndsWith("Two = Georgia 14"), "and takes the font of the text around it", await Drawn());
        await Load(""); await view.ExecAsync(EditorCommand.Font, "Verdana"); await view.ExecAsync(EditorCommand.Size, "9"); await Paste("<div>One</div><div>Two</div>");
        suite.Equal("One = Verdana 9 | Two = Verdana 9", await Drawn(), "A font and a size that were just chosen count for pasted text as well");
        await Load("<h1 style=\"font-family: Georgia\">Title</h1>"); await Js("(() => { getSelection().selectAllChildren(editor.firstChild); getSelection().collapseToEnd(); return ''; })()"); await Paste("<div>One</div><div>Two</div>");
        suite.Check((await Drawn()).EndsWith("Two = Segoe UI 12"), "Text pasted behind a heading is ordinary text", await Drawn());

        await Load(""); await Paste("<p style=\"margin:0\"><span style=\"font-family:Cambria;font-size:10pt\">Kept as it was</span></p><p style=\"margin:0;mso-pagination:none\">Says nothing</p>"); html = await view.HtmlAsync();
        suite.Equal("Kept as it was = Cambria 10 | Says nothing = Segoe UI 12", await Drawn(), "Text that keeps its own look keeps it, and only what is missing is added");
        suite.Check(html.Contains("<p style=\"margin:0\"><span style=\"font-family:Cambria;font-size:10pt\">") && html.Contains("margin:0;mso-pagination:none; font-family:"), "Styles that were there stay letter for letter", html);
        await Load(""); await Paste("<table style=\"border-collapse:collapse\"><tbody><tr><td style=\"padding:2pt\">Item</td><td><b>1,250</b></td></tr></tbody></table>"); suite.Equal("", await LeftOpen(await view.HtmlAsync()), "Every cell of a pasted table says its font itself");
        await Load(""); await Paste("<h2>Heading</h2><div>Text</div>"); html = await view.HtmlAsync(); suite.Check(!System.Text.RegularExpressions.Regex.IsMatch(html, "<h2[^>]*font-size") && html.Contains("<h2 style=\"font-family:"), "A heading says its font and keeps the size of a heading", html);
    }

    async Task Opening()
    {
        await Load("Hello Nora<br>A second line<div>And a third</div>"); string html = await view.HtmlAsync(); suite.Equal("", await LeftOpen(html), "Loose lines of a draft from a phone say their font"); suite.Equal("Hello NoraA second lineAnd a third", await Js($"plainText({Quoted(html)})"), "and stay the same words");
        await Load("<div>Typed elsewhere</div><ul><li>One<ul><li>Deeper</li></ul></li></ul><blockquote style=\"margin:0 0 0 8pt\">Loose <b>words</b><div>and a block</div></blockquote>"); suite.Equal("", await LeftOpen(await view.HtmlAsync()), "So do lists in lists and quotes of a draft from another program");
        int told = 0; void Told() => told++; view.Changed += Told; try { await view.HtmlAsync(); await Task.Delay(260); suite.Equal(0, told, "Saying the font is no change that would save the draft"); } finally { view.Changed -= Told; }
        suite.Check(!view.State.CanUndo, "and nothing to undo");
        await Load("<div class=\"correspo-quote\" style=\"text-align: start\">Copied out of an answer</div><ol><li><div class=\"correspo-quote\">An item</div></li></ol><div class=\"correspo-quote\" data-source=\"a@b.example\"><div style=\"border-top: 1pt solid #E1E1E1\"><p><b>From:</b> Nora</p></div><p>Hello</p></div>");
        html = await view.HtmlAsync(); suite.Equal("", await LeftOpen(html), "In a draft where copied text still has the mark of a quoted email, that text says its font"); suite.Equal(1, System.Text.RegularExpressions.Regex.Matches(html, "correspo-quote").Count, "and only the quoted email keeps the mark");
        await view.ReplaceSignatureAsync("mine", "<div>Sam</div>"); html = await view.HtmlAsync(); suite.Check(html.IndexOf("An item", StringComparison.Ordinal) < html.IndexOf("Sam", StringComparison.Ordinal) && html.IndexOf("Sam", StringComparison.Ordinal) < html.IndexOf("From:", StringComparison.Ordinal), "so the signature goes below it, not above", html);
    }

    async Task Leaving()
    {
        const string signature = "<div class=\"correspo-signature\" data-signature=\"mine\"><table><tbody><tr><td style=\"color:#111\">Sam</td></tr></tbody></table></div>", quote = "<div class=\"correspo-quote\" data-source=\"a@b.example\"><div style=\"border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> Nora</p></div><p>Hello</p></div>";
        await Load("<div>Words</div>" + signature + "<div><br></div>" + quote + "<div>Below</div>"); string html = await view.HtmlAsync();
        suite.Check(html.Contains(signature), "A signature stays letter for letter", html); suite.Check(html.Contains(quote), "and so does the quoted email", html); suite.Equal("", await LeftOpen(html), "Text above and below both says its font");
        await Load("<div>Words</div><div id=\"appendonsend\"></div><div style=\"border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> Nora</p></div><p>Hello</p>"); html = await view.HtmlAsync();
        suite.Check(html.EndsWith("<div id=\"appendonsend\"></div><div style=\"border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> Nora</p></div><p>Hello</p>"), "After Outlook's mark everything is quoted, and stays as it is", html);
        await Load("<div>Words</div>" + quote.Replace("data-source=\"a@b.example\"", "style=\"font-family:Aptos,Calibri;font-size:11pt\"").Replace("<p>Hello</p>", "<p id=\"q\"><br></p>")); await Js("(() => { getSelection().collapse(document.getElementById('q'), 0); return ''; })()"); await stage.TypeAsync("My answer");
        suite.Check((await Drawn()).EndsWith("My answer = Segoe UI 12"), "An answer written into the quoted email is in the writer's font", await Drawn());
        await view.LoadAsync(new EditorDocument("<div>Only shown</div>", ReadOnly: true), none); suite.Equal("<div>Only shown</div>", await view.HtmlAsync(), "Text that is only shown stays as it is");
    }

    /// <summary>Documents nobody would think of, always the same ones.</summary>
    async Task Anything()
    {
        var dice = new Random(28122026); int count = 0; List<string> wrong = []; string Word() => "w" + ++count;
        string Style() => dice.Next(6) switch { 0 => " style=\"font-family:Georgia\"", 1 => " style=\"font-size:9pt\"", 2 => " style=\"margin:0;color:#C00000\"", 3 => " style=\"font:10pt Arial\"", _ => "" };
        string Inline(int deep) => dice.Next(deep > 2 ? 2 : 7) switch { 0 or 1 => Word() + " ", 2 => $"<b>{Inline(deep + 1)}</b>", 3 => $"<span{Style()}>{Inline(deep + 1)}</span>", 4 => $"<font face=\"Arial\">{Inline(deep + 1)}</font>", 5 => Word() + "<br>" + Word(), _ => $"<a href=\"https://a.example\">{Word()}</a>" };
        string Block(int deep) => dice.Next(deep > 3 ? 3 : 11) switch
        {
            0 => $"<div{Style()}>{Inline(0)}</div>", 1 => $"<p{Style()}>{Inline(0)}{Inline(0)}</p>", 2 => "<div><br></div>", 3 => $"<h2>{Inline(1)}</h2>", 4 => $"<div class=\"correspo-quote\">{Inline(0)}</div>",
            5 => $"<ul{Style()}><li{Style()}>{Inline(0)}</li><li>{Block(deep + 1)}</li></ul>", 6 => $"<ol><li>{Word()}<ol><li>{Inline(0)}</li></ol></li></ol>", 7 => $"<blockquote{Style()}>{Inline(0)}{Block(deep + 1)}{Word()}</blockquote>",
            8 => $"<table{Style()}><tbody><tr><td{Style()}>{Inline(0)}</td><td>{Block(deep + 1)}</td></tr></tbody></table>", 9 => $"<div{Style()}>{Block(deep + 1)}{Block(deep + 1)}</div>", _ => Inline(0)
        };
        const string tail = "<div class=\"correspo-signature\" data-signature=\"m\"><p>Sam</p></div><div class=\"correspo-quote\" data-source=\"a@b.example\"><div style=\"border-top:solid #E1E1E1 1.0pt\"><p><b>From:</b> N</p></div><p>Hello <b>you</b></p></div>";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 150; i++)
        {
            var made = new StringBuilder(); for (int n = dice.Next(1, 6); n > 0; n--) made.Append(Block(0)); string source = made + (i % 2 == 0 ? tail : "");
            await Load(source); string html = await view.HtmlAsync(), open = await LeftOpen(html);
            if (open != "") wrong.Add($"left open: {open} in {source}"); if (await Js($"plainText({Quoted(html)})") != await Js($"plainText({Quoted(source)})")) wrong.Add("other words: " + source);
            if (i % 2 == 0 && !html.EndsWith(tail)) wrong.Add("the end changed: " + html); if (await view.HtmlAsync() != html) wrong.Add("changes again: " + source); if (view.State.CanUndo) wrong.Add("something to undo: " + source);
        }
        suite.Check(wrong.Count == 0, "In 150 made-up documents no text is left without a font, no word is lost, and signature and quoted email stay letter for letter", string.Join("\n", wrong.Take(3))); suite.Metric("made-up documents", $"150 in {clock.Elapsed.TotalSeconds:N1} s");
        var big = new StringBuilder(); for (int i = 0; i < 4000; i++) big.Append("<p>Paragraph ").Append(i).Append("</p>"); await Load(big.ToString()); clock.Restart(); await view.HtmlAsync(); double first = clock.Elapsed.TotalMilliseconds; clock.Restart(); await view.HtmlAsync();
        suite.Metric("4,000 own paragraphs without a font", $"{first:N0} ms the first time, {clock.Elapsed.TotalMilliseconds:N0} ms after that"); suite.Check(first < 1500, "Even 4,000 paragraphs are done in a moment", $"{first:N0} ms");
    }
}
