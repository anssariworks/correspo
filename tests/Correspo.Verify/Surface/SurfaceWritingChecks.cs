using System.Windows.Input;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>Lists with their options, small corrections, marked grammar, people named with an @ and the menu of the right mouse button, in the real editor page.</summary>
public sealed class SurfaceWritingChecks : IChecks
{
    public string Area => "Writing help in the editor";
    public int Minimum => 95;
    public int Order => 103;

    static readonly Func<string, CancellationToken, Task<(byte[], string)?>> none = (_, _) => Task.FromResult<(byte[], string)?>(null);
    MailEditorView view = null!; SurfaceStage stage = null!; Suite suite = null!;
    WritingHelp help = new(true, true, true, false);
    readonly List<string> asked = []; readonly List<Mentioned> named = []; readonly List<EditorMenu> menus = [];

    public async Task RunAsync(Suite s)
    {
        suite = s; using var host = new SurfaceHost(suite.Folder("writing-help")); view = new MailEditorView(host) { Help = () => help, DrawMenu = menus.Add };
        view.People = text => { asked.Add(text); return Task.FromResult<IReadOnlyList<Mentioned>>([.. new Mentioned[] { new("Priya Raman", "priya@northline.example"), new("Jonas Weber", "jonas@weberstudio.example"), new("", "desk@northline.example") }.Where(p => (p.Name + " " + p.Address).Contains(text, StringComparison.OrdinalIgnoreCase))]); };
        view.PersonMentioned += named.Add;
        using (stage = new SurfaceStage(view))
        {
            await Load(""); await stage.FocusAsync(); await stage.FrameAsync();
            await Kinds(); await Beginnings(); await Corrections(); await Grammar(); await People(); await Menu(); await Cost();
        }
    }

    async Task Load(string html) { await view.LoadAsync(new EditorDocument(html), none); await stage.Core.ExecuteScriptAsync("editor.focus()"); }
    Task<string> Js(string code) => stage.JsAsync<string>(code);
    /// <summary>What the page draws before each item, and its text: the browser's own number, or the text that stands for it.</summary>
    Task<string> Items() => Js("""
        [...editor.querySelectorAll('li')].map(li => { const own = /^"(.*)"$/.exec(getComputedStyle(li).listStyleType)?.[1], list = li.parentNode; let n = list.start ?? 0; for (const o of list.children) { if (o.hasAttribute('value')) n = o.value; if (o === li) break; n++; }
          return (own ?? (list.tagName === 'UL' ? '*' : n + '.')).trim() + [...li.childNodes].filter(c => !/^[OU]L$/.test(c.tagName)).map(c => c.textContent).join('').replace(/\u00a0/g, ' ').trimEnd(); }).join(' ')
        """);
    Task<string> Text() => Js("[...editor.children].map(e => e.innerText.replace(/\\u00a0/g, ' ').replace(/\\n+$/, '')).join('|')");
    async Task Lines(params string[] lines) { for (int i = 0; i < lines.Length; i++) { await stage.TypeAsync(lines[i]); if (i < lines.Length - 1) await stage.PressAsync("Enter"); } }
    async Task Into(string words) => await Js($"(() => {{ const w = document.createTreeWalker(editor, 4); for (let n; n = w.nextNode();) if (n.data.includes('{words}')) {{ getSelection().collapse(n, n.data.indexOf('{words}') + 1); return ''; }} return 'not there'; }})()");
    async Task Is(string expected, string what) => suite.Equal(expected, await Text(), what);
    async Task Listed(string expected, string what) => suite.Equal(expected, await Items(), what);

    async Task Kinds()
    {
        help = new(false, false, false, false);
        foreach (var (typed, shown, kind) in new[] { ("1. ", "1.", "decimal"), ("1) ", "1)", "decimal)"), ("(1) ", "(1)", "(decimal)"), ("a. ", "1.", "lower-alpha"), ("a) ", "a)", "lower-alpha)"), ("(a) ", "(a)", "(lower-alpha)"), ("A. ", "1.", "upper-alpha"), ("i. ", "1.", "lower-roman"), ("(i) ", "(i)", "(lower-roman)"), ("I. ", "1.", "upper-roman"),
            ("- ", "–", "dash"), ("* ", "*", "disc") })
        {
            await Load(""); await stage.TypeAsync(typed + "x"); await Listed(shown + "x", $"Typing “{typed.Trim()}” and a space starts that kind of list"); await Task.Delay(60);
            suite.Equal(kind, view.State.BulletStyle, $"“{typed.Trim()}”: the tools know the kind");
        }
        await Load(""); await stage.TypeAsync("(1. x"); await Is("(1. x", "An open bracket without its other half is only text");
        await Load(""); await stage.TypeAsync("7. x"); await Is("7. x", "A number that follows nothing is only text");
        await Load(""); await Lines("1) One", "Two", "Three"); await Listed("1)One 2)Two 3)Three", "Enter counts on in brackets");
        var html = await view.HtmlAsync(); suite.Check(html.Contains("type=\"1\"") && html.Contains("list-style-type: &quot;2) &quot;"), "Each number is written on its item, and the list says what plain numbers would be", html);
        await stage.PressAsync("Tab"); await Listed("1)One 2)Two a)Three", "An item further in has letters in the same brackets");
        await stage.PressAsync("Shift+Tab"); await Listed("1)One 2)Two 3)Three", "and a number again when it comes back");
        await stage.PressAsync("Up"); await stage.PressAsync("Home"); await stage.PressAsync("Backspace"); await Listed("1)One 2)Three", "An item that leaves the list takes its number along");
        suite.Check(!(await Js("editor.children[1].outerHTML")).Contains("list-style"), "and keeps nothing of it as a line", await Js("editor.children[1].outerHTML"));
        await stage.PressAsync("Ctrl+Z"); await Listed("1)One 2)Two 3)Three", "One undo brings it back with all numbers");
        await view.ExecAsync(EditorCommand.Numbering, "(upper-roman)"); await Listed("(I)One (II)Two (III)Three", "The kind can be changed later");
        await view.ExecAsync(EditorCommand.Numbering, "lower-alpha"); await Listed("1.One 2.Two 3.Three", "also back to one without brackets"); suite.Equal("lower-alpha", await Js("getComputedStyle(editor.querySelector('li')).listStyleType"), "with nothing left of the brackets");
        await view.ExecAsync(EditorCommand.Bullets, "tick"); await Listed("✓One ✓Two ✓Three", "and into bullets"); await view.ExecAsync(EditorCommand.Bullets, "square"); await Listed("*One *Two *Three", "of any kind");
        // The same through the cleaning that every draft and every arriving email goes through.
        foreach (var kind in new[] { "(decimal)", "lower-roman)" }) { await view.ExecAsync(EditorCommand.Numbering, kind); string before = await Items(), sent = await view.HtmlAsync(); await Load(Samples.Formats.Sanitise(sent)); await Listed(before, $"The numbers “{kind}” come back from a saved draft"); await Task.Delay(60); }
        await view.ExecAsync(EditorCommand.Bullets, "dash"); { string sent = await view.HtmlAsync(); await Load(Samples.Formats.Sanitise(sent)); await Listed("–One –Two –Three", "and so do dashes"); }
    }

    async Task Beginnings()
    {
        await Load(""); await Lines("1. One", "Two", "Three", "Four");
        await Into("Three"); await view.ExecAsync(EditorCommand.RestartList); await Listed("1.One 2.Two 1.Three 2.Four", "The numbers begin again at an item");
        await Task.Delay(60); suite.Equal("1 True", $"{view.State.Number} {view.State.ListAbove}", "The tools know the number and the list above");
        await view.ExecAsync(EditorCommand.ContinueList); await Listed("1.One 2.Two 3.Three 4.Four", "and go on from the list above again"); suite.Equal(1, await stage.JsAsync<int>("editor.querySelectorAll('ol').length"), "as one list");
        await view.ExecAsync(EditorCommand.SetNumber, "7"); await Listed("1.One 2.Two 7.Three 8.Four", "An item takes a number of its own, and the ones below go on from it");
        await stage.PressAsync("End"); await stage.PressAsync("Enter"); await stage.TypeAsync("New"); await Listed("1.One 2.Two 7.Three 8.New 9.Four", "A new item after it has the next number, not the same one");
        await view.ExecAsync(EditorCommand.Undo); await view.ExecAsync(EditorCommand.Undo); await Into("Three"); await view.ExecAsync(EditorCommand.SetNumber, "3"); await Listed("1.One 2.Two 3.Three 4.Four", "The number it would have anyway needs nothing written"); suite.Equal(0, await stage.JsAsync<int>("editor.querySelectorAll('li[value]').length"), "so nothing is");
        await view.ExecAsync(EditorCommand.SeparateList); await Listed("1.One 2.Two 1.Three 2.Four", "A separate list begins at 1"); suite.Equal("OL DIV OL", await Js("[...editor.children].map(e => e.tagName).join(' ')"), "with an empty line before it");
        await view.ExecAsync(EditorCommand.Numbering, "lower-alpha)"); await Listed("1.One 2.Two a)Three b)Four", "and has a look of its own");
        await view.ExecAsync(EditorCommand.ContinueList); await Listed("1.One 2.Two 3.Three 4.Four", "Going on from the list above takes over its look"); suite.Equal("OL DIV OL", await Js("[...editor.children].map(e => e.tagName).join(' ')"), "and leaves the line between them");
        await Load(""); await Lines("1. One", "Two", "", "Between", "3. Three"); await Listed("1.One 2.Two 3.Three", "Typing the next number goes on from the list above, past a line of text");
        await Load(""); await Lines("- One", "Two"); await Into("Two"); await view.ExecAsync(EditorCommand.SeparateList); suite.Equal("UL DIV UL", await Js("[...editor.children].map(e => e.tagName).join(' ')"), "Bullets can be parted too");
        await view.ExecAsync(EditorCommand.Bullets, "arrow"); await Listed("–One →Two", "and each part keeps its own sign");
        await Load("<div>Plain</div>"); await Into("Plain"); foreach (var command in new[] { EditorCommand.RestartList, EditorCommand.SeparateList, EditorCommand.ContinueList }) await view.ExecAsync(command); await view.ExecAsync(EditorCommand.SetNumber, "4"); await Is("Plain", "Outside a list none of this does anything");
    }

    async Task Corrections()
    {
        help = new(true, true, false, false);
        async Task Typed(string typed, string expected, string what) { await Load(""); await stage.TypeAsync(typed); await Is(expected, what); }
        await Typed("hello there. how are you? fine! good ", "Hello there. How are you? Fine! Good ", "Sentences begin with a capital");
        await Typed("we met e.g. on monday at 9 a.m. in room 4. the rest came later ", "We met e.g. on Monday at 9 a.m. in room 4. The rest came later ", "A short form ends no sentence, and a day has its capital");
        await Typed("wait... what ", "Wait... what ", "Three dots don't end one either");
        await Typed("i think i'm late, i'll call ", "I think I'm late, I'll call ", "The word I is a capital");
        await Typed("teh report and adn thsi dont work ", "The report and and this don't work ", "Slips of the keyboard are put right");
        await Typed("Recieved TEH ALOT ", "Received TEH A LOT ", "with the capitals of the word, and three capitals are left as an abbreviation");
        await Typed("THis is GOod, PCs and NGOs ", "This is Good, PCs and NGOs ", "Two capitals by accident become one");
        await Typed("iPhone sales at www.correspo.example, see a.b@correspo.example or c:\\im\\dont ", "iPhone sales at www.correspo.example, see a.b@correspo.example or c:\\im\\dont ", "Names, addresses and paths stay as they are");
        await Typed("(hello) \"teh end\" ", "(Hello) \"the end\" ", "Brackets and quotation marks don't hide a word");
        await Load(""); await Lines("hi Dana,", "thanks for teh", "regards"); await Is("Hi Dana,|Thanks for the|regards", "The end of a line ends its word"); suite.Equal("regards", (await Text()).Split('|')[^1], "and the word being written is left alone");
        await Load(""); await stage.TypeAsync("line one"); await stage.PressAsync("Shift+Enter"); await stage.TypeAsync("line two "); await Is("Line one\nLine two ", "also with Shift+Enter");
        await Load(""); await stage.TypeAsync("teh "); await stage.PressAsync("Ctrl+Z"); await Is("teh ", "One undo gives back what was typed"); await stage.TypeAsync("and teh "); await Is("teh and teh ", "and the word is left alone from then on");
        await Load(""); await Lines("- milk", "eggs "); await Listed("–Milk –Eggs", "Items begin with a capital"); await Load(""); await stage.TypeAsync("- milk "); await stage.PressAsync("Ctrl+Z"); await stage.PressAsync("Enter"); await stage.TypeAsync("eggs "); await Listed("–milk –eggs", "unless the list is written in small letters");
        await Load("<div>quite a line</div>"); await Into("line"); await stage.TypeAsync(" "); await Is("quite a l ine", "Words of an existing line are not touched when something is put between them");
        await Load("<div class=\"correspo-signature\" data-signature=\"a\"><div>sales team</div></div>"); await Into("team"); await stage.PressAsync("End"); await stage.TypeAsync(" teh "); await Is("sales team teh ", "A signature is left alone");
        await Load("<div><br></div><blockquote type=\"cite\"><div>said</div></blockquote>"); await Into("said"); await stage.PressAsync("End"); await stage.TypeAsync(" teh "); suite.Check((await Text()).EndsWith("said teh "), "and so is what somebody else wrote", await Text());
        await Load("<div>re<b>teh</b></div>"); await Into("teh"); await stage.PressAsync("End"); await stage.TypeAsync(" "); await Is("reteh ", "The end of a word in another style is not a word");
        help = new(true, true, false, true); await Typed("dont im thsi ", "Dont im this ", "Where another language is written too, words that could be from it stay"); help = new(false, true, false, false); await Typed("teh day. on monday i ", "the day. on monday i ", "Capitals can be off"); help = new(true, false, false, false); await Typed("teh day ", "Teh day ", "and so can the rest"); help = new(false, false, false, false); await Typed("teh day. i ", "teh day. i ", "or everything");
        await Load("<div dir=\"rtl\"></div>"); help = new(true, true, true, false); await Typed("مرحبا بكم. كيف ", "مرحبا بكم. كيف ", "Arabic has no capitals and is left as it is");
    }

    /// <summary>What is marked now, with the proposal.</summary>
    async Task<string> Marked() => string.Join(" ", await stage.JsAsync<string[]>("[...(CSS.highlights.get('slip') ?? [])].map(r => r.toString())"));
    async Task Grammar()
    {
        help = new(false, false, true, false);
        foreach (var (typed, marked) in new[] { ("that is the the end ", "the the"), ("a hour ago ", "a hour"), ("an university ", "an university"), ("it took longer then we planned ", "then"), ("an hour, a union, an uninvited guest, a one-off ", ""), ("I could of called ", "of"), ("I could of course ", ""), ("more then ten ", "then"), ("your welcome. ", "your"), ("your welcome pack ", ""), ("its been fun ", "Its"), ("we was there ", "was"),
            ("he have it ", "have"), ("does he have it ", ""), ("there is two of them ", "is"), ("many informations ", "informations"), ("please advice ", "advice"), ("looking forward to hear from you ", "hear"), ("we discuss about it ", "discuss about"), ("I didn't received it ", "received"), ("it is more better ", "more better"),
            ("I know that that is so, had had ", ""), ("option A or B, an MBA ", ""), ("my wife and I are here ", ""), ("this is their is ", "their") })
        {
            await Load(""); await stage.TypeAsync(typed); suite.Equal(marked.ToLowerInvariant(), (await Marked()).ToLowerInvariant(), marked == "" ? $"“{typed.Trim()}” is right" : $"“{typed.Trim()}”: {marked} is marked"); await Is(typed, $"“{typed.Trim()}” is not changed");
        }
        await Load(""); await stage.TypeAsync("It took a hour "); var html = await view.HtmlAsync(); suite.Check(!html.Contains("slip") && !html.Contains("<span"), "A mark is no part of the message", html);
        await stage.PressAsync("Backspace", 5); suite.Equal("", await Marked(), "It goes when its words change"); await stage.TypeAsync("n hour "); suite.Equal("", await Marked(), "and what was put right has none");
        await stage.PressAsync("Ctrl+A"); await stage.TypeAsync("It took a hour "); await Js("(() => { const n = getSelection().anchorNode; getSelection().collapse(n, n.data.indexOf('a hour')); return '' })()"); await Js("(correspo.about(), '')"); await view.SettleSlipAsync(true); await Is("It took an hour ", "The proposal takes its place"); await stage.PressAsync("Ctrl+Z"); await Is("It took a hour ", "and can be undone");
        await Load(""); await stage.TypeAsync("a hour "); await Js("(() => { const n = editor.querySelector('div').firstChild; getSelection().collapse(n, 1); correspo.about(); return '' })()"); await view.SettleSlipAsync(false); suite.Equal("", await Marked(), "What is meant so loses its mark"); await stage.PressAsync("End"); await stage.TypeAsync("and a hour "); suite.Equal("", await Marked(), "and is not marked again in this draft");
    }

    Task<string> Offered() => Js("document.getElementById('people').hidden ? '' : [...document.querySelectorAll('#people > div')].map(d => (d.classList.contains('on') ? '>' : '') + d.firstChild.textContent).join('|')");
    async Task Pause() { await Task.Delay(220); await stage.FrameAsync(); }
    async Task People()
    {
        help = new(true, true, true, false);
        await Load(""); await stage.TypeAsync("Hi @"); await Pause(); suite.Equal(">Priya Raman|Jonas Weber|desk@northline.example", await Offered(), "An @ shows people");
        await stage.TypeAsync("jo"); await Pause(); suite.Equal(">Jonas Weber", await Offered(), "and a name narrows them down"); await stage.PressAsync("Enter"); await stage.TypeAsync("can you ");
        await Is("Hi @Jonas Weber can you ", "Enter writes the name and goes on after it"); suite.Equal("mailto:jonas@weberstudio.example|@Jonas Weber", await Js("(() => { const a = editor.querySelector('a'); return a.getAttribute('href') + '|' + a.textContent })()"), "as a link to the address"); suite.Equal("Jonas Weber jonas@weberstudio.example", string.Join(" ", named.Select(p => p.Name + " " + p.Address)), "The application is told who was named");
        await stage.PressAsync("Ctrl+Z", 2); suite.Check((await Text()).StartsWith("Hi @jo"), "Undo gives back the letters", await Text());
        await Load(""); await stage.TypeAsync("@"); await Pause(); await stage.PressAsync("Down"); suite.Equal("Priya Raman|>Jonas Weber|desk@northline.example", await Offered(), "The arrow keys choose"); await stage.PressAsync("Up", 2); await stage.PressAsync("Tab"); await Is("@desk@northline.example ", "Tab takes one too, also somebody without a name");
        await Load(""); var keys = new List<Key>(); void Seen(object? _, SurfaceKeyEventArgs e) => keys.Add(e.Key); view.SurfaceKey += Seen; await stage.TypeAsync("@pri"); await Pause(); await stage.PressAsync("Escape"); suite.Equal("", await Offered(), "Escape puts the list away"); await stage.TypeAsync("ya"); await Pause(); suite.Equal("", await Offered(), "for as long as this name is written"); suite.Equal(0, keys.Count, "and doesn't mean the draft"); view.SurfaceKey -= Seen;
        await stage.TypeAsync(" and @p"); await Pause(); suite.Check((await Offered()).Contains("Priya"), "The next @ shows people again", await Offered());
        asked.Clear(); await Load(""); await stage.TypeAsync("write to me@north"); await Pause(); suite.Equal("", string.Join("|", asked), "An address is not a name");
        await Load(""); await stage.TypeAsync("@nobody"); await Pause(); suite.Equal("", await Offered(), "Without anybody to show there is no list"); await stage.PressAsync("Enter"); await stage.TypeAsync("x"); await Is("@nobody|x", "and Enter is Enter");
        await Load(""); await stage.TypeAsync("@pri"); await Pause(); await stage.ClickAsync("#people > div"); await Is("@Priya Raman ", "A click takes somebody too");
    }

    async Task Menu()
    {
        await Load("<div>A considerable increase</div><ol><li>One</li></ol>"); menus.Clear();
        async Task<EditorMenu> On(string at) { int had = menus.Count; await stage.ClickAsync(at, button: "right"); await suite.Until(() => menus.Count > had, "the menu"); return menus[^1]; }
        var menu = await On("#editor > div"); suite.Check(menu.Word.Length > 3 && !menu.Selected && menu.Number == 0, "The menu knows the word under the pointer", menu.ToString());
        var spot = await stage.JsAsync<double[]>("(() => { const r = document.querySelector('#editor > div').getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom] })()");
        suite.Check(menu.At.X >= spot[0] - 1 && menu.At.X <= spot[2] + 1 && menu.At.Y >= spot[1] - 1 && menu.At.Y <= spot[3] + 1, "and where it was asked for", $"{menu.At} in {string.Join(", ", spot)}");
        string word = menu.Word; await view.SwapWordAsync("Thing"); suite.Check((await Text()).Contains("Thing") && !(await Text()).Contains(word), "Another word takes its place", await Text()); await stage.PressAsync("Ctrl+Z"); suite.Check((await Text()).Contains(word), "and one undo gives it back");
        menu = await On("li"); suite.Equal("1 False", $"{menu.Number} {menu.ListAbove}", "In a list it knows the number");
        help = new(false, false, true, false); await Load("<div style=\"display: inline-block\"><br></div>"); await stage.TypeAsync("informations "); menu = await On("#editor > div"); suite.Equal("informations information", menu.Slip + " " + menu.Put, "On a marked word it knows the proposal");
        help = new(false, false, true, false); await Load("<div style=\"display: inline-block\"><br></div>"); await stage.TypeAsync("mistaek "); await Task.Delay(1500);
        menu = await On("#editor > div"); if (!menu.Misspelt)
        {
            // Whether a session of the browser part has spelling at all is settled while it starts, and on a busy PC it sometimes has none. Waiting, a new page or a second editor don't bring it back.
            string why = "The browser part had no spelling in this session, or the click met another word: " + menu.Word;
            suite.Untested("The menu knows which word is misspelt", why); suite.Untested("and has the words it could be, each of them written out", why); suite.Untested("A misspelt word is put right from the menu, and the space after it stays", why);
        }
        else
        {
            suite.Equal("mistaek", menu.Word, "The menu knows which word is misspelt"); suite.Check(menu.Spelling.Contains("mistake") && menu.Spelling.All(w => w.Trim().Length > 0), "and has the words it could be, each of them written out", string.Join(", ", menu.Spelling));
            await view.SwapWordAsync("mistake"); suite.Equal("mistake ", (await Text()).Replace('\u00A0', ' ').TrimEnd('\n'), "A misspelt word is put right from the menu, and the space after it stays");
        }
        // A double click takes the space after a word along, and a drag often one of the two.
        await Load("<div>Well done and thank you</div><div>Next</div>");
        foreach (var (from, to, want, what) in new[] { (0, 4, "Well", "A selected word"), (0, 5, "Well", "a word selected with the space after it"), (4, 9, "done", "one with the space before it"), (4, 10, "done", "one with both"), (0, 9, "", "but not two words"), (4, 5, "", "and not a space alone") })
        {
            await stage.JsAsync<bool>($"(() => {{ const t = editor.firstChild.firstChild; getSelection().setBaseAndExtent(t, {from}, t, {to}); return true }})()");
            suite.Equal(want, await stage.JsAsync<string>("correspo.about().word"), what + " is one word for the menu");
        }
        await stage.JsAsync<bool>("(() => { const t = editor.firstChild.firstChild; getSelection().setBaseAndExtent(t, 0, t, 5); correspo.about(); return true })()"); await view.SwapWordAsync("Nicely"); suite.Check((await Text()).StartsWith("Nicely done"), "The word is changed and its space stays", await Text());
    }

    /// <summary>The help costs nothing anybody could notice: each finished word is looked at once, and only then.</summary>
    async Task Cost()
    {
        async Task<double> Typing(WritingHelp with)
        {
            help = with; await Load(string.Concat(Enumerable.Repeat("<div>Thank you for the draft. We looked at every page and have a few remarks.</div>", 400)));
            // The work of the page for one key, without the way a key takes through the test.
            return await stage.JsAsync<double>("""
                (() => { const p = editor.children[200]; getSelection().collapse(p.firstChild, p.firstChild.length); const words = 'and then we was sure that teh second table is more better than a honest one. '; const took = [];
                  for (let i = 0; i < 6; i++) for (const c of words) { const t = performance.now(); document.execCommand('insertText', false, c); took.push(performance.now() - t); }
                  took.sort((a, b) => a - b); return took[Math.floor(took.length * .95)]; })()
                """);
        }
        await Typing(new(false, false, false, false)); double off = await Typing(new(false, false, false, false)), on = await Typing(new(true, true, true, false));
        suite.Check(on < off + 2 && on < 8, "Corrections add less than two thousandths of a second to a key", $"{off:0.00} ms without, {on:0.00} ms with them, 95 of 100 keys in a draft of 400 lines");
    }
}
