using System.Windows.Input;
using System.Windows.Media;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>The grey words after the caret, in the real editor page.</summary>
public sealed class SurfaceSuggestionChecks : IChecks
{
    public string Area => "Suggested words in the editor";
    public int Minimum => 81;
    public int Order => 102;

    const string Font = "font-family: Aptos, Calibri, &quot;Segoe UI&quot;; font-size: 12pt;";
    static string P(string html) => $"<div style=\"{Font}\">{html}</div>";
    static readonly Func<string, CancellationToken, Task<(byte[], string)?>> none = (_, _) => Task.FromResult<(byte[], string)?>(null);
    readonly Dictionary<string, string> known = new()
    {
        ["Than"] = "k you for your patience.", ["Thank you"] = " for your patience.", ["Hi"] = " Dana,", ["Please "] = "let me know.", ["One line. Than"] = "k you.", ["شكرا"] = " جزيلا على ردكم.", ["Thanks شكرا"] = " جزيلا.", ["شكرا Than"] = "k you.",
    };
    readonly List<string> asked = [], answers = []; readonly List<Key> keys = [];
    int delay;
    MailEditorView view = null!; SurfaceStage stage = null!; Suite suite = null!;

    public async Task RunAsync(Suite s)
    {
        suite = s; using var host = new SurfaceHost(suite.Folder("suggested-words")); view = new MailEditorView(host);
        view.Suggest = async line => { asked.Add(line); if (delay > 0) await Task.Delay(delay); return known.GetValueOrDefault(line); };
        view.Suggested += (line, words, taken) => answers.Add($"{line}|{words}|{taken}"); view.SurfaceKey += (_, e) => keys.Add(e.Key);
        using (stage = new SurfaceStage(view))
        {
            await Load(""); await stage.FocusAsync(); await stage.FrameAsync();
            await Shown(); await Taken(); await PutAway(); await Places(); await RightToLeft(); await Pictures();
        }
    }

    async Task Load(string html, bool rtl = false, string back = "#FFFFFF", string ink = "#1B1B1B") { await view.LoadAsync(new EditorDocument(html, rtl, Background: back, Foreground: ink), none); await stage.Core.ExecuteScriptAsync("editor.focus()"); }
    Task<string> Ghost() => stage.JsAsync<string>("document.getElementById('ghost').textContent");
    Task<string> Text() => stage.JsAsync<string>("editor.innerText.replace(/\\u00a0/g,'~').replace(/\\n+$/,'')");
    /// <summary>Longer than the pause and the answer.</summary>
    async Task<string> Wait() { await stage.CdpAsync("Runtime.evaluate", new { expression = "new Promise(r=>setTimeout(r,170))", awaitPromise = true }); await Task.Delay(40); await stage.FrameAsync(); return await Ghost(); }
    async Task<string> Type(string text) { await stage.TypeAsync(text); return await Wait(); }
    /// <summary>A fresh page on which these letters have just been typed, with the grey words behind them.</summary>
    async Task Begin(string text = "Than", string html = "") { await Load(html); answers.Clear(); asked.Clear(); keys.Clear(); await Type(text); }
    Task Caret(string selector, bool end = true) => stage.Core.ExecuteScriptAsync($"(()=>{{const s=getSelection();s.selectAllChildren(document.querySelector('{selector}'));s.collapseTo{(end ? "End" : "Start")}()}})()");

    async Task Shown()
    {
        await Begin(); suite.Equal("k you for your patience.", await Ghost(), "after a short rest the words appear");
        suite.Equal("Than", string.Join('|', asked), "it asks once, about the whole line, and not while letters follow each other");
        var (caret, ghost) = (await stage.JsAsync<double[]>("(()=>{const r=getSelection().getRangeAt(0).getClientRects()[0];return[r.left,r.top,r.bottom]})()"), await stage.BoxAsync("#ghost > span"));
        suite.Check(Math.Abs(caret[0] - ghost[0]) < 1.5 && Math.Abs(caret[1] - ghost[1]) < 1 && Math.Abs(caret[2] - ghost[3]) < 1, "they stand right after the caret, on its line and in its size", $"caret {string.Join(' ', caret)}, words {string.Join(' ', ghost)}");
        suite.Equal("rgb(95, 95, 95)", await stage.JsAsync<string>("getComputedStyle(document.getElementById('ghost')).color"), "in the muted colour");
        suite.Equal("status", await stage.JsAsync<string>("document.getElementById('ghost').getAttribute('role')"), "a screen reader hears them");
        var html = await view.HtmlAsync(); suite.Check(html.Contains("Than") && !html.Contains("patience") && await Ghost() != "", "what is saved and sent doesn't have them", html);
        suite.Equal("Than", await Text(), "nor does the text of the draft"); suite.Equal(false, view.State.HasSelection, "nothing is selected");
        int changes = 0; void Count() => changes++; await Task.Delay(150); view.Changed += Count; known["Thanx"] = "tra words"; await Begin("Thanx"); await Task.Delay(150); int typed = changes; await stage.PressAsync("Escape"); await Task.Delay(200);
        suite.Equal(typed, changes, "the draft isn't saved again because words appear or go"); view.Changed -= Count;
        await Begin(); await stage.PressAsync("Ctrl+A"); suite.Equal("Than", await stage.JsAsync<string>("getSelection().toString()"), "select all, and so a copy, takes the draft only"); suite.Equal("", await Ghost(), "and puts the words away");
        delay = 250; await Begin(); await stage.TypeAsync(" and"); await Task.Delay(400); suite.Equal("", await Wait(), "an answer that comes too late isn't shown"); delay = 0;
        view.Suggest = _ => Task.FromResult<string?>(null); suite.Equal("", await Type(" x"), "without an answer nothing is shown"); view.Suggest = Known();
        Func<string, Task<string?>> Known() => line => { asked.Add(line); return Task.FromResult(known.GetValueOrDefault(line)); };
    }

    async Task Taken()
    {
        await Begin(); await stage.PressAsync("Tab"); suite.Equal("Thank you for your patience.", await Text(), "Tab takes all of them"); suite.Equal("", await Ghost(), "and nothing grey is left");
        suite.Equal(P("Thank you for your patience."), await view.HtmlAsync(), "they become plain text of the paragraph"); await Task.Delay(60); suite.Equal("Than|k you for your patience.|24", string.Join(';', answers), "it is told that they were taken");
        await stage.PressAsync("Ctrl+Z"); suite.Equal("Than", await Text(), "one undo takes back exactly these words"); await stage.PressAsync("Ctrl+Y"); suite.Equal("Thank you for your patience.", await Text(), "and redo brings them back");
        await stage.TypeAsync(" Go"); suite.Equal("Thank you for your patience. Go", (await Text()).Replace('~', ' '), "typing goes on behind them");
        await Begin(); await stage.PressAsync("Right"); suite.Equal("Thank you for your patience.", await Text(), "the right arrow takes them too");
        await Begin(); await stage.PressAsync("Ctrl+Right"); suite.Equal("Thank", await Text(), "Ctrl and the right arrow take one word"); suite.Equal(" you for your patience.", await Ghost(), "and leave the others");
        await stage.PressAsync("Ctrl+Right"); suite.Equal("Thank you", await Text(), "then the next one"); await stage.PressAsync("Left"); await Task.Delay(60); suite.Equal("", await Ghost(), "leaving puts the others away"); suite.Equal("Than|k you for your patience.|5", string.Join(';', answers), "it is told how much was taken");
        await Begin("Thank you"); await stage.PressAsync("Tab"); suite.Equal(P("Thank you for your patience."), await view.HtmlAsync(), "a space before them is an ordinary space");
        await Begin("Please "); suite.Equal("let me know.", await Ghost(), "they also follow a space"); await stage.PressAsync("Tab"); suite.Equal(P("Please let me know."), await view.HtmlAsync(), "and that space is an ordinary one too");
        await Begin("Hello"); await stage.PressAsync("Tab"); suite.Equal("Hello\t", (await stage.JsAsync<string>("editor.textContent")).Replace("\u00a0", "~"), "without words Tab does what it always did");
        await Begin("- Than"); suite.Equal(known["Than"], await Ghost(), "a list that has just begun works too"); known["Item"] = "ised list"; await Load("<ul><li>x</li></ul>"); await Caret("#editor li"); await stage.PressAsync("Enter"); await Type("Item"); await stage.PressAsync("Tab");
        suite.Equal("Itemised list", await stage.JsAsync<string>("[...document.querySelectorAll('#editor li')].at(-1).textContent"), "in a list Tab takes the words before it moves the item");
    }

    async Task PutAway()
    {
        await Begin(); await stage.TypeAsync("k y"); suite.Equal("ou for your patience.", await Ghost(), "typing the same letters shortens them without a flicker"); suite.Equal(1, asked.Count, "and asks nothing new");
        await stage.PressAsync("Tab"); suite.Equal("Thank you for your patience.", await Text(), "the rest can still be taken");
        await Begin(); await Task.Delay(250); await stage.TypeAsync("e"); suite.Equal("", await Ghost(), "another letter puts them away at once"); await Task.Delay(60); suite.Equal("Than|k you for your patience.|0", string.Join(';', answers), "it is told that they were passed over");
        known["Thane"] = "ver"; suite.Equal("", await Type("") + await Ghost(), "and this word is left alone"); known["Thanes "] = "of Cawdor"; suite.Equal("of Cawdor", await Type("s "), "the next word may bring something again");
        await Begin(); int before = keys.Count; await stage.PressAsync("Escape"); suite.Equal("", await Ghost(), "Escape puts them away"); known["Thank"] = " you"; suite.Equal("", await Type("k"), "for this word"); suite.Equal(" for your patience.", await Type(" you"), "and not for the next");
        await Begin(); await stage.PostKeyAsync(0x1B); await Task.Delay(60); suite.Check(!keys.Contains(Key.Escape), "Escape doesn't reach the draft while words are shown"); if (await Ghost() != "") await stage.PressAsync("Escape"); await Task.Delay(60); await stage.PostKeyAsync(0x1B); suite.Check(keys.Contains(Key.Escape), "and does afterwards");
        foreach (var (press, id) in ((string, string)[])[("Left", "the left arrow"), ("Home", "Home"), ("Enter", "Enter"), ("Backspace", "Backspace"), ("Delete", "Delete"), ("Ctrl+B", "a command"), ("Shift+Tab", "Shift and Tab")]) { await Begin(); await stage.PressAsync(press); await Task.Delay(50); suite.Equal("", await Ghost(), id + " puts them away"); }
        suite.Equal("Tha", await Then("Backspace"), "Backspace takes a letter, no more"); await Begin(); await stage.PressAsync("Left"); suite.Equal("Than", await Text(), "the left arrow takes nothing");
        await Begin(html: P("First") + P("Second")); await Load(P("First") + P("Second")); await Caret("#editor > div:last-child"); known["SecondThan"] = "x words"; await Type("Than"); suite.Equal("x words", await Ghost(), "words at the end of a second paragraph");
        await stage.ClickAsync("#editor > div"); await Task.Delay(60); suite.Equal("", await Ghost(), "a click elsewhere puts them away"); suite.Equal("First\nSecondThan", await Text(), "and leaves nothing behind");
        await Begin(); await stage.Core.ExecuteScriptAsync("editor.blur()"); suite.Equal("", await Ghost(), "so does leaving the text"); await Begin(); await view.ReplaceSignatureAsync("s", "<div>Sara</div>"); await Task.Delay(60); suite.Equal("Than", (await Text()).Split('\n')[0], "a signature put in meanwhile takes nothing along");
        await Begin(); await Load(P("Other")); suite.Equal("", await Ghost(), "another draft starts without them");
        async Task<string> Then(string press) { await Begin(); await stage.PressAsync(press); return await Text(); }
    }

    async Task Places()
    {
        await Load(P("Than for all")); await Caret("#editor > div", end: false); known["xThan"] = known["Than"]; await stage.TypeAsync("Than"); suite.Equal("", await Wait(), "never before text that goes on");
        await Load(P("One line.") + P("Thaning")); await stage.Core.ExecuteScriptAsync("getSelection().collapse(document.querySelector('#editor > div:last-child').firstChild,3)"); await stage.TypeAsync("n"); suite.Equal("", await Wait(), "never inside a word");
        await Load($"<div style=\"{Font}\">One line.<br>x</div>"); await Caret("#editor > div"); await stage.PressAsync("Backspace"); suite.Equal(known["Than"], await Type("Than"), "a line break inside a paragraph starts a line");
        const string quote = "<div class=\"correspo-quote\"><div>From: Nora</div><div id=\"q\">Quoted</div></div>"; await Load(P("Text") + quote); await Caret("#q"); known["QuotedThan"] = "x words"; suite.Equal("", await Type("Than"), "never in a quoted email");
        await Load(P("Text") + "<div data-signature=\"own\"><div id=\"q\">Sara</div></div>"); await Caret("#q"); known["SaraThan"] = "x words"; suite.Equal("", await Type("Than"), "never in the signature");
        await Load("<table><tr><td id=\"q\">Cell</td><td>Next</td></tr></table>"); await Caret("#q"); known["CellThan"] = "x words"; suite.Equal("", await Type("Than"), "never in a table, where Tab moves to the next cell");
        await Load(P("See <a id=\"q\" href=\"https://files.example/\">link</a>")); await Caret("#q"); known["See linkThan"] = "x words"; await stage.TypeAsync("Than"); bool inside = await stage.JsAsync<bool>("document.getElementById('q').textContent.endsWith('Than')"); suite.Check((await Wait() == "") == inside, "never in a link", inside.ToString());
        await Begin(""); await stage.CdpAsync("Input.imeSetComposition", new { text = "Than", selectionStart = 4, selectionEnd = 4 }); suite.Equal("", await Wait(), "never while a character is being composed"); await stage.CdpAsync("Input.insertText", new { text = "Than" }); await Wait();
        view.Window(560); await Begin("Hi"); view.Window(760);
        // A page that changes its width puts the words away. On a busy PC it hears of its new width later.
        for (int i = 0; i < 60 && await stage.JsAsync<double>("innerWidth") < 700; i++) await Task.Delay(50); await Task.Delay(150);
        var line = string.Join(' ', Enumerable.Repeat("words", 13)); known[line + " Than"] = "k you for your patience with this rather long line."; await Begin(line + " Than");
        double edge = await stage.JsAsync<double>("editor.lastElementChild.getBoundingClientRect().right"), end = (await stage.BoxAsync("#ghost"))[2]; suite.Check(end <= edge + .1 && (await Ghost()).Length is > 0 and < 50, "only words that fit on the line are offered", $"{end} of {edge}: {await Ghost()}");
        suite.Equal(false, await stage.JsAsync<bool>("document.documentElement.scrollWidth>innerWidth"), "and the page never scrolls sideways for them");
        await Load("", rtl: false); await view.ExecAsync(EditorCommand.Size, "20"); await Type("Hi"); suite.Equal(true, await stage.JsAsync<bool>("Math.abs(parseFloat(getComputedStyle(document.getElementById('ghost')).fontSize)-20*96/72)<.5"), "they have the size that was chosen for the text");
    }

    async Task RightToLeft()
    {
        await Load("", rtl: true); suite.Equal(" جزيلا على ردكم.", await Type("شكرا"), "Arabic is suggested in Arabic"); var (caret, ghost) = (await stage.JsAsync<double>("getSelection().getRangeAt(0).getClientRects()[0].left"), await stage.BoxAsync("#ghost > span"));
        suite.Check(Math.Abs(caret - ghost[2]) < 1.5 && ghost[0] < caret, "to the left of the caret", $"{caret}, {string.Join(' ', ghost)}"); await stage.PressAsync("Left"); suite.Equal("شكرا جزيلا على ردكم.", await Text(), "the left arrow takes it, which points onward there");
        await Load("", rtl: true); await Type("شكرا"); await stage.PressAsync("Ctrl+Left"); suite.Equal("شكرا جزيلا", await Text(), "Ctrl and the left arrow take one word"); await stage.PressAsync("Right"); await Task.Delay(50); suite.Equal("", await Ghost(), "the right arrow goes back and puts the rest away");
        await Begin("Thanks شكرا"); suite.Equal("", await Ghost(), "nothing in a line that mixes both directions"); await Load("", rtl: true); suite.Equal("", await Type("شكرا Than"), "in either order");
    }

    async Task Pictures()
    {
        view.Surround = Color.FromRgb(0xFF, 0xFF, 0xFF); Directory.CreateDirectory(suite.Evidence);
        await Load(P("Hi Dana,") + P("<br>")); await Caret("#editor > div:last-child"); await Type("Than"); await Shot("light"); known["Hi Dana, Than"] = "";
        var tones = SurfaceTones.Current;
        try { SurfaceTones.Current = tones with { Surface = "#1F1F1F", Ink = "#F2F2F2", Sub = "#A6A6A6" }; await Load(P("Hi Dana,") + P("<br>"), back: "#1F1F1F", ink: "#F2F2F2"); await Caret("#editor > div:last-child"); await Type("Than"); await Shot("dark"); suite.Equal("rgb(166, 166, 166)", await stage.JsAsync<string>("getComputedStyle(document.getElementById('ghost')).color"), "on a dark page they have its muted colour"); }
        finally { SurfaceTones.Current = tones; }
        await Load("", rtl: true); await Type("شكرا"); await Shot("arabic"); known["شك"] = "را جزيلا على ردكم."; await Load("", rtl: true); await Type("شك"); await Shot("arabic-word");
        async Task Shot(string name) { var path = Path.Combine(suite.Evidence, $"words-{name}.png"); using (var png = File.Create(path)) await view.CaptureAsync(png); suite.Check(new FileInfo(path).Length > 2000 && await Ghost() != "", "a picture for the eye: " + name); }
    }
}

file static class Sizes { public static void Window(this MailEditorView view, double width) { if (System.Windows.Window.GetWindow(view) is { } w) w.Width = width; } }
