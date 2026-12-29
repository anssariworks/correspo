using System.Text;
using Correspo.Surface;

namespace Correspo.Verify;

/// <summary>The words of a mail search, marked in the email that was opened from it.</summary>
public sealed class SurfaceSeekChecks : IChecks
{
    public string Area => "Searched words in the reader";
    public int Minimum => 28;
    public int Order => 104;

    public async Task RunAsync(Suite suite)
    {
        using var host = new SurfaceHost(suite.Folder("seek")); var view = new MailReaderView(host); using var stage = new SurfaceStage(view); int n = 0;
        async Task Show(string body, string head = "") { if (!await view.ShowAsync(SurfaceReaderChecks.Message("seek" + ++n, body, head), SurfaceReaderChecks.none, default)) throw new InvalidOperationException("The email was not shown."); }
        // What is marked, with the one the page is at in brackets.
        Task<string> Marks() => stage.JsAsync<string>("(() => { const here = [...(CSS.highlights.get('correspo-here') ?? [])][0]; return [...(CSS.highlights.get('correspo-found') ?? [])].map(r => here && !r.compareBoundaryPoints(0, here) ? '[' + r + ']' : '' + r).join(' ') })()");
        async Task Finds(string body, string words, string expected, string what) { await Show(body); await view.SeekAsync([.. words.Split('/').Select(SearchWords.Pattern)], true); suite.Equal(expected, await Marks(), what); }
        string filler = string.Concat(Enumerable.Range(1, 120).Select(i => $"<p>Line {i} of the minutes says nothing of interest.</p>"));

        await Finds("<p>The cover is done. Covers and the hardcover, COVER.</p>", "cover", "[cover] Cover COVER", "A word is found from its beginning, whatever its capitals");
        await Finds("<p>Final notes. We need the final approval of the cover.</p>", "final/approval", "Final [final] approval", "Of several things that were asked for, the page goes to where they stand together");
        await Finds("<p>Final notes. We need the final approval of the cover. An approval, final.</p>", "final approval", "[final approval]", "Words side by side are one mark, and neither of them is marked elsewhere");
        await Finds("<p>Including all, we print in spr<b>ing</b>, not inside, or in<br>spring. In autumn too.</p>", "in spring", "[in spring] inspring", "also with a letter in bold and over the end of a line, and “in” is not marked in “Including”");
        await Finds("<p dir=rtl>أرسلنا بالتقرير <b>السنوي</b>، وللتقرير<br>السنوي غلاف. تقرير شهري.</p>", "تقرير سنوي", "[بالتقرير السنوي] وللتقريرالسنوي", "Arabic words are marked with what is written onto them");
        await Finds("<p>Final approval came. Approval of the final.</p>", "\"final approval\"", "[Final approval]", "Words in quotation marks are one piece of text"); await Finds("<p>Plans and plan.</p>", "\"plan\"", "[plan]", "and mean the whole word");
        await Finds("<p>The bud<b>get</b> and the bud</p><p>get.</p>", "budget", "[budget]", "A word that changes its style in the middle is found, and two halves in two lines are not");
        await Finds("<p>Résumé, resume, RÉSUMÉ</p>", "resume", "[Résumé] resume RÉSUMÉ", "Accents make no difference"); await Finds("<p>Resume and résumé</p>", "résumé", "[Resume] résumé", "in either direction");
        await Finds("<p dir=rtl>أحمد ومُراجَعة النسخة، احمد. الموافقة ٢٠٢٦</p>", "احمد/2026", "أحمد [احمد] ٢٠٢٦", "Arabic letters and numbers are found in all their forms");
        await Finds("<p>AR26 | Design-route and design route</p>", "design-route", "[Design-route] design route", "Signs between words are like spaces"); await Finds("<p>a (b) [c] $100 c++ .*</p>", "$100/.*/(b)", "[(b)] $100".Replace("[(b)]", "[b]").Replace("$100", "100"), "Signs in the search are not taken as commands");
        await Finds("<p style='display:none'>cover</p><style>.cover{}</style><p>One cover</p><p style='visibility:hidden'>cover</p>", "cover", "[cover]", "What cannot be seen is not counted"); await Finds("<p>Nothing here</p>", "cover", "", "An email without the words has no marks");
        await Finds("<table><tr><td>co</td><td>ver</td></tr></table>co<br>ver", "cover", "", "Cells and lines keep words apart");

        await Show(filler + "<p id=x>The hospital is in the middle.</p>" + filler + "<p>The hospital again.</p>"); var (at, of) = await view.SeekAsync(["hospital"], true); suite.Equal((1, 2), (at, of), "It says where it is and how many there are");
        async Task<bool> Seen(int which) => await stage.JsAsync<bool>($"(() => {{ const b = [...CSS.highlights.get('correspo-found')][{which}].getBoundingClientRect(); return b.top >= 0 && b.bottom <= innerHeight }})()");
        suite.Check(await Seen(0), "A word in the middle of a long email is brought into view"); suite.Equal((2, 2), await view.SeekOnAsync(false), "The next one"); suite.Check(await Seen(1) && !await Seen(0), "is brought into view as well"); suite.Equal((1, 2), await view.SeekOnAsync(false), "After the last comes the first"); suite.Equal((2, 2), await view.SeekOnAsync(true), "and before the first the last");
        suite.Equal(3, await view.FindAsync("again", false) + await view.FindAsync("hospital", false), "The search of the open email takes over"); suite.Equal("", await Marks(), "and has the page to itself"); await view.SeekAsync(["again"], false); suite.Equal("[again]", await Marks(), "The other way round too");
        view.EndFind(); await Task.Delay(120); suite.Equal("", await Marks(), "Closing it takes the marks away"); suite.Equal((0, 0), await view.SeekOnAsync(false), "and then there is nothing to go to");
        await Show(filler + "<p>hospital</p>"); suite.Equal("", await Marks(), "The next email has none"); await view.SeekAsync(["hospital"], false); suite.Equal(0d, await view.ScrollOffsetAsync(), "Marks alone leave the page where it is"); string before = await stage.JsAsync<string>("document.body.innerHTML"); await view.SeekAsync(["hospital"], true); suite.Check(before == await stage.JsAsync<string>("document.body.innerHTML"), "Nothing in the email is changed by it");
        await Show("<div style='overflow-x:auto;width:300px'><div style='width:3000px;text-align:right'>hospital</div></div>"); await view.SeekAsync(["hospital"], true); suite.Check(await stage.JsAsync<bool>("(() => { const b = [...CSS.highlights.get('correspo-found')][0].getBoundingClientRect(); return b.left >= 0 && b.right <= 320 })()"), "A wide table is moved sideways to show it");

        // A picture above arrives late and pushes the text down.
        var gate = new TaskCompletionSource(); byte[] tall = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='3000'><rect width='200' height='3000' fill='#888'/></svg>");
        var message = SurfaceReaderChecks.Message("seek-late", $"<img src=\"cid\">{filler}<p>The hospital.</p>"); message = message with { Html = message.Html.Replace("\"cid\"", "\"part/one\"") }; int told = 0; view.Found += (_, _) => told++;
        await view.ShowAsync(message, async (_, _) => { await gate.Task; return (tall, "image/svg+xml"); }, default); await view.SeekAsync(["hospital"], true); bool there = await Seen(0); gate.SetResult(); for (int i = 0; i < 50 && !await stage.JsAsync<bool>("document.images[0].naturalHeight > 100"); i++) await Task.Delay(100); await Task.Delay(500); suite.Check(there && await Seen(0), "A picture that arrives later doesn't push the word out of view", $"{there}, told {told}");

        await Show(string.Concat(Enumerable.Range(0, 6000).Select(i => $"<p>Paragraph {i} about the <b>annual</b> budget, with some more words to read and to look through.</p>"))); var clock = System.Diagnostics.Stopwatch.StartNew(); (at, of) = await view.SeekAsync(["budget", "annual"], true); double took = clock.Elapsed.TotalMilliseconds;
        suite.Check(of == 5000 && took < 600, "A very long email is searched without a wait", $"{took:0} ms for half a million letters, {of} marks"); suite.Metric("half a million letters searched and marked", $"{took:0} ms");
    }
}
